# PostgreSQL evidence

PostgreSQL rejected the concurrent index build inside a transaction. It rewrote the table for both volatile defaults and for a narrower `varchar`. A constant default and a wider `varchar` kept the original heap file.

The [experiment](../benchmarks/pg-verify.mjs) used one in memory database with PGlite 0.6.0. `SELECT version()` returned:

```text
PostgreSQL 19.0 (PGlite 0.6.0) on wasm32-unknown-emscripten, compiled by emcc (Emscripten gcc/clang-like replacement + linker emulating GNU ld) 6.0.13 (e13ee988ce3d87a738dd8f3661d02223308c412a), 32-bit
```

## Transaction and validation errors

| Rule | Statement or condition | SQLSTATE and message |
| :--- | :--- | :--- |
| EF015 | `CREATE INDEX CONCURRENTLY` after `BEGIN` | `25001` `CREATE INDEX CONCURRENTLY cannot run inside a transaction block` |
| EF005 | `ADD COLUMN status text NOT NULL` on ten rows | `23502` `column "status" of relation "nn" contains null values` |
| EF008 | `CHECK (amount > 0)` on values `-5` and `10` | `23514` `check constraint "chk_amount_positive" of relation "chk" is violated by some row` |
| EF008 | Insert `-1` after adding the check with `NOT VALID` | `23514` `new row for relation "chk" violates check constraint "chk_amount_positive"` |
| EF008 | `VALIDATE CONSTRAINT` with the original violation present | `23514` `check constraint "chk_amount_positive" of relation "chk" is violated by some row` |

After `ROLLBACK`, the same concurrent build succeeded and `pg_index.indisvalid` was true. EF015 checks the migration transaction. EF007 warns about ordinary index builds that can block writers. The concurrent build test does not measure that blocking.

`NOT VALID` let PostgreSQL add the check with `pg_constraint.convalidated = false`. The original violation remained. New writes had to pass immediately. These results demonstrate deferred validation. The script does not count physical reads.

## Heap rewrites

Each table below held ten rows. The script queried `pg_class.relfilenode` by table OID before and after each statement. A changed value shows that PostgreSQL replaced the heap file. The numbers depend on object creation order. The assertions compare the values within each run.

| Rule | Change | Before | After | Rewrite |
| :--- | :--- | ---: | ---: | :--- |
| EF005 | Add `status text NOT NULL DEFAULT 'active'` | 16387 | 16387 | No |
| EF009 | Add `uuid_col uuid NOT NULL DEFAULT gen_random_uuid()` | 16390 | 16409 | Yes |
| EF009 | Add `score double precision NOT NULL DEFAULT random()` | 16409 | 16414 | Yes |
| EF006 | `varchar(50)` to `varchar(200)` | 16393 | 16393 | No |
| EF006 | `varchar(200)` to `varchar(20)` | 16393 | 16417 | Yes |
| EF006 | `varchar(20)` to `text` | 16417 | 16417 | No |

All ten existing rows returned `active`. PostgreSQL introduced the [constant default optimization in version 11](https://www.postgresql.org/docs/11/ddl-alter.html#DDL-ALTER-ADDING-A-COLUMN). This run tested version 19.0 only. All strings fit the narrower column, so the rewrite did not depend on a conversion error.

## Limits

A stable file does not mean the operation took no lock. A separate single session check of the [PostgreSQL lock probe](../benchmarks/two-session-locks.sql) showed a granted `ShareLock` on the table after a regular index build inside `BEGIN`. PGlite cannot run a second client against this session. Neither contention nor production latency was measured. Use the [two session instructions](../benchmarks/README.md) on a full server.

The measurements cover the specific EF005, EF006, EF008, EF009 and EF015 cases above. Other types, foreign keys, time functions, SQL Server behavior and the remaining rule guidance are static assessments here.

## Reproduce

From the repository root with Node.js and npm:

```bash
scratch=$(mktemp -d)
npm install --prefix "$scratch" @electric-sql/pglite@0.6.0
PGLITE_MODULE="$scratch/node_modules/@electric-sql/pglite" node benchmarks/pg-verify.mjs
rm -rf "$scratch"
```

If the package is already available to Node, run `node benchmarks/pg-verify.mjs` directly. An unexpected SQLSTATE, index state, constraint result or rewrite exits with an error.
