# Configuration

## Database permissions

To create the tables on the first start, the user needs `CREATE SESSION`, `CREATE TABLE`, `CREATE SEQUENCE` and a quota on its tablespace:

```sql
CREATE USER hangfire IDENTIFIED BY "your-password" DEFAULT TABLESPACE users QUOTA UNLIMITED ON users;
GRANT CREATE SESSION, CREATE TABLE, CREATE SEQUENCE TO hangfire;
```

The user must already exist. Hangfire.Oracle creates tables, not users.

If the application cannot create tables:

1. Run [Install.sql](../Hangfire.Oracle/Install.sql) and [InstallIndexes.sql](../Hangfire.Oracle/InstallIndexes.sql) as the owner of the schema.
2. If the application uses another user, grant it `SELECT`, `INSERT`, `UPDATE` and `DELETE` on the `HF_` tables, and `SELECT` on `HF_SEQUENCE` and `HF_JOB_ID_SEQ`.
3. Set `PrepareSchemaIfNecessary` to `false`, and `SchemaName` to the owner.

## SchemaName

The schema that holds the Hangfire tables, in any case. By default, it is the schema of the connection.

With a connection string, Hangfire then has a connection pool of its own, so `Max Pool Size` applies to Hangfire and to the application separately.

With your own connection factory, give it a connection string that the application does not use. Pooled connections stay in the Hangfire schema.

## QueuePollInterval

How often an idle server looks for new jobs. All its workers together make one query in each interval, whatever `WorkerCount` is.

- **Jobs created by the same process** start at once if they use the same storage, which is the normal setup. The interval does not matter.
- **Jobs created by another process**, such as a website with a separate Hangfire server, can wait for the whole interval. If 15 seconds is too long, use 1 to 5 seconds. One second costs about one small query a second for each server.

Values below 1 second also work. The minimum is 100 milliseconds, and lower values count as that.

Scheduled jobs also depend on [`SchedulePollingInterval`](https://docs.hangfire.io/en/latest/background-methods/calling-methods-with-delay.html), an option of the Hangfire server.

## InvisibilityTimeout

How long a job stays reserved for a worker that stopped renewing it, for example after a crash. Then another worker runs it.

A running job is renewed five times in this period, so it can take longer than the timeout.

Every server on the same schema needs the same value. With different ones, a server can take a job that is still running on another.

## Clocks

Hangfire compares scheduled and recurring jobs with the clock of the database, as Hangfire.SqlServer does. The delay of a scheduled job is still added to the clock of the application that creates it, so a difference between the two makes the job start that much earlier or later. Keep both synchronized, for example with NTP.

## CommandTimeout

How long each query can take before it is cancelled, in whole seconds. By default there is no limit, so a stuck query holds its worker. The queries that look for new jobs stop after 30 seconds if you do not set a limit. Creating and upgrading the tables is never limited.

Oracle cancels a query with an out-of-band break, so the limit does not always work:

- If the network loses these breaks, as some proxies and port forwarding do, a query can go on past the limit.
- If the server has `DISABLE_OOB=ON` in `sqlnet.ora`, a query that waits for a lock is not cancelled.

## Your own connection factory

```csharp
configuration.UseOracleStorage(() => new OracleConnection(connectionString));
```

It also accepts `OracleStorageOptions` as the second argument.

## Number of connections

It depends mostly on the number of workers. To use fewer connections, [lower `WorkerCount`](https://docs.hangfire.io/en/latest/background-processing/configuring-degree-of-parallelism.html):

```csharp
builder.Services.AddHangfireServer(options => options.WorkerCount = 5);
```

## Older forms

`UseStorage(new OracleStorage(...))` still works, with the same arguments. `TransactionTimeout` is obsolete and never had an effect.
