using System;
using System.Collections.Generic;
using System.Linq;

using TH.Hangfire.Oracle.Sql;

namespace TH.Hangfire.Oracle.JobQueue
{
    internal class OracleJobQueueMonitoringApi : IPersistentJobQueueMonitoringApi
    {
        private static readonly TimeSpan QueuesCacheTimeout = TimeSpan.FromSeconds(5);
        private readonly object _cacheLock = new object();
        private List<string> _queuesCache = new List<string>();
        private DateTime _cacheUpdated;

        private readonly OracleStorage _storage;
        public OracleJobQueueMonitoringApi(OracleStorage storage)
        {
            _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        }

        public IEnumerable<string> GetQueues()
        {
            lock (_cacheLock)
            {
                if (_queuesCache.Count == 0 || _cacheUpdated.Add(QueuesCacheTimeout) < DateTime.UtcNow)
                {
                    var result = _storage.UseConnection(connection =>
                    {
                        return connection.Query<string>("SELECT DISTINCT(QUEUE) as QUEUE FROM HF_JOB_QUEUE");
                    });

                    _queuesCache = result;
                    _cacheUpdated = DateTime.UtcNow;
                }

                return _queuesCache.ToList();
            }
        }

        public IEnumerable<int> GetEnqueuedJobIds(string queue, int from, int perPage)
        {
            return GetJobIds(queue, from, perPage, "FETCHED_AT IS NULL");
        }

        public IEnumerable<int> GetFetchedJobIds(string queue, int from, int perPage)
        {
            return GetJobIds(queue, from, perPage, "FETCHED_AT IS NOT NULL");
        }

        private List<int> GetJobIds(string queue, int from, int perPage, string condition)
        {
            var sqlQuery = $@"
SELECT JOB_ID AS JobId
  FROM (SELECT JOB_ID, RANK () OVER (ORDER BY ID) AS RANK
          FROM HF_JOB_QUEUE
         WHERE QUEUE = :QUEUE AND {condition})
 WHERE RANK BETWEEN :S AND :E
ORDER BY RANK
";

            return _storage.UseConnection(connection =>
                connection.Query<int>(sqlQuery, new { QUEUE = queue, S = from + 1, E = from + perPage }));
        }

        public EnqueuedAndFetchedCountDto GetEnqueuedAndFetchedCount(string queue)
        {
            return _storage.UseConnection(connection => connection.QuerySingle<EnqueuedAndFetchedCountDto>(
                "SELECT COUNT (*) - COUNT (FETCHED_AT) AS EnqueuedCount, COUNT (FETCHED_AT) AS FetchedCount FROM HF_JOB_QUEUE WHERE QUEUE = :QUEUE",
                new { QUEUE = queue }));
        }
    }
}