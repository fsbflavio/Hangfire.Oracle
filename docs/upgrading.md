# Upgrading from 1.8.21.1 or earlier

The first start of the new version upgrades the `HF_DISTRIBUTED_LOCK` table. It removes duplicate rows, makes `RESOURCE` unique and adds the columns `OWNER_ID` and `EXPIRE_AT`.

Missing indexes are also created on that start, which can block writes to the Hangfire tables for a while.

## Before you start

The database user needs to be able to alter the table. If it cannot, or if `PrepareSchemaIfNecessary` is `false`, run [UpgradeDistributedLock.sql](../Hangfire.Oracle/UpgradeDistributedLock.sql) as the owner of the table first.

.NET 6 is no longer supported. Use .NET 8 or later, or .NET Framework 4.8.

## While old and new versions run together

Both can use the upgraded table at the same time, with these limits until every application is updated:

- The old version does not renew its locks, so they expire 5 minutes after they are taken. If an old server holds a lock for longer, a new one can take it over, and the old one then deletes the new owner's row when it finishes.
- When the old version finds a lock older than its own timeout, it now gets `ORA-00001` instead of taking the lock.
- Only the new version clears a lock left behind by a crashed server.

## Going back to the old version

Delete the leftover rows from `HF_DISTRIBUTED_LOCK` while no server is running.
