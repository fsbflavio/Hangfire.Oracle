# Changes

The first three numbers are the version of Hangfire that the package is built with.

## Unreleased

- Remove the dependency on Dapper, and on .NET Framework also `Microsoft.CSharp`. An application that uses Dapper without its own reference to it now needs one.
- Start jobs created by the same process at once, without waiting for `QueuePollInterval`.
- Check an empty queue with one query in each `QueuePollInterval` for the whole server, instead of one for each worker. A job created by another process can now wait for the whole interval more often. If that is too long, [lower it](docs/configuration.md#queuepollinterval).
- Treat a `QueuePollInterval` below 100 milliseconds as 100 milliseconds.
- Limit the queries that look for new jobs to 30 seconds, unless `CommandTimeout` is set.
- Read scheduled and recurring jobs in batches, and use the clock of the database for them and for server heartbeats. [Keep the clocks synchronized](docs/configuration.md#clocks). While old and new versions run together, a difference of more than 5 minutes can remove a running server from the list until it registers again.
- Stop a worker from waiting up to 10 seconds for a job without a state.
- Add an index on the state of the jobs, and a table with the version of the schema. The first start creates them. [Read this first if you have many jobs](docs/upgrading.md#upgrading-from-18254-or-earlier).
- Show running jobs as fetched in the dashboard, instead of counting them as queued.
- Show the type, method and error of a job whose class the dashboard cannot load.
- Fix the dashboard pages that failed for a job without state data.
- Show the graph of deleted jobs, the awaiting jobs and the number of retries.

## 1.8.25.4

- Fix the dashboard page of fetched jobs, which failed with ORA-00923 before Oracle 23.
- Fix `AddRangeToSet`, which failed when an item was already in the set.
- Fix the order of `GetRangeFromSet` and of the enqueued jobs in the dashboard.
- Fix the queues and the worker count of a server that is announced again.

## 1.8.25.3

- Add `UseOracleStorage`, with the same forms as `UseSqlServerStorage`.
- Add `CommandTimeout`, to limit how long each query can take.
- `TransactionTimeout`, which never had an effect, is obsolete.
- Fix dashboard counters that could be wrong, and counter rows that piled up.
- Fix a deadlock that could prevent the start when upgrading from 1.8.21.1 or earlier while older servers are running.

## 1.8.25.2

- Fix job results above 32 KB and recurring jobs with large arguments, which could not be saved.
- Fix the start when another schema also has Hangfire, or when `SchemaName` is in lower case.
- With `SchemaName`, Hangfire has its own connection pool, so `Max Pool Size` applies to it separately.
- Missing indexes are created on the first start, which can block writes to the Hangfire tables for a while.
- Fix lock names above 100 characters, servers that did not return to the dashboard, `GetCounter`, `TrimList` and `RemoveFromList`.
- Jobs can be created inside a `TransactionScope`. They are created [outside the caller's transaction](docs/how-it-works.md#jobs-created-inside-a-transactionscope).

## 1.8.25.1

- Fix jobs longer than `InvisibilityTimeout` (30 minutes by default) being processed twice.

## 1.8.25

- Remove .NET 6, which is out of support. The package targets .NET 8 and .NET Framework 4.8.
- Update Hangfire.Core, Dapper and the Oracle drivers, and replace dependencies that have security advisories.

## 1.8.21.2

- Fix the distributed lock, which two servers could hold at the same time.
- The first start changes the `HF_DISTRIBUTED_LOCK` table. Read [how to upgrade](docs/upgrading.md) before you update.

## 1.8.21.1

- Add indexes to the tables.

## 1.8.21

- Add .NET 8.

## 1.8.4 to 1.8.14.1

- First versions of this fork, for .NET 6 and .NET Framework 4.8.
