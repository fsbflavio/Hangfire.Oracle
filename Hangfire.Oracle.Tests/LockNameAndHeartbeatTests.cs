using System;
using System.Linq;
using System.Threading;

using Dapper;

using Hangfire;
using Hangfire.Storage;

using Xunit;

namespace TH.Hangfire.Oracle.Tests
{
    public class LockNameAndHeartbeatTests
    {
        private static readonly string LongName = new string('n', 150);

        private static OracleStorage StorageWithABusyLock() => new OracleStorage(
            () => new FakeConnection(_ => 0),
            new OracleStorageOptions { PrepareSchemaIfNecessary = false });

        [Fact]
        public void Timeout_IsRecognizedByHangfire_AndNamesTheLock()
        {
            using (var connection = StorageWithABusyLock().GetConnection())
            {
                var exception = Assert.Throws<OracleDistributedLockException>(() => connection.AcquireDistributedLock("the-lock", TimeSpan.Zero));

                Assert.Contains("the-lock", exception.Message);
                Assert.IsAssignableFrom<DistributedLockTimeoutException>(exception);
            }
        }

        [Fact]
        public void HeartbeatOfARemovedServer_Throws()
        {
            using (var connection = StorageWithABusyLock().GetConnection())
            {
                Assert.Throws<BackgroundServerGoneException>(() => connection.Heartbeat("server"));
            }
        }

        [OracleFact]
        public void LongLockName_IsExclusive()
        {
            using (var schema = new OracleSchema())
            using (var connection = schema.CreateStorage().GetConnection())
            {
                using (connection.AcquireDistributedLock(LongName, TimeSpan.Zero))
                {
                    Assert.Throws<OracleDistributedLockException>(() => connection.AcquireDistributedLock(LongName, TimeSpan.FromSeconds(1)));

                    connection.AcquireDistributedLock(LongName + "2", TimeSpan.Zero).Dispose();
                }

                connection.AcquireDistributedLock(LongName, TimeSpan.Zero).Dispose();
            }
        }

        [OracleFact]
        public void LockNameThatFitsTheColumn_IsNotChanged()
        {
            using (var schema = new OracleSchema())
            using (var storageConnection = schema.CreateStorage().GetConnection())
            using (var connection = schema.Open())
            {
                foreach (var name in new[] { "n", new string('n', 100), new string('ç', 100) })
                {
                    using (storageConnection.AcquireDistributedLock(name, TimeSpan.Zero))
                    {
                        Assert.Equal(name, connection.ExecuteScalar<string>("SELECT \"RESOURCE\" FROM HF_DISTRIBUTED_LOCK"));
                    }
                }
            }
        }

        [OracleFact]
        public void RecurringJobWithALongId_IsCreated()
        {
            using (var schema = new OracleSchema())
            {
                var storage = schema.CreateStorage();

                new RecurringJobManager(storage).AddOrUpdate(LongName, () => Thread.Yield(), Cron.Yearly());

                using (var connection = storage.GetConnection())
                {
                    Assert.Equal(LongName, connection.GetRecurringJobs().Single().Id);
                }
            }
        }

        [OracleFact]
        public void ServerWhoseRowWasDeleted_RegistersAgain()
        {
            using (var schema = new OracleSchema())
            using (var connection = schema.Open())
            {
                var options = new BackgroundJobServerOptions { WorkerCount = 1, HeartbeatInterval = TimeSpan.FromSeconds(1) };
                bool IsRegistered() => connection.ExecuteScalar<int>("SELECT COUNT (*) FROM HF_SERVER") > 0;
                bool Registers() => SpinWait.SpinUntil(() =>
                {
                    Thread.Sleep(100);
                    return IsRegistered();
                }, TimeSpan.FromSeconds(20));

                using (new BackgroundJobServer(options, schema.CreateStorage()))
                {
                    Assert.True(Registers(), "The server did not start.");

                    connection.Execute("DELETE FROM HF_SERVER");

                    Assert.True(Registers(), "The server did not register again.");
                }
            }
        }
    }
}
