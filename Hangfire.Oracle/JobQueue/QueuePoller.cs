using System;
using System.Collections.Generic;
using System.Threading;

namespace TH.Hangfire.Oracle.JobQueue
{
    /// <summary>
    /// Lets one worker at a time check a set of queues while the others wait, and wakes it up for a new job.
    /// </summary>
    internal sealed class QueuePoller
    {
        private readonly HashSet<string> _queues;
        private readonly SemaphoreSlim _turn = new SemaphoreSlim(1);
        private readonly AutoResetEvent _newJob = new AutoResetEvent(false);

        public QueuePoller(IEnumerable<string> queues)
        {
            _queues = new HashSet<string>(queues);
        }

        /// <summary>
        /// Calls <paramref name="fetch"/> until it returns a job. The next worker then takes over and checks at once,
        /// so one signal is enough for any number of new jobs.
        /// </summary>
        public T Poll<T>(Func<T> fetch, TimeSpan interval, CancellationToken cancellationToken) where T : class
        {
            _turn.Wait(cancellationToken);

            try
            {
                var signals = new[] { cancellationToken.WaitHandle, _newJob };

                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var job = fetch();
                    if (job != null) return job;

                    WaitHandle.WaitAny(signals, interval);
                }
            }
            finally
            {
                _turn.Release();
            }
        }

        public void NotifyNewJob(string queue)
        {
            if (_queues.Contains(queue)) _newJob.Set();
        }
    }
}
