using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;

using TH.Hangfire.Oracle.Sql;

using Hangfire.Annotations;
using Hangfire.Common;
using TH.Hangfire.Oracle.Entities;
using TH.Hangfire.Oracle.JobQueue;
using Hangfire.States;
using Hangfire.Storage;
using Hangfire.Storage.Monitoring;

namespace TH.Hangfire.Oracle.Monitoring
{
    internal class OracleMonitoringApi : JobStorageMonitor
    {
        private readonly OracleStorage _storage;
        private readonly int? _jobListLimit;

        public OracleMonitoringApi([NotNull] OracleStorage storage, int? jobListLimit)
        {
            _storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _jobListLimit = jobListLimit;
        }

        public override IList<QueueWithTopEnqueuedJobsDto> Queues()
        {
            var tuples = _storage.QueueProviders
                .Select(x => x.GetJobQueueMonitoringApi())
                .SelectMany(x => x.GetQueues(), (monitoring, queue) => new { Monitoring = monitoring, Queue = queue })
                .OrderBy(x => x.Queue)
                .ToArray();

            var result = new List<QueueWithTopEnqueuedJobsDto>(tuples.Length);

            foreach (var tuple in tuples)
            {
                var enqueuedJobIds = tuple.Monitoring.GetEnqueuedJobIds(tuple.Queue, 0, 5);
                var counters = tuple.Monitoring.GetEnqueuedAndFetchedCount(tuple.Queue);

                var firstJobs = UseConnection(connection => EnqueuedJobs(connection, enqueuedJobIds));

                result.Add(new QueueWithTopEnqueuedJobsDto
                {
                    Name = tuple.Queue,
                    Length = counters.EnqueuedCount ?? 0,
                    Fetched = counters.FetchedCount,
                    FirstJobs = firstJobs
                });
            }

            return result;
        }

        public override IList<ServerDto> Servers()
        {
            return UseConnection<IList<ServerDto>>(connection =>
            {
                var servers =
                    connection.Query<Entities.Server>("SELECT ID as ID, DATA as Data, LAST_HEART_BEAT as LastHeartBeat FROM HF_SERVER").ToList();

                var result = new List<ServerDto>();

                foreach (var server in servers)
                {
                    var data = SerializationHelper.Deserialize<ServerData>(server.Data, SerializationOption.User);
                    result.Add(new ServerDto
                    {
                        Name = server.Id,
                        Heartbeat = server.LastHeartbeat,
                        Queues = data.Queues,
                        StartedAt = data.StartedAt ?? DateTime.MinValue,
                        WorkersCount = data.WorkerCount
                    });
                }

                return result;
            });
        }

        public override JobDetailsDto JobDetails(string jobId)
        {
            if (!JobId.TryParse(jobId, out var id))
            {
                return null;
            }

            return UseConnection(connection =>
            {
                const string jobQuery = @"
    SELECT ID              AS Id
          ,STATE_ID        AS StateId
          ,STATE_NAME      AS StateName
          ,INVOCATION_DATA AS InvocationData
          ,ARGUMENTS       AS Arguments
          ,CREATED_AT      AS CreatedAt
          ,EXPIRE_AT       AS ExpireAt
      FROM HF_JOB
     WHERE ID = :ID
";
                var sqlJob = connection.QuerySingleOrDefault<SqlJob>(jobQuery, new { ID = id });
                if (sqlJob == null)
                {
                    return null;
                }

                const string jobParametersQuery = @"
    SELECT ID     AS Id
          ,NAME   AS Name
          ,VALUE  AS Value
          ,JOB_ID AS JobId
      FROM HF_JOB_PARAMETER
     WHERE JOB_ID = :ID
";

                var jobParameters = connection.Query<JobParameter>(jobParametersQuery, new { ID = id }).ToDictionary(x => x.Name, parameter => parameter.Value);

                const string jobStatesQuery = @"
     SELECT ID       AS Id
           ,JOB_ID   AS JobId
           ,NAME     AS Name
           ,REASON   AS Reason
           ,CREATED_AT AS CreatedAt
           ,DATA     AS Data
       FROM HF_JOB_STATE
      WHERE JOB_ID = :ID
   ORDER BY ID DESC
";

                var jobStates = connection.Query<SqlState>(jobStatesQuery, new { ID = id }).Select(x => new StateHistoryDto
                {
                    StateName = x.Name,
                    CreatedAt = x.CreatedAt,
                    Reason = x.Reason,
                    Data = DeserializeStateData(x.Data),
                }).ToList();

                var job = DeserializeJob(sqlJob, out var invocationData, out var loadException);

                // The dashboard shows the parameters with this prefix when it cannot load the job.
                if (job == null)
                {
                    jobParameters["DBG_Type"] = invocationData?.Type;
                    jobParameters["DBG_Method"] = invocationData?.Method;
                    jobParameters["DBG_Args"] = invocationData?.Arguments;
                    jobParameters["DBG_Exception"] = (loadException?.InnerException ?? loadException)?.Message;
                }

                return new JobDetailsDto
                {
                    CreatedAt = sqlJob.CreatedAt,
                    ExpireAt = sqlJob.ExpireAt,
                    Job = job,
                    InvocationData = invocationData,
                    LoadException = loadException,
                    History = jobStates,
                    Properties = jobParameters
                };
            });
        }

        public override StatisticsDto GetStatistics()
        {
            const string jobQuery = "SELECT COUNT(ID) FROM HF_JOB WHERE STATE_NAME = :STATE_NAME";
            const string succeededQuery = @"
 SELECT SUM (VALUE)
   FROM (SELECT SUM (VALUE) AS VALUE
           FROM HF_COUNTER
          WHERE KEY = :KEY
         UNION ALL
         SELECT VALUE
           FROM HF_AGGREGATED_COUNTER
          WHERE KEY = :KEY)
";

            var statistics =
                UseConnection(connection =>
                    new StatisticsDto
                    {
                        Enqueued = connection.ExecuteScalar<int>(jobQuery, new { STATE_NAME = "Enqueued" }),
                        Failed = connection.ExecuteScalar<int>(jobQuery, new { STATE_NAME = "Failed" }),
                        Processing = connection.ExecuteScalar<int>(jobQuery, new { STATE_NAME = "Processing" }),
                        Scheduled = connection.ExecuteScalar<int>(jobQuery, new { STATE_NAME = "Scheduled" }),
                        Servers = connection.ExecuteScalar<int>("SELECT COUNT(ID) FROM HF_SERVER"),
                        Succeeded = connection.ExecuteScalar<int>(succeededQuery, new { KEY = "stats:succeeded" }),
                        Deleted = connection.ExecuteScalar<int>(succeededQuery, new { KEY = "stats:deleted" }),
                        Awaiting = connection.ExecuteScalar<int>(jobQuery, new { STATE_NAME = AwaitingState.StateName }),
                        Recurring = connection.ExecuteScalar<int>("SELECT COUNT(*) FROM HF_SET WHERE KEY = 'recurring-jobs'"),
                        Retries = connection.ExecuteScalar<int>("SELECT COUNT(*) FROM HF_SET WHERE KEY = 'retries'")
                    });

            statistics.Queues = _storage.QueueProviders
                .SelectMany(x => x.GetJobQueueMonitoringApi().GetQueues())
                .Count();

            return statistics;
        }

        public override JobList<EnqueuedJobDto> EnqueuedJobs(string queue, int from, int perPage)
        {
            var queueApi = GetQueueApi(queue);
            var enqueuedJobIds = queueApi.GetEnqueuedJobIds(queue, from, perPage);

            return UseConnection(connection => EnqueuedJobs(connection, enqueuedJobIds));
        }

        public override JobList<FetchedJobDto> FetchedJobs(string queue, int from, int perPage)
        {
            var queueApi = GetQueueApi(queue);
            var fetchedJobIds = queueApi.GetFetchedJobIds(queue, from, perPage);

            return UseConnection(connection => FetchedJobs(connection, fetchedJobIds));
        }

        public override JobList<ProcessingJobDto> ProcessingJobs(int from, int count)
        {
            return GetJobs(from, count, ProcessingState.StateName, job => new ProcessingJobDto
                {
                    Job = job.Job,
                    InvocationData = job.InvocationData,
                    LoadException = job.LoadException,
                    StateData = job.StateData,
                    InProcessingState = true,
                    ServerId = job.StateValue("ServerId") ?? job.StateValue("ServerName"),
                    StartedAt = job.StateDate("StartedAt")
                });
        }

        public override JobList<ScheduledJobDto> ScheduledJobs(int from, int count)
        {
            return GetJobs(from, count, ScheduledState.StateName, job => new ScheduledJobDto
                {
                    Job = job.Job,
                    InvocationData = job.InvocationData,
                    LoadException = job.LoadException,
                    StateData = job.StateData,
                    InScheduledState = true,
                    EnqueueAt = JobHelper.DeserializeNullableDateTime(job.StateValue("EnqueueAt")) ?? DateTime.MinValue,
                    ScheduledAt = job.StateDate("ScheduledAt")
                });
        }

        public override JobList<SucceededJobDto> SucceededJobs(int from, int count)
        {
            return GetJobs(from, count, SucceededState.StateName, job => new SucceededJobDto
                {
                    Job = job.Job,
                    InvocationData = job.InvocationData,
                    LoadException = job.LoadException,
                    StateData = job.StateData,
                    InSucceededState = true,
                    Result = job.StateValue("Result"),
                    TotalDuration = job.StateValue("PerformanceDuration") != null && job.StateValue("Latency") != null
                        ? long.Parse(job.StateValue("PerformanceDuration"), CultureInfo.InvariantCulture) + long.Parse(job.StateValue("Latency"), CultureInfo.InvariantCulture)
                        : (long?)null,
                    SucceededAt = job.StateDate("SucceededAt")
                });
        }

        public override JobList<FailedJobDto> FailedJobs(int from, int count)
        {
            return GetJobs(from, count, FailedState.StateName, job => new FailedJobDto
                {
                    Job = job.Job,
                    InvocationData = job.InvocationData,
                    LoadException = job.LoadException,
                    StateData = job.StateData,
                    InFailedState = true,
                    Reason = job.Row.StateReason,
                    ExceptionDetails = job.StateValue("ExceptionDetails"),
                    ExceptionMessage = job.StateValue("ExceptionMessage"),
                    ExceptionType = job.StateValue("ExceptionType"),
                    FailedAt = job.StateDate("FailedAt")
                });
        }

        public override JobList<DeletedJobDto> DeletedJobs(int from, int count)
        {
            return GetJobs(from, count, DeletedState.StateName, job => new DeletedJobDto
                {
                    Job = job.Job,
                    InvocationData = job.InvocationData,
                    LoadException = job.LoadException,
                    StateData = job.StateData,
                    InDeletedState = true,
                    DeletedAt = job.StateDate("DeletedAt")
                });
        }

        public override JobList<AwaitingJobDto> AwaitingJobs(int from, int count)
        {
            var jobs = GetJobs(from, count, AwaitingState.StateName, job => new AwaitingJobDto
                {
                    Job = job.Job,
                    InvocationData = job.InvocationData,
                    LoadException = job.LoadException,
                    StateData = job.StateData,
                    InAwaitingState = true,
                    AwaitingAt = job.Row.StateChanged
                });

            long? ParentOf(AwaitingJobDto job) =>
                job != null && job.StateData.TryGetValue("ParentId", out var value) && JobId.TryParse(value, out var id) ? id : (long?)null;

            var parentIds = jobs.Select(job => ParentOf(job.Value)).Where(id => id.HasValue).Distinct().ToList();
            var parents = UseConnection(connection => connection.Query<ParentJob>(
                "SELECT ID AS Id, STATE_NAME AS StateName FROM HF_JOB WHERE ID IN :IDS",
                new { IDS = parentIds })).ToDictionary(parent => parent.Id, parent => parent.StateName);

            foreach (var job in jobs)
            {
                if (ParentOf(job.Value) is long id && parents.TryGetValue(id, out var stateName)) job.Value.ParentStateName = stateName;
            }

            return jobs;
        }

        public override long ScheduledCount()
        {
            return UseConnection(connection => GetNumberOfJobsByStateName(connection, ScheduledState.StateName));
        }

        public override long EnqueuedCount(string queue)
        {
            var queueApi = GetQueueApi(queue);
            var counters = queueApi.GetEnqueuedAndFetchedCount(queue);

            return counters.EnqueuedCount ?? 0;
        }

        public override long FetchedCount(string queue)
        {
            var queueApi = GetQueueApi(queue);
            var counters = queueApi.GetEnqueuedAndFetchedCount(queue);

            return counters.FetchedCount ?? 0;
        }

        public override long FailedCount()
        {
            return UseConnection(connection => GetNumberOfJobsByStateName(connection, FailedState.StateName));
        }

        public override long ProcessingCount()
        {
            return UseConnection(connection => GetNumberOfJobsByStateName(connection, ProcessingState.StateName));
        }

        public override long SucceededListCount()
        {
            return UseConnection(connection => GetNumberOfJobsByStateName(connection, SucceededState.StateName));
        }

        public override long DeletedListCount()
        {
            return UseConnection(connection => GetNumberOfJobsByStateName(connection, DeletedState.StateName));
        }

        public override long AwaitingCount()
        {
            return UseConnection(connection => GetNumberOfJobsByStateName(connection, AwaitingState.StateName));
        }

        public override IDictionary<DateTime, long> SucceededByDatesCount()
        {
            return UseConnection(connection => GetTimelineStats(connection, "succeeded"));
        }

        public override IDictionary<DateTime, long> FailedByDatesCount()
        {
            return UseConnection(connection => GetTimelineStats(connection, "failed"));
        }

        public override IDictionary<DateTime, long> DeletedByDatesCount()
        {
            return UseConnection(connection => GetTimelineStats(connection, "deleted"));
        }

        public override IDictionary<DateTime, long> HourlySucceededJobs()
        {
            return UseConnection(connection => GetHourlyTimelineStats(connection, "succeeded"));
        }

        public override IDictionary<DateTime, long> HourlyFailedJobs()
        {
            return UseConnection(connection => GetHourlyTimelineStats(connection, "failed"));
        }

        public override IDictionary<DateTime, long> HourlyDeletedJobs()
        {
            return UseConnection(connection => GetHourlyTimelineStats(connection, "deleted"));
        }

        private T UseConnection<T>(Func<IDbConnection, T> action)
        {
            return _storage.UseTransaction(action, IsolationLevel.ReadCommitted);
        }

        private long GetNumberOfJobsByStateName(IDbConnection connection, string stateName)
        {
            return _jobListLimit.HasValue
                ? connection.QuerySingle<int>(
                    "SELECT COUNT(ID) FROM (SELECT ID FROM HF_JOB WHERE STATE_NAME = :STATE_NAME AND ROWNUM <= :LIMIT)",
                    new { STATE_NAME = stateName, LIMIT = _jobListLimit })
                : connection.QuerySingle<int>(
                    "SELECT COUNT(ID) FROM HF_JOB WHERE STATE_NAME = :STATE_NAME",
                    new { STATE_NAME = stateName });
        }
        private IPersistentJobQueueMonitoringApi GetQueueApi(string queueName)
        {
            var provider = _storage.QueueProviders.GetProvider(queueName);
            var monitoringApi = provider.GetJobQueueMonitoringApi();

            return monitoringApi;
        }

        private const string JobColumns = @"
       J.ID              AS Id
      ,J.STATE_NAME      AS StateName
      ,J.INVOCATION_DATA AS InvocationData
      ,J.ARGUMENTS       AS Arguments
      ,J.CREATED_AT      AS CreatedAt
      ,J.EXPIRE_AT       AS ExpireAt
      ,S.REASON          AS StateReason
      ,S.DATA            AS StateData
      ,S.CREATED_AT      AS StateChanged";

        private JobList<TDto> GetJobs<TDto>(int from, int count, string stateName, Func<LoadedJob, TDto> selector)
        {
            // The page is chosen from the index alone, before the large columns are read.
            const string jobsSql = @"
SELECT " + JobColumns + @"
  FROM (SELECT ID, ROW_NUMBER () OVER (ORDER BY ID DESC) AS POSITION
          FROM HF_JOB
         WHERE STATE_NAME = :STATE_NAME) P
  JOIN HF_JOB J ON J.ID = P.ID
  LEFT JOIN HF_JOB_STATE S ON S.ID = J.STATE_ID
 WHERE P.POSITION BETWEEN :S AND :E
ORDER BY P.POSITION
";

            return UseConnection(connection => LoadJobs(
                connection.Query<SqlJob>(jobsSql, new { STATE_NAME = stateName, S = from + 1, E = from + count }),
                selector));
        }

        private static JobList<TDto> LoadJobs<TDto>(IEnumerable<SqlJob> rows, Func<LoadedJob, TDto> selector)
        {
            return new JobList<TDto>(rows.Select(row => new KeyValuePair<string, TDto>(
                row.Id.ToString(CultureInfo.InvariantCulture),
                // The dashboard shows a job without a value as expired.
                row.InvocationData == null ? default(TDto) : selector(new LoadedJob(row)))));
        }

        private static Job DeserializeJob(SqlJob row, out InvocationData data, out JobLoadException loadException)
        {
            loadException = null;
            data = row.InvocationData == null ? null : SerializationHelper.Deserialize<InvocationData>(row.InvocationData, SerializationOption.User);
            if (data == null) return null;

            data.Arguments = row.Arguments;

            try
            {
                return data.DeserializeJob();
            }
            catch (JobLoadException ex)
            {
                loadException = ex;
                return null;
            }
        }

        private static Dictionary<string, string> DeserializeStateData(string data)
        {
            var values = string.IsNullOrEmpty(data) ? null : SerializationHelper.Deserialize<Dictionary<string, string>>(data, SerializationOption.User);
            return new Dictionary<string, string>(values ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>A job whose class may be unknown to this application, and whose state may have no data.</summary>
        private class LoadedJob
        {
            public LoadedJob(SqlJob row)
            {
                Row = row;
                Job = DeserializeJob(row, out var invocationData, out var loadException);
                InvocationData = invocationData;
                LoadException = loadException;
                StateData = DeserializeStateData(row.StateData);
            }

            public SqlJob Row { get; }
            public Job Job { get; }
            public InvocationData InvocationData { get; }
            public JobLoadException LoadException { get; }
            public Dictionary<string, string> StateData { get; }

            public string StateValue(string name) => StateData.TryGetValue(name, out var value) ? value : null;
            public DateTime? StateDate(string name) => JobHelper.DeserializeNullableDateTime(StateValue(name)) ?? Row.StateChanged;
        }

        private class ParentJob
        {
            public long Id { get; set; }
            public string StateName { get; set; }
        }

        private static Dictionary<DateTime, long> GetTimelineStats(IDbConnection connection, string type)
        {
            var endDate = DateTime.UtcNow.Date;
            var dates = new List<DateTime>();
            for (var i = 0; i < 7; i++)
            {
                dates.Add(endDate);
                endDate = endDate.AddDays(-1);
            }

            var keyMaps = dates.ToDictionary(x => $"stats:{type}:{x:yyyy-MM-dd}", x => x);

            return GetTimelineStats(connection, keyMaps);
        }

        private static Dictionary<DateTime, long> GetTimelineStats(IDbConnection connection, IDictionary<string, DateTime> keyMaps)
        {
            var valuesMap = connection.Query<AggregatedCounter>("SELECT KEY, VALUE FROM HF_AGGREGATED_COUNTER WHERE KEY in :KEYS",
                new { KEYS = keyMaps.Keys })
                .ToDictionary(x => x.Key, x => x.Value);

            foreach (var key in keyMaps.Keys)
            {
                if (!valuesMap.ContainsKey(key)) valuesMap.Add(key, 0);
            }

            var result = new Dictionary<DateTime, long>();
            for (var i = 0; i < keyMaps.Count; i++)
            {
                var value = valuesMap[keyMaps.ElementAt(i).Key];
                result.Add(keyMaps.ElementAt(i).Value, value);
            }

            return result;
        }

        private static JobList<EnqueuedJobDto> EnqueuedJobs(IDbConnection connection, IEnumerable<int> jobIds)
        {
            return LoadJobs(GetQueuedJobs(connection, jobIds), job =>
            {
                var isEnqueued = job.Row.StateName == EnqueuedState.StateName;

                return new EnqueuedJobDto
                {
                    Job = job.Job,
                    InvocationData = job.InvocationData,
                    LoadException = job.LoadException,
                    StateData = job.StateData,
                    State = job.Row.StateName,
                    InEnqueuedState = isEnqueued,
                    EnqueuedAt = isEnqueued ? job.StateDate("EnqueuedAt") : null
                };
            });
        }

        private static JobList<FetchedJobDto> FetchedJobs(IDbConnection connection, IEnumerable<int> jobIds)
        {
            return LoadJobs(GetQueuedJobs(connection, jobIds), job => new FetchedJobDto
            {
                Job = job.Job,
                InvocationData = job.InvocationData,
                LoadException = job.LoadException,
                State = job.Row.StateName,
                FetchedAt = job.Row.FetchedAt
            });
        }

        // In the order of the given ids, which is the order of the queue.
        private static IEnumerable<SqlJob> GetQueuedJobs(IDbConnection connection, IEnumerable<int> jobIds)
        {
            const string jobsSql = @"
SELECT " + JobColumns + @"
      ,(SELECT MAX (Q.FETCHED_AT) FROM HF_JOB_QUEUE Q WHERE Q.JOB_ID = J.ID) AS FetchedAt
  FROM HF_JOB J
  LEFT JOIN HF_JOB_STATE S ON S.ID = J.STATE_ID
 WHERE J.ID IN :JOB_IDS
";

            var ids = jobIds.ToList();
            if (ids.Count == 0) return Enumerable.Empty<SqlJob>();

            var jobsById = connection.Query<SqlJob>(jobsSql, new { JOB_IDS = ids }).ToDictionary(x => x.Id);
            return ids.Where(jobsById.ContainsKey).Select(id => jobsById[id]);
        }

        private static Dictionary<DateTime, long> GetHourlyTimelineStats(IDbConnection connection, string type)
        {
            var endDate = DateTime.UtcNow;
            var dates = new List<DateTime>();
            for (var i = 0; i < 24; i++)
            {
                dates.Add(endDate);
                endDate = endDate.AddHours(-1);
            }

            var keyMaps = dates.ToDictionary(x => $"stats:{type}:{x:yyyy-MM-dd-HH}", x => x);

            return GetTimelineStats(connection, keyMaps);
        }
    }
}
