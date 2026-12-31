using System;
using System.Data;

using Dapper;

namespace TH.Hangfire.Oracle.Tests
{
    /// <summary>The exact statements of version 1.8.21.1, which can share the table during a rollout.</summary>
    internal static class LegacyLock
    {
        public static int TryAcquire(IDbConnection connection, string resource, TimeSpan timeout)
        {
            return connection.Execute(
                @" 
INSERT INTO HF_DISTRIBUTED_LOCK (""RESOURCE"", CREATED_AT)
                (SELECT :RES, :NOW
                FROM DUAL
                WHERE NOT EXISTS
            (SELECT ""RESOURCE"", CREATED_AT
                FROM HF_DISTRIBUTED_LOCK
                WHERE ""RESOURCE"" = :RES AND CREATED_AT > :EXPIRED))
",
                new { RES = resource, NOW = DateTime.UtcNow, EXPIRED = DateTime.UtcNow.Add(timeout.Negate()) });
        }

        public static void Release(IDbConnection connection, string resource)
        {
            connection.Execute(
                @"
DELETE FROM HF_DISTRIBUTED_LOCK 
 WHERE ""RESOURCE"" = :RES
",
                new { RES = resource });
        }
    }
}
