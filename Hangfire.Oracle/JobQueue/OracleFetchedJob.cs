using System;
using System.Globalization;
using System.Threading;

using TH.Hangfire.Oracle.Sql;

using Hangfire.Logging;
using Hangfire.Storage;

namespace TH.Hangfire.Oracle.JobQueue
{
    internal class OracleFetchedJob : IFetchedJob
    {
        private static readonly ILog Logger = LogProvider.GetLogger(typeof(OracleFetchedJob));

        // Four renewals in a row can fail before another worker may fetch the job.
        private const int RenewalsPerTimeout = 5;

        // Timers do not accept intervals above 49 days, and the timeout has no upper limit.
        private static readonly TimeSpan MaxRenewalInterval = TimeSpan.FromHours(1);

        // ODP.NET waits forever by default, which would block the worker behind a stuck renewal.
        private const int RenewalTimeoutInSeconds = 15;

        private readonly OracleStorage _storage;
        private readonly long _id;
        private readonly string _fetchToken;
        private readonly TimeSpan _renewalInterval;
        private readonly Timer _renewalTimer;
        private readonly Action _onRequeued;
        private readonly object _sync = new object();
        private bool _lost;
        private bool _removedFromQueue;
        private bool _requeued;
        private bool _disposed;

        public OracleFetchedJob(OracleStorage storage, FetchedJob fetchedJob, string fetchToken, TimeSpan invisibilityTimeout, Action onRequeued = null)
        {
            if (fetchedJob == null)
            {
                throw new ArgumentNullException(nameof(fetchedJob));
            }

            _storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _fetchToken = fetchToken ?? throw new ArgumentNullException(nameof(fetchToken));
            _onRequeued = onRequeued;
            _id = fetchedJob.Id;
            JobId = fetchedJob.JobId.ToString(CultureInfo.InvariantCulture);
            Queue = fetchedJob.Queue;

            var interval = TimeSpan.FromTicks(invisibilityTimeout.Ticks / RenewalsPerTimeout);
            _renewalInterval = interval < MaxRenewalInterval ? interval : MaxRenewalInterval;
            _renewalTimer = new Timer(_ => Renew(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            ScheduleRenewal();
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;

                _renewalTimer.Dispose();

                if (!_removedFromQueue && !_requeued)
                {
                    Requeue();
                }
            }
        }

        public void RemoveFromQueue()
        {
            Logger.TraceFormat("RemoveFromQueue JobId={0}", JobId);

            lock (_sync)
            {
                WarnIfLost(ExecuteOnOwnRow("DELETE FROM HF_JOB_QUEUE WHERE ID = :ID AND FETCH_TOKEN = :FETCH_TOKEN"));

                _removedFromQueue = true;
            }
        }

        public void Requeue()
        {
            Logger.TraceFormat("Requeue JobId={0}", JobId);

            lock (_sync)
            {
                WarnIfLost(ExecuteOnOwnRow("UPDATE HF_JOB_QUEUE SET FETCHED_AT = NULL, FETCH_TOKEN = NULL WHERE ID = :ID AND FETCH_TOKEN = :FETCH_TOKEN"));

                _requeued = true;
                _onRequeued?.Invoke();
            }
        }

        public string JobId { get; }

        public string Queue { get; }

        private void Renew()
        {
            lock (_sync)
            {
                if (_disposed || _removedFromQueue || _requeued) return;

                try
                {
                    WarnIfLost(ExecuteOnOwnRow(
                        "UPDATE HF_JOB_QUEUE SET FETCHED_AT = SYS_EXTRACT_UTC (SYSTIMESTAMP) WHERE ID = :ID AND FETCH_TOKEN = :FETCH_TOKEN",
                        RenewalTimeoutInSeconds));
                }
                catch (Exception ex)
                {
                    // An exception escaping a timer callback would end the process.
                    Logger.WarnException($"Could not renew job '{JobId}' in the queue, will try again.", ex);
                }

                if (!_lost)
                {
                    ScheduleRenewal();
                }
            }
        }

        private void ScheduleRenewal()
        {
            _renewalTimer.Change(_renewalInterval, Timeout.InfiniteTimeSpan);
        }

        // Each command opens its own connection: the timer runs on another thread, and a connection
        // kept idle during a long job can be dropped by the network.
        private int ExecuteOnOwnRow(string sql, int? commandTimeout = null)
        {
            return _storage.UseConnection(connection =>
                connection.Execute(sql, new { ID = _id, FETCH_TOKEN = _fetchToken }, commandTimeout: commandTimeout));
        }

        private void WarnIfLost(int affectedRows)
        {
            if (affectedRows > 0 || _lost) return;

            _lost = true;
            Logger.WarnFormat("Job '{0}' is no longer held by this worker. Another worker may be processing it.", JobId);
        }
    }
}
