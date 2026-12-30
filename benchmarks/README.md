# Two session lock probes

Use a fresh disposable database on a full server. Open two independent connections to that database with autocommit enabled. Use the same login with permission to create and drop tables. Do not run either file as one batch.

Choose [PostgreSQL](two-session-locks.sql) or [SQL Server](two-session-locks-sqlserver.sql). Run each numbered block separately. The outcomes below are predictions. Neither server was available for a contention measurement.

1. Run block 1 in A. Stop on any error. If the table exists, use a fresh database and do not run cleanup against the existing table.
2. Run block 2 in A. Leave the transaction open. PostgreSQL should list a granted `ShareLock` on the table after `CREATE INDEX`. SQL Server holds a schema modification lock after `ALTER TABLE`.
3. Run block 3 in B. PostgreSQL should allow the read and time out the write with `55P03`. In `psql`, use `\errverbose` to see the code. SQL Server should time out the read with error `1222`. Both timeouts are three seconds.
4. Run block 4 in A to roll back the schema change. Do this even if B returned an unexpected result.
5. Run block 5 in B. The same operation should now succeed. Record both results and the server version from `SELECT version()` or `SELECT @@VERSION`.
6. Run block 6 in A to remove the probe table. Close both connections.

Keeping the transaction open makes the lock observable. The wait does not measure how long an index build or column addition takes in production.

For the single session experiments, see [PostgreSQL evidence](../docs/empirical-evidence.md). For the static analyzer runs, see [corpus results](../docs/corpus-benchmark.md).
