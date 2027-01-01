using System;
using System.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

using Dapper;

using Hangfire.Storage;

using Xunit;

namespace TH.Hangfire.Oracle.Tests
{
    public class CountersAggregatorIntegrationTests
    {
        private static void AddCounters(IDbConnection connection, string key, int count, string expireAt = "NULL") =>
            connection.Execute(
                $"INSERT INTO HF_COUNTER (ID, KEY, VALUE, EXPIRE_AT) SELECT HF_SEQUENCE.NEXTVAL, :KEY, 1, {expireAt} FROM (SELECT LEVEL FROM DUAL CONNECT BY LEVEL <= :COUNT)",
                new { KEY = key, COUNT = count });

        private static void Aggregate(OracleStorage storage) =>
            new CountersAggregator(storage, TimeSpan.Zero).Execute(new CancellationTokenSource(TimeSpan.FromMinutes(1)).Token);

        private static int Waiting(IDbConnection connection) => connection.ExecuteScalar<int>("SELECT COUNT (*) FROM HF_COUNTER");

        private static long Total(IDbConnection connection, string key) =>
            connection.ExecuteScalar<long>("SELECT NVL (SUM (VALUE), 0) FROM HF_AGGREGATED_COUNTER WHERE KEY = :KEY", new { KEY = key });

        private static string ExpireAt(IDbConnection connection, string key) =>
            connection.ExecuteScalar<string>("SELECT TO_CHAR (EXPIRE_AT, 'YYYY-MM-DD') FROM HF_AGGREGATED_COUNTER WHERE KEY = :KEY", new { KEY = key });

        [OracleFact]
        public void AllRows_AreAddedUpInOneRun()
        {
            using (var schema = new OracleSchema())
            using (var connection = schema.Open())
            {
                var storage = schema.CreateStorage();
                AddCounters(connection, "first", 1700);
                AddCounters(connection, "second", 800);

                Aggregate(storage);

                Assert.Equal(0, Waiting(connection));
                Assert.Equal(1700, Total(connection, "first"));
                Assert.Equal(800, Total(connection, "second"));
            }
        }

        [OracleFact]
        public void Total_IsExact_WithTwoServersWhileRowsArrive()
        {
            const int writers = 3;
            const int transactionsPerWriter = 400;

            using (var schema = new OracleSchema())
            using (var connection = schema.Open())
            {
                var storages = new[] { schema.CreateStorage(), schema.CreateStorage() };
                AddCounters(connection, "key", 3000);

                var writing = Enumerable.Range(0, writers).Select(_ => Task.Factory.StartNew(() =>
                {
                    using (var storageConnection = storages[0].GetConnection())
                    {
                        for (var i = 0; i < transactionsPerWriter; i++)
                        {
                            using (var transaction = storageConnection.CreateWriteTransaction())
                            {
                                transaction.IncrementCounter("key");
                                transaction.IncrementCounter("other", TimeSpan.FromDays(1));
                                transaction.Commit();
                            }
                        }
                    }
                }, TaskCreationOptions.LongRunning)).ToArray();

                var aggregating = storages.Select(storage => Task.Factory.StartNew(() =>
                {
                    while (!Task.WaitAll(writing, 0)) Aggregate(storage);
                }, TaskCreationOptions.LongRunning)).ToArray();

                Task.WaitAll(writing.Concat(aggregating).ToArray());

                using (var storageConnection = (JobStorageConnection)storages[0].GetConnection())
                {
                    Assert.Equal(3000 + writers * transactionsPerWriter, storageConnection.GetCounter("key"));
                    Assert.Equal(writers * transactionsPerWriter, storageConnection.GetCounter("other"));

                    Aggregate(storages[0]);

                    Assert.Equal(0, Waiting(connection));
                    Assert.Equal(3000 + writers * transactionsPerWriter, storageConnection.GetCounter("key"));
                }
            }
        }

        [OracleFact]
        public void Rows_AreLeftToTheServerThatIsAlreadyAggregating()
        {
            using (var schema = new OracleSchema())
            using (var connection = schema.Open())
            {
                var storage = schema.CreateStorage();
                AddCounters(connection, "key", 1);

                using (new OracleDistributedLock(storage, "countersaggregator", TimeSpan.Zero).Acquire())
                {
                    Aggregate(storage);
                    Assert.Equal(1, Waiting(connection));
                }

                Aggregate(storage);
                Assert.Equal(0, Waiting(connection));
            }
        }

        [OracleFact]
        public void ExpirationDate_IsKept()
        {
            using (var schema = new OracleSchema())
            using (var connection = schema.Open())
            {
                var storage = schema.CreateStorage();

                AddCounters(connection, "dated", 1, "TIMESTAMP '2030-01-02 00:00:00'");
                AddCounters(connection, "dated", 1, "TIMESTAMP '2030-01-01 00:00:00'");
                AddCounters(connection, "permanent", 2);
                Aggregate(storage);
                Assert.Equal("2030-01-02", ExpireAt(connection, "dated"));
                Assert.Null(ExpireAt(connection, "permanent"));

                AddCounters(connection, "dated", 1, "TIMESTAMP '2029-01-01 00:00:00'");
                Aggregate(storage);
                Assert.Equal("2030-01-02", ExpireAt(connection, "dated"));

                AddCounters(connection, "dated", 1, "TIMESTAMP '2031-01-01 00:00:00'");
                AddCounters(connection, "permanent", 1);
                Aggregate(storage);
                Assert.Equal("2031-01-01", ExpireAt(connection, "dated"));
                Assert.Null(ExpireAt(connection, "permanent"));
                Assert.Equal(4, Total(connection, "dated"));
                Assert.Equal(3, Total(connection, "permanent"));
            }
        }
    }
}
