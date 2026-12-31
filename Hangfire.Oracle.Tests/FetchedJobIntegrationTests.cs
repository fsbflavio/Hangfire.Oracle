using System;
using System.Collections.Concurrent;
using System.Data;
using System.Diagnostics;
using System.Threading;

using Dapper;

using Hangfire;

using TH.Hangfire.Oracle.JobQueue;

using Xunit;

namespace TH.Hangfire.Oracle.Tests
{
    public class FetchedJobIntegrationTests
    {
        private static readonly string[] Queues = { "default" };
        private static readonly ConcurrentDictionary<string, int> Executions = new ConcurrentDictionary<string, int>();

        public static void RunFor(string key, int milliseconds)
        {
            Executions.AddOrUpdate(key, 1, (_, count) => count + 1);
            Thread.Sleep(milliseconds);
        }

        private static OracleStorageOptions ShortTimeout() => new OracleStorageOptions
        {
            InvisibilityTimeout = TimeSpan.FromSeconds(3),
            QueuePollInterval = TimeSpan.FromMilliseconds(500)
        };

        private static void EnqueueOne(OracleJobQueue queue, IDbConnection connection)
        {
            connection.Execute("INSERT INTO HF_JOB (ID) VALUES (1)");
            queue.Enqueue(connection, "default", "1");
        }

        private static CancellationToken WaitAtMost(int seconds) => new CancellationTokenSource(TimeSpan.FromSeconds(seconds)).Token;

        [OracleFact]
        public void JobLongerThanTheTimeout_IsProcessedOnce_WithTwoServers()
        {
            using (var schema = new OracleSchema())
            {
                var key = Guid.NewGuid().ToString();
                var first = schema.CreateStorage(ShortTimeout());
                var second = schema.CreateStorage(ShortTimeout());
                var options = new BackgroundJobServerOptions { WorkerCount = 1 };

                using (new BackgroundJobServer(options, first))
                using (new BackgroundJobServer(options, second))
                {
                    var jobId = new BackgroundJobClient(first).Enqueue(() => RunFor(key, 10000));

                    var succeeded = SpinWait.SpinUntil(() =>
                    {
                        Thread.Sleep(200);
                        using (var connection = first.GetConnection())
                        {
                            return connection.GetJobData(jobId)?.State == "Succeeded";
                        }
                    }, TimeSpan.FromSeconds(60));

                    Assert.True(succeeded);
                }

                Assert.Equal(1, Executions[key]);
            }
        }

        [OracleFact]
        public void JobOfACrashedWorker_IsFetchedAgain_OnlyAfterTheTimeout()
        {
            using (var schema = new OracleSchema())
            using (var connection = schema.Open())
            {
                var queue = new OracleJobQueue(schema.CreateStorage(), ShortTimeout());
                EnqueueOne(queue, connection);
                connection.Execute("UPDATE HF_JOB_QUEUE SET FETCHED_AT = SYS_EXTRACT_UTC (SYSTIMESTAMP), FETCH_TOKEN = 'crashed'");
                var waiting = Stopwatch.StartNew();

                using (var job = queue.Dequeue(Queues, WaitAtMost(30)))
                {
                    Assert.Equal("1", job.JobId);
                    Assert.InRange(waiting.Elapsed.TotalSeconds, 2, 15);
                }
            }
        }

        [OracleFact]
        public void PreviousWorker_NeitherRemovesNorRequeuesAJobThatWasTakenOver()
        {
            using (var schema = new OracleSchema())
            using (var connection = schema.Open())
            {
                var queue = new OracleJobQueue(schema.CreateStorage(), new OracleStorageOptions());
                EnqueueOne(queue, connection);

                using (var removed = queue.Dequeue(Queues, WaitAtMost(30)))
                {
                    connection.Execute("UPDATE HF_JOB_QUEUE SET FETCH_TOKEN = 'other worker'");
                    removed.RemoveFromQueue();
                }

                Assert.Equal(1, FetchedByOtherWorker(connection));

                connection.Execute("UPDATE HF_JOB_QUEUE SET FETCHED_AT = NULL");
                using (queue.Dequeue(Queues, WaitAtMost(30)))
                {
                    connection.Execute("UPDATE HF_JOB_QUEUE SET FETCH_TOKEN = 'other worker'");
                }

                Assert.Equal(1, FetchedByOtherWorker(connection));
            }
        }

        [OracleFact]
        public void DisposedJob_GoesBackToTheQueue()
        {
            using (var schema = new OracleSchema())
            using (var connection = schema.Open())
            {
                var queue = new OracleJobQueue(schema.CreateStorage(), new OracleStorageOptions());
                EnqueueOne(queue, connection);

                queue.Dequeue(Queues, WaitAtMost(30)).Dispose();

                using (var job = queue.Dequeue(Queues, WaitAtMost(30)))
                {
                    job.RemoveFromQueue();
                }

                Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT (*) FROM HF_JOB_QUEUE"));
            }
        }

        private static int FetchedByOtherWorker(IDbConnection connection) =>
            connection.ExecuteScalar<int>("SELECT COUNT (*) FROM HF_JOB_QUEUE WHERE FETCH_TOKEN = 'other worker' AND FETCHED_AT IS NOT NULL");
    }
}
