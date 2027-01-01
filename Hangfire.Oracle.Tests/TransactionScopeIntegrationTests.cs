using System;
using System.Threading;
using System.Transactions;

using Dapper;

using Hangfire;

using Oracle.ManagedDataAccess.Client;

using Xunit;

namespace TH.Hangfire.Oracle.Tests
{
    public class TransactionScopeIntegrationTests
    {
#if NETFRAMEWORK
        private const int JobsAfterARollback = 0;
#else
        private const int JobsAfterARollback = 1;
#endif

        private static int EnqueuedJobs(OracleSchema schema)
        {
            using (var connection = schema.Open())
            {
                return connection.ExecuteScalar<int>("SELECT COUNT (*) FROM HF_JOB J JOIN HF_JOB_QUEUE Q ON Q.JOB_ID = J.ID WHERE J.STATE_NAME = 'Enqueued'");
            }
        }

        private static void EnqueueInAScope(OracleStorage storage, bool complete, TransactionScopeAsyncFlowOption asyncFlow = TransactionScopeAsyncFlowOption.Suppress)
        {
            using (var scope = new TransactionScope(asyncFlow))
            {
                new BackgroundJobClient(storage).Enqueue(() => Thread.Yield());
                Assert.NotNull(Transaction.Current);
                if (complete) scope.Complete();
            }
        }

        [OracleFact]
        public void Job_IsCreated_WhenTheCallerCommits()
        {
            using (var schema = new OracleSchema())
            {
                EnqueueInAScope(schema.CreateStorage(), complete: true);
                EnqueueInAScope(new OracleStorage(schema.ConnectionString), complete: true, asyncFlow: TransactionScopeAsyncFlowOption.Enabled);

                Assert.Equal(2, EnqueuedJobs(schema));
            }
        }

        [OracleFact]
        public void Job_FollowsTheCallerOnlyOnNetFramework_WhenTheCallerRollsBack()
        {
            using (var schema = new OracleSchema())
            {
                EnqueueInAScope(schema.CreateStorage(), complete: false);

                Assert.Equal(JobsAfterARollback, EnqueuedJobs(schema));
            }
        }

        [OracleFact]
        public void Job_CanBeCreated_WhileTheCallerHasItsOwnConnectionInTheScope()
        {
            using (var schema = new OracleSchema())
            using (var database = schema.Open())
            {
                var storage = schema.CreateStorage();
                database.Execute("CREATE TABLE ORDERS (ID NUMBER)");

                foreach (var complete in new[] { false, true })
                {
                    using (var scope = new TransactionScope())
                    using (var connection = new OracleConnection(schema.ConnectionString))
                    {
                        connection.Open();
                        connection.Execute("INSERT INTO ORDERS VALUES (1)");
                        new BackgroundJobClient(storage).Enqueue(() => Thread.Yield());
                        if (complete) scope.Complete();
                    }

                    Assert.Equal(complete ? 1 : 0, database.ExecuteScalar<int>("SELECT COUNT (*) FROM ORDERS"));
                    Assert.Equal(complete ? JobsAfterARollback + 1 : JobsAfterARollback, EnqueuedJobs(schema));
                }
            }
        }

        [OracleFact]
        public void Storage_CanBeCreatedInsideAScope()
        {
            using (var schema = new OracleSchema())
            {
                using (new TransactionScope())
                {
                    schema.CreateStorage();
                }

                EnqueueInAScope(schema.CreateStorage(), complete: true);
                Assert.Equal(1, EnqueuedJobs(schema));
            }
        }

        [OracleFact]
        public void ConnectionThatDoesNotEnlist_StaysOutsideTheScope()
        {
            using (var schema = new OracleSchema())
            {
                var connectionString = schema.ConnectionString + ";Enlist=false";
                EnqueueInAScope(new OracleStorage(connectionString), complete: false);

                Assert.Equal(1, EnqueuedJobs(schema));
                OracleConnection.ClearPool(new OracleConnection(connectionString));
            }
        }

        [OracleFact]
        public void FailedWrite_LeavesNothingBehind_WhenTheCallerCommitsAnyway()
        {
            using (var schema = new OracleSchema())
            {
                var storage = schema.CreateStorage();

                try
                {
                    using (var scope = new TransactionScope())
                    {
                        using (var connection = storage.GetConnection())
                        using (var transaction = connection.CreateWriteTransaction())
                        {
                            transaction.AddToSet("key", "value");
                            transaction.AddToQueue(new string('q', 60), "1");
                            Assert.ThrowsAny<OracleException>(() => transaction.Commit());
                        }

                        scope.Complete();
                    }
                }
                catch (TransactionAbortedException)
                {
                }

                using (var connection = schema.Open())
                {
                    Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT (*) FROM HF_SET"));
                }
            }
        }
    }
}
