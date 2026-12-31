using System;
using System.Data;

namespace TH.Hangfire.Oracle
{
    public class OracleStorageOptions
    {
        private TimeSpan _queuePollInterval;
        private TimeSpan _invisibilityTimeout;

        public OracleStorageOptions()
        {
            TransactionIsolationLevel = IsolationLevel.ReadCommitted;
            QueuePollInterval = TimeSpan.FromSeconds(15);
            JobExpirationCheckInterval = TimeSpan.FromHours(1);
            CountersAggregateInterval = TimeSpan.FromMinutes(5);
            PrepareSchemaIfNecessary = true;
            DashboardJobListLimit = 50000;
            TransactionTimeout = TimeSpan.FromMinutes(1);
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
        public TimeSpan TransactionTimeout { get; set; }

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

        public string SchemaName { get; set; }
    }
}