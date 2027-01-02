using System;
using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Threading;

using TH.Hangfire.Oracle.Sql;

using Hangfire.Logging;
using Hangfire.Storage;

namespace TH.Hangfire.Oracle.JobQueue
{
    internal class OracleJobQueue : IPersistentJobQueue
    {
        private static readonly ILog Logger = LogProvider.GetLogger(typeof(OracleJobQueue));

        private static readonly TimeSpan MinPollInterval = TimeSpan.FromMilliseconds(100);

        // ODP.NET waits forever by default, and a stuck check would keep the other workers waiting for their turn.
        private static readonly TimeSpan DefaultCheckTimeout = TimeSpan.FromSeconds(30);

        private readonly OracleStorage _storage;
        private readonly OracleStorageOptions _options;
        private readonly ConcurrentDictionary<string, QueuePoller> _pollers = new ConcurrentDictionary<string, QueuePoller>();

        public OracleJobQueue(OracleStorage storage, OracleStorageOptions options)
        {
            _storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _options = options ?? throw new ArgumentNullException(nameof(options));
        }

        public IFetchedJob Dequeue(string[] queues, CancellationToken cancellationToken)
        {
            if (queues == null) throw new ArgumentNullException(nameof(queues));
            if (queues.Length == 0) throw new ArgumentException("Queue array must be non-empty.", nameof(queues));

            cancellationToken.ThrowIfCancellationRequested();

            // Workers that find a job do not wait for their turn, so they stay busy while the queue has work.
            return TryFetch(queues) ?? PollerFor(queues).Poll(() => TryFetch(queues), PollInterval, cancellationToken);
        }

        /// <summary>Wakes up the worker that checks the queue. Call it once the job is committed.</summary>
        public void NotifyNewJob(string queue)
        {
            foreach (var poller in _pollers.Values) poller.NotifyNewJob(queue);
        }

        private TimeSpan PollInterval => _options.QueuePollInterval < MinPollInterval ? MinPollInterval : _options.QueuePollInterval;

        private QueuePoller PollerFor(string[] queues)
        {
            var key = string.Join(",", queues.Distinct().OrderBy(queue => queue, StringComparer.Ordinal));
            return _pollers.GetOrAdd(key, _ => new QueuePoller(queues));
        }

        private IFetchedJob TryFetch(string[] queues)
        {
            var token = Guid.NewGuid().ToString();

            try
            {
                var fetchedJob = _storage.UseConnection(connection => TryFetch(
                    _options.CommandTimeout.HasValue ? connection : new CommandTimeoutConnection(connection, DefaultCheckTimeout),
                    queues,
                    token));

                return fetchedJob == null
                    ? null
                    : new OracleFetchedJob(_storage, fetchedJob, token, _options.InvisibilityTimeout, () => NotifyNewJob(fetchedJob.Queue));
            }
            catch (DbException ex)
            {
                Logger.ErrorException(ex.Message, ex);
                throw;
            }
        }

        private FetchedJob TryFetch(IDbConnection connection, string[] queues, string token)
        {
            var nUpdated = connection.Execute(@"
UPDATE HF_JOB_QUEUE
   SET FETCHED_AT = SYS_EXTRACT_UTC (SYSTIMESTAMP), FETCH_TOKEN = :FETCH_TOKEN
 WHERE (FETCHED_AT IS NULL OR FETCHED_AT < SYS_EXTRACT_UTC (SYSTIMESTAMP) + numToDSInterval(:TIMEOUT, 'second' )) AND (QUEUE IN :QUEUES) AND ROWNUM = 1
",
                new
                {
                    QUEUES = queues,
                    TIMEOUT = _options.InvisibilityTimeout.Negate().TotalSeconds,
                    FETCH_TOKEN = token
                });

            if (nUpdated == 0) return null;

            return connection.QuerySingle<FetchedJob>(
                @"
 SELECT ID as Id, JOB_ID as JobId, QUEUE as Queue
   FROM HF_JOB_QUEUE
  WHERE FETCH_TOKEN = :FETCH_TOKEN
",
                new
                {
                    FETCH_TOKEN = token
                });
        }

        public void Enqueue(IDbConnection connection, string queue, string jobId)
        {
            Logger.TraceFormat("Enqueue JobId={0} Queue={1}", jobId, queue);
            connection.Execute("INSERT INTO HF_JOB_QUEUE (ID, JOB_ID, QUEUE) VALUES (HF_SEQUENCE.NEXTVAL, :JOB_ID, :QUEUE)", new { JOB_ID = jobId, QUEUE = queue });
        }
    }
}