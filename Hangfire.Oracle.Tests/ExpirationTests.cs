using System;
using System.Collections.Generic;
using System.Threading;

using Dapper;

using Hangfire.States;

using Xunit;

namespace TH.Hangfire.Oracle.Tests
{
    public class ExpirationTests
    {
        private static void RemoveExpired(TestStorage test)
        {
            using (var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(1)))
            {
                new ExpirationManager(test.Storage, TimeSpan.Zero).Execute(timeout.Token);
            }
        }

        [OracleFact]
        public void ExpiredJob_IsRemovedWithEverythingThatBelongsToIt()
        {
            using (var test = new TestStorage())
            {
                string Create()
                {
                    var id = test.CreateJob(new EnqueuedState(), new Dictionary<string, string> { ["name"] = "value" });
                    test.Write(t => t.AddToQueue("default", id));
                    return id;
                }

                var expired = Create();
                var expiresLater = Create();
                var neverExpires = Create();
                test.Write(t =>
                {
                    t.ExpireJob(expired, TimeSpan.FromMinutes(-5));
                    t.PersistJob(neverExpires);
                });

                RemoveExpired(test);

                Assert.Null(test.Connection.GetJobData(expired));
                Assert.NotNull(test.Connection.GetJobData(expiresLater));
                Assert.NotNull(test.Connection.GetJobData(neverExpires));
                foreach (var table in new[] { "HF_JOB", "HF_JOB_PARAMETER", "HF_JOB_STATE", "HF_JOB_QUEUE" })
                {
                    Assert.Equal(2, test.Rows(table));
                }
            }
        }

        [OracleFact]
        public void ExpiredSetsListsHashesAndCounters_AreRemoved()
        {
            using (var test = new TestStorage())
            {
                foreach (var key in new[] { "expired", "later", "never" })
                {
                    test.Write(t =>
                    {
                        t.AddToSet(key, "a");
                        t.InsertToList(key, "a");
                        t.SetRangeInHash(key, new Dictionary<string, string> { ["a"] = "1" });
                    });
                    test.Database.Execute("INSERT INTO HF_AGGREGATED_COUNTER (ID, KEY, VALUE) VALUES (HF_SEQUENCE.NEXTVAL, :KEY, 1)", new { KEY = key });
                }

                var tables = new[] { "HF_SET", "HF_LIST", "HF_HASH", "HF_AGGREGATED_COUNTER" };
                foreach (var table in tables)
                {
                    test.Database.Execute($"UPDATE {table} SET EXPIRE_AT = SYS_EXTRACT_UTC (SYSTIMESTAMP) + NUMTODSINTERVAL (DECODE (KEY, 'expired', -5, 5), 'MINUTE') WHERE KEY <> 'never'");
                }

                RemoveExpired(test);

                foreach (var table in tables)
                {
                    Assert.Equal(new[] { "later", "never" }, test.Database.Query<string>($"SELECT KEY FROM {table} ORDER BY KEY"));
                }
            }
        }

        [OracleFact]
        public void MoreExpiredRowsThanOnePassRemoves_AreAllRemoved()
        {
            using (var test = new TestStorage())
            {
                test.Database.Execute("INSERT INTO HF_JOB (ID, EXPIRE_AT) SELECT LEVEL, SYS_EXTRACT_UTC (SYSTIMESTAMP) - INTERVAL '5' MINUTE FROM DUAL CONNECT BY LEVEL <= 2100");
                test.Database.Execute("INSERT INTO HF_JOB_PARAMETER (ID, JOB_ID, NAME) SELECT HF_SEQUENCE.NEXTVAL, ID, 'name' FROM HF_JOB");

                RemoveExpired(test);

                Assert.Equal(0, test.Rows("HF_JOB") + test.Rows("HF_JOB_PARAMETER"));
            }
        }
    }
}
