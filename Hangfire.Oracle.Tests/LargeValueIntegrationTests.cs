using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

using Hangfire;
using Hangfire.Common;
using Hangfire.States;
using Hangfire.Storage;

using Xunit;

namespace TH.Hangfire.Oracle.Tests
{
    public class LargeValueIntegrationTests
    {
        public static string Return(int length) => new string('r', length);

        public static void Accept(string value)
        {
        }

        private static IEnumerable<string> Values()
        {
            foreach (var length in new[] { 1, 2001, 4000, 4001, 5000, 32767, 32768, 40000 })
            {
                yield return new string('a', length);
                yield return new string('é', length);
                yield return string.Concat(Enumerable.Repeat("😀", length / 2 + 1));
            }
        }

        private static string Describe(string value) => $"{value.Length} x '{value.Substring(0, Math.Min(2, value.Length))}'";

        // Collects the failures, so one run shows every size that a write path cannot save.
        private static void AssertSaved(Func<JobStorageConnection, string, string> saveAndRead)
        {
            using (var schema = new OracleSchema())
            using (var connection = (JobStorageConnection)schema.CreateStorage().GetConnection())
            {
                var failures = new List<string>();
                foreach (var value in Values())
                {
                    try
                    {
                        if (saveAndRead(connection, value) != value) failures.Add($"{Describe(value)}: changed");
                    }
                    catch (Exception ex)
                    {
                        failures.Add($"{Describe(value)}: {ex.Message}");
                    }
                }

                Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
            }
        }

        private static string CreateJob(IStorageConnection connection, string argument = "", string parameter = "") =>
            connection.CreateExpiredJob(
                Job.FromExpression(() => Accept(argument)),
                new Dictionary<string, string> { ["P"] = parameter },
                DateTime.UtcNow,
                TimeSpan.FromDays(1));

        private static void Write(IStorageConnection connection, Action<JobStorageTransaction> action)
        {
            using (var transaction = (JobStorageTransaction)connection.CreateWriteTransaction())
            {
                action(transaction);
                transaction.Commit();
            }
        }

        [OracleFact]
        public void CurrentState_IsSaved() => AssertSaved((connection, value) =>
        {
            var jobId = CreateJob(connection);
            Write(connection, t => t.SetJobState(jobId, new StateWithData(value)));
            return connection.GetStateData(jobId).Data["Value"];
        });

        [OracleFact]
        public void AddedState_IsSaved()
        {
            using (var schema = new OracleSchema())
            {
                var storage = schema.CreateStorage();
                using (var connection = storage.GetConnection())
                {
                    foreach (var value in Values())
                    {
                        var jobId = CreateJob(connection);
                        Write(connection, t => t.AddJobState(jobId, new StateWithData(value)));
                        Assert.Equal(value, storage.GetMonitoringApi().JobDetails(jobId).History.Single().Data["Value"]);
                    }
                }
            }
        }

        [OracleFact]
        public void ArgumentsAndParametersOfANewJob_AreSaved() => AssertSaved((connection, value) =>
        {
            var jobId = CreateJob(connection, value, value);
            Assert.Equal(value, connection.GetJobData(jobId).Job.Args[0]);
            return connection.GetJobParameter(jobId, "P");
        });

        [OracleFact]
        public void JobParameter_IsSaved()
        {
            string jobId = null;
            AssertSaved((connection, value) =>
            {
                jobId = jobId ?? CreateJob(connection);
                connection.SetJobParameter(jobId, "P", value);
                return connection.GetJobParameter(jobId, "P");
            });
        }

        [OracleFact]
        public void HashValue_IsSaved() => AssertSaved((connection, value) =>
        {
            connection.SetRangeInHash("key", new Dictionary<string, string> { ["F"] = value });
            return connection.GetValueFromHash("key", "F");
        });

        [OracleFact]
        public void HashValueInATransaction_IsSaved() => AssertSaved((connection, value) =>
        {
            Write(connection, t => t.SetRangeInHash("key", new Dictionary<string, string> { ["other"] = "short", ["F"] = value }));
            Assert.Equal("short", connection.GetValueFromHash("key", "other"));
            return connection.GetValueFromHash("key", "F");
        });

        [OracleFact]
        public void ListValue_IsSaved() => AssertSaved((connection, value) =>
        {
            Write(connection, t => t.InsertToList("key", value));
            return connection.GetRangeFromList("key", 0, 0).Single();
        });

        [OracleFact]
        public void NullAndEmptyValues_AreReadBackAsNull() // Oracle has always stored both as NULL here.
        {
            using (var schema = new OracleSchema())
            using (var connection = (JobStorageConnection)schema.CreateStorage().GetConnection())
            {
                connection.SetRangeInHash("key", new Dictionary<string, string> { ["null"] = null, ["empty"] = "" });

                Assert.Null(connection.GetValueFromHash("key", "null"));
                Assert.Null(connection.GetValueFromHash("key", "empty"));
            }
        }

        [OracleFact]
        public void JobWithALargeResult_Succeeds()
        {
            using (var schema = new OracleSchema())
            {
                var storage = schema.CreateStorage(new OracleStorageOptions { QueuePollInterval = TimeSpan.FromSeconds(1) });

                using (new BackgroundJobServer(new BackgroundJobServerOptions { WorkerCount = 1 }, storage))
                using (var connection = storage.GetConnection())
                {
                    var jobId = new BackgroundJobClient(storage).Enqueue(() => Return(40000));

                    Assert.True(
                        SpinWait.SpinUntil(() =>
                        {
                            Thread.Sleep(200);
                            return connection.GetJobData(jobId).State == SucceededState.StateName;
                        }, TimeSpan.FromSeconds(60)),
                        $"The job is in the state '{connection.GetJobData(jobId).State}'.");
                    Assert.Contains(Return(40000), connection.GetStateData(jobId).Data["Result"]);
                }
            }
        }

        private class StateWithData : IState
        {
            private readonly string _value;

            public StateWithData(string value)
            {
                _value = value;
            }

            public string Name => "Test";
            public string Reason => null;
            public bool IsFinal => false;
            public bool IgnoreJobLoadException => false;
            public Dictionary<string, string> SerializeData() => new Dictionary<string, string> { ["Value"] = _value };
        }
    }
}
