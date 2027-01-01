using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

using Dapper;

using Hangfire;
using Hangfire.Common;

using Oracle.ManagedDataAccess.Client;

using Xunit;

namespace TH.Hangfire.Oracle.Tests
{
    public class SetupTests
    {
        private static readonly ConcurrentDictionary<string, int> Executions = new ConcurrentDictionary<string, int>();

        public static void Run(string key) => Executions.AddOrUpdate(key, 1, (_, count) => count + 1);

        private static OracleStorageOptions Offline(TimeSpan? commandTimeout = null) =>
            new OracleStorageOptions { PrepareSchemaIfNecessary = false, CommandTimeout = commandTimeout };

        [OracleFact]
        public void EachFormOfUseOracleStorage_ProcessesAJob()
        {
            using (var schema = new OracleSchema())
            {
                OracleStorageOptions Options() => new OracleStorageOptions
                {
                    SchemaName = schema.User,
                    QueuePollInterval = TimeSpan.FromSeconds(1),
                    CommandTimeout = TimeSpan.FromSeconds(30)
                };

                var forms = new Func<IGlobalConfiguration, IGlobalConfiguration<OracleStorage>>[]
                {
                    c => c.UseOracleStorage(schema.ConnectionString),
                    c => c.UseOracleStorage(schema.ConnectionString, Options()),
                    c => c.UseOracleStorage(() => new OracleConnection(schema.ConnectionString)),
                    c => c.UseOracleStorage(() => new OracleConnection(schema.ConnectionString), Options())
                };

                foreach (var form in forms)
                {
                    var storage = form(GlobalConfiguration.Configuration).Entry;
                    Assert.Same(storage, JobStorage.Current);
                    var key = Guid.NewGuid().ToString();

                    using (new BackgroundJobServer(new BackgroundJobServerOptions { WorkerCount = 1 }, storage))
                    using (var connection = storage.GetConnection())
                    {
                        var jobId = new BackgroundJobClient(storage).Enqueue(() => Run(key));

                        Assert.True(SpinWait.SpinUntil(() =>
                        {
                            Thread.Sleep(200);
                            return connection.GetJobData(jobId).State == "Succeeded";
                        }, TimeSpan.FromSeconds(60)));
                    }

                    Assert.Equal(1, Executions[key]);
                }
            }
        }

        [OracleFact]
        public void QueryThatPassesCommandTimeout_IsCancelled()
        {
            using (var schema = new OracleSchema())
            using (var blocker = schema.Open())
            {
                var storage = schema.CreateStorage(new OracleStorageOptions { CommandTimeout = TimeSpan.FromSeconds(2) });
                using (var connection = storage.GetConnection())
                {
                    var jobId = connection.CreateExpiredJob(Job.FromExpression(() => Thread.Yield()), new Dictionary<string, string> { ["P"] = "before" }, DateTime.UtcNow, TimeSpan.FromDays(1));

                    using (var transaction = blocker.BeginTransaction())
                    {
                        blocker.Execute("UPDATE HF_JOB_PARAMETER SET VALUE = 'blocked'");
                        var update = Task.Run(() => connection.SetJobParameter(jobId, "P", "after"));

                        // Releases the row after 20 seconds, so that a command that is not cancelled succeeds instead of hanging.
                        Task.WaitAny(new Task[] { update }, TimeSpan.FromSeconds(20));
                        transaction.Rollback();

                        Assert.Equal(1013, Assert.Throws<OracleException>(() => update.GetAwaiter().GetResult()).Number);
                    }

                    connection.SetJobParameter(jobId, "P", "after");
                    Assert.Equal("after", connection.GetJobParameter(jobId, "P"));
                }
            }
        }

        [Fact]
        public void CommandTimeout_IsGivenToEveryCommand_UnlessItHasItsOwn()
        {
            var timeouts = new ConcurrentQueue<int>();
            OracleStorage Storage(TimeSpan? timeout) => new OracleStorage(() => new FakeConnection(command =>
            {
                timeouts.Enqueue(command.CommandTimeout);
                return 1;
            }), Offline(timeout));

            void Execute(OracleStorage storage)
            {
                storage.UseConnection(c => { c.Execute("UPDATE T"); });
                storage.UseConnection(c => { c.Execute("UPDATE T", commandTimeout: 15); });
            }

            Execute(Storage(TimeSpan.FromMilliseconds(6500)));
            Execute(Storage(null));

            Assert.Equal(new[] { 7, 15, 0, 15 }, timeouts);
        }

        [Fact]
        public void CommandTimeout_RefusesValuesThatWouldMeanNoTimeout()
        {
            Assert.Null(new OracleStorageOptions().CommandTimeout);
            Assert.Throws<ArgumentException>(() => new OracleStorageOptions { CommandTimeout = TimeSpan.Zero });
            Assert.Throws<ArgumentException>(() => new OracleStorageOptions { CommandTimeout = TimeSpan.FromSeconds(-1) });
            Assert.Throws<ArgumentException>(() => new OracleStorageOptions { CommandTimeout = TimeSpan.MaxValue });
        }

        [Fact]
        public void TransactionTimeout_IsObsolete_ButStillThere()
        {
            var property = typeof(OracleStorageOptions).GetProperty("TransactionTimeout");

            Assert.NotNull(property.GetCustomAttribute<ObsoleteAttribute>());
            Assert.False(property.GetCustomAttribute<ObsoleteAttribute>().IsError);
            Assert.Equal(TimeSpan.FromMinutes(1), property.GetValue(new OracleStorageOptions()));
        }

        [Fact]
        public void ConstructorsOf18251_AreStillThere()
        {
            foreach (var parameters in new[]
                     {
                         new[] { typeof(string) },
                         new[] { typeof(string), typeof(OracleStorageOptions) },
                         new[] { typeof(Func<IDbConnection>), typeof(OracleStorageOptions) }
                     })
            {
                Assert.NotNull(typeof(OracleStorage).GetConstructor(parameters));
            }
        }

        [Fact]
        public void NameOfAConnectionString_IsAcceptedOnlyOnNetFramework()
        {
#if NETFRAMEWORK
            Assert.Equal("Oracle: server-from-config", new OracleStorage("HangfireFromConfig", Offline()).ToString());
            Assert.Contains("missing", Assert.Throws<ArgumentException>(() => new OracleStorage("missing", Offline())).Message);
#else
            Assert.Throws<ArgumentException>(() => new OracleStorage("HangfireFromConfig", Offline()));
#endif
        }

        [Fact]
        public void NullArguments_AreRefused()
        {
            var configuration = GlobalConfiguration.Configuration;

            Assert.Throws<ArgumentNullException>(() => ((IGlobalConfiguration)null).UseOracleStorage("a;b"));
            Assert.Throws<ArgumentNullException>(() => ((IGlobalConfiguration)null).UseOracleStorage(() => new OracleConnection()));
            Assert.Throws<ArgumentNullException>(() => configuration.UseOracleStorage((string)null));
            Assert.Throws<ArgumentNullException>(() => configuration.UseOracleStorage((Func<IDbConnection>)null));
            Assert.Throws<ArgumentNullException>(() => configuration.UseOracleStorage("a;b", null));
        }
    }
}
