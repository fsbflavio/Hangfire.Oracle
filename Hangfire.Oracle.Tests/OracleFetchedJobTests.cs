using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;

using TH.Hangfire.Oracle.JobQueue;

using Xunit;

namespace TH.Hangfire.Oracle.Tests
{
    public class OracleFetchedJobTests
    {
        private static readonly TimeSpan ShortTimeout = TimeSpan.FromMilliseconds(500);

        private readonly ConcurrentQueue<FakeCommand> _commands = new ConcurrentQueue<FakeCommand>();
        private readonly ConcurrentQueue<FakeConnection> _connections = new ConcurrentQueue<FakeConnection>();

        private OracleFetchedJob Fetch(Func<FakeCommand, int> execute, TimeSpan? timeout = null)
        {
            var storage = new OracleStorage(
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

            return new OracleFetchedJob(storage, new FetchedJob { Id = 7, JobId = 1, Queue = "default" }, "token", timeout ?? ShortTimeout);
        }

        private static bool IsRenewal(FakeCommand command) => command.CommandText.Contains("SET FETCHED_AT = SYS_EXTRACT_UTC");
        private static bool IsRequeue(FakeCommand command) => command.CommandText.Contains("SET FETCHED_AT = NULL");

        private int Renewals => _commands.Count(IsRenewal);

        private static void WaitUntil(Func<bool> condition) =>
            Assert.True(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(10)));

        [Fact]
        public void RunningJob_IsRenewed_AndEveryCommandIsLimitedToItsToken()
        {
            using (var job = Fetch(_ => 1))
            {
                WaitUntil(() => Renewals >= 3);
                job.RemoveFromQueue();
            }

            Assert.Equal("DELETE", _commands.Last().Verb);
            Assert.All(_commands, c =>
            {
                Assert.Equal(7L, c.ParameterValue("ID"));
                Assert.Equal("token", c.ParameterValue("FETCH_TOKEN"));
            });
            Assert.All(_connections, c => Assert.True(c.IsDisposed));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Renewal_Stops_WhenTheJobEnds(bool removed)
        {
            var job = Fetch(_ => 1);
            WaitUntil(() => Renewals >= 1);
            if (removed) job.RemoveFromQueue();
            job.Dispose();
            job.Dispose();
            var count = _commands.Count;

            Thread.Sleep(ShortTimeout);

            Assert.Equal(count, _commands.Count);
            Assert.Equal(removed ? 0 : 1, _commands.Count(IsRequeue));
        }

        [Fact]
        public void Renewal_IsTriedAgain_WhenItFails()
        {
            using (Fetch(c => IsRenewal(c) ? throw new InvalidOperationException("database is away") : 1))
            {
                WaitUntil(() => Renewals >= 3);
            }
        }

        [Fact]
        public void Renewal_Stops_WhenAnotherWorkerTookTheJob()
        {
            using (Fetch(_ => 0))
            {
                WaitUntil(() => Renewals >= 1);
                Thread.Sleep(ShortTimeout);

                Assert.Equal(1, Renewals);
            }
        }

        [Fact]
        public void VeryLongTimeout_IsAccepted()
        {
            Fetch(_ => 1, TimeSpan.MaxValue).Dispose();
        }

        [Fact]
        public void InvisibilityTimeout_MustBePositive()
        {
            Assert.Throws<ArgumentException>(() => new OracleStorageOptions { InvisibilityTimeout = TimeSpan.Zero });
        }
    }
}
