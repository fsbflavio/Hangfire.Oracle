using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

using Dapper;

using Hangfire.Server;
using Hangfire.Storage;

using Xunit;

using static TH.Hangfire.Oracle.Tests.TestStorage;

namespace TH.Hangfire.Oracle.Tests
{
    public class StorageConnectionTests
    {
        private static ServerContext Context(int workers, params string[] queues) => new ServerContext { WorkerCount = workers, Queues = queues };

        [OracleFact]
        public void CreatedJob_IsReadBack()
        {
            using (var test = new TestStorage())
            {
                var jobId = test.CreateJob(parameters: new Dictionary<string, string> { ["first"] = "1", ["second"] = "2" });
                Assert.NotEqual(jobId, test.CreateJob());

                var job = test.Connection.GetJobData(jobId);
                Assert.Equal(nameof(Thread.Sleep), job.Job.Method.Name);
                Assert.Equal(7, job.Job.Args.Single());
                Assert.Null(job.LoadException);
                AssertClose(DateTime.UtcNow, job.CreatedAt);
                Assert.Equal("2", test.Connection.GetJobParameter(jobId, "second"));

                test.Connection.SetJobParameter(jobId, "second", "changed");
                test.Connection.SetJobParameter(jobId, "third", "3");
                Assert.Equal(
                    new[] { "first=1", "second=changed", "third=3" },
                    test.Monitoring.JobDetails(jobId).Properties.Select(p => $"{p.Key}={p.Value}").OrderBy(x => x));
            }
        }

        [OracleFact]
        public void JobWhoseTypeIsMissing_IsReturnedWithTheError()
        {
            using (var test = new TestStorage())
            {
                var jobId = test.CreateJob();
                test.Database.Execute("UPDATE HF_JOB SET INVOCATION_DATA = REPLACE (TO_CHAR (INVOCATION_DATA), 'Thread', 'Missing')");

                var job = test.Connection.GetJobData(jobId);

                Assert.Null(job.Job);
                Assert.NotNull(job.LoadException);
            }
        }

        [OracleFact]
        public void MissingKeysAndJobs_AreEmpty()
        {
            using (var test = new TestStorage())
            {
                var connection = test.Connection;

                Assert.Null(connection.GetJobData("1"));
                Assert.Null(connection.GetStateData("1"));
                Assert.Null(connection.GetJobParameter("1", "name"));
                Assert.Empty(connection.GetAllItemsFromSet("key"));
                Assert.Empty(connection.GetRangeFromSet("key", 0, 10));
                Assert.Null(connection.GetFirstByLowestScoreFromSet("key", 0, 1));
                Assert.Empty(connection.GetAllItemsFromList("key"));
                Assert.Empty(connection.GetRangeFromList("key", 0, 10));
                Assert.Null(connection.GetAllEntriesFromHash("key"));
                Assert.Null(connection.GetValueFromHash("key", "field"));
                Assert.Equal(0, connection.GetSetCount("key") + connection.GetListCount("key") + connection.GetHashCount("key") + connection.GetCounter("key"));
                Assert.Equal(TimeSpan.FromSeconds(-1), connection.GetSetTtl("key"));
            }
        }

        [OracleFact]
        public void SetItems_AreReadByScore()
        {
            using (var test = new TestStorage())
            {
                test.Write(t =>
                {
                    t.AddToSet("key", "third", 3);
                    t.AddToSet("key", "first", 1.5);
                    t.AddToSet("key", "second", 2);
                    t.AddToSet("key", "negative", -1);
                    t.AddToSet("other", "x", 0);
                });

                Assert.Equal(new[] { "negative", "first", "second", "third" }, test.Connection.GetRangeFromSet("key", 0, 10));
                Assert.Equal(new[] { "first", "second" }, test.Connection.GetRangeFromSet("key", 1, 2));
                Assert.Equal("first", test.Connection.GetFirstByLowestScoreFromSet("key", 0, 10));
                Assert.Equal("negative", test.Connection.GetFirstByLowestScoreFromSet("key", -5, 10));
                Assert.Null(test.Connection.GetFirstByLowestScoreFromSet("key", 4, 10));
                Assert.Throws<ArgumentException>(() => test.Connection.GetFirstByLowestScoreFromSet("key", 2, 1));

                Assert.Equal(new[] { "first", "second" }, test.Connection.GetFirstByLowestScoreFromSet("key", 0, 10, 2));
                Assert.Equal(new[] { "first", "second", "third" }, test.Connection.GetFirstByLowestScoreFromSet("key", 0, 10, 1000));
                Assert.Empty(test.Connection.GetFirstByLowestScoreFromSet("key", 4, 10, 2));
                Assert.Throws<ArgumentNullException>(() => test.Connection.GetFirstByLowestScoreFromSet(null, 0, 0, 1));
                Assert.Throws<ArgumentException>(() => test.Connection.GetFirstByLowestScoreFromSet("key", 0, 1, 0));
            }
        }

        [OracleFact]
        public void UtcDateTime_ComesFromTheDatabase()
        {
            using (var test = new TestStorage())
            {
                var now = test.Connection.GetUtcDateTime();

                Assert.Equal(DateTimeKind.Utc, now.Kind);
                TestStorage.AssertClose(DateTime.UtcNow, now);
            }
        }

        // Scheduled and recurring jobs use the time in seconds as the score.
        [OracleFact]
        public void ScoreAsLargeAsATimestamp_IsExact()
        {
            using (var test = new TestStorage())
            {
                const double timestamp = 4102444799;
                test.Write(t => t.AddToSet("key", "a", timestamp));

                Assert.Equal("a", test.Connection.GetFirstByLowestScoreFromSet("key", timestamp, timestamp));
                Assert.Null(test.Connection.GetFirstByLowestScoreFromSet("key", 0, timestamp - 1));
            }
        }

        [OracleFact]
        public void ListItems_AreReadFromTheNewest()
        {
            using (var test = new TestStorage())
            {
                test.Write(t =>
                {
                    foreach (var value in new[] { "a", "b", "c", "d" }) t.InsertToList("key", value);
                    t.InsertToList("other", "x");
                });

                Assert.Equal(new[] { "d", "c", "b", "a" }, test.Connection.GetAllItemsFromList("key"));
                Assert.Equal(new[] { "c", "b" }, test.Connection.GetRangeFromList("key", 1, 2));
                Assert.Equal(4, test.Connection.GetListCount("key"));
            }
        }

        [OracleFact]
        public void Hash_IsWrittenAndUpdated_WithoutATransaction()
        {
            using (var test = new TestStorage())
            {
                test.Connection.SetRangeInHash("key", new Dictionary<string, string> { ["a"] = "1", ["b"] = "2" });
                test.Connection.SetRangeInHash("key", new Dictionary<string, string> { ["b"] = "3" });

                Assert.Equal(2, test.Connection.GetHashCount("key"));
                Assert.Equal("1", test.Connection.GetValueFromHash("key", "a"));
                Assert.Equal("3", test.Connection.GetValueFromHash("key", "b"));
                Assert.Null(test.Connection.GetValueFromHash("key", "c"));
            }
        }

        [OracleFact]
        public void Servers_AreAnnouncedAndRemoved()
        {
            using (var test = new TestStorage())
            {
                test.Connection.AnnounceServer("first", Context(3, "default", "critical"));
                test.Connection.AnnounceServer("second", Context(1, "default"));

                var server = test.Monitoring.Servers().Single(s => s.Name == "first");
                Assert.Equal(3, server.WorkersCount);
                Assert.Equal(new[] { "default", "critical" }, server.Queues);
                AssertClose(DateTime.UtcNow, server.StartedAt);
                AssertClose(DateTime.UtcNow, server.Heartbeat);

                test.Connection.RemoveServer("second");
                Assert.Equal("first", test.Monitoring.Servers().Single().Name);
            }
        }

        [OracleFact]
        public void ServerThatIsAnnouncedAgain_UpdatesItsData()
        {
            using (var test = new TestStorage())
            {
                test.Connection.AnnounceServer("server", Context(3, "default"));
                test.Connection.AnnounceServer("server", Context(5, "critical"));

                var server = test.Monitoring.Servers().Single();
                Assert.Equal(5, server.WorkersCount);
                Assert.Equal(new[] { "critical" }, server.Queues);
            }
        }

        [OracleFact]
        public void OnlyServersWithoutAHeartbeat_TimeOut()
        {
            using (var test = new TestStorage())
            {
                test.Connection.AnnounceServer("alive", Context(1, "default"));
                test.Connection.AnnounceServer("stopped", Context(1, "default"));
                test.Database.Execute("UPDATE HF_SERVER SET LAST_HEART_BEAT = LAST_HEART_BEAT - INTERVAL '10' MINUTE");
                test.Connection.Heartbeat("alive");

                Assert.Equal(0, test.Connection.RemoveTimedOutServers(TimeSpan.FromMinutes(20)));
                Assert.Equal(1, test.Connection.RemoveTimedOutServers(TimeSpan.FromMinutes(5)));
                Assert.Equal("alive", test.Monitoring.Servers().Single().Name);
                Assert.Throws<ArgumentException>(() => test.Connection.RemoveTimedOutServers(TimeSpan.FromMinutes(-5)));
            }
        }

        [OracleFact]
        public void NextJob_ComesOnlyFromTheGivenQueues()
        {
            using (var test = new TestStorage())
            {
                var jobs = new[] { "first", "second", "third" }.ToDictionary(queue => queue, _ => test.CreateJob());
                test.Write(t =>
                {
                    foreach (var job in jobs) t.AddToQueue(job.Key, job.Value);
                });

                using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
                {
                    var fetched = new List<string>();
                    for (var i = 0; i < 2; i++)
                    {
                        using (var job = test.Connection.FetchNextJob(new[] { "first", "third" }, timeout.Token))
                        {
                            fetched.Add(job.JobId);
                            job.RemoveFromQueue();
                        }
                    }

                    Assert.Equal(new[] { jobs["first"], jobs["third"] }.OrderBy(x => x), fetched.OrderBy(x => x));
                }

                using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1)))
                {
                    Assert.ThrowsAny<OperationCanceledException>(() => test.Connection.FetchNextJob(new[] { "first", "third" }, timeout.Token));
                }

                Assert.Equal(1, test.Rows("HF_JOB_QUEUE"));
            }
        }

        [OracleFact]
        public void DistributedLock_ExcludesAnotherConnection_UntilItIsReleased()
        {
            using (var test = new TestStorage())
            using (var other = test.Storage.GetConnection())
            {
                using (test.Connection.AcquireDistributedLock("resource", TimeSpan.Zero))
                {
                    Assert.ThrowsAny<DistributedLockTimeoutException>(() => other.AcquireDistributedLock("resource", TimeSpan.Zero));
                    other.AcquireDistributedLock("another", TimeSpan.Zero).Dispose();
                }

                other.AcquireDistributedLock("resource", TimeSpan.Zero).Dispose();
            }
        }
    }
}
