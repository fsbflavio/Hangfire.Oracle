using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;

using Hangfire;
using Hangfire.Storage;

using Xunit;

namespace TH.Hangfire.Oracle.Tests
{
    public class JobLifecycleTests
    {
        private static readonly ConcurrentDictionary<string, int> Executions = new ConcurrentDictionary<string, int>();

        private static int Count(string key) => Executions.TryGetValue(key, out var count) ? count : 0;

        public class Jobs
        {
            public void Run(string key) => Executions.AddOrUpdate(key, 1, (_, count) => count + 1);

            [AutomaticRetry(Attempts = 3, DelaysInSeconds = new[] { 1 })]
            public void SucceedOnAttempt(string key, int attempt)
            {
                Run(key);
                if (Count(key) < attempt) throw new InvalidOperationException("Attempt " + Count(key));
            }

            [AutomaticRetry(Attempts = 0)]
            public void Fail(string key)
            {
                Run(key);
                throw new InvalidOperationException("Always fails");
            }
        }

        private static void RunServer(Action<TestStorage, BackgroundJobClient, string> test)
        {
            using (var storage = new TestStorage(new OracleStorageOptions { QueuePollInterval = TimeSpan.FromSeconds(1) }))
            using (new BackgroundJobServer(new BackgroundJobServerOptions { WorkerCount = 2, SchedulePollingInterval = TimeSpan.FromSeconds(1) }, storage.Storage))
            {
                test(storage, new BackgroundJobClient(storage.Storage), Guid.NewGuid().ToString());
            }
        }

        private static void WaitFor(Func<bool> condition, Func<string> state) =>
            Assert.True(SpinWait.SpinUntil(() =>
            {
                Thread.Sleep(200);
                return condition();
            }, TimeSpan.FromSeconds(60)), state());

        private static void WaitForState(TestStorage test, string jobId, string state) =>
            WaitFor(() => test.Connection.GetJobData(jobId).State == state, () => $"The job is in the state '{test.Connection.GetJobData(jobId).State}'.");

        private static string[] History(TestStorage test, string jobId) =>
            test.Monitoring.JobDetails(jobId).History.Select(h => h.StateName).Reverse().ToArray();

        [OracleFact]
        public void DelayedJob_RunsOnce_AfterItsTime() => RunServer((test, client, key) =>
        {
            var later = client.Schedule<Jobs>(x => x.Run(key + "later"), TimeSpan.FromHours(1));
            var jobId = client.Schedule<Jobs>(x => x.Run(key), TimeSpan.FromSeconds(2));

            WaitForState(test, jobId, "Succeeded");

            Assert.Equal(1, Count(key));
            Assert.Equal(new[] { "Scheduled", "Enqueued", "Processing", "Succeeded" }, History(test, jobId));
            Assert.Equal("Scheduled", test.Connection.GetJobData(later).State);
            Assert.Equal(0, Count(key + "later"));
        });

        [OracleFact]
        public void RecurringJob_RunsAgainAndAgain_UntilItIsRemoved() => RunServer((test, client, key) =>
        {
            var manager = new RecurringJobManager(test.Storage);
            manager.AddOrUpdate<Jobs>("every-second", x => x.Run(key), "* * * * * *");
            manager.AddOrUpdate<Jobs>("yearly", x => x.Run(key + "yearly"), Cron.Yearly());

            WaitFor(() => Count(key) >= 2, () => $"The job ran {Count(key)} times.");

            var recurring = test.Connection.GetRecurringJobs();
            Assert.Equal(new[] { "every-second", "yearly" }, recurring.Select(j => j.Id).OrderBy(x => x));
            Assert.NotNull(recurring.Single(j => j.Id == "every-second").LastExecution);

            manager.Trigger("yearly");
            WaitFor(() => Count(key + "yearly") == 1, () => "The triggered job did not run.");

            manager.RemoveIfExists("every-second");
            Assert.Equal("yearly", test.Connection.GetRecurringJobs().Single().Id);
        });

        [OracleFact]
        public void Continuation_RunsAfterItsParent() => RunServer((test, client, key) =>
        {
            var parent = client.Schedule<Jobs>(x => x.Run(key), TimeSpan.FromSeconds(2));
            var child = client.ContinueJobWith<Jobs>(parent, x => x.Run(key + "child"));
            Assert.Equal("Awaiting", test.Connection.GetJobData(child).State);

            WaitForState(test, child, "Succeeded");

            Assert.Equal("Succeeded", test.Connection.GetJobData(parent).State);
            Assert.Equal(1, Count(key));
            Assert.Equal(1, Count(key + "child"));
        });

        [OracleFact]
        public void JobThatFails_IsRetried_UntilItSucceeds() => RunServer((test, client, key) =>
        {
            var jobId = client.Enqueue<Jobs>(x => x.SucceedOnAttempt(key, 3));

            WaitForState(test, jobId, "Succeeded");

            Assert.Equal(3, Count(key));
            Assert.Equal("2", test.Connection.GetJobParameter(jobId, "RetryCount"));
        });

        [OracleFact]
        public void JobWithoutRetries_StaysFailed_AndCanBeRequeuedOrDeleted() => RunServer((test, client, key) =>
        {
            var jobId = client.Enqueue<Jobs>(x => x.Fail(key));

            WaitForState(test, jobId, "Failed");
            Assert.Equal("Always fails", test.Monitoring.FailedJobs(0, 10).Single().Value.ExceptionMessage);

            Assert.True(client.Requeue(jobId));
            WaitFor(() => Count(key) == 2, () => $"The job ran {Count(key)} times.");
            WaitForState(test, jobId, "Failed");

            Assert.True(client.Delete(jobId));
            Assert.Equal("Deleted", test.Connection.GetJobData(jobId).State);
        });
    }
}
