using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

using Dapper;

using Hangfire.Common;
using Hangfire.Server;
using Hangfire.States;

using Xunit;

using static TH.Hangfire.Oracle.Tests.TestStorage;

namespace TH.Hangfire.Oracle.Tests
{
    public class MonitoringApiTests
    {
        private static void AssertJob(Job job) => Assert.Equal(nameof(Thread.Sleep), job.Method.Name);

        [OracleFact]
        public void EmptyStorage_HasNothingToShow()
        {
            using (var test = new TestStorage())
            {
                var api = test.Monitoring;

                Assert.Empty(api.Queues());
                Assert.Empty(api.Servers());
                Assert.Null(api.JobDetails("1"));
                Assert.Empty(api.EnqueuedJobs("default", 0, 10));
                Assert.Empty(api.FetchedJobs("default", 0, 10));
                Assert.Empty(api.ProcessingJobs(0, 10));
                Assert.Empty(api.ScheduledJobs(0, 10));
                Assert.Empty(api.SucceededJobs(0, 10));
                Assert.Empty(api.FailedJobs(0, 10));
                Assert.Empty(api.DeletedJobs(0, 10));
                Assert.Equal(0, api.EnqueuedCount("default") + api.FetchedCount("default"));
                Assert.Equal(0, api.ScheduledCount() + api.FailedCount() + api.ProcessingCount() + api.SucceededListCount() + api.DeletedListCount());

                var statistics = api.GetStatistics();
                Assert.Equal(0, statistics.Enqueued + statistics.Succeeded + statistics.Deleted + statistics.Recurring + statistics.Servers + statistics.Queues);
            }
        }

        [OracleFact]
        public void JobsOfEachState_AreListedAndCounted()
        {
            using (var test = new TestStorage())
            {
                var processing = test.CreateJob(TestState.Processing("server"));
                var scheduled = test.CreateJob(new ScheduledState(TimeSpan.FromHours(3)));
                var succeeded = test.CreateJob(new SucceededState("result", 100, 20));
                var failed = test.CreateJob(new FailedState(new InvalidOperationException("went wrong")) { Reason = "because" });
                var deleted = test.CreateJob(new DeletedState());
                var api = test.Monitoring;

                var processingJob = api.ProcessingJobs(0, 10).Single();
                Assert.Equal(processing, processingJob.Key);
                AssertJob(processingJob.Value.Job);
                Assert.Equal("server", processingJob.Value.ServerId);
                AssertClose(DateTime.UtcNow, processingJob.Value.StartedAt);

                var scheduledJob = api.ScheduledJobs(0, 10).Single();
                Assert.Equal(scheduled, scheduledJob.Key);
                AssertJob(scheduledJob.Value.Job);
                AssertClose(DateTime.UtcNow.AddHours(3), scheduledJob.Value.EnqueueAt);
                AssertClose(DateTime.UtcNow, scheduledJob.Value.ScheduledAt);

                var succeededJob = api.SucceededJobs(0, 10).Single();
                Assert.Equal(succeeded, succeededJob.Key);
                AssertJob(succeededJob.Value.Job);
                Assert.Contains("result", (string)succeededJob.Value.Result);
                Assert.Equal(120, succeededJob.Value.TotalDuration);
                AssertClose(DateTime.UtcNow, succeededJob.Value.SucceededAt);

                var failedJob = api.FailedJobs(0, 10).Single();
                Assert.Equal(failed, failedJob.Key);
                AssertJob(failedJob.Value.Job);
                Assert.Equal("because", failedJob.Value.Reason);
                Assert.Equal("went wrong", failedJob.Value.ExceptionMessage);
                Assert.Equal(typeof(InvalidOperationException).FullName, failedJob.Value.ExceptionType);
                Assert.Contains("went wrong", failedJob.Value.ExceptionDetails);
                AssertClose(DateTime.UtcNow, failedJob.Value.FailedAt);

                var deletedJob = api.DeletedJobs(0, 10).Single();
                Assert.Equal(deleted, deletedJob.Key);
                AssertJob(deletedJob.Value.Job);
                AssertClose(DateTime.UtcNow, deletedJob.Value.DeletedAt);

                Assert.Equal(new long[] { 1, 1, 1, 1, 1 }, new[] { api.ProcessingCount(), api.ScheduledCount(), api.SucceededListCount(), api.FailedCount(), api.DeletedListCount() });
            }
        }

        [OracleFact]
        public void JobLists_ArePaged_FromTheNewest()
        {
            using (var test = new TestStorage())
            {
                var ids = Enumerable.Range(0, 5).Select(_ => test.CreateJob(new DeletedState())).Reverse().ToList();

                Assert.Equal(ids.Take(2), test.Monitoring.DeletedJobs(0, 2).Select(j => j.Key));
                Assert.Equal(ids.Skip(2).Take(2), test.Monitoring.DeletedJobs(2, 2).Select(j => j.Key));
                Assert.Equal(ids.Skip(4), test.Monitoring.DeletedJobs(4, 2).Select(j => j.Key));
            }
        }

        [OracleFact]
        public void CountOfEachState_StopsAtTheDashboardLimit()
        {
            using (var test = new TestStorage(new OracleStorageOptions { DashboardJobListLimit = 2 }))
            {
                for (var i = 0; i < 3; i++) test.CreateJob(new DeletedState());
                Assert.Equal(2, test.Monitoring.DeletedListCount());
            }

            using (var test = new TestStorage(new OracleStorageOptions { DashboardJobListLimit = null }))
            {
                for (var i = 0; i < 3; i++) test.CreateJob(new DeletedState());
                Assert.Equal(3, test.Monitoring.DeletedListCount());
            }
        }

        [OracleFact]
        public void EnqueuedJobs_AreListedInTheOrderOfTheQueue()
        {
            using (var test = new TestStorage())
            {
                var ids = Enumerable.Range(0, 8).Select(_ => test.CreateJob(new EnqueuedState())).ToList();
                var queued = new[] { 5, 2, 7, 0, 6, 1, 4, 3 }.Select(i => ids[i]).ToList();
                test.Write(t => queued.ForEach(id => t.AddToQueue("default", id)));
                test.Write(t => t.AddToQueue("another", ids[0]));
                var api = test.Monitoring;

                Assert.Equal(queued, api.EnqueuedJobs("default", 0, 10).Select(j => j.Key));
                Assert.Equal(queued.Skip(3).Take(2), api.EnqueuedJobs("default", 3, 2).Select(j => j.Key));
                Assert.Equal(8, api.EnqueuedCount("default"));

                var job = api.EnqueuedJobs("another", 0, 10).Single().Value;
                AssertJob(job.Job);
                Assert.Equal(EnqueuedState.StateName, job.State);
                AssertClose(DateTime.UtcNow, job.EnqueuedAt);

                var queues = api.Queues();
                Assert.Equal(new[] { "another", "default" }, queues.Select(q => q.Name));
                Assert.Equal(new long[] { 1, 8 }, queues.Select(q => q.Length));
                Assert.Equal(queued.Take(5), queues[1].FirstJobs.Select(j => j.Key));
            }
        }

        [OracleFact]
        public void JobDetails_HaveEverythingAboutTheJob()
        {
            using (var test = new TestStorage())
            {
                var jobId = test.CreateJob(new ScheduledState(TimeSpan.FromHours(1)), new Dictionary<string, string> { ["name"] = "value" });
                test.Write(t => t.SetJobState(jobId, new EnqueuedState("default") { Reason = "because" }));

                var job = test.Monitoring.JobDetails(jobId);

                AssertJob(job.Job);
                AssertClose(DateTime.UtcNow, job.CreatedAt);
                AssertClose(DateTime.UtcNow.AddDays(1), job.ExpireAt);
                Assert.Equal("value", job.Properties["name"]);
                Assert.Equal(new[] { "Enqueued", "Scheduled" }, job.History.Select(h => h.StateName));
                Assert.Equal("because", job.History[0].Reason);
                Assert.Equal("default", job.History[0].Data["queue"]);
                AssertClose(DateTime.UtcNow, job.History[0].CreatedAt);
            }
        }

        [OracleFact]
        public void Statistics_CountEverything()
        {
            using (var test = new TestStorage())
            {
                var enqueued = test.CreateJob(new EnqueuedState());
                test.CreateJob(TestState.Processing("server"));
                test.CreateJob(new ScheduledState(TimeSpan.FromHours(1)));
                test.CreateJob(new FailedState(new InvalidOperationException()));
                test.Connection.AnnounceServer("server", new ServerContext { WorkerCount = 1, Queues = new[] { "default" } });
                test.Write(t =>
                {
                    t.AddToQueue("default", enqueued);
                    t.AddToSet("recurring-jobs", "one");
                    t.AddToSet("recurring-jobs", "two");
                    t.IncrementCounter("stats:succeeded");
                    t.IncrementCounter("stats:deleted");
                });
                test.Database.Execute("INSERT INTO HF_AGGREGATED_COUNTER (ID, KEY, VALUE) VALUES (HF_SEQUENCE.NEXTVAL, 'stats:succeeded', 10)");

                var statistics = test.Monitoring.GetStatistics();

                Assert.Equal(
                    new long[] { 1, 1, 1, 1, 1, 1, 2, 11, 1 },
                    new[] { statistics.Enqueued, statistics.Processing, statistics.Scheduled, statistics.Failed, statistics.Servers, statistics.Queues, statistics.Recurring, statistics.Succeeded, statistics.Deleted });
            }
        }

        [OracleFact]
        public void Graphs_ShowTheLastWeekAndTheLastDay()
        {
            using (var test = new TestStorage())
            {
                var now = DateTime.UtcNow;
                void Add(string key, int value) => test.Database.Execute("INSERT INTO HF_AGGREGATED_COUNTER (ID, KEY, VALUE) VALUES (HF_SEQUENCE.NEXTVAL, :KEY, :VALUE)", new { KEY = key, VALUE = value });
                Add($"stats:succeeded:{now.AddDays(-2):yyyy-MM-dd}", 3);
                Add($"stats:failed:{now.AddDays(-3):yyyy-MM-dd}", 4);
                Add($"stats:succeeded:{now.AddHours(-5):yyyy-MM-dd-HH}", 5);
                Add($"stats:failed:{now.AddHours(-6):yyyy-MM-dd-HH}", 6);
                var api = test.Monitoring;

                void AssertGraph(IDictionary<DateTime, long> graph, int points, DateTime expected, string format, long value)
                {
                    Assert.Equal(points, graph.Count);
                    var point = graph.Single(p => p.Value != 0);
                    Assert.Equal(value, point.Value);
                    Assert.Equal(expected.ToString(format), point.Key.ToString(format));
                }

                AssertGraph(api.SucceededByDatesCount(), 7, now.AddDays(-2), "yyyy-MM-dd", 3);
                AssertGraph(api.FailedByDatesCount(), 7, now.AddDays(-3), "yyyy-MM-dd", 4);
                AssertGraph(api.HourlySucceededJobs(), 24, now.AddHours(-5), "yyyy-MM-dd-HH", 5);
                AssertGraph(api.HourlyFailedJobs(), 24, now.AddHours(-6), "yyyy-MM-dd-HH", 6);
            }
        }
    }
}
