# efvet

Static migration linter for Entity Framework Core and SQL.

`efvet` inspects C# EF Core migration files using the Roslyn compiler API and scans raw `.sql` scripts for schema changes that break rolling deployments or lock production tables. It runs offline with no database connection required.

## Why

During a rolling deploy, old application instances stay online while new migrations run. Operations like `DropColumn`, `RenameColumn`, non nullable `AddColumn` without a constant default, or blocking `CreateIndex` can take down live traffic or lock hot tables for minutes. `efvet` catches those patterns locally and in pull request checks before a migration merges.

## Install

Install from a packed `.nupkg` or build directly from source with the .NET 10 SDK:

```bash
dotnet pack src/EfVet.Cli/EfVet.Cli.csproj -c Release -o ./artifacts
dotnet tool install --global --add-source ./artifacts EfVet
```

Or run directly from source without installing globally:

```bash
dotnet run --project src/EfVet.Cli -- check ./Migrations
```

## Quick start

Check all EF Core migrations and SQL files under a directory:

```bash
efvet check ./src/MyApp.Infrastructure/Migrations
```

Check only migrations added or changed since `origin/main` (ideal for pull requests):

```bash
efvet check --since origin/main
```

Emit inline GitHub Actions annotations or SARIF 2.1.0 for GitHub Code Scanning:

```bash
efvet check --since origin/main --format github
efvet check --since origin/main --format sarif > efvet.sarif
```

List all built in rules or print guidance for a specific rule:

```bash
efvet rules
efvet explain EF001
```

## Rollout and rollback

Every finding has a `Direction`. Text and GitHub annotations show it in brackets. JSON uses `direction` and SARIF uses `properties.direction`.

| Direction | What it means | Counts toward `--fail-on` |
| :--- | :--- | :--- |
| `Up` | Forward migration, including embedded SQL | Yes |
| `Down` | Rollback, including embedded SQL | Only with `--include-down` |
| `Sql` | Standalone SQL script | Yes |

By default, rollback findings appear as `info` even when the rule normally reports an error. They cannot fail the check, even with `--fail-on info`. Use `--include-down` to restore their configured severities and apply the same threshold to both directions.

```bash
efvet check examples/safe
efvet check examples/safe --include-down
```

The first command reports two rollback notes and exits `0` without suppressions. The second reports both column drops as errors and exits `1`. The default threshold is `error`. Use `--fail-on warning` to include warnings or `--fail-on off` to report findings without failing. Usage and scan errors exit `2`.

## What gets checked

`efvet` scans direct builder calls in `Up()` and `Down()`. For `Sql(...)`, it reads string literals, constants declared in the same file and `static readonly string` fields with constant initializers. Findings for named scripts point to the argument at the call site.

`EF000` marks SQL that efvet cannot resolve, including interpolated strings, method calls and mutable variables. It also marks assignments of the builder to an alias and calls that pass the builder to a helper. Inspect those operations manually. The analyzer does not follow aliases, inline helpers or execute your migration.

`EF006` checks the old and new column metadata supplied to `AlterColumn`. Increasing `maxLength`, allowing nulls and widening `int` to `bigint` do not trigger it by themselves. A shorter length, a new `NOT NULL` requirement or an incompatible type change still can. Standalone SQL lacks the prior schema, so type changes there get a more conservative check.

`EF007` skips indexes on a table created earlier in the same `Up()` when the table and schema match. For PostgreSQL, `ON CONFLICT ... DO UPDATE SET` is part of the insert. A separate `UPDATE` without `WHERE` still triggers `EF010`.

PostgreSQL forbids concurrent index builds inside a transaction. EF Core normally wraps migrations in a transaction, so pass `suppressTransaction: true` for that call:

```csharp
migrationBuilder.Sql(
    "CREATE UNIQUE INDEX CONCURRENTLY ix_accounts_email ON accounts (email)",
    suppressTransaction: true);
```

For SQLite migrations, use `--dialect sqlite` to ignore schema moves that leave the table name unchanged. Other dialects still flag those moves. In `auto` mode, an explicit `text` column does not imply SQL Server. Use `--dialect sqlserver` to check that mapping with `EF011`.

## Empirical evidence & benchmark

The [corpus benchmark](docs/corpus-benchmark.md) covers 91 migrations from six public repositories. Review found 48 false positives in 0.1.0. Version 0.2.0 removed 22 in `auto` mode and the other 26 with `sqlite` selected for Jellyfin.

The [PostgreSQL experiments](docs/empirical-evidence.md) show which changes rewrote populated tables and which statements failed. The [two session probes](benchmarks/README.md) let you check contention on a full server.

## Rules

| Rule | Default | What it catches |
| :--- | :--- | :--- |
| `EF000` | Info | Dynamic SQL, a builder alias or a helper call needs manual inspection |
| `EF001` | Error | `DropColumn` breaks running app instances still selecting that column |
| `EF002` | Error | `DropTable` removes a table still referenced by running code |
| `EF003` | Error | `RenameColumn` breaks queries from older app nodes during rollout |
| `EF004` | Error | `RenameTable` breaks queries from older app nodes during rollout |
| `EF005` | Error | Non nullable `AddColumn` with no constant default fails or locks non empty tables |
| `EF006` | Warning | `AlterColumn` narrowing type/length or switching to non nullable risks locks and runtime failures |
| `EF007` | Warning | `CreateIndex` without `ONLINE = ON` (SQL Server) or `CONCURRENTLY` (PostgreSQL) blocks writes |
| `EF008` | Warning | `AddForeignKey` or check constraint without `WITH NOCHECK` / `NOT VALID` scans and locks existing rows |
| `EF009` | Warning | Time or random functions in column defaults may require a table rewrite. The risk depends on function volatility, database provider and version |
| `EF010` | Error | Raw `Sql(...)` or `.sql` script containing destructive statements (`TRUNCATE`, `DROP`, unfiltered `DELETE`/`UPDATE`) |
| `EF011` | Info | Unbounded string column (`nvarchar(max)`) without explicit `maxLength` in SQL Server |
| `EF012` | Warning | `DropPrimaryKey` and `DropUniqueConstraint` remove constraints. SQL checks recognize `DROP PRIMARY KEY` and constraint names starting with `PK_`. Without prior schema, efvet does not infer uniqueness from `DropIndex` |
| `EF013` | Info | Empty `Down()` method on a migration that makes schema changes in `Up()` |
| `EF014` | Warning | Mixing destructive DDL (`DropColumn`/`DropTable`) with additive schema changes in a single migration |
| `EF015` | Warning | `Sql(...)` builds a PostgreSQL index concurrently without `suppressTransaction: true`. This includes unique indexes. Standalone scripts have no assumed EF transaction |

`efvet` automatically skips `*.Designer.cs` and `*ModelSnapshot.cs` files so it only checks executable migrations.

## Configuration

Add an optional `.efvet.json` in your repository root:

```json
{
  "dialect": "sqlserver",
  "failOn": "error",
  "exclude": [
    "**/Migrations/Legacy/**"
  ],
  "rules": {
    "EF007": "error",
    "EF011": "off",
    "EF013": "off"
  }
}
```

### Inline suppressions

When a destructive change is intentional (for example, the contract phase of a two release rollout), suppress a specific rule with a comment on the preceding line or the same line:

```csharp
// efvet-ignore EF001: column reads removed in release 2026.11
migrationBuilder.DropColumn(
    name: "LegacyStatus",
    table: "Accounts");
```

In `.sql` scripts, use SQL comment syntax:

```sql
-- efvet-ignore EF010: one time staging cleanup
TRUNCATE TABLE StagingImports;
```

## GitHub Actions

Use the composite action in any pull request workflow:

```yaml
name: Migration safety
on: [pull_request]

jobs:
  efvet:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v4
        with:
          fetch-depth: 0
      - uses: NaxeCode/efvet@main
        with:
          since: origin/${{ github.base_ref }}
          dialect: sqlserver
          format: github
```

## Examples

Run `efvet check examples/unsafe` to see why dropping and renaming columns can break older readers. `examples/safe` shows the expansion step: it adds nullable columns and keeps the old ones available. Backfill the data and switch readers before removing the old columns in a later release.

## Development

```bash
dotnet build
dotnet test
```

## License

MIT
