# Hangfire.Oracle
This package is an implementation for Hangfire for Oracle.

The idea is to keep it updated with [Microsoft life cycle](https://dotnet.microsoft.com/en-us/learn/dotnet/what-is-dotnet-framework)

Hangfire.Oracle is a fork from [Hangfire.Oracle.Core](https://github.com/akoylu/Hangfire.Oracle.Core). I tried to contact the repository owner but it seems that the repository Hangfire.Oracle.Core is no longer been maintain, so I start a new one here to get updated.

If you want to help to maintain this repo, feel free to create a Pull request.

[Repository Url](https://github.com/fsbflavio/Hangfire.Oracle)

Main Changes:  
Fix the dashboard page of fetched jobs, which failed with ORA-00923 before Oracle 23.

Fix `AddRangeToSet`, which failed when an item was already in the set, and the order of `GetRangeFromSet` and of the enqueued jobs in the dashboard.

Fix the queues and the worker count of a server that is announced again.

Add `UseOracleStorage`, with the same forms as `UseSqlServerStorage`. `UseStorage(new OracleStorage(...))` still works.

Add `CommandTimeout`, to limit how long each query can take. It is empty by default, which does not limit it. `TransactionTimeout`, which never had an effect, is obsolete.

Fix dashboard counters that could be wrong, and counter rows that piled up.

Fix a deadlock that could prevent the start when upgrading from 1.8.21.1 or earlier while older servers are running.

Fix job results above 32 KB and recurring jobs with large arguments, which could not be saved.

Fix the start when another schema also has Hangfire, or when `SchemaName` is in lower case. With `SchemaName`, Hangfire now has its own connection pool, so `Max Pool Size` applies to it separately. Missing indexes are created on the first start, which can block writes to the Hangfire tables for a while.

Fix lock names above 100 characters, servers that did not return to the dashboard, `GetCounter`, `TrimList` and `RemoveFromList`.

Jobs can be created inside a `TransactionScope`. They are created [outside the caller's transaction](https://github.com/fsbflavio/Hangfire.Oracle#jobs-created-inside-a-transactionscope).

Fix jobs longer than `InvisibilityTimeout` (30 minutes by default) being processed twice.

Remove net6.0, which is out of support. The package targets net48 and net8.0.

Update Hangfire.Core, Dapper and the Oracle drivers, and replace dependencies that have security advisories.

Fix the distributed lock, which two servers could hold at the same time.

The first start of this version changes the `HF_DISTRIBUTED_LOCK` table. Read [how to upgrade](https://github.com/fsbflavio/Hangfire.Oracle#upgrading-from-18211-or-earlier) before you update.