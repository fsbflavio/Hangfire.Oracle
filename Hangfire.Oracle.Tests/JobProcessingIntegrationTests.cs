using System;
using System.Collections.Concurrent;
using System.Threading;

using Hangfire;

using Xunit;

namespace TH.Hangfire.Oracle.Tests
{
    public class JobProcessingIntegrationTests
    {
        private static readonly ConcurrentDictionary<string, int> Executions = new ConcurrentDictionary<string, int>();

        public static void Run(string key) => Executions.AddOrUpdate(key, 1, (_, count) => count + 1);

        [OracleFact]
        public void EnqueuedJob_IsProcessedOnce()
        {
            using (var schema = new OracleSchema())
            {
                var storage = schema.CreateStorage();
                var key = Guid.NewGuid().ToString();
                string jobId;

                using (new BackgroundJobServer(new BackgroundJobServerOptions { WorkerCount = 2 }, storage))
                {
                    jobId = new BackgroundJobClient(storage).Enqueue(() => Run(key));

                    Assert.True(
                        SpinWait.SpinUntil(() => StateOf(storage, jobId) == "Succeeded", TimeSpan.FromSeconds(60)),
                        $"The job is in the state '{StateOf(storage, jobId)}'.");
                }

                Assert.Equal(1, Executions[key]);
            }
        }

        private static string StateOf(JobStorage storage, string jobId)
        {
            Thread.Sleep(200);
            using (var connection = storage.GetConnection())
            {
                return connection.GetJobData(jobId)?.State;
            }
        }
    }
}
