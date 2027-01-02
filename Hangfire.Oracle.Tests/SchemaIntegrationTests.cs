using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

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

        // What the schema looked like up to version 1.8.25.4.
        private static void RemoveVersion2(IDbConnection connection)
        {
            connection.Execute("DROP TABLE HF_SCHEMA");
            connection.Execute("DROP INDEX HF_JOB_STATENAME");
        }

        private static List<string> Describe(IDbConnection connection) => connection.Query<string>(@"
SELECT 'column ' || TABLE_NAME || '.' || COLUMN_NAME || ' ' || DATA_TYPE || ' ' || DATA_LENGTH || ' ' || DATA_PRECISION || ' ' || NULLABLE FROM USER_TAB_COLUMNS
UNION ALL
SELECT 'index ' || I.INDEX_NAME || ' ' || I.UNIQUENESS || ' ' || C.TABLE_NAME || '.' || C.COLUMN_NAME || ' ' || C.COLUMN_POSITION
  FROM USER_INDEXES I JOIN USER_IND_COLUMNS C ON C.INDEX_NAME = I.INDEX_NAME
UNION ALL
SELECT 'version ' || VERSION FROM HF_SCHEMA
ORDER BY 1").ToList();

        [OracleFact]
        public void NewAndUpgradedSchemas_AreEqual()
        {
            using (var schema = new OracleSchema())
            using (var connection = schema.Open())
            {
                schema.CreateStorage();
                var created = Describe(connection);
                Assert.Contains("version 2", created);
                Assert.Contains("index HF_JOB_STATENAME NONUNIQUE HF_JOB.STATE_NAME 1", created);

                RemoveVersion2(connection);
                schema.DowngradeLockTable();
                AssertWorks(schema.CreateStorage());

                Assert.Equal(created, Describe(connection));
                AssertWorks(schema.CreateStorage());
                Assert.Equal(created, Describe(connection));
            }
        }

        [OracleFact]
        public void ServersThatStartTogether_UpgradeTheSchemaOnce()
        {
            using (var schema = new OracleSchema())
            using (var connection = schema.Open())
            {
                schema.CreateStorage();
                RemoveVersion2(connection);

                Task.WaitAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => AssertWorks(schema.CreateStorage()))).ToArray());

                Assert.Equal(2, connection.QuerySingle<int>("SELECT VERSION FROM HF_SCHEMA"));
                Assert.Equal(1, connection.ExecuteScalar<int>("SELECT COUNT (*) FROM USER_INDEXES WHERE INDEX_NAME = 'HF_JOB_STATENAME' AND STATUS = 'VALID'"));
            }
        }

        [OracleFact]
        public void IndexOnTheStateWithAnotherName_IsKept()
        {
            using (var schema = new OracleSchema())
            using (var connection = schema.Open())
            {
                schema.CreateStorage();
                RemoveVersion2(connection);
                connection.Execute("CREATE INDEX MY_INDEX ON HF_JOB (STATE_NAME)");

                AssertWorks(schema.CreateStorage());

                Assert.Equal(2, connection.QuerySingle<int>("SELECT VERSION FROM HF_SCHEMA"));
            }
        }

        [OracleFact]
        public void UpgradeThatTheUserCannotMake_DoesNotPreventTheStart_NorCreateATableElsewhere()
        {
            using (var owner = new OracleSchema())
            using (var application = new OracleSchema())
            using (var ownerConnection = owner.Open())
            using (var connection = application.Open())
            {
                owner.CreateStorage();
                owner.GrantHangfireObjectsTo(application, withSynonyms: true);

                // The owner upgraded, but the synonym for the new table is missing.
                connection.Execute("DROP SYNONYM HF_SCHEMA");
                AssertWorks(new OracleStorage(application.ConnectionString));
                Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT (*) FROM USER_TABLES"));

                // Nobody upgraded yet.
                RemoveVersion2(ownerConnection);
                AssertWorks(new OracleStorage(application.ConnectionString));
                Assert.Equal(0, connection.ExecuteScalar<int>("SELECT COUNT (*) FROM USER_TABLES"));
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
