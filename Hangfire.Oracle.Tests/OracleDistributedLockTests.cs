using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Transactions;

using Xunit;

namespace TH.Hangfire.Oracle.Tests
{
    public class OracleDistributedLockTests
    {
        private static readonly TimeSpan ShortLease = TimeSpan.FromMilliseconds(400);

        private readonly ConcurrentQueue<FakeCommand> _commands = new ConcurrentQueue<FakeCommand>();
        private readonly ConcurrentQueue<FakeConnection> _connections = new ConcurrentQueue<FakeConnection>();

        private OracleStorage CreateStorage(Func<FakeCommand, int> execute)
        {
            return new OracleStorage(
                () =>
                {
                    var connection = new FakeConnection(command =>
                    {
                        _commands.Enqueue(command);
                        return execute(command);
                    });
                    _connections.Enqueue(connection);
                    return connection;
                },
                new OracleStorageOptions { PrepareSchemaIfNecessary = false });
        }

        private static int FreeLock(FakeCommand command) => command.Verb == "UPDATE" && !command.IsRenewal ? 0 : 1;

        private int Renewals => _commands.Count(c => c.IsRenewal);

        private static OracleDistributedLock CreateLock(OracleStorage storage, TimeSpan timeout) =>
            new OracleDistributedLock(storage, "res", timeout, CancellationToken.None, ShortLease);

        private static void WaitUntil(Func<bool> condition) =>
            Assert.True(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(10)));

        [Fact]
        public void Acquire_ThrowsAndReleasesTheConnection_WhenTheTimeoutElapses()
        {
            var distributedLock = CreateLock(CreateStorage(_ => 0), TimeSpan.FromMilliseconds(250));

            Assert.Throws<OracleDistributedLockException>(() => distributedLock.Acquire());

            Assert.All(_connections, c => Assert.True(c.IsDisposed));
        }

        [Fact]
        public void Acquire_TriesOnce_WhenTheTimeoutIsZero()
        {
            var distributedLock = CreateLock(CreateStorage(_ => 0), TimeSpan.Zero);

            Assert.Throws<OracleDistributedLockException>(() => distributedLock.Acquire());

            Assert.Single(_commands, c => c.Verb == "INSERT");
        }

        [Fact]
        public void Acquire_StopsWaiting_WhenCancelled()
        {
            using (var cancellation = new CancellationTokenSource(200))
            {
                var distributedLock = new OracleDistributedLock(CreateStorage(_ => 0), "res", TimeSpan.FromMinutes(5), cancellation.Token);

                Assert.Throws<OperationCanceledException>(() => distributedLock.Acquire());
            }
        }

        [Fact]
        public void Dispose_DoesNotTouchTheDatabase_WhenTheLockWasNotAcquired()
        {
            CreateLock(CreateStorage(FreeLock), TimeSpan.Zero).Dispose();

            Assert.Empty(_commands);
        }

        [Fact]
        public void HeldLock_IsRenewedAndReleasedByItsOwner()
        {
            using (CreateLock(CreateStorage(FreeLock), TimeSpan.Zero).Acquire())
            {
                WaitUntil(() => Renewals >= 3);
            }

            Assert.Equal("DELETE", _commands.Last().Verb);
            Assert.Single(_commands.Select(c => c.ParameterValue("OWNER_ID")).Distinct());
            Assert.All(_connections, c => Assert.True(c.IsDisposed));
        }

        [Fact]
        public void Renewal_Stops_AfterDispose()
        {
            var distributedLock = CreateLock(CreateStorage(FreeLock), TimeSpan.Zero).Acquire();
            WaitUntil(() => Renewals >= 1);
            distributedLock.Dispose();
            distributedLock.Dispose();
            var count = _commands.Count;

            Thread.Sleep(ShortLease);

            Assert.Equal(count, _commands.Count);
            Assert.Single(_commands, c => c.Verb == "DELETE");
        }

        [Fact]
        public void Renewal_IsTriedAgain_WhenItFails()
        {
            var storage = CreateStorage(c => c.IsRenewal ? throw new InvalidOperationException("database is away") : FreeLock(c));

            using (CreateLock(storage, TimeSpan.Zero).Acquire())
            {
                WaitUntil(() => Renewals >= 3);
            }
        }

        [Fact]
        public void LostLock_IsNeitherRenewedNorReleased()
        {
            using (CreateLock(CreateStorage(c => c.IsRenewal ? 0 : FreeLock(c)), TimeSpan.Zero).Acquire())
            {
                WaitUntil(() => Renewals >= 1);
                Thread.Sleep(ShortLease);
            }

            Assert.Equal(1, Renewals);
            Assert.DoesNotContain(_commands, c => c.Verb == "DELETE");
        }

        [Fact]
        public void Dispose_DoesNotThrow_WhenTheReleaseFails()
        {
            var storage = CreateStorage(c => c.Verb == "DELETE" ? throw new InvalidOperationException("database is away") : FreeLock(c));

            CreateLock(storage, TimeSpan.Zero).Acquire().Dispose();
        }

        [Theory]
        [InlineData(TransactionScopeAsyncFlowOption.Suppress)]
        [InlineData(TransactionScopeAsyncFlowOption.Enabled)]
        public void Commands_RunOutsideTheAmbientTransaction(TransactionScopeAsyncFlowOption asyncFlow)
        {
            var ambient = new ConcurrentQueue<Transaction>();
            var storage = CreateStorage(c =>
            {
                ambient.Enqueue(Transaction.Current);
                return FreeLock(c);
            });

            using (new TransactionScope(asyncFlow))
            {
                using (CreateLock(storage, TimeSpan.Zero).Acquire())
                {
                    WaitUntil(() => Renewals >= 1);
                }

                Assert.NotNull(Transaction.Current);
            }

            Assert.All(ambient, Assert.Null);
        }
    }
}
