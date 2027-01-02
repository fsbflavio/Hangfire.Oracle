using System;
using System.Collections.Generic;
using System.Linq;

using Dapper;

using Hangfire.States;
using Hangfire.Storage;

using Xunit;

using static TH.Hangfire.Oracle.Tests.TestStorage;

namespace TH.Hangfire.Oracle.Tests
{
    public class WriteTransactionTests
    {
        private static Dictionary<string, string> Values(params string[] fieldsAndValues) =>
            Enumerable.Range(0, fieldsAndValues.Length / 2).ToDictionary(i => fieldsAndValues[2 * i], i => fieldsAndValues[2 * i + 1]);

        [OracleFact]
        public void JobExpiration_IsSetAndRemoved_OnlyOnTheGivenJob()
        {
            using (var test = new TestStorage())
            {
                var jobId = test.CreateJob();
                var other = test.CreateJob();

                test.Write(t => t.ExpireJob(jobId, TimeSpan.FromHours(3)));
                AssertClose(DateTime.UtcNow.AddHours(3), test.Monitoring.JobDetails(jobId).ExpireAt);

                test.Write(t => t.PersistJob(jobId));
                Assert.Null(test.Monitoring.JobDetails(jobId).ExpireAt);
                AssertClose(DateTime.UtcNow.AddDays(1), test.Monitoring.JobDetails(other).ExpireAt);
            }
        }

        [OracleFact]
        public void SetJobState_ChangesTheCurrentState_AndAddJobStateOnlyTheHistory()
        {
            using (var test = new TestStorage())
            {
                var jobId = test.CreateJob();
                var other = test.CreateJob();
                Assert.Null(test.Connection.GetStateData(jobId));

                test.Write(t => t.SetJobState(jobId, new TestState("First", new Dictionary<string, string> { ["Key"] = "1" }) { Reason = "because" }));
                test.Write(t => t.AddJobState(jobId, new TestState("Second")));

                var state = test.Connection.GetStateData(jobId);
                Assert.Equal("First", state.Name);
                Assert.Equal("because", state.Reason);
                Assert.Equal("1", state.Data["key"]);
                Assert.Equal("First", test.Connection.GetJobData(jobId).State);
                Assert.Equal(new[] { "Second", "First" }, test.Monitoring.JobDetails(jobId).History.Select(h => h.StateName));
                Assert.Null(test.Connection.GetJobData(other).State);
            }
        }

        [OracleFact]
        public void Counters_AreIncrementedAndDecremented()
        {
            using (var test = new TestStorage())
            {
                test.Write(t =>
                {
                    t.IncrementCounter("key");
                    t.IncrementCounter("key");
                    t.IncrementCounter("key", TimeSpan.FromHours(3));
                    t.DecrementCounter("key");
                });
                Assert.Equal(2, test.Connection.GetCounter("key"));
                AssertClose(DateTime.UtcNow.AddHours(3), test.Database.ExecuteScalar<DateTime>("SELECT MIN (EXPIRE_AT) FROM HF_COUNTER"));

                test.Write(t => t.DecrementCounter("negative", TimeSpan.FromHours(5)));
                Assert.Equal(-1, test.Connection.GetCounter("negative"));
                AssertClose(DateTime.UtcNow.AddHours(5), test.Database.ExecuteScalar<DateTime>("SELECT EXPIRE_AT FROM HF_COUNTER WHERE KEY = 'negative'"));
            }
        }

        [OracleFact]
        public void SetItems_AreAddedOnce_AndTheScoreIsUpdated()
        {
            using (var test = new TestStorage())
            {
                test.Write(t =>
                {
                    t.AddToSet("key", "a");
                    t.AddToSet("key", "b", 5.5);
                    t.AddToSet("key", "a", 9);
                    t.AddToSet("other", "a");
                });

                Assert.Equal(2, test.Connection.GetSetCount("key"));
                Assert.Equal("b", test.Connection.GetFirstByLowestScoreFromSet("key", 0, 100));
                Assert.Equal("a", test.Connection.GetFirstByLowestScoreFromSet("key", 9, 9));

                test.Write(t => t.RemoveFromSet("key", "a"));
                Assert.Equal(new[] { "b" }, test.Connection.GetAllItemsFromSet("key"));

                test.Write(t => t.RemoveSet("key"));
                Assert.Empty(test.Connection.GetAllItemsFromSet("key"));
                Assert.Equal(1, test.Connection.GetSetCount("other"));
            }
        }

        [OracleFact]
        public void AddRangeToSet_AddsTheNewItems_WhenSomeAlreadyExist()
        {
            using (var test = new TestStorage())
            {
                test.Write(t => t.AddRangeToSet("key", new List<string>()));
                test.Write(t => t.AddRangeToSet("key", new List<string> { "a", "b" }));
                Assert.Equal(new[] { "a", "b" }, test.Connection.GetAllItemsFromSet("key").OrderBy(x => x));

                test.Write(t => t.AddToSet("key", "a", 7));
                test.Write(t => t.AddRangeToSet("key", new List<string> { "a", "c", "c" }));

                Assert.Equal(new[] { "a", "b", "c" }, test.Connection.GetAllItemsFromSet("key").OrderBy(x => x));
                Assert.Equal("a", test.Connection.GetFirstByLowestScoreFromSet("key", 7, 7));
            }
        }

        [OracleFact]
        public void Hash_IsWrittenUpdatedAndRemoved()
        {
            using (var test = new TestStorage())
            {
                test.Write(t => t.SetRangeInHash("key", Values("a", "1", "b", "2")));
                test.Write(t => t.SetRangeInHash("key", Values("b", "3", "c", "4")));
                test.Write(t => t.SetRangeInHash("other", Values("a", "x")));

                Assert.Equal(Values("a", "1", "b", "3", "c", "4"), test.Connection.GetAllEntriesFromHash("key"));

                test.Write(t => t.RemoveHash("key"));
                Assert.Null(test.Connection.GetAllEntriesFromHash("key"));
                Assert.Equal(1, test.Connection.GetHashCount("other"));
            }
        }

        [OracleFact]
        public void ExpirationOfSetsListsAndHashes_IsSetAndRemoved()
        {
            using (var test = new TestStorage())
            {
                foreach (var key in new[] { "key", "other" })
                {
                    test.Write(t =>
                    {
                        t.AddToSet(key, "a");
                        t.InsertToList(key, "a");
                        t.SetRangeInHash(key, Values("a", "1"));
                    });
                }

                test.Write(t =>
                {
                    t.ExpireSet("key", TimeSpan.FromHours(1));
                    t.ExpireList("key", TimeSpan.FromHours(2));
                    t.ExpireHash("key", TimeSpan.FromHours(3));
                });
                AssertClose(TimeSpan.FromHours(1), test.Connection.GetSetTtl("key"));
                AssertClose(TimeSpan.FromHours(2), test.Connection.GetListTtl("key"));
                AssertClose(TimeSpan.FromHours(3), test.Connection.GetHashTtl("key"));
                AssertNoExpiration(test.Connection, "other");

                test.Write(t =>
                {
                    t.PersistSet("key");
                    t.PersistList("key");
                    t.PersistHash("key");
                });
                AssertNoExpiration(test.Connection, "key");
            }
        }

        private static void AssertNoExpiration(JobStorageConnection connection, string key)
        {
            Assert.Equal(TimeSpan.FromSeconds(-1), connection.GetSetTtl(key));
            Assert.Equal(TimeSpan.FromSeconds(-1), connection.GetListTtl(key));
            Assert.Equal(TimeSpan.FromSeconds(-1), connection.GetHashTtl(key));
        }

        [OracleFact]
        public void Transaction_WritesNothing_UntilItIsCommitted()
        {
            using (var test = new TestStorage())
            {
                var jobId = test.CreateJob();

                using (var transaction = test.Connection.CreateWriteTransaction())
                {
                    transaction.AddToQueue("default", jobId);
                    transaction.SetJobState(jobId, new EnqueuedState());
                    transaction.IncrementCounter("key");
                }

                Assert.Equal(0, test.Rows("HF_JOB_QUEUE") + test.Rows("HF_JOB_STATE") + test.Rows("HF_COUNTER"));
            }
        }
    }
}
