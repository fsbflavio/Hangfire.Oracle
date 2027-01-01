namespace TH.Hangfire.Oracle.JobQueue
{
    internal class FetchedJob
    {
        public long Id { get; set; }
        public long JobId { get; set; }
        public string Queue { get; set; }
    }
}
