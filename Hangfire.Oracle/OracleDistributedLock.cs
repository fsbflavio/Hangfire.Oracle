using System;
using System.Data;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Transactions;

using TH.Hangfire.Oracle.Sql;

using Hangfire.Logging;

using Oracle.ManagedDataAccess.Client;

namespace TH.Hangfire.Oracle
{
    public class OracleDistributedLock : IDisposable, IComparable
    {
        private static readonly ILog Logger = LogProvider.GetLogger(typeof(OracleDistributedLock));

        // Three renewals in a row can fail before another server may take the lock over.
        internal static readonly TimeSpan DefaultLease = TimeSpan.FromMinutes(2);
        private const int RenewalsPerLease = 4;

        private const int DelayBetweenPasses = 100;
        private const int UniqueConstraintViolated = 1;

        private const int MaxResourceLength = 100;
        private const int HashLengthInBytes = 16;

        // ODP.NET waits forever by default, which would block Dispose behind a stuck renewal.
        private const int CommandTimeoutInSeconds = 15;

        private readonly OracleStorage _storage;
        private readonly TimeSpan _timeout;
        private readonly TimeSpan _lease;
        private readonly CancellationToken _cancellationToken;
        private readonly string _storedResource;
        private readonly string _ownerId = Guid.NewGuid().ToString("N");
        private readonly object _sync = new object();

        private Timer _renewalTimer;
        private bool _held;

        public OracleDistributedLock(OracleStorage storage, string resource, TimeSpan timeout)
            : this(storage, resource, timeout, CancellationToken.None)
        {
        }

        public OracleDistributedLock(OracleStorage storage, string resource, TimeSpan timeout, CancellationToken cancellationToken)
            : this(storage, resource, timeout, cancellationToken, DefaultLease)
        {
        }

        internal OracleDistributedLock(OracleStorage storage, string resource, TimeSpan timeout, CancellationToken cancellationToken, TimeSpan lease)
        {
            Logger.TraceFormat("OracleDistributedLock resource={0}, timeout={1}", resource, timeout);

            _storage = storage ?? throw new ArgumentNullException(nameof(storage));
            Resource = resource;
            _storedResource = FitToColumn(resource);
            _timeout = timeout;
            _cancellationToken = cancellationToken;
            _lease = lease;
        }

        public string Resource { get; }

        private TimeSpan RenewalInterval => TimeSpan.FromTicks(_lease.Ticks / RenewalsPerLease);

        public void Dispose()
        {
            Release();
        }

        internal OracleDistributedLock Acquire()
        {
            Logger.TraceFormat("Acquire resource={0}, timeout={1}", Resource, _timeout);

            var acquired = UseConnection(connection =>
            {
                var waiting = Stopwatch.StartNew();

                while (true)
                {
                    _cancellationToken.ThrowIfCancellationRequested();

                    if (TryTakeOverExpired(connection) || TryInsert(connection))
                    {
                        return true;
                    }

                    if (waiting.Elapsed >= _timeout)
                    {
                        return false;
                    }

                    _cancellationToken.WaitHandle.WaitOne(DelayBetweenPasses);
                }
            });

            if (!acquired)
            {
                throw new OracleDistributedLockException(Resource);
            }

            lock (_sync)
            {
                _held = true;
                _renewalTimer = new Timer(_ => Renew(), null, RenewalInterval, Timeout.InfiniteTimeSpan);
            }

            return this;
        }

        // Names that fit stay as they are, because older versions can share the table.
        private static string FitToColumn(string resource)
        {
            if (resource == null || resource.Length <= MaxResourceLength) return resource;

            using (var sha256 = SHA256.Create())
            {
                var hash = string.Concat(sha256.ComputeHash(Encoding.UTF8.GetBytes(resource)).Take(HashLengthInBytes).Select(b => b.ToString("x2")));
                return resource.Substring(0, MaxResourceLength - hash.Length) + hash;
            }
        }

        private bool TryTakeOverExpired(IDbConnection connection)
        {
            return connection.Execute(
                @"
UPDATE HF_DISTRIBUTED_LOCK
   SET OWNER_ID = :OWNER_ID,
       CREATED_AT = SYS_EXTRACT_UTC (SYSTIMESTAMP),
       EXPIRE_AT = SYS_EXTRACT_UTC (SYSTIMESTAMP) + NUMTODSINTERVAL (:LEASE, 'SECOND')
 WHERE ""RESOURCE"" = :RES AND EXPIRE_AT <= SYS_EXTRACT_UTC (SYSTIMESTAMP)
",
                new { OWNER_ID = _ownerId, LEASE = _lease.TotalSeconds, RES = _storedResource }) > 0;
        }

        private bool TryInsert(IDbConnection connection)
        {
            try
            {
                return connection.Execute(
                    @"
INSERT INTO HF_DISTRIBUTED_LOCK (""RESOURCE"", OWNER_ID, CREATED_AT, EXPIRE_AT)
    (SELECT :RES, :OWNER_ID, SYS_EXTRACT_UTC (SYSTIMESTAMP), SYS_EXTRACT_UTC (SYSTIMESTAMP) + NUMTODSINTERVAL (:LEASE, 'SECOND')
       FROM DUAL
      WHERE NOT EXISTS (SELECT 1 FROM HF_DISTRIBUTED_LOCK WHERE ""RESOURCE"" = :RES))
",
                    new { RES = _storedResource, OWNER_ID = _ownerId, LEASE = _lease.TotalSeconds }) > 0;
            }
            catch (OracleException ex) when (ex.Number == UniqueConstraintViolated)
            {
                // NOT EXISTS cannot see a row that another session is inserting right now.
                return false;
            }
        }

        private void Renew()
        {
            lock (_sync)
            {
                if (!_held) return;

                try
                {
                    var renewed = UseConnection(connection => connection.Execute(
                        @"
UPDATE HF_DISTRIBUTED_LOCK
   SET EXPIRE_AT = SYS_EXTRACT_UTC (SYSTIMESTAMP) + NUMTODSINTERVAL (:LEASE, 'SECOND')
 WHERE ""RESOURCE"" = :RES AND OWNER_ID = :OWNER_ID
",
                        new { LEASE = _lease.TotalSeconds, RES = _storedResource, OWNER_ID = _ownerId },
                        commandTimeout: CommandTimeoutInSeconds));

                    if (renewed == 0)
                    {
                        _held = false;
                        Logger.ErrorFormat("Distributed lock '{0}' was lost while it was held.", Resource);
                        return;
                    }
                }
                catch (Exception ex)
                {
                    // An exception escaping a timer callback would end the process.
                    Logger.WarnException($"Could not renew distributed lock '{Resource}', will try again.", ex);
                }

                _renewalTimer.Change(RenewalInterval, Timeout.InfiniteTimeSpan);
            }
        }

        internal void Release()
        {
            Logger.TraceFormat("Release resource={0}", Resource);

            lock (_sync)
            {
                _renewalTimer?.Dispose();

                if (!_held) return;
                _held = false;

                try
                {
                    var deleted = UseConnection(connection => connection.Execute(
                        @"
DELETE FROM HF_DISTRIBUTED_LOCK
 WHERE ""RESOURCE"" = :RES AND OWNER_ID = :OWNER_ID
",
                        new { RES = _storedResource, OWNER_ID = _ownerId },
                        commandTimeout: CommandTimeoutInSeconds));

                    if (deleted == 0)
                    {
                        Logger.ErrorFormat("Distributed lock '{0}' was lost before it was released.", Resource);
                    }
                }
                catch (Exception ex)
                {
                    // The protected work is already done, and the row expires by itself.
                    Logger.WarnException($"Could not release distributed lock '{Resource}', it will expire in {_lease}.", ex);
                }
            }
        }

        // Inside a caller's TransactionScope the row would stay uncommitted, so other sessions
        // could not see it and would block on the unique index past their timeout.
        private T UseConnection<T>(Func<IDbConnection, T> func)
        {
            using (new TransactionScope(TransactionScopeOption.Suppress))
            {
                return _storage.UseConnection(func);
            }
        }

        public int CompareTo(object obj)
        {
            if (obj == null)
            {
                return 1;
            }

            if (obj is OracleDistributedLock oracleDistributedLock)
            {
                return string.Compare(Resource, oracleDistributedLock.Resource, StringComparison.OrdinalIgnoreCase);
            }
            
            throw new ArgumentException("Object is not a OracleDistributedLock");
        }
    }
}
