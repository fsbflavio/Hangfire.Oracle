using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Threading;

using Dapper;

using Hangfire.Common;
using Hangfire.Logging;
using Hangfire.States;
using Hangfire.Storage;

using TH.Hangfire.Oracle.JobQueue;

using Xunit;

namespace TH.Hangfire.Oracle.Tests
{
    public class StorageTests
    {
        private static void Write(IStorageConnection connection, Action<JobStorageTransaction> action)
        {
            using (var transaction = (JobStorageTransaction)connection.CreateWriteTransaction())
            {
                action(transaction);
                transaction.Commit();
            }
        }

        [OracleFact]
        public void GetCounter_AddsUpBothTables()
        {
            using (var schema = new OracleSchema())
            {
                var storage = schema.CreateStorage();
                using (var connection = (JobStorageConnection)storage.GetConnection())
                using (var database = schema.Open())
                {
                    Write(connection, t =>
                    {
                        t.IncrementCounter("key");
                        t.IncrementCounter("key");
                        t.IncrementCounter("other");
                    });
                    Assert.Equal(2, connection.GetCounter("key"));

                    database.Execute("INSERT INTO HF_AGGREGATED_COUNTER (ID, KEY, VALUE) VALUES (HF_SEQUENCE.NEXTVAL, 'key', 40)");
                    Assert.Equal(42, connection.GetCounter("key"));
                    Assert.Equal(0, connection.GetCounter("missing"));
                }
            }
        }

        [OracleFact]
        public void TrimList_KeepsTheRequestedRange()
        {
            using (var schema = new OracleSchema())
            using (var connection = (JobStorageConnection)schema.CreateStorage().GetConnection())
            {
                Write(connection, t =>
                {
                    for (var i = 0; i < 6; i++) t.InsertToList("key", i.ToString());
                    t.InsertToList("other", "x");
                });
                var expected = connection.GetRangeFromList("key", 1, 3);

                Write(connection, t => t.TrimList("key", 1, 3));
                Assert.Equal(expected, connection.GetAllItemsFromList("key"));

                Write(connection, t => t.TrimList("key", 0, int.MaxValue));
                Assert.Equal(expected, connection.GetAllItemsFromList("key"));
                Assert.Equal(1, connection.GetListCount("other"));

                Write(connection, t => t.TrimList("key", 10, 20));
                Assert.Equal(0, connection.GetListCount("key"));
            }
        }

        [OracleFact]
        public void RemoveFromList_RemovesEveryItemWithTheValue()
        {
            using (var schema = new OracleSchema())
            using (var connection = (JobStorageConnection)schema.CreateStorage().GetConnection())
            {
                foreach (var value in new[] { "a", new string('a', 4000), new string('a', 40000), "😀" })
                {
                    Write(connection, t =>
                    {
                        t.InsertToList("key", value);
                        t.InsertToList("key", value + "b");
                        t.InsertToList("key", value);
                        t.InsertToList("other", value);
                    });

                    Write(connection, t => t.RemoveFromList("key", value));

                    Assert.Equal(new[] { value + "b" }, connection.GetAllItemsFromList("key"));
                    Assert.Equal(new[] { value }, connection.GetAllItemsFromList("other"));

                    Write(connection, t =>
                    {
                        t.RemoveFromList("key", value + "b");
                        t.RemoveFromList("other", value);
                    });
                    Assert.Equal(0, connection.GetListCount("key") + connection.GetListCount("other"));
                }
            }
        }

        [OracleFact]
        public void QueueRowIdAboveTheIntegerLimit_IsProcessed()
        {
            using (var schema = new OracleSchema())
            using (var connection = schema.Open())
            {
                var queue = new OracleJobQueue(schema.CreateStorage(), new OracleStorageOptions());
                connection.Execute("INSERT INTO HF_JOB (ID) VALUES (1)");
                connection.Execute("INSERT INTO HF_JOB_QUEUE (ID, JOB_ID, QUEUE) VALUES (2147483648, 1, 'default')");

                using (var job = queue.Dequeue(new[] { "default" }, new CancellationTokenSource(TimeSpan.FromSeconds(20)).Token))
                {
                    Assert.Equal("1", job.JobId);
                    job.RemoveFromQueue();
                }

                Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT (*) FROM HF_JOB_QUEUE"));
            }
        }

        [OracleFact]
        public void LongStateReason_IsShortened()
        {
            using (var schema = new OracleSchema())
            {
                var storage = schema.CreateStorage();
                using (var connection = storage.GetConnection())
                {
                    var jobId = connection.CreateExpiredJob(Job.FromExpression(() => Thread.Yield()), new Dictionary<string, string>(), DateTime.UtcNow, TimeSpan.FromDays(1));
                    var reason = new string('é', 200);

                    Write(connection, t =>
                    {
                        t.AddJobState(jobId, new DeletedState { Reason = reason });
                        t.SetJobState(jobId, new DeletedState { Reason = reason });
                    });

                    Assert.Equal(reason.Substring(0, 100), connection.GetStateData(jobId).Reason);
                    Assert.All(storage.GetMonitoringApi().JobDetails(jobId).History, h => Assert.Equal(reason.Substring(0, 100), h.Reason));
                }
            }
        }

        [OracleFact]
        public void JobIdThatIsNotANumber_IsNotFound()
        {
            using (var schema = new OracleSchema())
            {
                var storage = schema.CreateStorage();
                using (var connection = storage.GetConnection())
                {
                    // Oracle converts the id only when there are rows to compare it with.
                    var existing = connection.CreateExpiredJob(Job.FromExpression(() => Thread.Yield()), new Dictionary<string, string> { ["name"] = "value" }, DateTime.UtcNow, TimeSpan.FromDays(1));
                    Write(connection, t => t.SetJobState(existing, new DeletedState()));
                    Assert.NotNull(storage.GetMonitoringApi().JobDetails(existing));

                    foreach (var jobId in new[] { "abc", "", "1.5", "99999999999999999999999999" })
                    {
                        Assert.Null(connection.GetJobData(jobId));
                        Assert.Null(connection.GetStateData(jobId));
                        Assert.Null(connection.GetJobParameter(jobId, "name"));
                        Assert.Null(storage.GetMonitoringApi().JobDetails(jobId));
                    }
                }
            }
        }

        [Fact]
        public void ExpirationManager_GoesOnToTheNextTable_AfterAnError()
        {
            var deletes = new ConcurrentQueue<string>();
            var storage = new OracleStorage(() => new FakeConnection(command =>
            {
                if (command.CommandText.Contains("HF_DISTRIBUTED_LOCK")) return command.Verb == "UPDATE" && !command.IsRenewal ? 0 : 1;

                deletes.Enqueue(command.CommandText);
                if (!command.CommandText.Contains("HF_JOB_PARAMETER")) return 0;
                return deletes.Count == 1 ? 1 : throw new DatabaseException();
            }), new OracleStorageOptions { PrepareSchemaIfNecessary = false });

            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
            {
                new ExpirationManager(storage, TimeSpan.Zero).Execute(timeout.Token);
            }

            Assert.Equal(2, deletes.Count(d => d.Contains("HF_JOB_PARAMETER")));
            Assert.Equal(9, deletes.Count);
        }

        [Fact]
        public void Storage_DeclaresItsComponentsAndFeatures()
        {
            var storage = new OracleStorage(() => new FakeConnection(_ => 0), new OracleStorageOptions { PrepareSchemaIfNecessary = false });

#pragma warning disable 618
            Assert.Equal(new[] { typeof(ExpirationManager), typeof(CountersAggregator) }, storage.GetComponents().Select(c => c.GetType()));
#pragma warning restore 618
            Assert.True(storage.HasFeature(JobStorageFeatures.ExtendedApi));
            Assert.True(storage.HasFeature(JobStorageFeatures.JobQueueProperty));
            Assert.True(storage.HasFeature(JobStorageFeatures.Connection.BatchedGetFirstByLowest));
            Assert.True(storage.HasFeature(JobStorageFeatures.Connection.GetUtcDateTime));
            Assert.True(storage.HasFeature(JobStorageFeatures.Monitoring.DeletedStateGraphs));
            Assert.True(storage.HasFeature(JobStorageFeatures.Monitoring.AwaitingJobs));
            Assert.False(storage.HasFeature(JobStorageFeatures.Transaction.AcquireDistributedLock));
            Assert.Throws<ArgumentNullException>(() => storage.HasFeature(null));
        }

        // A queue outside the database can hand out a job before its transaction is committed.
        [Fact]
        public void Reads_AreLinearizable_UnlessAQueueIsOutsideTheDatabase()
        {
            var storage = new OracleStorage(() => new FakeConnection(_ => 0), new OracleStorageOptions { PrepareSchemaIfNecessary = false });
            Assert.True(storage.LinearizableReads);

            storage.QueueProviders.Add(new ExternalQueueProvider(), new[] { "external" });
            Assert.False(storage.LinearizableReads);
        }

        private class ExternalQueueProvider : IPersistentJobQueueProvider
        {
            public IPersistentJobQueue GetJobQueue() => throw new NotSupportedException();
            public IPersistentJobQueueMonitoringApi GetJobQueueMonitoringApi() => throw new NotSupportedException();
        }

        [Fact]
        public void Log_SaysOracle()
        {
            var log = new ListLog();

            new OracleStorage(() => new FakeConnection(_ => 0), new OracleStorageOptions { PrepareSchemaIfNecessary = false }).WriteOptionsToLog(log);

            Assert.Contains(log.Messages, m => m.Contains("Oracle job storage"));
            Assert.DoesNotContain(log.Messages, m => m.Contains("SQL Server"));
        }

        private class DatabaseException : DbException
        {
        }

        private class ListLog : ILog
        {
            public List<string> Messages { get; } = new List<string>();

            public bool Log(LogLevel logLevel, Func<string> messageFunc, Exception exception = null)
            {
                if (messageFunc != null) Messages.Add(messageFunc());
                return true;
            }
        }
    }
}
