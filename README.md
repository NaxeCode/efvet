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

## Rules

| Rule | Default | What it catches |
| :--- | :--- | :--- |
| `EF001` | Error | `DropColumn` breaks running app instances still selecting that column |
| `EF002` | Error | `DropTable` removes a table still referenced by running code |
| `EF003` | Error | `RenameColumn` breaks queries from older app nodes during rollout |
| `EF004` | Error | `RenameTable` breaks queries from older app nodes during rollout |
| `EF005` | Error | Non nullable `AddColumn` with no constant default fails or locks non empty tables |
| `EF006` | Warning | `AlterColumn` narrowing type/length or switching to non nullable risks locks and runtime failures |
| `EF007` | Warning | `CreateIndex` without `ONLINE = ON` (SQL Server) or `CONCURRENTLY` (PostgreSQL) blocks writes |
| `EF008` | Warning | `AddForeignKey` or check constraint without `WITH NOCHECK` / `NOT VALID` scans and locks existing rows |
| `EF009` | Warning | `AddColumn` with volatile `defaultValueSql` (`NEWID()`, `GETUTCDATE()`, `now()`, `random()`) forces a table rewrite |
| `EF010` | Error | Raw `Sql(...)` or `.sql` script containing destructive statements (`TRUNCATE`, `DROP`, unfiltered `DELETE`/`UPDATE`) |
| `EF011` | Info | Unbounded string column (`nvarchar(max)`) without explicit `maxLength` in SQL Server |
| `EF012` | Warning | Dropping a primary key or unique index risks duplicate writes or heavy locks during rollout |
| `EF013` | Info | Empty `Down()` method on a migration that makes schema changes in `Up()` |
| `EF014` | Warning | Mixing destructive DDL (`DropColumn`/`DropTable`) with additive schema changes in a single migration |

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

The `examples/` directory contains a pair of migrations showing both an unsafe single step migration (`examples/unsafe/20261201_DropAndRename.cs`) and its safe expand and contract equivalent (`examples/safe/20261202_ExpandStatusColumn.cs`). Run `efvet check examples` to see the output.

## Development

```bash
dotnet build
dotnet test
```

## License

MIT
