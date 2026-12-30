# Changelog

## 0.2.0

* Use `--dialect sqlite` to skip schema moves that keep the same table name.
* EF006 recognizes PostgreSQL widening from `character varying(n)` to `text`. EF011 no longer assumes an explicit `text` mapping means SQL Server in `auto` mode.
* EF002 and EF010 recognize cleanup of temporary tables created in the same SQL batch.
* Added a [public migration benchmark](docs/corpus-benchmark.md), [PostgreSQL experiments](docs/empirical-evidence.md) and [server lock probes](benchmarks/README.md).

## 0.1.0

Initial CLI for checking EF migrations and SQL scripts, with separate rollout and rollback findings, rule configuration and inline suppressions.
