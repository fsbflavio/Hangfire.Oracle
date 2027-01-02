using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Transactions;

using Dapper;

using Oracle.ManagedDataAccess.Client;

using TH.Hangfire.Oracle.JobQueue;

using Xunit;

namespace TH.Hangfire.Oracle.Tests
{
    public class OracleDistributedLockIntegrationTests
    {
        private const int Deadlock = 60;
        private const string Res = "res";
        private static readonly TimeSpan LongWait = TimeSpan.FromSeconds(60);

        private static OracleDistributedLock Lock(OracleStorage storage, TimeSpan timeout, TimeSpan? lease = null) =>
            new OracleDistributedLock(storage, Res, timeout, CancellationToken.None, lease ?? OracleDistributedLock.DefaultLease);

        private static void RunInParallel(int count, Action<int> action) =>
            Task.WaitAll(Enumerable.Range(0, count)
                .Select(i => Task.Factory.StartNew(() => action(i), TaskCreationOptions.LongRunning))
                .ToArray());

        [OracleFact]
        public void CompetingSessions_NeverHoldTheLockTogether()
        {
            using (var schema = new OracleSchema())
            {
                var storage = schema.CreateStorage();
                int inside = 0, overlaps = 0, acquired = 0;

                RunInParallel(8, _ =>
                {
                    for (var i = 0; i < 15; i++)
                    {
                        using (Lock(storage, LongWait).Acquire())
                        {
                            if (Interlocked.Increment(ref inside) != 1) Interlocked.Increment(ref overlaps);
                            Interlocked.Increment(ref acquired);
                            Thread.Sleep(2);
                            Interlocked.Decrement(ref inside);
                        }
                    }
                });

                Assert.Equal(0, overlaps);
                Assert.Equal(120, acquired);
            }
        }

        [OracleFact]
        public void CompetingSessions_TakeAnExpiredLockOverOnlyOnce()
        {
            using (var schema = new OracleSchema())
            using (var connection = schema.Open())
            {
                var storage = schema.CreateStorage();

                for (var round = 0; round < 10; round++)
                {
                    connection.Execute("DELETE FROM HF_DISTRIBUTED_LOCK");
                    connection.Execute("INSERT INTO HF_DISTRIBUTED_LOCK (\"RESOURCE\", OWNER_ID, EXPIRE_AT) VALUES ('res', 'crashed', SYS_EXTRACT_UTC (SYSTIMESTAMP) - INTERVAL '1' SECOND)");
                    var winners = new ConcurrentBag<OracleDistributedLock>();

                    RunInParallel(8, _ =>
                    {
                        try
                        {
                            winners.Add(Lock(storage, TimeSpan.Zero).Acquire());
                        }
                        catch (OracleDistributedLockException)
                        {
                        }
                    });

                    Assert.Single(winners).Dispose();
                }
            }
        }

        [OracleFact]
        public void LockHeldLongerThanItsLeaseAndTheWaitersTimeout_IsNotTaken()
        {
            using (var schema = new OracleSchema())
            {
                var storage = schema.CreateStorage();

                // A shorter lease can expire between two renewals when the test machine is busy.
                using (Lock(storage, TimeSpan.Zero, TimeSpan.FromSeconds(10)).Acquire())
                {
                    Assert.Throws<OracleDistributedLockException>(() => Lock(storage, TimeSpan.Zero).Acquire());
                    Assert.Throws<OracleDistributedLockException>(() => Lock(storage, TimeSpan.FromSeconds(15)).Acquire());
                }

                Lock(storage, TimeSpan.Zero).Acquire().Dispose();
            }
        }

        [OracleFact]
        public void PreviousOwner_DoesNotReleaseALockThatWasTakenOver()
        {
            using (var schema = new OracleSchema())
            using (var connection = schema.Open())
            {
                var storage = schema.CreateStorage();
                var previous = Lock(storage, TimeSpan.Zero).Acquire();
                connection.Execute("UPDATE HF_DISTRIBUTED_LOCK SET EXPIRE_AT = SYS_EXTRACT_UTC (SYSTIMESTAMP) - INTERVAL '1' SECOND");

                using (Lock(storage, TimeSpan.Zero).Acquire())
                {
                    previous.Dispose();

                    Assert.Equal(1, connection.ExecuteScalar<int>("SELECT COUNT (*) FROM HF_DISTRIBUTED_LOCK"));
                }

                Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT (*) FROM HF_DISTRIBUTED_LOCK"));
            }
        }

        [OracleFact]
        public void LockTakenInsideATransactionScope_IsVisibleToOtherSessions()
        {
            using (var schema = new OracleSchema())
            using (var connection = schema.Open())
            {
                var storage = schema.CreateStorage();

                using (new TransactionScope())
                using (Lock(storage, TimeSpan.Zero).Acquire())
                {
                    Assert.Equal(1, connection.ExecuteScalar<int>("SELECT COUNT (*) FROM HF_DISTRIBUTED_LOCK"));
                }

                Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT (*) FROM HF_DISTRIBUTED_LOCK"));
            }
        }

        [OracleFact]
        public void Upgrade_RemovesDuplicatesAndKeepsTheNewestRow()
        {
            using (var schema = new OracleSchema())
            using (var connection = schema.Open())
            {
                schema.CreateStorage();
                schema.DowngradeLockTable();
                connection.Execute("INSERT INTO HF_DISTRIBUTED_LOCK VALUES ('res', TIMESTAMP '2025-01-01 00:00:00')");
                connection.Execute("INSERT INTO HF_DISTRIBUTED_LOCK VALUES ('res', TIMESTAMP '2025-01-03 00:00:00')");
                connection.Execute("INSERT INTO HF_DISTRIBUTED_LOCK VALUES ('res', NULL)");
                connection.Execute("INSERT INTO HF_DISTRIBUTED_LOCK VALUES ('other', TIMESTAMP '2025-01-02 00:00:00')");

                schema.CreateStorage();
                schema.CreateStorage();

                Assert.Equal(new[] { 2, 3 }, connection.Query<int>("SELECT EXTRACT (DAY FROM CREATED_AT) FROM HF_DISTRIBUTED_LOCK ORDER BY 1"));
                Assert.Equal(2, connection.ExecuteScalar<int>("SELECT COUNT (*) FROM HF_DISTRIBUTED_LOCK WHERE EXPIRE_AT BETWEEN SYS_EXTRACT_UTC (SYSTIMESTAMP) + INTERVAL '4' MINUTE AND SYS_EXTRACT_UTC (SYSTIMESTAMP) + INTERVAL '5' MINUTE"));
                Assert.Equal(1, connection.ExecuteScalar<int>("SELECT COUNT (*) FROM USER_CONSTRAINTS WHERE TABLE_NAME = 'HF_DISTRIBUTED_LOCK' AND CONSTRAINT_TYPE = 'U'"));
            }
        }

        [OracleFact]
        public void Upgrade_Works_WhenSeveralServersStartWhileTheOldVersionIsLocking()
        {
            using (var schema = new OracleSchema())
            {
                schema.CreateStorage();

                for (var round = 0; round < 3; round++)
                {
                    schema.DowngradeLockTable();

                    using (var stop = new CancellationTokenSource())
                    {
                        var oldServers = Enumerable.Range(0, 3).Select(_ => Task.Factory.StartNew(() =>
                        {
                            using (var connection = schema.Open())
                            {
                                while (!stop.IsCancellationRequested)
                                {
                                    try
                                    {
                                        LegacyLock.TryAcquire(connection, Res, TimeSpan.Zero);
                                        LegacyLock.TryAcquire(connection, Res, TimeSpan.Zero);
                                    }
                                    catch (OracleException ex) when (ex.Number == 1)
                                    {
                                    }

                                    try
                                    {
                                        LegacyLock.Release(connection, Res);
                                    }
                                    catch (OracleException ex) when (ex.Number == Deadlock)
                                    {
                                        // The old version leaves duplicate rows, and two sessions can delete them in a different order.
                                    }
                                }
                            }
                        }, TaskCreationOptions.LongRunning)).ToArray();

                        try
                        {
                            RunInParallel(4, _ => schema.CreateStorage());
                        }
                        finally
                        {
                            stop.Cancel();
                        }

                        Task.WaitAll(oldServers);
                    }

                    using (var connection = schema.Open())
                    {
                        Assert.Equal(1, connection.ExecuteScalar<int>("SELECT COUNT (*) FROM USER_CONSTRAINTS WHERE TABLE_NAME = 'HF_DISTRIBUTED_LOCK' AND CONSTRAINT_TYPE = 'U'"));
                    }

                    Lock(schema.CreateStorage(), TimeSpan.Zero).Acquire().Dispose();
                }
            }
        }

        [OracleFact]
        public void Upgrade_Works_WhenItDeadlocksWithTheOldVersion()
        {
            using (var schema = new OracleSchema())
            using (var oldServer = schema.Open())
            {
                schema.CreateStorage();
                schema.DowngradeLockTable();

                for (var age = 0; age < 4; age++)
                {
                    oldServer.Execute(@"INSERT INTO HF_DISTRIBUTED_LOCK (""RESOURCE"", CREATED_AT) VALUES (:RES, :CREATED)", new { RES = Res, CREATED = DateTime.UtcNow.AddMinutes(-age) });
                }

                using (var transaction = oldServer.BeginTransaction())
                {
                    // The middle one of the three rows that the upgrade deletes, so it holds another one whatever its order is.
                    Assert.Equal(1, oldServer.Execute("DELETE FROM HF_DISTRIBUTED_LOCK WHERE CREATED_AT = (SELECT MIN (CREATED_AT) FROM HF_DISTRIBUTED_LOCK WHERE CREATED_AT > (SELECT MIN (CREATED_AT) FROM HF_DISTRIBUTED_LOCK))"));

                    var upgrade = Task.Run(() => schema.CreateStorage());
                    using (var admin = new OracleConnection(OracleSchema.AdminConnectionString))
                    {
                        Assert.True(SpinWait.SpinUntil(() =>
                        {
                            Thread.Sleep(100);
                            return admin.ExecuteScalar<int>("SELECT COUNT (*) FROM V$SESSION WHERE USERNAME = :NAME AND BLOCKING_SESSION IS NOT NULL", new { NAME = schema.User }) > 0;
                        }, TimeSpan.FromSeconds(20)));
                    }

                    try
                    {
                        LegacyLock.Release(oldServer, Res);
                        transaction.Commit();
                    }
                    catch (OracleException ex) when (ex.Number == Deadlock)
                    {
                        transaction.Rollback();
                    }

                    upgrade.GetAwaiter().GetResult();
                }

                Lock(schema.CreateStorage(), TimeSpan.Zero).Acquire().Dispose();
            }
        }

        [OracleFact]
        public void OldAndNewVersions_ExcludeEachOther()
        {
            using (var schema = new OracleSchema())
            using (var connection = schema.Open())
            {
                var storage = schema.CreateStorage();

                Assert.Equal(1, LegacyLock.TryAcquire(connection, Res, LongWait));
                Assert.Throws<OracleDistributedLockException>(() => Lock(storage, TimeSpan.FromSeconds(1)).Acquire());
                LegacyLock.Release(connection, Res);

                using (Lock(storage, TimeSpan.Zero).Acquire())
                {
                    Assert.Equal(0, LegacyLock.TryAcquire(connection, Res, LongWait));
                    Thread.Sleep(50);
                    Assert.Equal(1, Assert.Throws<OracleException>(() => LegacyLock.TryAcquire(connection, Res, TimeSpan.Zero)).Number);
                }

                Assert.Equal(1, LegacyLock.TryAcquire(connection, Res, LongWait));
            }
        }

        [OracleFact]
        public void Dequeue_GivesEachJobToASingleWorker()
        {
            using (var schema = new OracleSchema())
            using (var connection = schema.Open())
            {
                var storage = schema.CreateStorage();
                var queue = new OracleJobQueue(storage, new OracleStorageOptions());
                for (var id = 1; id <= 40; id++)
                {
                    connection.Execute("INSERT INTO HF_JOB (ID) VALUES (:ID)", new { ID = id });
                    queue.Enqueue(connection, "default", id.ToString());
                }

                var fetched = new ConcurrentBag<string>();
                RunInParallel(8, _ =>
                {
                    for (var i = 0; i < 5; i++)
                    {
                        using (var job = queue.Dequeue(new[] { "default" }, new CancellationTokenSource(LongWait).Token))
                        {
                            fetched.Add(job.JobId);
                            job.RemoveFromQueue();
                        }
                    }
                });

                Assert.Equal(40, fetched.Distinct().Count());
            }
        }
    }
}
