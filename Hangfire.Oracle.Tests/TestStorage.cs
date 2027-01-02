using System;
using System.Collections.Generic;
using System.Data;
using System.Threading;

using Dapper;

using Hangfire;
using Hangfire.Common;
using Hangfire.States;
using Hangfire.Storage;

using Xunit;

namespace TH.Hangfire.Oracle.Tests
{
    /// <summary>A storage on a throwaway schema, with a Hangfire connection and a plain one to check the tables.</summary>
    internal sealed class TestStorage : IDisposable
    {
        private readonly OracleSchema _schema = new OracleSchema();

        public TestStorage(OracleStorageOptions options = null)
        {
            Storage = _schema.CreateStorage(options ?? new OracleStorageOptions());
            Connection = (JobStorageConnection)Storage.GetConnection();
            Database = _schema.Open();
        }

        public OracleStorage Storage { get; }

        public JobStorageConnection Connection { get; }

        public IDbConnection Database { get; }

        public IMonitoringApi Monitoring => Storage.GetMonitoringApi();

        public void Write(Action<JobStorageTransaction> action)
        {
            using (var transaction = (JobStorageTransaction)Connection.CreateWriteTransaction())
            {
                action(transaction);
                transaction.Commit();
            }
        }

        public string CreateJob(IState state = null, IDictionary<string, string> parameters = null)
        {
            var jobId = Connection.CreateExpiredJob(Job.FromExpression(() => Thread.Sleep(7)), parameters ?? new Dictionary<string, string>(), DateTime.UtcNow, TimeSpan.FromDays(1));
            if (state != null) Write(t => t.SetJobState(jobId, state));
            return jobId;
        }

        public int Rows(string table) => Database.ExecuteScalar<int>($"SELECT COUNT (*) FROM {table}");

        public void Dispose()
        {
            Connection.Dispose();
            Database.Dispose();
            _schema.Dispose();
        }

        public static void AssertClose(DateTime expected, DateTime? actual)
        {
            Assert.NotNull(actual);
            Assert.InRange((actual.Value - expected).TotalMinutes, -2, 2);
        }

        public static void AssertClose(TimeSpan expected, TimeSpan actual) => Assert.InRange((actual - expected).TotalMinutes, -2, 2);
    }

    /// <summary>For states whose constructor is internal in Hangfire, such as ProcessingState.</summary>
    internal sealed class TestState : IState
    {
        private readonly Dictionary<string, string> _data;

        public TestState(string name, Dictionary<string, string> data = null)
        {
            Name = name;
            _data = data ?? new Dictionary<string, string>();
        }

        public string Name { get; }
        public string Reason { get; set; }
        public bool IsFinal => false;
        public bool IgnoreJobLoadException => false;
        public Dictionary<string, string> SerializeData() => _data;

        public static TestState Processing(string serverId) => new TestState(ProcessingState.StateName, new Dictionary<string, string>
        {
            ["StartedAt"] = JobHelper.SerializeDateTime(DateTime.UtcNow),
            ["ServerId"] = serverId,
            ["WorkerId"] = "1"
        });
    }
}
