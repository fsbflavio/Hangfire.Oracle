using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Dapper;

using Hangfire;

using Oracle.ManagedDataAccess.Client;

using TH.Hangfire.Oracle.JobQueue;

using Xunit;

namespace TH.Hangfire.Oracle.Tests
{
    public static class QueuedJobs
    {
        public static readonly ConcurrentDictionary<string, int> Executions = new ConcurrentDictionary<string, int>();
        public static readonly ConcurrentDictionary<string, CountdownEvent> Meetings = new ConcurrentDictionary<string, CountdownEvent>();

        public static void Run(string key) => Executions.AddOrUpdate(key, 1, (_, count) => count + 1);

        public static void MeetTheOthers(string key)
        {
            Meetings[key].Signal();
            Meetings[key].Wait(TimeSpan.FromSeconds(30));
        }
    }

    public class JobQueueIntegrationTests
    {
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

        private static BackgroundJobServer StartServer(OracleStorage storage, int workers)
        {
            return new BackgroundJobServer(
                new BackgroundJobServerOptions { WorkerCount = workers, SchedulePollingInterval = TimeSpan.FromSeconds(1) },
                storage);
        }

        private static int QueueChecks(OracleSchema schema)
        {
            using (var admin = new OracleConnection(OracleSchema.AdminConnectionString))
            {
                return admin.ExecuteScalar<int>(
                    "SELECT NVL (SUM (EXECUTIONS), 0) FROM V$SQL WHERE PARSING_SCHEMA_NAME = :SCHEMA AND SQL_TEXT LIKE '%UPDATE HF_JOB_QUEUE%ROWNUM = 1%'",
                    new { SCHEMA = schema.User });
            }
        }

        [OracleFact]
        public void IdleServer_ChecksTheQueueOnceAnInterval_WithAnyNumberOfWorkers()
        {
            using (var schema = new OracleSchema())
            {
                using (StartServer(schema.CreateStorage(new OracleStorageOptions { QueuePollInterval = TimeSpan.FromSeconds(1) }), 20))
                {
                    Assert.True(SpinWait.SpinUntil(() => { Thread.Sleep(200); return QueueChecks(schema) >= 20; }, Timeout));
                    Thread.Sleep(2000);

                    var before = QueueChecks(schema);
                    Thread.Sleep(5000);

                    Assert.InRange(QueueChecks(schema) - before, 2, 8);
                }
            }
        }

        [OracleFact]
        public void IdleWorkers_AllStartJobsOfTheirProcess_WithoutWaitingForTheInterval()
        {
            const int workers = 5;

            using (var schema = new OracleSchema())
            {
                var storage = schema.CreateStorage(new OracleStorageOptions { QueuePollInterval = TimeSpan.FromMinutes(5) });
                var key = Guid.NewGuid().ToString();
                var meeting = QueuedJobs.Meetings[key] = new CountdownEvent(workers);

                using (StartServer(storage, workers))
                {
                    Assert.True(SpinWait.SpinUntil(() => { Thread.Sleep(200); return QueueChecks(schema) >= workers; }, Timeout));
                    Thread.Sleep(1000);

                    var client = new BackgroundJobClient(storage);
                    for (var i = 1; i < workers; i++) client.Enqueue(() => QueuedJobs.MeetTheOthers(key));
                    // The scheduler is part of the same process too.
                    client.Schedule(() => QueuedJobs.MeetTheOthers(key), TimeSpan.FromSeconds(1));

                    Assert.True(meeting.Wait(Timeout), $"{meeting.CurrentCount} of {workers} jobs did not start.");
                }
            }
        }

        [OracleFact]
        public void TwoServers_RunEachJobOnce()
        {
            using (var schema = new OracleSchema())
            {
                var options = new OracleStorageOptions { QueuePollInterval = TimeSpan.FromMilliseconds(200) };
                var first = schema.CreateStorage(options);
                var second = schema.CreateStorage(options);
                var keys = Enumerable.Range(0, 60).Select(_ => Guid.NewGuid().ToString()).ToList();

                using (StartServer(first, 10))
                using (StartServer(second, 10))
                using (var connection = schema.Open())
                {
                    var client = new BackgroundJobClient(first);
                    foreach (var key in keys) client.Enqueue(() => QueuedJobs.Run(key));

                    Assert.True(SpinWait.SpinUntil(() =>
                    {
                        Thread.Sleep(200);
                        return connection.ExecuteScalar<int>("SELECT COUNT (*) FROM HF_JOB WHERE STATE_NAME = 'Succeeded'") == keys.Count;
                    }, TimeSpan.FromSeconds(60)));
                    Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT (*) FROM HF_JOB_QUEUE"));
                }

                Assert.All(keys, key => Assert.Equal(1, QueuedJobs.Executions[key]));
            }
        }

        [OracleFact]
        public void JobWithoutAState_DoesNotHoldItsWorker()
        {
            using (var test = new TestStorage(new OracleStorageOptions { QueuePollInterval = TimeSpan.FromMilliseconds(200) }))
            using (StartServer(test.Storage, 1))
            {
                var jobId = test.CreateJob();
                test.Database.Execute("INSERT INTO HF_JOB_QUEUE (ID, JOB_ID, QUEUE) VALUES (HF_SEQUENCE.NEXTVAL, :ID, 'default')", new { ID = jobId });

                Assert.True(SpinWait.SpinUntil(() => { Thread.Sleep(100); return test.Rows("HF_JOB_QUEUE WHERE FETCHED_AT IS NULL") == 0; }, Timeout));
                Assert.True(
                    SpinWait.SpinUntil(() => { Thread.Sleep(100); return test.Rows("HF_JOB_QUEUE") == 0; }, TimeSpan.FromSeconds(5)),
                    "The worker still waits for the job.");
            }
        }

        [OracleFact]
        public void JobThatIsGivenBack_WakesUpAWaitingWorker()
        {
            using (var test = new TestStorage(new OracleStorageOptions { QueuePollInterval = TimeSpan.FromMinutes(5) }))
            using (var stop = new CancellationTokenSource(Timeout))
            {
                var queues = new[] { "default" };
                var jobId = test.CreateJob();
                test.Write(t => t.AddToQueue("default", jobId));

                var job = test.Connection.FetchNextJob(queues, stop.Token);
                var waiting = Task.Factory.StartNew(() => test.Connection.FetchNextJob(queues, stop.Token), TaskCreationOptions.LongRunning);
                Thread.Sleep(3000);
                Assert.False(waiting.IsCompleted);

                job.Dispose();

                Assert.True(Task.WaitAny(new Task[] { waiting }, TimeSpan.FromSeconds(10)) == 0, "The worker was not woken up.");
                Assert.Equal(jobId, waiting.Result.JobId);
                waiting.Result.RemoveFromQueue();
                waiting.Result.Dispose();
            }
        }

        // A check that never ends would keep the other workers waiting for their turn. Without a database, to read the timeout.
        [Theory]
        [InlineData(null, 30)]
        [InlineData(7, 7)]
        public void QueueCheck_AlwaysHasATimeout(int? configured, int expected)
        {
            var timeouts = new List<int>();
            var options = new OracleStorageOptions { PrepareSchemaIfNecessary = false };
            if (configured.HasValue) options.CommandTimeout = TimeSpan.FromSeconds(configured.Value);

            using (var stop = new CancellationTokenSource())
            {
                var storage = new OracleStorage(() => new FakeConnection(command =>
                {
                    timeouts.Add(command.CommandTimeout);
                    stop.Cancel();
                    return 0;
                }), options);

                Assert.ThrowsAny<OperationCanceledException>(() => new OracleJobQueue(storage, options).Dequeue(new[] { "default" }, stop.Token));
            }

            Assert.Equal(new[] { expected }, timeouts);
        }

        // Without a database, to see when each check happens.
        [Fact]
        public void IntervalBelowTheMinimum_DoesNotFloodTheDatabase()
        {
            var clock = Stopwatch.StartNew();
            var checks = new List<TimeSpan>();
            var options = new OracleStorageOptions { PrepareSchemaIfNecessary = false, QueuePollInterval = TimeSpan.FromMilliseconds(1) };
            var storage = new OracleStorage(() => new FakeConnection(_ =>
            {
                checks.Add(clock.Elapsed);
                return 0;
            }), options);

            using (var stop = new CancellationTokenSource(TimeSpan.FromSeconds(1)))
            {
                Assert.Throws<OperationCanceledException>(() => new OracleJobQueue(storage, options).Dequeue(new[] { "default" }, stop.Token));
            }

            // The first two are immediate: one before the worker waits for its turn, and one when it gets it.
            var pauses = checks.Skip(2).Zip(checks.Skip(1), (next, previous) => (next - previous).TotalMilliseconds).ToList();
            Assert.NotEmpty(pauses);
            Assert.All(pauses, pause => Assert.True(pause > 50, $"Only {pause} ms between two checks."));
        }
    }
}
