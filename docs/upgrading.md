# Upgrading

## Upgrading from 1.8.25.4 or earlier

The first start of the new version makes two changes:

- It creates the index `HF_JOB_STATENAME` on `HF_JOB (STATE_NAME)`. The dashboard counts the jobs of each state every 2 seconds, and without the index each count reads the whole table.
- It creates the table `HF_SCHEMA`, whose only row has the version of the tables. Later upgrades use it.

Creating the index blocks writes to `HF_JOB` while it runs, so jobs are not created or finished in that time. With many jobs, run [UpgradeToVersion2.sql](../Hangfire.Oracle/UpgradeToVersion2.sql) as the owner of the tables before you update. If the edition of your database can create indexes online, such as Enterprise Edition, add `ONLINE` to the end of the `CREATE INDEX` statement, and writes go on.

Also run the script by hand if the user of the application cannot change the tables, or if `PrepareSchemaIfNecessary` is `false`. Without it, Hangfire works, only slower. With `PrepareSchemaIfNecessary`, it also writes a warning to the log on each start.

If the application uses another user than the owner, grant it `SELECT` on `HF_SCHEMA`. If that user has synonyms for the tables, create one for `HF_SCHEMA` too.

Old and new versions can use the upgraded tables at the same time. To go back to the old version, there is nothing to undo.

## Upgrading from 1.8.21.1 or earlier

This comes in addition to the changes above.

The first start of the new version upgrades the `HF_DISTRIBUTED_LOCK` table. It removes duplicate rows, makes `RESOURCE` unique and adds the columns `OWNER_ID` and `EXPIRE_AT`.

Missing indexes are also created on that start, which can block writes to the Hangfire tables for a while.

### Before you start

The database user needs to be able to alter the table. If it cannot, or if `PrepareSchemaIfNecessary` is `false`, run [UpgradeDistributedLock.sql](../Hangfire.Oracle/UpgradeDistributedLock.sql) as the owner of the table first.

.NET 6 is no longer supported. Use .NET 8 or later, or .NET Framework 4.8.

### While old and new versions run together

Both can use the upgraded table at the same time, with these limits until every application is updated:

- The old version does not renew its locks, so they expire 5 minutes after they are taken. If an old server holds a lock for longer, a new one can take it over, and the old one then deletes the new owner's row when it finishes.
- When the old version finds a lock older than its own timeout, it now gets `ORA-00001` instead of taking the lock.
- Only the new version clears a lock left behind by a crashed server.

### Going back to the old version

Delete the leftover rows from `HF_DISTRIBUTED_LOCK` while no server is running.
