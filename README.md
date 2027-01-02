# Hangfire.Oracle - Oracle Storage for Hangfire Background Jobs
This repository contains an Oracle implementation of Hangfire for running fire-and-forget, delayed and recurring background jobs in .NET.

It **supports both .NET Core and .NET Framework** applications.

Hangfire.Oracle was originally forked from [Hangfire.Oracle.Core](https://github.com/akoylu/Hangfire.Oracle.Core), which is no longer maintained. This project aims to provide an up-to-date Oracle storage option for Hangfire with support for recent .NET versions.

Changes include:
- Removed Dapper.Oracle dependency
- Upgraded packages
- Added support for .NET 8.0
- General maintenance and improvements

Hangfire.Oracle keeps parity with the main Hangfire project as much as possible.

[![Latest version](https://img.shields.io/nuget/v/Th.Hangfire.Oracle.svg)](https://www.nuget.org/packages/TH.Hangfire.Oracle)

Oracle storage implementation of [Hangfire](http://hangfire.io/) - fire-and-forget, delayed and recurring tasks runner for .NET. Scalable and reliable background job runner. Supports multiple servers, CPU and I/O intensive, long-running and short-running jobs.

## Installation
The package works with Oracle Database 19c or later, which are the versions that the [Oracle driver supports](https://docs.oracle.com/en/database/oracle/oracle-database/26/odpnt/InstallSystemRequirements.html). Every change is tested on Oracle 23 (Free) with .NET Framework 4.8, .NET 8 and .NET 10, and on Oracle 21 (XE) with .NET 8. Oracle 19c itself is not tested, because there is no free image of it.

Run the following command in the NuGet Package Manager console:

```
Install-Package TH.Hangfire.Oracle
```

## Contributing
If you are interested in contributing, please open a pull request! All improvements are appreciated.

## Usage

Set the storage with `UseOracleStorage`, which is in the `Hangfire` namespace:
```csharp
using Hangfire;

GlobalConfiguration.Configuration.UseOracleStorage(connectionString);
```
In ASP.NET Core, use it in `AddHangfire`:
```csharp
builder.Services.AddHangfire(configuration => configuration.UseOracleStorage(connectionString));
builder.Services.AddHangfireServer();
```
On .NET Framework, it also accepts the name of a connection string from the configuration file.

The options are in the `TH.Hangfire.Oracle` namespace, and all of them are optional:
```csharp
using Hangfire;
using TH.Hangfire.Oracle;

GlobalConfiguration.Configuration.UseOracleStorage(
    connectionString,
    new OracleStorageOptions
    {
        TransactionIsolationLevel = IsolationLevel.ReadCommitted,
        QueuePollInterval = TimeSpan.FromSeconds(15),
        JobExpirationCheckInterval = TimeSpan.FromHours(1),
        CountersAggregateInterval = TimeSpan.FromMinutes(5),
        PrepareSchemaIfNecessary = true,
        DashboardJobListLimit = 50000,
        CommandTimeout = TimeSpan.FromMinutes(1),
        SchemaName = "HANGFIRE"
    });
```
You can also provide your own connection factory, with or without options:
```csharp
GlobalConfiguration.Configuration.UseOracleStorage(() => new OracleConnection(connectionString));
```
`UseStorage(new OracleStorage(...))` still works, with the same arguments.

Description of optional parameters:
- `TransactionIsolationLevel` - transaction isolation level. Default is read committed. Didn't test with other options!
- `QueuePollInterval` - job queue polling interval. Default is 15 seconds.
- `JobExpirationCheckInterval` - job expiration check interval (manages expired records). Default is 1 hour.
- `CountersAggregateInterval` - interval to aggregate counter. Default is 5 minutes.
- `PrepareSchemaIfNecessary` - if set to `true`, it creates the database tables and upgrades existing ones. Default is `true`.
- `DashboardJobListLimit` - dashboard job list limit. Default is 50000.
- `CommandTimeout` - how long each query can take before it is cancelled, in whole seconds. Default is empty, which does not limit it, so a stuck query holds its worker. The creation and upgrade of the tables are not limited. The cancellation depends on the out-of-band breaks of Oracle Net. If the network between the application and the database loses them (some proxies and port forwarding do), a query can go on past the limit. If the server has `DISABLE_OOB=ON` in `sqlnet.ora`, a query that waits for a lock is not cancelled.
- `TransactionTimeout` - obsolete. It has never had an effect.
- `InvisibilityTimeout` - how long a job stays reserved for a worker that stopped renewing it, for example after a crash. Then another worker processes it. Running jobs are renewed five times in this period, so they can take longer than it. Every server on the same schema needs the same value: with different ones, a server can take a job that is still running on another. Default is 30 minutes.
- `SchemaName` - the schema that holds the Hangfire tables, in any case. Default is empty, which uses the schema of the connection. With a connection string, Hangfire then uses a connection pool of its own, so `Max Pool Size` applies to Hangfire and to the application separately. With your own connection factory, give it a connection string that the application does not use: pooled connections stay in the Hangfire schema.

### Jobs created inside a `TransactionScope`

The job is created outside the caller's transaction. It stays even if the caller rolls back, and it can start before the caller commits. Create the job after the transaction is committed if this matters. This is different from Hangfire.SqlServer on .NET Framework, which joins the caller's transaction by default.

### Distributed locks

A lock is a row in `HF_DISTRIBUTED_LOCK` with its owner and an expiration time, both based on the database clock. The owner renews it every 30 seconds while it is held. If the owner crashes, another server can take the lock over after 2 minutes. A server that cannot reach the database for longer than that can lose a lock it still holds; this is written to the log as an error.

### Upgrading from 1.8.21.1 or earlier

The first start of the new version upgrades `HF_DISTRIBUTED_LOCK`: it removes duplicate rows, makes `RESOURCE` unique and adds `OWNER_ID` and `EXPIRE_AT`. The database user needs to be able to alter the table. If it is not, or if `PrepareSchemaIfNecessary` is `false`, run [UpgradeDistributedLock.sql](Hangfire.Oracle/UpgradeDistributedLock.sql) as the owner of the table before starting the new version.

Old and new versions can use the upgraded table at the same time, with these limits until every application is updated:
- The old version does not renew its locks, so they expire 5 minutes after they are taken. If an old server holds a lock for longer, a new one can take it over, and the old one then deletes the new owner's row when it finishes.
- When the old version finds a lock older than its own timeout, it now gets `ORA-00001` instead of taking the lock.
- Only the new version clears a lock left behind by a crashed server. If you go back to running only the old version, delete the leftover rows from `HF_DISTRIBUTED_LOCK` while no server is running.

### How to limit number of open connections

Number of opened connections depends on Hangfire worker count. You can limit worker count by setting `WorkerCount` property value in `BackgroundJobServerOptions`:
```csharp
app.UseHangfireServer(
   new BackgroundJobServerOptions
   {
      WorkerCount = 1
   });
```

More info: http://hangfire.io/features.html#concurrency-level-control

## Dashboard
Hangfire provides a dashboard
![Dashboard](https://camo.githubusercontent.com/f263ab4060a09e4375cc4197fb5bfe2afcacfc20/687474703a2f2f68616e67666972652e696f2f696d672f75692f64617368626f6172642d736d2e706e67)  
More info: [Hangfire Overview](http://hangfire.io/overview.html#integrated-monitoring-ui)

## Build
Please use Visual Studio or any other tool of your choice to build the solution.

`dotnet test` runs the tests. The ones that need Oracle are skipped unless `HANGFIRE_ORACLE_TEST_CONNECTION` has the connection string of a user that can create users. Each of those tests creates its own user and drops it at the end. Use a disposable database.

## Known Issues
If the DB User/Schema does not exist, Install.sql is not deployed. As a workaround for this issue, you can create the User/Schema in the database and give CRUD grants to it. When Hangfire runs for the first time, it will create the tables for the User/Schema specified in the connection string.
