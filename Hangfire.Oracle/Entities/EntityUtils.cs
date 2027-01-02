using System.Data;

using TH.Hangfire.Oracle.Sql;

namespace TH.Hangfire.Oracle.Entities
{
    public static class EntityUtils
    {
        public static long GetNextId(this IDbConnection connection)
        {
            return connection.QuerySingle<long>("SELECT HF_SEQUENCE.NEXTVAL FROM dual");
        }

        public static long GetNextJobId(this IDbConnection connection)
        {
            return connection.QuerySingle<long>("SELECT HF_JOB_ID_SEQ.NEXTVAL FROM dual");
        }
    }
}
