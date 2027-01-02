# Hangfire.Oracle

Run background jobs in .NET with [Hangfire](https://www.hangfire.io/), stored in your Oracle database.

Works with .NET 8 or later, .NET Framework 4.8, and Oracle Database 19c or later.

```csharp
using Hangfire;

builder.Services.AddHangfire(configuration => configuration.UseOracleStorage(connectionString));
builder.Services.AddHangfireServer();
```

`AddHangfire` is in the `Hangfire.AspNetCore` package. The tables are created on the first start.

- [Get started](https://github.com/fsbflavio/Hangfire.Oracle#get-started)
- [Options](https://github.com/fsbflavio/Hangfire.Oracle#options)
- [Changes in each version](https://github.com/fsbflavio/Hangfire.Oracle/blob/main/CHANGELOG.md)
- [Upgrading from 1.8.21.1 or earlier](https://github.com/fsbflavio/Hangfire.Oracle/blob/main/docs/upgrading.md): read it before you update
- [Report a problem](https://github.com/fsbflavio/Hangfire.Oracle/issues)
