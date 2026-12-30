using EfVet.Core.Analyzers;
using EfVet.Core.Models;
using Xunit;

namespace EfVet.Tests;

public class SqlMigrationAnalyzerTests
{
    private static readonly EfVetConfig Pg = new() { Dialect = SqlDialect.Postgres };
    private static readonly EfVetConfig Ms = new() { Dialect = SqlDialect.SqlServer };

    private static IReadOnlyList<Diagnostic> Sql(string source, EfVetConfig? config = null) =>
        SqlMigrationAnalyzer.Analyze("migration.sql", source, config);

    private static void AssertHas(IReadOnlyList<Diagnostic> ds, string rule, int? line = null, int? col = null)
    {
        var d = Assert.Single(ds, x => x.RuleId == rule);
        if (line is not null) Assert.Equal(line.Value, d.Line);
        if (col is not null) Assert.Equal(col.Value, d.Column);
    }
    private static void AssertNone(IReadOnlyList<Diagnostic> ds, string rule) =>
        Assert.DoesNotContain(ds, x => x.RuleId == rule);

    [Fact]
    public void DropColumn_ReportsEF001_AndEF010_AtDrop()
    {
        var ds = Sql("ALTER TABLE Accounts DROP COLUMN LegacyStatus;");
        AssertHas(ds, "EF001", 1, 22); AssertHas(ds, "EF010", 1, 22);
    }
    [Fact]
    public void DropTable_ReportsEF002_AndEF010()
    {
        var ds = Sql("DROP TABLE IF EXISTS dbo.OldAccounts;");
        AssertHas(ds, "EF002", 1, 1); AssertHas(ds, "EF010", 1, 1);
    }
    [Fact]
    public void OnlyTheDropOfAKnownTemporaryTableIsSafe()
    {
        var findings = Sql("""
            DROP TABLE IF EXISTS "Work";
            CREATE TEMPORARY TABLE "Work" (id int);
            CREATE TEMP TABLE other_work (id int);
            INSERT INTO "Work" SELECT id FROM orders;
            DROP TABLE public."Work";
            DROP TABLE "Work";
            DROP TABLE IF EXISTS other_work;
            DROP TABLE "Work";
            """);
        Assert.Equal([1, 5, 8], findings.Where(d => d.RuleId == "EF002").Select(d => d.Line));
        Assert.Equal([1, 5, 8], findings.Where(d => d.RuleId == "EF010").Select(d => d.Line));
    }

    [Theory]
    [InlineData("DROP TABLE scratch, orders;")]
    [InlineData("ROLLBACK; DROP TABLE scratch;")]
    [InlineData("DROP TABLE pg_temp.scratch; DROP TABLE scratch;")]
    [InlineData("DROP TABLE scratch CASCADE; DROP TABLE scratch;")]
    [InlineData("ALTER TABLE scratch RENAME TO tmp; DROP TABLE scratch;")]
    public void UncertainTempLifetimeOrAdditionalTargetsStillReportDrops(string sql)
    {
        var script = "CREATE TEMP TABLE scratch (id int); " + sql;
        var findings = Sql(script);
        int lastDrop = script.LastIndexOf("DROP TABLE", StringComparison.Ordinal) + 1;
        Assert.Contains(findings, d => d.RuleId == "EF002" && d.Column == lastDrop);
        Assert.Contains(findings, d => d.RuleId == "EF010" && d.Column == lastDrop);
    }

    [Fact]
    public void DropDatabase_ReportsEF010_Only()
    {
        var ds = Sql("DROP DATABASE Staging;");
        AssertHas(ds, "EF010"); AssertNone(ds, "EF002");
    }
    [Fact]
    public void RenameColumn_ReportsEF003()
    {
        AssertHas(Sql("ALTER TABLE Accounts RENAME COLUMN OldName TO NewName;", Pg), "EF003");
    }
    [Fact]
    public void SpRename_ReportsEF003()
    {
        AssertHas(Sql("EXEC sp_rename 'dbo.Accounts.OldName', 'NewName';", Ms), "EF003");
    }
    [Fact]
    public void RenameTable_ReportsEF004()
    {
        AssertHas(Sql("ALTER TABLE OldAccounts RENAME TO NewAccounts;", Pg), "EF004");
    }
    [Fact]
    public void AddNotNull_WithoutDefault_ReportsEF005()
    {
        AssertHas(Sql("ALTER TABLE Accounts ADD COLUMN Status int NOT NULL;", Ms), "EF005");
    }
    [Fact]
    public void AddNotNull_WithConstantDefault_IsSafe()
    {
        AssertNone(Sql("ALTER TABLE Accounts ADD COLUMN Status int NOT NULL DEFAULT 0;", Ms), "EF005");
    }
    [Fact]
    public void AddNullableColumn_IsSafe()
    {
        AssertNone(Sql("ALTER TABLE Accounts ADD COLUMN Nickname nvarchar(50);", Ms), "EF005");
    }
    [Fact]
    public void AlterColumn_SetNotNull_ReportsEF006()
    {
        AssertHas(Sql("ALTER TABLE Accounts ALTER COLUMN Status SET NOT NULL;", Pg), "EF006");
    }
    [Fact]
    public void AlterColumn_Type_ReportsEF006()
    {
        AssertHas(Sql("ALTER TABLE Accounts ALTER COLUMN Status TYPE varchar(20);", Pg), "EF006");
    }
    [Fact]
    public void AlterColumn_TSqlTypeChange_ReportsEF006()
    {
        AssertHas(Sql("ALTER TABLE Accounts ALTER COLUMN Status varchar(20);", Ms), "EF006");
    }
    [Fact]
    public void CreateIndex_Postgres_WithoutConcurrently_ReportsEF007()
    {
        AssertHas(Sql("CREATE INDEX IX_Accounts_Status ON Accounts (Status);", Pg), "EF007");
    }
    [Fact]
    public void CreateIndex_Postgres_Concurrently_IsSafe()
    {
        AssertNone(Sql("CREATE INDEX CONCURRENTLY IX_Accounts_Status ON Accounts (Status);", Pg), "EF007");
    }
    [Fact]
    public void CreateIndex_SqlServer_WithoutOnline_ReportsEF007()
    {
        AssertHas(Sql("CREATE UNIQUE INDEX IX_Accounts_Status ON Accounts (Status);", Ms), "EF007");
    }
    [Fact]
    public void CreateIndex_SqlServer_Online_IsSafe()
    {
        AssertNone(Sql("CREATE INDEX IX_Accounts_Status ON Accounts (Status) WITH (ONLINE = ON);", Ms), "EF007");
    }
    [Fact]
    public void AddForeignKey_Postgres_WithoutNotValid_ReportsEF008()
    {
        AssertHas(Sql("ALTER TABLE Orders ADD CONSTRAINT FK_Orders_Accounts FOREIGN KEY (AccountId) REFERENCES Accounts (Id);", Pg), "EF008");
    }
    [Fact]
    public void AddForeignKey_Postgres_NotValid_IsSafe()
    {
        AssertNone(Sql("ALTER TABLE Orders ADD CONSTRAINT FK_Orders_Accounts FOREIGN KEY (AccountId) REFERENCES Accounts (Id) NOT VALID;", Pg), "EF008");
    }
    [Fact]
    public void AddCheckConstraint_SqlServer_WithNoCheck_IsSafe()
    {
        AssertNone(Sql("ALTER TABLE Accounts WITH NOCHECK ADD CONSTRAINT CK_A CHECK (Age > 0);", Ms), "EF008");
    }
    [Fact]
    public void AddCheckConstraint_Postgres_WithoutNotValid_ReportsEF008()
    {
        AssertHas(Sql("ALTER TABLE Accounts ADD CONSTRAINT CK_A CHECK (Age > 0);", Pg), "EF008");
    }
    [Theory]
    [InlineData("GETUTCDATE()")]
    [InlineData("NEWID()")]
    [InlineData("NEWSEQUENTIALID()")]
    [InlineData("GETDATE()")]
    [InlineData("(SYSDATETIME())")]
    [InlineData("now()")]
    [InlineData("gen_random_uuid()")]
    [InlineData("random()")]
    [InlineData("clock_timestamp()")]
    [InlineData("CURRENT_TIMESTAMP")]
    public void VolatileDefault_ReportsEF009(string fn)
    {
        AssertHas(Sql($"ALTER TABLE Accounts ADD COLUMN CreatedAt datetime2 NOT NULL DEFAULT {fn};", Ms), "EF009");
    }
    [Fact]
    public void ConstantDefault_DoesNotReportEF009()
    {
        AssertNone(Sql("ALTER TABLE Accounts ADD COLUMN Status int NOT NULL DEFAULT 1;", Ms), "EF009");
    }
    [Theory]
    [InlineData("'GETUTCDATE()'")]
    [InlineData("'2026-01-01'")]
    [InlineData("42")]
    [InlineData("$$now()$$")]
    public void ConstantExpressionsAreNotVolatile(string value)
    {
        AssertNone(Sql($"ALTER TABLE T ADD CreatedAt varchar(50) DEFAULT {value};"), "EF009");
    }
    [Fact]
    public void MixedAutoScriptAcceptsEachProvidersOnlineOptions()
    {
        Assert.Empty(Sql("""
            CREATE INDEX CONCURRENTLY ix ON t (c);
            CREATE INDEX ix ON t (c) WITH (ONLINE = ON);
            ALTER TABLE t ADD CONSTRAINT ck CHECK (c > 0) NOT VALID;
            ALTER TABLE t WITH NOCHECK ADD CONSTRAINT fk FOREIGN KEY (x) REFERENCES p(id);
            """));
    }
    [Fact]
    public void MultipleAlterActionsRespectParenthesizedCommas()
    {
        var results = Sql("ALTER TABLE t ADD x decimal(5,2) NOT NULL, ADD y int DEFAULT 3, DROP PRIMARY KEY;");
        Assert.Equal(["EF005", "EF012"], results.Select(d => d.RuleId).ToArray());
    }
    [Fact]
    public void Truncate_ReportsEF010()
    {
        AssertHas(Sql("TRUNCATE TABLE StagingImports;"), "EF010");
    }
    [Fact]
    public void Delete_WithoutWhere_ReportsEF010()
    {
        AssertHas(Sql("DELETE FROM Accounts;"), "EF010");
    }
    [Fact]
    public void Delete_WithWhere_IsSafe()
    {
        AssertNone(Sql("DELETE FROM Accounts WHERE Id = 1;"), "EF010");
    }
    [Fact]
    public void ConflictUpdateDoesNotHideALaterUnfilteredUpdate()
    {
        var results = Sql("""
            INSERT INTO t (id) VALUES (1) ON CONFLICT (id) DO UPDATE SET id = excluded.id;
            UPDATE t SET id = 2;
            """, Pg);
        var finding = Assert.Single(results);
        Assert.Equal(("EF010", 2), (finding.RuleId, finding.Line));
    }

    [Fact]
    public void Update_WithoutWhere_ReportsEF010()
    {
        AssertHas(Sql("UPDATE Accounts SET Status = 0;"), "EF010");
    }
    [Fact]
    public void Update_WithWhere_IsSafe()
    {
        AssertNone(Sql("UPDATE Accounts SET Status = 0 WHERE Id = 1;"), "EF010");
    }
    [Fact]
    public void Delete_WithWhere_OnlyInSubquery_StillReportsEF010()
    {
        // WHERE inside parentheses is not a top-level filter.
        AssertHas(Sql("UPDATE Accounts SET Value = (SELECT MAX(v) FROM t WHERE v > 0);"), "EF010");
    }
    [Fact]
    public void DropPrimaryKey_ReportsEF012()
    {
        AssertHas(Sql("ALTER TABLE Accounts DROP CONSTRAINT PK_Accounts;"), "EF012");
    }
    [Fact]
    public void DropNonPkConstraint_DoesNotReportEF012()
    {
        AssertNone(Sql("ALTER TABLE Accounts DROP CONSTRAINT CK_Age;"), "EF012");
    }
    [Fact]
    public void VarcharMax_ReportsEF011_SqlServer()
    {
        AssertHas(Sql("ALTER TABLE Accounts ADD COLUMN Bio varchar(max);", Ms), "EF011");
    }
    [Fact]
    public void BoundedVarchar_DoesNotReportEF011()
    {
        AssertNone(Sql("ALTER TABLE Accounts ADD COLUMN Bio nvarchar(200);", Ms), "EF011");
    }
    [Fact]
    public void CommentsAndStrings_AreIgnored()
    {
        var ds = Sql("-- DROP TABLE Accounts;\n/* DROP TABLE X; */\nINSERT INTO Logs (Msg) VALUES ('DROP TABLE Y; DELETE FROM Z');\nSELECT 1;");
        Assert.Empty(ds);
    }
    [Fact]
    public void NestedBlockComment_IsIgnored()
    {
        Assert.Empty(Sql("/* outer /* inner DROP TABLE X; */ still comment */ SELECT 1;"));
    }
    [Fact]
    public void QuotedIdentifiers_AreNotKeywords()
    {
        Assert.Empty(Sql("ALTER TABLE [DROP] ADD COLUMN [DELETE] int;"));
    }
    [Fact]
    public void MultipleStatements_AllReported_WithLocations()
    {
        var ds = Sql("SELECT 1;\nDROP TABLE Old;\n\nDELETE FROM Logs;");
        AssertHas(ds, "EF002", 2, 1);
        Assert.Equal([(2, 1), (4, 1)], ds.Where(d => d.RuleId == "EF010").Select(d => (d.Line, d.Column)).ToArray());
    }
    [Fact]
    public void NoSemicolon_TSql_Statements_AreSeparated()
    {
        var ds = Sql("DROP TABLE Old\nALTER TABLE Accounts DROP COLUMN LegacyStatus", Ms);
        AssertHas(ds, "EF002", 1, 1);
        AssertHas(ds, "EF001", 2, 22);
    }
    [Fact]
    public void Suppression_OnPrecedingLine_Applies()
    {
        var ds = Sql("-- efvet-ignore EF010\nTRUNCATE TABLE StagingImports;");
        AssertNone(ds, "EF010");
    }
    [Fact]
    public void Suppression_OnSameLine_Applies()
    {
        var ds = Sql("TRUNCATE TABLE StagingImports; -- efvet-ignore EF010");
        AssertNone(ds, "EF010");
    }
    [Fact]
    public void Suppression_ForOtherRule_DoesNotApply()
    {
        AssertHas(Sql("-- efvet-ignore EF001\nTRUNCATE TABLE StagingImports;"), "EF010");
    }
    [Fact]
    public void Subquery_Insert_Select_IsSafe()
    {
        Assert.Empty(Sql("INSERT INTO Archive SELECT * FROM Accounts WHERE Id > 100;"));
    }
    [Fact]
    public void AutoDialect_FlagsBlockingIndex()
    {
        AssertHas(Sql("CREATE INDEX IX ON Accounts (Status);"), "EF007");
    }
    [Fact]
    public void Diagnostic_CarriesFilePath_AndSnippet()
    {
        var d = Assert.Single(Sql("DROP TABLE Old;"), item => item.RuleId == "EF002");
        Assert.Equal("migration.sql", d.FilePath);
        Assert.Equal("DROP TABLE Old;", d.Snippet);
        Assert.Equal(Severity.Error, d.Severity);
    }
    [Fact]
    public void EmptySource_NoDiagnostics()
    {
        Assert.Empty(Sql("   \n  "));
    }
}
