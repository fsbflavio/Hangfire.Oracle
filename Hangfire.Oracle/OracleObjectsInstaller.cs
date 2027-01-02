using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

using TH.Hangfire.Oracle.Sql;

using Hangfire.Logging;

using Oracle.ManagedDataAccess.Client;

namespace TH.Hangfire.Oracle
{
    public static class OracleObjectsInstaller
    {
        private static readonly ILog Log = LogProvider.GetLogger(typeof(OracleStorage));

        private const int ResourceBusy = 54;
        private const int Deadlock = 60;
        private const int InvalidIdentifier = 904;
        private const int TableDoesNotExist = 942;
        private const int ObjectNameAlreadyUsed = 955;
        private const int ColumnsAlreadyIndexed = 1408;
        private const int ColumnAlreadyExists = 1430;
        private const int UniqueKeyAlreadyExists = 2261;
        private const int ConstraintNameAlreadyUsed = 2264;
        private const int DuplicateKeysFound = 2299;
        private const int ConcurrentDdl = 14411;

        private const int MaxSynonymDepth = 5;

        private static readonly TimeSpan DdlRetryTimeout = TimeSpan.FromSeconds(30);
        private static readonly TimeSpan DdlRetryDelay = TimeSpan.FromMilliseconds(200);

        /// <param name="connection">A connection whose current schema is the one for the Hangfire tables.</param>
        /// <param name="schemaName">Not used: the names resolve through the current schema of the connection.</param>
        public static void Install(IDbConnection connection, string schemaName)
        {
            if (connection == null) throw new ArgumentNullException(nameof(connection));

            if (!TablesExist(connection))
            {
                Log.Info("Start installing Hangfire SQL objects...");

                GetStatements("Hangfire.Oracle.Install.sql").ForEach(s => connection.Execute(s));
                GetStatements("Hangfire.Oracle.InstallIndexes.sql").ForEach(s => connection.Execute(s));

                Log.Info("Hangfire SQL objects installed.");
            }
            else if (!IndexesExist(connection))
            {
                InstallMissingIndexes(connection);
            }
            else
            {
                Log.Info("DB tables and indexes already exist.");
            }

            UpgradeDistributedLockTable(connection);
        }

        // Hangfire works without the indexes, only slower, so a failure here does not prevent the start.
        private static void InstallMissingIndexes(IDbConnection connection)
        {
            Log.Info("Start installing Hangfire Indexes...");

            var elapsed = Stopwatch.StartNew();

            foreach (var statement in GetStatements("Hangfire.Oracle.InstallIndexes.sql"))
            {
                while (true)
                {
                    try
                    {
                        connection.Execute(statement);
                        break;
                    }
                    catch (OracleException ex) when (ex.Number == ObjectNameAlreadyUsed || ex.Number == ColumnsAlreadyIndexed)
                    {
                        Log.Debug($"Index already exists: {ex.Message}");
                        break;
                    }
                    catch (OracleException ex) when (ex.Number == ResourceBusy && elapsed.Elapsed < DdlRetryTimeout)
                    {
                        Thread.Sleep(DdlRetryDelay);
                    }
                    catch (OracleException ex)
                    {
                        Log.WarnException("Could not create the Hangfire indexes. Run InstallIndexes.sql as the owner of the tables.", ex);
                        return;
                    }
                }
            }

            Log.Info("Hangfire Indexes installed.");
        }

        private static void UpgradeDistributedLockTable(IDbConnection connection)
        {
            if (IsDistributedLockTableUpgraded(connection)) return;

            Log.Info("Start upgrading the Hangfire distributed lock table...");

            var statements = GetStatements("Hangfire.Oracle.UpgradeDistributedLock.sql");
            var elapsed = Stopwatch.StartNew();

            while (true)
            {
                try
                {
                    statements.ForEach(s => ExecuteUnlessAlreadyApplied(connection, s));
                    break;
                }
                catch (OracleException ex) when (IsCausedByConcurrentUse(ex) && elapsed.Elapsed < DdlRetryTimeout)
                {
                    Log.Debug($"Distributed lock table is in use, will retry the upgrade: {ex.Message}");
                    Thread.Sleep(DdlRetryDelay);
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
                   || ex.Number == Deadlock
                   || ex.Number == ConcurrentDdl
                   || ex.Number == DuplicateKeysFound
                   || ex.Number == ObjectNameAlreadyUsed;
        }

        // Asks for the table instead of reading the dictionary, so that synonyms work and other schemas do not matter.
        private static bool TablesExist(IDbConnection connection)
        {
            try
            {
                connection.ExecuteScalar<int>("SELECT COUNT (*) FROM HF_JOB WHERE 1 = 0");
                return true;
            }
            catch (OracleException ex) when (ex.Number == TableDoesNotExist)
            {
                return false;
            }
        }

        // HF_JOB_STATEID is the last one in the script, so an installation that stopped halfway continues on the next start.
        private static bool IndexesExist(IDbConnection connection)
        {
            var owner = connection.ExecuteScalar<string>("SELECT SYS_CONTEXT ('USERENV', 'CURRENT_SCHEMA') FROM DUAL");
            var table = "HF_JOB";

            for (var i = 0; i < MaxSynonymDepth; i++)
            {
                var parameters = new { OWNER = owner, NAME = table };

                if (connection.ExecuteScalar<int>("SELECT COUNT (*) FROM ALL_TABLES WHERE OWNER = :OWNER AND TABLE_NAME = :NAME", parameters) > 0)
                {
                    return connection.ExecuteScalar<int>(
                        "SELECT COUNT (*) FROM ALL_INDEXES WHERE TABLE_OWNER = :OWNER AND TABLE_NAME = :NAME AND INDEX_NAME = 'HF_JOB_STATEID'",
                        parameters) > 0;
                }

                var target = connection.Query<SynonymTarget>(
                    @"
SELECT TABLE_OWNER AS Owner, TABLE_NAME AS Name
  FROM ALL_SYNONYMS
 WHERE OWNER IN (:OWNER, 'PUBLIC') AND SYNONYM_NAME = :NAME
ORDER BY DECODE (OWNER, 'PUBLIC', 1, 0)
",
                    parameters).FirstOrDefault();

                if (target == null) break;

                owner = target.Owner;
                table = target.Name;
            }

            // A view or a remote table: its indexes are not for this package to create.
            return true;
        }

        private class SynonymTarget
        {
            public string Owner { get; set; }
            public string Name { get; set; }
        }

        private static List<string> GetStatements(string resourceName)
        {
            return GetStringResource(resourceName)
                .Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .ToList();
        }

        private static string GetStringResource(string resourceName)
        {
            var assembly = typeof(OracleObjectsInstaller).Assembly;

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
