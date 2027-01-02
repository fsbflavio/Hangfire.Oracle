using System;
using System.Data;
using System.Text.RegularExpressions;

namespace TH.Hangfire.Oracle
{
    public class OracleStorageOptions
    {
        // It goes into ALTER SESSION, which does not accept parameters. Unquoted, Oracle accepts it in any case.
        private static readonly Regex ValidSchemaName = new Regex(@"^(\p{L}[\p{L}\p{N}_$#]*|""[^""\0]+"")\z", RegexOptions.CultureInvariant);

        private TimeSpan _queuePollInterval;
        private TimeSpan _invisibilityTimeout;
        private string _schemaName;
        private TimeSpan? _commandTimeout;

        public OracleStorageOptions()
        {
            TransactionIsolationLevel = IsolationLevel.ReadCommitted;
            QueuePollInterval = TimeSpan.FromSeconds(15);
            JobExpirationCheckInterval = TimeSpan.FromHours(1);
            CountersAggregateInterval = TimeSpan.FromMinutes(5);
            PrepareSchemaIfNecessary = true;
            DashboardJobListLimit = 50000;
            InvisibilityTimeout = TimeSpan.FromMinutes(30);
        }

        public IsolationLevel? TransactionIsolationLevel { get; set; }

        public TimeSpan QueuePollInterval
        {
            get => _queuePollInterval;
            set
            {
                var message = $"The QueuePollInterval property value should be positive. Given: {value}.";

                if (value == TimeSpan.Zero)
                {
                    throw new ArgumentException(message, nameof(value));
                }
                if (value != value.Duration())
                {
                    throw new ArgumentException(message, nameof(value));
                }

                _queuePollInterval = value;
            }
        }

        public bool PrepareSchemaIfNecessary { get; set; }

        public TimeSpan JobExpirationCheckInterval { get; set; }
        public TimeSpan CountersAggregateInterval { get; set; }

        public int? DashboardJobListLimit { get; set; }

        [Obsolete("This option has never had an effect. Use CommandTimeout to limit how long a query can take.")]
        public TimeSpan TransactionTimeout { get; set; } = TimeSpan.FromMinutes(1);

        /// <summary>
        /// How long each query can take before it is cancelled, in whole seconds. Null, the default, does not limit it.
        /// The creation and upgrade of the tables are never limited.
        /// </summary>
        public TimeSpan? CommandTimeout
        {
            get => _commandTimeout;
            set
            {
                if (value <= TimeSpan.Zero || value?.TotalSeconds > int.MaxValue)
                {
                    throw new ArgumentException($"The CommandTimeout property value should be positive, and at most {int.MaxValue} seconds. Given: {value}.", nameof(value));
                }

                _commandTimeout = value;
            }
        }

        /// <summary>
        /// How long a fetched job stays hidden from other workers without being renewed. The worker renews it
        /// while the job runs, so this is the time until the job of a crashed worker is fetched again.
        /// </summary>
        public TimeSpan InvisibilityTimeout
        {
            get => _invisibilityTimeout;
            set
            {
                if (value <= TimeSpan.Zero)
                {
                    throw new ArgumentException($"The InvisibilityTimeout property value should be positive. Given: {value}.", nameof(value));
                }

                _invisibilityTimeout = value;
            }
        }

        /// <summary>
        /// The schema that holds the Hangfire tables, in any case. Only a name that needs quotes is written with them.
        /// </summary>
        public string SchemaName
        {
            get => _schemaName;
            set
            {
                if (!string.IsNullOrWhiteSpace(value) && !ValidSchemaName.IsMatch(value))
                {
                    throw new ArgumentException($"The SchemaName property value should be a valid Oracle schema name. Given: {value}.", nameof(value));
                }

                _schemaName = value;
            }
        }
    }
}