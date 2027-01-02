# How it works

## Jobs

A worker reserves a job in `HF_JOB_QUEUE` and renews it while the job runs. If the worker crashes, another one runs the job after [`InvisibilityTimeout`](configuration.md#invisibilitytimeout).

As in any Hangfire storage, a job can run more than once, for example after a crash. Write jobs that can be repeated safely.

While the queues are empty, one worker of each server checks them and the others wait. A new job from the same process wakes it up. When it finds a job, the next worker takes over and checks at once, so all of them get busy while there is work.

## Jobs created inside a `TransactionScope`

The job is created outside the caller's transaction:

- It stays even if the caller rolls back.
- It can start before the caller commits.

If this matters, create the job after the transaction is committed.

This is different from Hangfire.SqlServer on .NET Framework, which joins the caller's transaction by default.

## Distributed locks

A lock is a row in `HF_DISTRIBUTED_LOCK` with its owner and an expiration time, which uses the database clock.

- The owner renews the lock every 30 seconds while it holds it.
- If the owner crashes, another server can take the lock over after 2 minutes.
- A server that cannot reach the database for longer than that can lose a lock that it still holds. This is written to the log as an error.
