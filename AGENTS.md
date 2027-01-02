# Instructions for coding agents

Oracle storage for Hangfire. `Hangfire.Oracle` is the package, and `Hangfire.Oracle.Tests` has its tests.

## Changelog

- A change that users can notice adds a line to `CHANGELOG.md` in the same pull request, under `## Unreleased` at the top. Create the section if it is not there.
- Write what changes for the user, not how the code changed. Leave out tests, CI and refactoring.

## Releasing

A push to `main` with a new `PackageVersion` publishes to NuGet, and a published version cannot be replaced. Change the version only when the maintainer asks.

1. In `Hangfire.Oracle/Hangfire.Oracle.csproj`, set `PackageVersion` and `AssemblyVersion`, and write `PackageReleaseNotes`. The first three numbers are the version of Hangfire.Core, and the fourth is ours.
2. In `CHANGELOG.md`, rename `## Unreleased` to the new version. CI fails if the version has no section.

## Tests

- Prefer integration tests on a real Oracle. Use fakes only for what is hard to cause on a database.
- For a bug, write the test that fails first, and then the fix.
- [How to run them](docs/contributing.md). CI runs them on Oracle 21 and 23. SQL that works on 23 can fail on older versions.

## Code

- The database changes only through `Install.sql`, `InstallIndexes.sql` and an upgrade script, and old and new versions must be able to share the tables.
- When the options, the permissions or the supported versions change, update `README.md` and `docs/`.
- Keep the README sections "Upgrading from 1.8.21.1 or earlier" and "Jobs created inside a `TransactionScope`": published NuGet pages link to them.
