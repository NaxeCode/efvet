# Public EF Core migration benchmark

I reviewed all 385 diagnostics from 91 migrations at six pinned revisions. Version 0.2.0 removed 22 false positives under the same settings. Selecting SQLite for Jellyfin removed 26 more. The other 337 diagnostics matched the original file, line, rule and direction.

| CLI and dialect | Up | Down | Total | False positives |
| :--- | ---: | ---: | ---: | ---: |
| 0.1.0 auto | 149 | 236 | 385 | 48 |
| 0.2.0 auto | 138 | 225 | 363 | 26 |
| 0.2.0 with SQLite for Jellyfin | 125 | 212 | 337 | 0 found |

These are counts of diagnostics. One operation can trigger more than one rule. This sample mixes applications, demos and templates. It does not measure missed risks or predict the rate of false positives in another project.

## What changed

* **EF004, 26 diagnostics.** Jellyfin [removed a schema name](https://github.com/jellyfin/jellyfin/blob/035e2cdfbd61feb6505a238b8f33558d233ae576/src/Jellyfin.Database/Jellyfin.Database.Providers.Sqlite/Migrations/20230526173516_RemoveEasyPassword.cs#L18) from 13 tables and restored it in `Down`. All table names stayed the same. The [SQLite generator](https://github.com/dotnet/efcore/blob/3ee9c3f6a895da5e9888d8c44b5710d9d2761f9e/src/EFCore.Sqlite.Core/Migrations/SqliteMigrationsSqlGenerator.cs#L856) emits no rename in that case. Select `sqlite` explicitly. A schema move can break qualified queries on other providers.
* **EF011, 10 diagnostics.** Explicit `text` mappings such as Bitwarden's [Filters column](https://github.com/bitwarden/server/blob/927625a8e0c9b56d7bdf499ba8ca172e8f763284/util/PostgresMigrations/Migrations/20250619184947_AddFiltersToOrganizationIntegrationConfiguration.cs#L13) drew SQL Server advice on PostgreSQL and SQLite. The fix removed five reports in each direction. Explicit `sqlserver` still checks `text`.
* **EF006, 8 diagnostics.** Two forward changes and six rollbacks removed a length limit. Bitwarden [widened a public key](https://github.com/bitwarden/server/blob/927625a8e0c9b56d7bdf499ba8ca172e8f763284/util/PostgresMigrations/Migrations/20261207043448_WebAuthnCredentialPublicKeyLength.cs#L13) from `character varying(256)` to `text`. The reverse change can reject data and still warns.
* **EF002 and EF010, 4 diagnostics.** Jellyfin [dropped two temporary tables](https://github.com/jellyfin/jellyfin/blob/035e2cdfbd61feb6505a238b8f33558d233ae576/src/Jellyfin.Database/Jellyfin.Database.Providers.Sqlite/Migrations/20260113203012_ChangeOwnerIdToGuid.cs#L78) in the batch that created them. Each drop triggered both rules. The earlier unqualified `DROP TABLE IF EXISTS` statements still warrant review. Before creation, those names could resolve to persistent tables.

## What remained

The configured run reported 110 forward risk diagnostics (32 errors and 78 warnings), 12 string advisories and three coverage notes. The 212 rollback risks appear as information by default. A true positive means the operation presents the risk described by the rule. It does not establish that a deployment failed or that a table had live readers.

| Rule | Up | Down | Review |
| :--- | ---: | ---: | :--- |
| EF000 | 3 | 0 | Resource helpers supplied SQL that was not checked |
| EF001 | 22 | 77 | Removed columns |
| EF002 | 4 | 89 | Removed tables or unresolved drop targets |
| EF003 | 1 | 1 | Renamed a column used by older queries |
| EF006 | 52 | 19 | Tightened nullability, length or type limits |
| EF007 | 15 | 15 | Built indexes on existing tables |
| EF008 | 7 | 9 | Added foreign keys to existing dependent tables |
| EF010 | 5 | 1 | Destructive SQL or updates affecting all rows |
| EF011 | 12 | 0 | ABP string columns without explicit bounds |
| EF012 | 1 | 1 | Removed primary keys |
| EF014 | 3 | 0 | Combined expansion and removal |

For example, eShop [backfilled every payment method](https://github.com/dotnet/eShop/blob/f75cb1d7f56b6a65dbe0eb578a3e8317a542d6bd/src/Ordering.Infrastructure/Migrations/20261118154013_RemoveSensitivePaymentMethodData.cs#L36) before requiring the token. That reduces the risk of nulls but still writes every row. Recreating a referenced table does not make the dependent table empty. Both foreign keys restored in eShop rollbacks still need review.

All three EF000 notes came from Bitwarden calls to `CoreHelpers.GetEmbeddedResourceContentsAsync`, including [the seat count migration](https://github.com/bitwarden/server/blob/927625a8e0c9b56d7bdf499ba8ca172e8f763284/util/PostgresMigrations/Migrations/20211021204521_SetMaxAutoscaleSeatsToCurrentSeatCount.cs#L13). The runner did not fetch the resources or execute migrations. The sample also contained 37 `DropIndex`, eight `UpdateData` and one `InsertData` calls. None triggered a diagnostic by itself. There was no `DeleteData` example.

## Corpus

The [manifest](../benchmarks/corpus-manifest.json) lists each path. The sample includes the complete timestamped migration sets for eShop, eShopOnWeb and the ABP blogging app, plus selected PostgreSQL, identity and SQLite migrations for type changes, data updates, constraints and indexes. Designer files and snapshots are excluded.

| Repository | Commit | Files | 0.1.0 | 0.2.0 configured |
| :--- | :--- | ---: | ---: | ---: |
| dotnet/eShop | `f75cb1d7f56b6a65dbe0eb578a3e8317a542d6bd` | 11 | 47 | 43 |
| dotnet-architecture/eShopOnWeb | `4da8212117e87d808d4bbc7da6286fd2147ce606` | 4 | 20 | 20 |
| abpframework/abp | `c6e06f23efc7c87cf5e963f724bd325a98a3c157` | 25 | 147 | 147 |
| bitwarden/server | `927625a8e0c9b56d7bdf499ba8ca172e8f763284` | 25 | 59 | 48 |
| duendesoftware/Samples | `665f55afbe05336f2dec585a1af53ef0542ef2e3` | 6 | 16 | 15 |
| jellyfin/jellyfin | `035e2cdfbd61feb6505a238b8f33558d233ae576` | 20 | 96 | 64 |

## Reproduce

Use Python 3.12 or newer, an authenticated `gh` and the .NET 10 SDK. From the repository root:

```bash
dotnet build -c Release
python3 benchmarks/run-corpus.py --auto
python3 benchmarks/run-corpus.py
```

To compare with 0.1.0, build the original CLI in a temporary directory without switching branches:

```bash
scratch=$(mktemp -d)
git archive 98ac40736f42bf0c01b46abf12c908fd9aca36f5 | tar -x -C "$scratch"
dotnet build "$scratch/src/EfVet.Cli" -c Release -o "$scratch/cli"
python3 benchmarks/run-corpus.py --auto "$scratch/cli/EfVet.Cli.dll"
rm -rf "$scratch"
```

The runner fetches each source through `gh api`, checks for a migration and `Up(MigrationBuilder ...)`, and scans each repository with `--format json --fail-on off` and an empty configuration. It deletes the temporary copy by default. Add `--keep` to inspect the sources and `findings.json` under `/tmp/efvet-corpus/`. Remove the printed directory after review. The counts are automatic. The classifications above are manual.
