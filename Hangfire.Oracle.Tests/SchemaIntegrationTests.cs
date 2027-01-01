using System;
using System.Data;
using System.Threading;

using Dapper;

using Hangfire;

using Oracle.ManagedDataAccess.Client;

using Xunit;

namespace TH.Hangfire.Oracle.Tests
{
    public class SchemaIntegrationTests
    {
        private static int IndexCount(IDbConnection connection) =>
            connection.ExecuteScalar<int>("SELECT COUNT (*) FROM USER_INDEXES WHERE INDEX_NAME = 'HF_JOB_STATEID'");

        private static string CurrentSchema(IDbConnection connection) =>
            connection.ExecuteScalar<string>("SELECT SYS_CONTEXT ('USERENV', 'CURRENT_SCHEMA') FROM DUAL");

        private static void AssertWorks(OracleStorage storage)
        {
            var jobId = new BackgroundJobClient(storage).Enqueue(() => Thread.Yield());

            using (var connection = storage.GetConnection())
            {
                Assert.Equal("Enqueued", connection.GetJobData(jobId).State);
            }
        }

        [OracleFact]
        public void TablesAndIndexes_AreCreated_WhenAnotherVisibleSchemaHasThem()
        {
            using (var other = new OracleSchema())
            using (var schema = new OracleSchema())
            using (var connection = schema.Open())
            {
                other.CreateStorage();
                other.GrantHangfireObjectsTo(schema);

                AssertWorks(new OracleStorage(schema.ConnectionString));
                Assert.Equal(1, IndexCount(connection));
            }
        }

        [OracleFact]
        public void MissingIndexes_AreCreated_WhenAnotherVisibleSchemaHasThem()
        {
            using (var other = new OracleSchema())
            using (var schema = new OracleSchema())
            using (var connection = schema.Open())
            {
                schema.CreateStorage();
                other.CreateStorage();
                other.GrantHangfireObjectsTo(schema);
                connection.Execute("DROP INDEX HF_JOB_STATEID");

                AssertWorks(new OracleStorage(schema.ConnectionString));
                Assert.Equal(1, IndexCount(connection));
            }
        }

        [OracleFact]
        public void TablesAreCreated_WhenAnUnrelatedTableHasASimilarName()
        {
            using (var schema = new OracleSchema())
            using (var connection = schema.Open())
            {
                connection.Execute("CREATE TABLE HFX1 (ID NUMBER)");

                AssertWorks(schema.CreateStorage());
            }
        }

        [OracleFact]
        public void SchemaNameInAnyCase_WorksOnEveryStart()
        {
            using (var schema = new OracleSchema())
            {
                AssertWorks(schema.CreateStorage(new OracleStorageOptions { SchemaName = schema.User.ToLowerInvariant() }));
                AssertWorks(schema.CreateStorage(new OracleStorageOptions { SchemaName = schema.User.ToLowerInvariant() }));
                AssertWorks(schema.CreateStorage(new OracleStorageOptions { SchemaName = "\"" + schema.User + "\"" }));
                AssertWorks(schema.CreateStorage());
            }
        }

        [OracleFact]
        public void InstallationWithSynonyms_Starts()
        {
            using (var owner = new OracleSchema())
            using (var application = new OracleSchema())
            using (var connection = application.Open())
            {
                owner.CreateStorage();
                owner.GrantHangfireObjectsTo(application, withSynonyms: true);

                AssertWorks(new OracleStorage(application.ConnectionString));
                Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT (*) FROM USER_TABLES"));
            }
        }

        [OracleFact]
        public void MissingIndexesThatTheUserCannotCreate_DoNotPreventTheStart()
        {
            using (var owner = new OracleSchema())
            using (var application = new OracleSchema())
            using (var connection = owner.Open())
            {
                owner.CreateStorage();
                owner.GrantHangfireObjectsTo(application, withSynonyms: true);
                connection.Execute("DROP INDEX HF_JOB_STATEID");

                AssertWorks(new OracleStorage(application.ConnectionString));
            }
        }

        [OracleFact]
        public void ApplicationWithTheSameConnectionString_StaysInItsOwnSchema()
        {
            AssertApplicationStaysInItsOwnSchema("");
            AssertApplicationStaysInItsOwnSchema(";");
        }

        private static void AssertApplicationStaysInItsOwnSchema(string endOfConnectionString)
        {
            using (var owner = new OracleSchema())
            using (var application = new OracleSchema())
            {
                owner.CreateStorage();
                owner.GrantHangfireObjectsTo(application);

                var connectionString = application.ConnectionString + endOfConnectionString;
                AssertWorks(new OracleStorage(connectionString, new OracleStorageOptions { SchemaName = owner.User }));

                using (var first = new OracleConnection(connectionString))
                using (var second = new OracleConnection(connectionString))
                {
                    first.Open();
                    second.Open();
                    Assert.All(new[] { first, second }, c => Assert.Equal(application.User, CurrentSchema(c)));
                    OracleConnection.ClearPool(first);
                }

                using (var hangfire = new OracleConnection(OracleStorage.WithOwnPool(connectionString)))
                {
                    OracleConnection.ClearPool(hangfire);
                }
            }
        }

        [Theory]
        [InlineData("HF; DROP USER X")]
        [InlineData("1HF")]
        [InlineData("HF HF")]
        [InlineData("\"HF")]
        [InlineData("\"H\"F\"")]
        [InlineData("\"\"")]
        public void InvalidSchemaName_IsRefused(string name)
        {
            Assert.Throws<ArgumentException>(() => new OracleStorageOptions { SchemaName = name });
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("hangfire")]
        [InlineData("HF_1$#")]
        [InlineData("FORMAÇÃO")]
        [InlineData("\"My schema\"")]
        public void ValidSchemaName_IsKept(string name)
        {
            Assert.Equal(name, new OracleStorageOptions { SchemaName = name }.SchemaName);
        }
    }
}
