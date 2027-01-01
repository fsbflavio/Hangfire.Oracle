using Hangfire.Storage;

namespace TH.Hangfire.Oracle
{
    public class OracleDistributedLockException : DistributedLockTimeoutException
    {
        public OracleDistributedLockException(string resource) : base(resource)
        {
        }
    }
}
