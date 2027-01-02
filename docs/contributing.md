# Build and test

```
dotnet build
dotnet test
```

The tests that need Oracle are skipped unless `HANGFIRE_ORACLE_TEST_CONNECTION` has the connection string of a user that can create users. Each of these tests creates its own user and drops it at the end. Use a disposable database.

CI runs all the tests on each pull request:

| | Oracle 23 (Free) | Oracle 21 (XE) |
|---|---|---|
| .NET 8 | Yes | Yes |
| .NET 10 | Yes | |
| .NET Framework 4.8 | Yes | |

Oracle 19c is supported but not tested, because there is no free image of it.
