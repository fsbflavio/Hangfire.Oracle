# Hangfire.Oracle

Oracle storage for Hangfire, published on NuGet as `TH.Hangfire.Oracle`.

## Layout

- `Hangfire.Oracle/`: the package, for `net48` and `net8.0`. The `.sql` files create and upgrade the tables.
- `Hangfire.Oracle.Tests/`: the tests, for `net48`, `net8.0` and `net10.0`.
- `docs/`: details that are too long for `README.md`.

## Commands

- Build: `dotnet build Hangfire.Oracle.Tests/Hangfire.Oracle.Tests.csproj`
- Test: `dotnet test Hangfire.Oracle.Tests/Hangfire.Oracle.Tests.csproj`

Tests marked `[OracleFact]` are skipped without `HANGFIRE_ORACLE_TEST_CONNECTION` (see `docs/contributing.md`). CI runs them on each pull request, on Oracle 21 and 23.

## Rules

- Write integration tests on Oracle. Use `FakeConnection` only for what is hard to cause on a database.
- For a bug, first write a test that fails.
- SQL must work on Oracle 19c. Oracle 23 accepts statements that older versions refuse, such as `SELECT` without `FROM`.
- Old and new versions of the package must be able to share the same tables.
- Do not change `PackageVersion` unless the maintainer asks: a push to `main` with a new one publishes to NuGet, and that cannot be undone.
- Keep the README headings "Upgrading from 1.8.21.1 or earlier" and "Jobs created inside a `TransactionScope`". Published NuGet pages link to them.

## Done means

- The build has no new warnings, and CI passes on every target.
- `README.md` and `docs/` match any change to options, permissions or supported versions.
- `CHANGELOG.md` has a line for each change that users can notice, under `## Unreleased` at the top.

## Releasing

Only when the maintainer asks:

1. In `Hangfire.Oracle/Hangfire.Oracle.csproj`, set `PackageVersion`, `AssemblyVersion` and `PackageReleaseNotes`. The first three numbers of the version are those of Hangfire.Core.
2. In `CHANGELOG.md`, rename `## Unreleased` to the new version.
