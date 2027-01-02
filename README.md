# Hangfire.Oracle

Run background jobs in .NET with [Hangfire](https://www.hangfire.io/), stored in your Oracle database.

[![NuGet](https://img.shields.io/nuget/v/TH.Hangfire.Oracle.svg)](https://www.nuget.org/packages/TH.Hangfire.Oracle)
[![Downloads](https://img.shields.io/nuget/dt/TH.Hangfire.Oracle.svg)](https://www.nuget.org/packages/TH.Hangfire.Oracle)
[![CI](https://github.com/fsbflavio/Hangfire.Oracle/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/fsbflavio/Hangfire.Oracle/actions/workflows/ci.yml)

- **Easy to start:** you create a database user, and the tables are created on the first start.
- **Safe with several servers:** a crashed server loses its jobs and locks to the others, and a long job is not run twice.
- **Tested on real Oracle databases:** every change runs on Oracle 21 and 23.

| | Supported |
|---|---|
| .NET | .NET 8 or later, .NET Framework 4.8 |
| Oracle Database | 19c or later |
| Hangfire | 1.8.25 or later in 1.8 |

## Get started

**1. Install the packages**

```
dotnet add package TH.Hangfire.Oracle
dotnet add package Hangfire.AspNetCore
```

**2. Create a database user**

```sql
CREATE USER hangfire IDENTIFIED BY "your-password" DEFAULT TABLESPACE users QUOTA UNLIMITED ON users;
GRANT CREATE SESSION, CREATE TABLE, CREATE SEQUENCE TO hangfire;
```

You can also use an existing user with these permissions.

**3. Set up Hangfire in `Program.cs`**

```csharp
using Hangfire;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddHangfire(configuration => configuration.UseOracleStorage(
    "User Id=hangfire;Password=your-password;Data Source=localhost:1521/FREEPDB1"));
builder.Services.AddHangfireServer();

var app = builder.Build();

app.UseHangfireDashboard();
app.MapGet("/", (IBackgroundJobClient jobs) => jobs.Enqueue(() => Console.WriteLine("Hello from Hangfire!")));

app.Run();
```

Open `/` to create a job, and `/hangfire` to see it in the [dashboard](https://docs.hangfire.io/en/latest/configuration/using-dashboard.html). By default, the dashboard opens only on the same computer.

![Hangfire dashboard](https://www.hangfire.io/img/ui/dashboard-sm.png)

Delayed jobs, recurring jobs, continuations and retries work as in the [Hangfire documentation](https://docs.hangfire.io/en/latest/).

<details>
<summary>Without ASP.NET Core, or on .NET Framework</summary>

```csharp
using Hangfire;

GlobalConfiguration.Configuration.UseOracleStorage(connectionString);

using (new BackgroundJobServer())
{
    BackgroundJob.Enqueue(() => Console.WriteLine("Hello from Hangfire!"));
    Console.ReadLine();
}
```

On .NET Framework, `UseOracleStorage` also accepts the name of a connection string from the configuration file.

</details>

## Options

All of them are optional:

```csharp
using TH.Hangfire.Oracle;

configuration.UseOracleStorage(connectionString, new OracleStorageOptions
{
    QueuePollInterval = TimeSpan.FromSeconds(5),
    SchemaName = "HANGFIRE"
});
```

| Option | Default | What it does |
|---|---|---|
| `QueuePollInterval` | 15 seconds | [How often a server looks for jobs created by other processes](docs/configuration.md#queuepollinterval) |
| `InvisibilityTimeout` | 30 minutes | How long until the job of a crashed worker runs again. [Use the same value on every server](docs/configuration.md#invisibilitytimeout) |
| `SchemaName` | The connection's schema | [The schema that holds the tables](docs/configuration.md#schemaname) |
| `PrepareSchemaIfNecessary` | `true` | Creates and upgrades the tables on start |
| `CommandTimeout` | No limit | [How long each query can take](docs/configuration.md#commandtimeout) |
| `DashboardJobListLimit` | 50,000 | The highest number of jobs that the dashboard counts for each state |
| `JobExpirationCheckInterval` | 1 hour | How often expired jobs are removed |
| `CountersAggregateInterval` | 5 minutes | How often the dashboard counters are added up |
| `TransactionIsolationLevel` | `ReadCommitted` | The isolation level of the write transactions. Only the default is tested |

More in [Configuration](docs/configuration.md): permissions, your own connection factory and the number of connections.

## Good to know

### Jobs created inside a `TransactionScope`

The job is created outside your transaction, so it stays even if you roll back. [Details](docs/how-it-works.md#jobs-created-inside-a-transactionscope)

### Upgrading from 1.8.25.4 or earlier

The first start adds an index to `HF_JOB`, which blocks writes to that table while it is created, and a small table with the version. If you have many jobs, [you can do it by hand first](docs/upgrading.md#upgrading-from-18254-or-earlier).

### Upgrading from 1.8.21.1 or earlier

The first start changes the lock table. [Read this before you update](docs/upgrading.md).

## More

- [Changes in each version](CHANGELOG.md)
- [How it works](docs/how-it-works.md): locks, jobs and transactions
- [Build and test](docs/contributing.md)

Issues and pull requests are welcome.

Forked from [Hangfire.Oracle.Core](https://github.com/akoylu/Hangfire.Oracle.Core), which is no longer maintained. Licensed under [GPL-2.0](License.md).
