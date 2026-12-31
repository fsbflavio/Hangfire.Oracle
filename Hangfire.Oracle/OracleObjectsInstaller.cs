using System;
using System.Data;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;

using Dapper;

using Hangfire.Logging;

using Oracle.ManagedDataAccess.Client;

namespace TH.Hangfire.Oracle
{
    public static class OracleObjectsInstaller
    {
        private static readonly ILog Log = LogProvider.GetLogger(typeof(OracleStorage));

        private const int ResourceBusy = 54;
        private const int InvalidIdentifier = 904;
        private const int ObjectNameAlreadyUsed = 955;
        private const int ColumnAlreadyExists = 1430;
        private const int UniqueKeyAlreadyExists = 2261;
        private const int ConstraintNameAlreadyUsed = 2264;
        private const int DuplicateKeysFound = 2299;
        private const int ConcurrentDdl = 14411;

        private static readonly TimeSpan UpgradeRetryTimeout = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan UpgradeRetryDelay = TimeSpan.FromMilliseconds(200);

        public static void Install(IDbConnection connection, string schemaName)
        {
            if (connection == null) throw new ArgumentNullException(nameof(connection));
            var tablesExist = TablesExists(connection, schemaName);
            var indexExists = IndexExists(connection, schemaName);
            if (tablesExist && indexExists)
            {
                Log.Info("DB tables and indexes already exist.");
            }
            if (!tablesExist)
            {
                Log.Info("Start installing Hangfire SQL objects...");

                var script = GetStringResource("Hangfire.Oracle.Install.sql");

                var sqlCommands = script.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
                sqlCommands.ToList().ForEach(s => connection.Execute(s));

                Log.Info("Hangfire SQL objects installed.");
            }

            if (!indexExists)
            {
                Log.Info("Start installing Hangfire Indexes...");

                var script = GetStringResource("Hangfire.Oracle.InstallIndexes.sql");

                var sqlCommands = script.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
                sqlCommands.ToList().ForEach(s => connection.Execute(s));

                Log.Info("Hangfire Indexes installed.");
            }

            UpgradeDistributedLockTable(connection);
        }

        private static void UpgradeDistributedLockTable(IDbConnection connection)
        {
            if (IsDistributedLockTableUpgraded(connection)) return;

            Log.Info("Start upgrading the Hangfire distributed lock table...");

            var statements = GetStringResource("Hangfire.Oracle.UpgradeDistributedLock.sql")
                .Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .ToList();
            var elapsed = Stopwatch.StartNew();

            while (true)
            {
                try
                {
                    statements.ForEach(s => ExecuteUnlessAlreadyApplied(connection, s));
                    break;
                }
                catch (OracleException ex) when (IsCausedByConcurrentUse(ex) && elapsed.Elapsed < UpgradeRetryTimeout)
                {
                    Log.Debug($"Distributed lock table is in use, will retry the upgrade: {ex.Message}");
                    Thread.Sleep(UpgradeRetryDelay);
                }
                catch (OracleException ex)
                {
                    throw new InvalidOperationException(
                        "Could not upgrade HF_DISTRIBUTED_LOCK. Run UpgradeDistributedLock.sql as the owner of the table and start again.", ex);
                }
            }

            Log.Info("Hangfire distributed lock table upgraded.");
        }

        // Asks for the columns instead of reading the dictionary, so the name resolves exactly as it does for the lock itself.
        private static bool IsDistributedLockTableUpgraded(IDbConnection connection)
        {
            try
            {
                connection.ExecuteScalar<int>("SELECT COUNT (OWNER_ID) + COUNT (EXPIRE_AT) FROM HF_DISTRIBUTED_LOCK WHERE 1 = 0");
                return true;
            }
            catch (OracleException ex) when (ex.Number == InvalidIdentifier)
            {
                return false;
            }
        }

        // Several servers can start, and upgrade, at the same time.
        private static void ExecuteUnlessAlreadyApplied(IDbConnection connection, string statement)
        {
            try
            {
                connection.Execute(statement);
            }
            catch (OracleException ex) when (ex.Number == ColumnAlreadyExists
                                             || ex.Number == UniqueKeyAlreadyExists
                                             || ex.Number == ConstraintNameAlreadyUsed)
            {
                Log.Debug($"Already applied by another server: {ex.Message}");
            }
        }

        private static bool IsCausedByConcurrentUse(OracleException ex)
        {
            return ex.Number == ResourceBusy
                   || ex.Number == ConcurrentDdl
                   || ex.Number == DuplicateKeysFound
                   || ex.Number == ObjectNameAlreadyUsed;
        }

        private static bool TablesExists(IDbConnection connection, string schemaName)
        {
            string tableExistsQuery;

            if (!string.IsNullOrEmpty(schemaName))
            {
                tableExistsQuery = $@"SELECT TABLE_NAME FROM all_tables WHERE OWNER = '{schemaName}' AND TABLE_NAME LIKE 'HF_%'";
            }
            else
            {
                tableExistsQuery = @"SELECT TABLE_NAME FROM all_tables WHERE TABLE_NAME LIKE 'HF_%'";
            }

            return connection.ExecuteScalar<string>(tableExistsQuery) != null;
        }

        private static bool IndexExists(IDbConnection connection, string schemaName)
        {
            string indexExistsQuery;

            if (!string.IsNullOrEmpty(schemaName))
            {
                indexExistsQuery = $@"SELECT index_name FROM all_indexes WHERE OWNER = '{schemaName}' AND INDEX_NAME = 'HF_JOB_STATEID'";
            }
            else
            {
                indexExistsQuery = @"SELECT index_name FROM all_indexes WHERE INDEX_NAME = 'HF_JOB_STATEID'";
            }

            return connection.ExecuteScalar<string>(indexExistsQuery) != null;
        }

        private static string GetStringResource(string resourceName)
        {
#if NET45
            var assembly = typeof(OracleObjectsInstaller).Assembly;
#else
            var assembly = typeof(OracleObjectsInstaller).GetTypeInfo().Assembly;
#endif

            using (var stream = assembly.GetManifestResourceStream(resourceName))
            {
                if (stream == null)
                {
                    throw new InvalidOperationException($"Requested resource `{resourceName}` was not found in the assembly `{assembly}`.");
                }

                using (var reader = new StreamReader(stream))
                {
                    return reader.ReadToEnd();
                }
            }
        }
    }
}
