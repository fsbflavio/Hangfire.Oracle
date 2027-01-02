using System;
using System.Collections.Generic;
#if NETFRAMEWORK
using System.Configuration;
#endif
using System.Data;
using System.Linq;
using System.Text;

using TH.Hangfire.Oracle.Sql;

using Hangfire.Annotations;
using Hangfire.Logging;
using TH.Hangfire.Oracle.JobQueue;
using TH.Hangfire.Oracle.Monitoring;
using Hangfire.Server;
using Hangfire.Storage;

using Oracle.ManagedDataAccess.Client;
using Hangfire;

using TransactionScope = System.Transactions.TransactionScope;
using TransactionScopeOption = System.Transactions.TransactionScopeOption;

namespace TH.Hangfire.Oracle
{
    public class OracleStorage : JobStorage
    {
        private static readonly ILog Logger = LogProvider.GetLogger(typeof(OracleStorage));

        private string _string;
        private readonly string _connectionString;
        private readonly Func<IDbConnection> _connectionFactory;
        private readonly OracleStorageOptions _options;

        private readonly Dictionary<string, bool> _features =
           new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
           {
                { JobStorageFeatures.ExtendedApi, true },
                { JobStorageFeatures.JobQueueProperty, true },
                { JobStorageFeatures.Connection.BatchedGetFirstByLowest, true },
                { JobStorageFeatures.Connection.GetUtcDateTime, true },
                { JobStorageFeatures.Monitoring.DeletedStateGraphs, true },
                { JobStorageFeatures.Monitoring.AwaitingJobs, true }
           };

        public virtual PersistentJobQueueProviderCollection QueueProviders { get; private set; }

        /// <summary>
        /// A job in a queue of this package is committed together with its data. A queue outside the database can hand
        /// the job out before that, and Hangfire must then wait for the data.
        /// </summary>
        public override bool LinearizableReads => QueueProviders.All(provider => provider is OracleJobQueueProvider);

        public OracleStorage(string connectionString)
            : this(connectionString, new OracleStorageOptions())
        {
        }

        public OracleStorage(string connectionString, OracleStorageOptions options)
        {
            if (connectionString == null)
            {
                throw new ArgumentNullException(nameof(connectionString));
            }

            _connectionString = GetConnectionString(connectionString);
            _options = options ?? throw new ArgumentNullException(nameof(options));
            if (!string.IsNullOrWhiteSpace(options.SchemaName))
            {
                _connectionString = WithOwnPool(_connectionString);
            }

            PrepareSchemaIfNecessary(options);

            InitializeQueueProviders();
        }       
     
        public OracleStorage(Func<IDbConnection> connectionFactory)
            : this(connectionFactory, new OracleStorageOptions())
        {
        }

        public OracleStorage(Func<IDbConnection> connectionFactory, OracleStorageOptions options)
        {
            _connectionFactory = connectionFactory ?? throw new ArgumentNullException(nameof(connectionFactory));

            _options = options ?? throw new ArgumentNullException(nameof(options));
            PrepareSchemaIfNecessary(options);

            InitializeQueueProviders();
        }

        private void PrepareSchemaIfNecessary(OracleStorageOptions options)
        {
            if (options.PrepareSchemaIfNecessary)
            {
                using (var connection = CreateAndOpenConnection())
                {
                    OracleObjectsInstaller.Install(connection, options.SchemaName);
                }
            }
        }

        private void InitializeQueueProviders()
        {
            QueueProviders = new PersistentJobQueueProviderCollection(new OracleJobQueueProvider(this, _options));
        }

#pragma warning disable 618
        public override IEnumerable<IServerComponent> GetComponents()
#pragma warning restore 618
        {
            yield return new ExpirationManager(this, _options.JobExpirationCheckInterval);
            yield return new CountersAggregator(this, _options.CountersAggregateInterval);
        }

        public override void WriteOptionsToLog(ILog logger)
        {
            logger.Info("Using the following options for Oracle job storage:");
            logger.InfoFormat("    Queue poll interval: {0}.", _options.QueuePollInterval);
        }

        public override string ToString()
        {
            if (!string.IsNullOrWhiteSpace(_string))
            {
                return _string;
            }

            var connectionString = _connectionString;

            if (string.IsNullOrWhiteSpace(connectionString))
            {
                using (var connection = CreateAndOpenConnection())
                {
                    connectionString = connection.ConnectionString;
                }
            }

            if (string.IsNullOrWhiteSpace(connectionString))
            {
                _string = "Oracle";
                return _string;
            }

            try
            {
                var parts = connectionString.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => x.Split(new[] { '=' }, StringSplitOptions.RemoveEmptyEntries))
                    .Select(x => new { Key = x[0].Trim(), Value = x.Length > 1 ? x[1].Trim() : "" })
                    .ToDictionary(x => x.Key, x => x.Value, StringComparer.OrdinalIgnoreCase);

                var builder = new StringBuilder();

                foreach (var alias in new[] { "Data Source", "Server", "Address", "Addr", "Network Address" })
                {
                    if (parts.ContainsKey(alias))
                    {
                        builder.Append(parts[alias]);
                        break;
                    }
                }

                _string = $"Oracle: {builder}";
                return _string;
            }
            catch (Exception ex)
            {
                Logger.ErrorException(ex.Message, ex);
                _string = "<Connection string can not be parsed>";
                return _string;
            }
        }

        public override IMonitoringApi GetMonitoringApi()
        {
            return new OracleMonitoringApi(this, _options.DashboardJobListLimit);
        }

        public override IStorageConnection GetConnection()
        {
            return new OracleStorageConnection(this);
        }

        private static string GetConnectionString(string nameOrConnectionString)
        {
            if (IsConnectionString(nameOrConnectionString)) return nameOrConnectionString;

#if NETFRAMEWORK
            return ConfigurationManager.ConnectionStrings[nameOrConnectionString]?.ConnectionString
                   ?? throw new ArgumentException($"Could not find connection string with name '{nameOrConnectionString}' in application config file");
#else
            throw new ArgumentException("The value is not a connection string. The name of a connection string is accepted only on .NET Framework.", nameof(nameOrConnectionString));
#endif
        }

        private static bool IsConnectionString(string nameOrConnectionString)
        {
            return nameOrConnectionString.Contains(";");
        }

        // Pooled connections keep CURRENT_SCHEMA, so the application must not get one that Hangfire used.
        // ODP.NET has a pool for each distinct connection string, and an extra semicolon changes nothing else.
        internal static string WithOwnPool(string connectionString) => connectionString + ";";

        internal void UseTransaction([InstantHandle] Action<IDbConnection> action)
        {
            UseTransaction(connection =>
            {
                action(connection);
                return true;
            }, null);
        }

        internal T UseTransaction<T>([InstantHandle] Func<IDbConnection, T> func, IsolationLevel? isolationLevel)
        {
            return UseConnection(connection =>
            {
                using (var transaction = connection.BeginTransaction(isolationLevel ?? _options.TransactionIsolationLevel ?? IsolationLevel.ReadCommitted))
                {
                    var result = func(connection);
                    transaction.Commit();

                    return result;
                }
            });
        }

        internal void UseConnection([InstantHandle] Action<IDbConnection> action)
        {
            UseConnection(connection =>
            {
                action(connection);
                return true;
            });
        }

        internal T UseConnection<T>([InstantHandle] Func<IDbConnection, T> func)
        {
            IDbConnection connection = null;

            try
            {
                connection = CreateAndOpenConnection();
                if (_options.CommandTimeout.HasValue)
                {
                    connection = new CommandTimeoutConnection(connection, _options.CommandTimeout.Value);
                }

                return func(connection);
            }
            finally
            {
                ReleaseConnection(connection);
            }
        }

        // ODP.NET enlists a connection when it opens, and Hangfire needs transactions of its own. Joining the caller's
        // would often need a distributed transaction, which .NET disables by default.
        internal IDbConnection CreateAndOpenConnection()
        {
            using (new TransactionScope(TransactionScopeOption.Suppress))
            {
                return OpenConnection();
            }
        }

        private IDbConnection OpenConnection()
        {
            var connection = _connectionFactory != null ? _connectionFactory() : new OracleConnection(_connectionString);

            if (connection.State == ConnectionState.Closed)
            {
                connection.Open();

                if (!string.IsNullOrWhiteSpace(_options.SchemaName))
                {
                    connection.Execute($"ALTER SESSION SET CURRENT_SCHEMA={_options.SchemaName}");
                }
            }

            return connection;
        }

        internal void ReleaseConnection(IDbConnection connection)
        {
            connection?.Dispose();
        }
       

        public override bool HasFeature(string featureId)
        {
            if (featureId == null) throw new ArgumentNullException(nameof(featureId));

            return _features.TryGetValue(featureId, out var isSupported)
                ? isSupported
                : base.HasFeature(featureId);
        }
    }
}
