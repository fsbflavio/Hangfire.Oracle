using System.Globalization;

namespace TH.Hangfire.Oracle
{
    internal static class JobId
    {
        /// <summary>Returns false for an id that no job can have, which Oracle would refuse with ORA-01722.</summary>
        public static bool TryParse(string jobId, out long id)
        {
            return long.TryParse(jobId, NumberStyles.Integer, CultureInfo.InvariantCulture, out id);
        }
    }
}
