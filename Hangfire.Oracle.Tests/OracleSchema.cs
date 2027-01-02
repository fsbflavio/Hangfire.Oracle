using System;
using System.Data;
using System.Diagnostics;
using System.Threading;

using Dapper;

using Oracle.ManagedDataAccess.Client;

using Xunit;

namespace TH.Hangfire.Oracle.Tests
{
    /// <summary>Runs only when HANGFIRE_ORACLE_TEST_CONNECTION has the connection string of a user that can create users.</summary>
    public sealed class OracleFactAttribute : FactAttribute
    {
        public OracleFactAttribute()
        {
            if (string.IsNullOrEmpty(OracleSchema.AdminConnectionString))
            {
                Skip = "HANGFIRE_ORACLE_TEST_CONNECTION is not set.";
            }
        }
    }

    /// <summary>A throwaway user with its own schema, so the tests never touch objects that already exist.</summary>
    internal sealed class OracleSchema : IDisposable
    {
        public static readonly string AdminConnectionString = Environment.GetEnvironmentVariable("HANGFIRE_ORACLE_TEST_CONNECTION");

        private const int UserIsConnected = 1940;

        // How a deadlock in the dictionary (ORA-04020) is reported when other tests drop their users at the same time.
        private const int RecursiveSqlError = 604;

        private const string LegacyLockTable = @"CREATE TABLE HF_DISTRIBUTED_LOCK (""RESOURCE"" NVARCHAR2 (100), CREATED_AT TIMESTAMP (4))";

        private readonly string _user = "HFTEST_" + Guid.NewGuid().ToString("N").Substring(0, 16).ToUpperInvariant();

        public OracleSchema()
        {
            using (var admin = new OracleConnection(AdminConnectionString))
            {
                admin.Execute($"CREATE USER {_user} IDENTIFIED BY \"{_user}\" QUOTA UNLIMITED ON USERS DEFAULT TABLESPACE USERS");
                // Only what the README tells people to grant.
                admin.Execute($"GRANT CREATE SESSION, CREATE TABLE, CREATE SEQUENCE TO {_user}");
            }

            ConnectionString = new OracleConnectionStringBuilder(AdminConnectionString)
            {
                UserID = _user,
                Password = _user,
                MaxPoolSize = 50
            }.ConnectionString;
        }

        public string ConnectionString { get; }

        public string User => _user;

        public OracleStorage CreateStorage() => CreateStorage(new OracleStorageOptions());

        public OracleStorage CreateStorage(OracleStorageOptions options)
        {
            options.SchemaName = options.SchemaName ?? _user;
            return new OracleStorage(ConnectionString, options);
        }

        public IDbConnection Open()
        {
            var connection = new OracleConnection(ConnectionString);
            connection.Open();
            return connection;
        }

        public void GrantHangfireObjectsTo(OracleSchema other, bool withSynonyms = false)
        {
            if (withSynonyms)
            {
                using (var admin = new OracleConnection(AdminConnectionString))
                {
                    admin.Execute($"GRANT CREATE SYNONYM TO {other.User}");
                }
            }

            using (var connection = Open())
            using (var otherConnection = other.Open())
            {
                foreach (var table in connection.Query<string>("SELECT TABLE_NAME FROM USER_TABLES").AsList())
                {
                    connection.Execute($"GRANT SELECT, INSERT, UPDATE, DELETE ON {table} TO {other.User}");
                    if (withSynonyms) otherConnection.Execute($"CREATE SYNONYM {table} FOR {_user}.{table}");
                }

                foreach (var sequence in connection.Query<string>("SELECT SEQUENCE_NAME FROM USER_SEQUENCES").AsList())
                {
                    connection.Execute($"GRANT SELECT ON {sequence} TO {other.User}");
                    if (withSynonyms) otherConnection.Execute($"CREATE SYNONYM {sequence} FOR {_user}.{sequence}");
                }
            }
        }

        public void DowngradeLockTable()
        {
            using (var connection = Open())
            {
                connection.Execute("DROP TABLE HF_DISTRIBUTED_LOCK");
                connection.Execute(LegacyLockTable);
            }
        }

        public void Dispose()
        {
            using (var admin = new OracleConnection(AdminConnectionString))
            {
                var waiting = Stopwatch.StartNew();
                while (true)
                {
                    // Inside the loop because the pool can still be opening connections in the background.
                    using (var connection = new OracleConnection(ConnectionString))
                    using (var ownPool = new OracleConnection(OracleStorage.WithOwnPool(ConnectionString)))
                    {
                        OracleConnection.ClearPool(connection);
                        OracleConnection.ClearPool(ownPool);
                    }

                    try
                    {
                        admin.Execute($"DROP USER {_user} CASCADE");
                        return;
                    }
                    catch (OracleException ex) when (ex.Number == UserIsConnected || ex.Number == RecursiveSqlError)
                    {
                        if (waiting.Elapsed > TimeSpan.FromSeconds(20))
                        {
                            // Throwing here would replace the exception of a failed test.
                            Console.WriteLine($"CLEANUP FAILED: user {_user} was not dropped: {ex.Message}");
                            return;
                        }

                        Thread.Sleep(200);
                    }
                }
            }
        }
    }
}
