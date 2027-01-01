using System;
using System.Data;
using System.Threading;

using Dapper;

using Hangfire.Logging;
using Hangfire.Server;

namespace TH.Hangfire.Oracle
{
#pragma warning disable 618
    internal class CountersAggregator : IServerComponent
#pragma warning restore 618
    {
        private static readonly ILog Logger = LogProvider.GetLogger(typeof(CountersAggregator));

        private const string DistributedLockKey = "countersaggregator";
        private const int NumberOfRecordsInSinglePass = 1000;
        private static readonly TimeSpan DelayBetweenPasses = TimeSpan.FromMilliseconds(500);

        private readonly OracleStorage _storage;
        private readonly TimeSpan _interval;

        public CountersAggregator(OracleStorage storage, TimeSpan interval)
        {
            _storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _interval = interval;
        }

        public void Execute(CancellationToken cancellationToken)
        {
            try
            {
                using (new OracleDistributedLock(_storage, DistributedLockKey, TimeSpan.Zero, cancellationToken).Acquire())
                {
                    AggregateAll(cancellationToken);
                }
            }
            catch (OracleDistributedLockException)
            {
                Logger.DebugFormat("Another server is aggregating records in 'Counter' table.");
            }

            cancellationToken.WaitHandle.WaitOne(_interval);
        }

        private void AggregateAll(CancellationToken cancellationToken)
        {
            Logger.DebugFormat("Aggregating records in 'Counter' table...");

            while (_storage.UseConnection(AggregateOnePass) >= NumberOfRecordsInSinglePass)
            {
                cancellationToken.WaitHandle.WaitOne(DelayBetweenPasses);
                cancellationToken.ThrowIfCancellationRequested();
            }
        }

        private static int AggregateOnePass(IDbConnection connection)
        {
            var parameters = new DynamicParameters();
            parameters.Add("COUNT", NumberOfRecordsInSinglePass);
            parameters.Add("REMOVED", dbType: DbType.Int32, direction: ParameterDirection.Output);

            connection.Execute(AggregateQuery, parameters);

            return parameters.Get<int>("REMOVED");
        }

        public override string ToString()
        {
            return GetType().ToString();
        }

        // Adds up exactly the rows that it deleted, so a row is never lost or counted twice, even by another server.
        // The lock only keeps servers from waiting for each other's rows. The number of rows comes in a parameter
        // because ODP.NET returns -1 for a PL/SQL block.
        private const string AggregateQuery = @"
DECLARE
    TYPE KEY_LIST IS TABLE OF HF_COUNTER.KEY%TYPE;
    TYPE VALUE_LIST IS TABLE OF HF_COUNTER.VALUE%TYPE;
    TYPE EXPIRE_AT_LIST IS TABLE OF HF_COUNTER.EXPIRE_AT%TYPE;
    KEYS KEY_LIST;
    AMOUNTS VALUE_LIST;
    DATES EXPIRE_AT_LIST;
BEGIN
    DELETE FROM HF_COUNTER
     WHERE ROWNUM <= :COUNT
    RETURNING KEY, VALUE, EXPIRE_AT BULK COLLECT INTO KEYS, AMOUNTS, DATES;

    FOR I IN 1 .. KEYS.COUNT LOOP
        UPDATE HF_AGGREGATED_COUNTER
           SET VALUE = VALUE + AMOUNTS (I), EXPIRE_AT = GREATEST (EXPIRE_AT, DATES (I))
         WHERE KEY = KEYS (I);

        IF SQL%ROWCOUNT = 0 THEN
            INSERT INTO HF_AGGREGATED_COUNTER (ID, KEY, VALUE, EXPIRE_AT)
                 VALUES (HF_SEQUENCE.NEXTVAL, KEYS (I), AMOUNTS (I), DATES (I));
        END IF;
    END LOOP;

    :REMOVED := KEYS.COUNT;
END;
";
    }
}
