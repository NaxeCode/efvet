using EfVet.Core.Models;
using static EfVet.Core.Models.Severity;

namespace EfVet.Core.Rules;

public static class RuleCatalog
{
    public static IReadOnlyList<RuleDefinition> All { get; } = Array.AsReadOnly<RuleDefinition>([
        new("EF000", "Migration operation not checked", Info,
            "Dynamic SQL and operations through builder aliases or helpers are not checked.",
            "Inspect the generated SQL or builder operations manually."),
        new("EF001", "Dropping a column", Error,
            "Older application instances may still read or write the dropped column.",
            "Deploy code that stops using the column, drain older instances, then drop it."),
        new("EF002", "Dropping a table", Error,
            "Dropping a table removes its data and breaks queries from older instances.",
            "Retire all callers and verify a backup before dropping the table in a later release."),
        new("EF003", "Renaming a column", Error,
            "Running queries still refer to the old column name.",
            "Add a new column, write to both, backfill, then switch readers before removing the old one."),
        new("EF004", "Renaming a table", Error,
            "Older instances cannot resolve the table under its new name.",
            "Keep a compatible view or migrate callers to a new table before retiring the old name."),
        new("EF005", "Required column without a default", Error,
            "Existing rows have no value for the new required column.",
            "Use a constant default or add a nullable column and backfill before enforcing NOT NULL."),
        new("EF006", "Changing a column type or tightening a constraint", Warning,
            "The conversion can reject existing values or hold a lock while rewriting rows.",
            "Validate and backfill existing values first. For large tables, migrate through a new column."),
        new("EF007", "Blocking index build", Warning,
            "Building this index can block writes while the database scans the table.",
            "Use WITH (ONLINE = ON) where supported or CREATE INDEX CONCURRENTLY outside a PostgreSQL transaction."),
        new("EF008", "Immediate constraint validation", Warning,
            "Adding this constraint can scan existing rows under a lock.",
            "Use NOT VALID or WITH NOCHECK, then validate the constraint separately."),
        new("EF009", "Time or random function in a column default", Warning,
            "Evaluating the default for existing rows can force a table rewrite.",
            "Backfill in batches and set the default for future inserts separately."),
        new("EF010", "Destructive SQL", Error,
            "This statement can remove data or modify every row in a table.",
            "Scope writes with WHERE. For intentional removals, verify backups and isolate the operation."),
        new("EF011", "Unbounded string column", Info,
            "An unbounded SQL Server string can increase storage costs and limit indexing options.",
            "Set maxLength or choose a bounded type such as nvarchar(200)."),
        new("EF012", "Removing a key or uniqueness constraint", Warning,
            "Dropping the key can admit duplicate writes and block dependent operations.",
            "Establish a replacement key and migrate dependent references first."),
        new("EF013", "Missing rollback steps", Info,
            "The migration changes the schema but Down has no rollback steps.",
            "Implement Down or document the recovery plan for an irreversible migration."),
        new("EF014", "Adding and removing schema in one migration", Warning,
            "Removing the old schema during expansion leaves no overlap for older instances.",
            "Deploy the additive migration first. Remove the old schema after every caller has switched."),
        new("EF015", "Concurrent index inside a migration transaction", Warning,
            "PostgreSQL forbids CREATE INDEX CONCURRENTLY inside a transaction block. EF Core normally wraps migrations in a transaction.",
            "Pass suppressTransaction: true to migrationBuilder.Sql for this statement.")
    ]);

    private static readonly Dictionary<string, RuleDefinition> ById =
        All.ToDictionary(rule => rule.Id, StringComparer.OrdinalIgnoreCase);

    public static RuleDefinition? Find(string id) => ById.GetValueOrDefault(id);
}
