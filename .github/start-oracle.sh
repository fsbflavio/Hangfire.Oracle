#!/bin/bash
# Starts the test database and waits until it accepts connections.
set -euo pipefail

docker run -d --name oracle -p 1521:1521 -e ORACLE_PASSWORD="$1" "$2"
wait_healthy() { timeout 300 bash -c 'until docker exec oracle healthcheck.sh; do sleep 2; done' || { docker logs oracle; exit 1; }; }
wait_healthy

# The image turns out-of-band breaks off, and without them Oracle does not cancel a command that waits for a lock.
docker exec oracle bash -c 'sed -i -E "/DISABLE_OOB|BREAK_POLL_SKIP/d" "$ORACLE_BASE/oradata/dbconfig/$ORACLE_SID/sqlnet.ora"'

# The tests open connections faster than the listener notices the closed ones: the default of 200 gives ORA-12516.
docker exec -i oracle sqlplus -s / as sysdba <<'SQL'
WHENEVER SQLERROR EXIT FAILURE
ALTER SYSTEM SET PROCESSES = 600 SCOPE = SPFILE;
SHUTDOWN IMMEDIATE
STARTUP
SQL
wait_healthy
docker exec -i oracle sqlplus -s / as sysdba <<'SQL'
WHENEVER SQLERROR EXIT FAILURE
ALTER SYSTEM REGISTER;
SELECT 'processes: ' || VALUE FROM V$PARAMETER WHERE NAME = 'processes';
SQL
