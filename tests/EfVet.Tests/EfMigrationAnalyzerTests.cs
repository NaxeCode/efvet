using EfVet.Core.Analyzers;
using EfVet.Core.Models;
using Xunit;

namespace EfVet.Tests;

public sealed class EfMigrationAnalyzerTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string body, EfVetConfig? config = null) =>
        EfMigrationAnalyzer.Analyze("TestMigration.cs", Migration(body), config);

    private static string Migration(string body, string baseType = "Migration") =>
        $$"""
        using Microsoft.EntityFrameworkCore.Migrations;
        public class TestMigration : {{baseType}}
        {
            protected override void Up(MigrationBuilder migrationBuilder)
            {
                {{body}}
            }
            protected override void Down(MigrationBuilder migrationBuilder)
            {
                 migrationBuilder.DropIndex(name: "IX", table: "T");
            }
        }
        """;

    private static bool Has(IReadOnlyList<Diagnostic> diagnostics, string ruleId) =>
        diagnostics.Any(d => d.RuleId == ruleId);

    private static int Count(IReadOnlyList<Diagnostic> diagnostics, string ruleId) =>
        diagnostics.Count(d => d.RuleId == ruleId);

    [Theory]
    [InlineData("migrationBuilder.DropColumn(name: \"A\", table: \"T\");", "EF001")]
    [InlineData("migrationBuilder.DropTable(name: \"T\");", "EF002")]
    [InlineData("migrationBuilder.RenameColumn(table: \"T\", name: \"A\", newName: \"B\");", "EF003")]
    [InlineData("migrationBuilder.RenameTable(name: \"Old\", newName: \"New\");", "EF004")]
    [InlineData("migrationBuilder.DropPrimaryKey(name: \"PK\", table: \"T\");", "EF012")]
    [InlineData("migrationBuilder.DropUniqueConstraint(name: \"UQ\", table: \"T\");", "EF012")]
    [InlineData("migrationBuilder.CreateIndex(name: \"IX\", table: \"T\", columns: new[] { \"A\" });", "EF007")]
    [InlineData("migrationBuilder.AddForeignKey(name: \"FK\", table: \"T\", column: \"A\", principalTable: \"P\", principalColumn: \"Id\");", "EF008")]
    [InlineData("migrationBuilder.AddCheckConstraint(name: \"CK\", table: \"T\", sql: \"A > 0\");", "EF008")]
    public void UpOperationsReportExpectedRule(string body, string ruleId)
    {
        var diagnostics = Analyze(body);
        Assert.True(Has(diagnostics, ruleId), $"Expected {ruleId} in {string.Join(",", diagnostics.Select(d => d.RuleId))}");
    }

    [Fact]
    public void OnlyEarlierCreatesInTheSameSchemaProtectAnIndex()
    {
        var findings = Analyze("""
            migrationBuilder.CreateIndex("before", "T", "Id");
            migrationBuilder.CreateTable("T", t => new { Id = t.Column<int>() });
            migrationBuilder.CreateIndex("fresh", "T", "Id");
            migrationBuilder.CreateIndex("other", "T", "Id", schema: "archive");
            migrationBuilder.CreateTable(name: "T", schema: "archive", columns: t => new { Id = t.Column<int>() });
            migrationBuilder.CreateIndex(name: "fresh2", table: "T", column: "Id", schema: "archive");
            """);
        Assert.Collection(findings,
            d => Assert.Contains("before", d.Snippet),
            d => Assert.Contains("other", d.Snippet));
    }

    [Fact]
    public void DownOperationsAreCheckedToo()
    {
        var source = """
        public class TestMigration : Migration
        {
            protected override void Up(MigrationBuilder migrationBuilder) { }
            protected override void Down(MigrationBuilder migrationBuilder)
            {
                migrationBuilder.DropColumn(name: "A", table: "T");
            }
        }
        """;
        var diagnostics = EfMigrationAnalyzer.Analyze("M.cs", source);
        Assert.True(Has(diagnostics, "EF001"));
        Assert.False(Has(diagnostics, "EF013")); // no schema ops in Up
    }

    [Fact]
    public void DbMigrationIsRecognized()
    {
        var diagnostics = EfMigrationAnalyzer.Analyze("M.cs", Migration(
            "migrationBuilder.DropTable(name: \"T\");", baseType: "DbMigration"));
        Assert.True(Has(diagnostics, "EF002"));
    }

    [Fact]
    public void NonMigrationClassIsIgnored()
    {
        var source = """
        public class Helper
        {
            public void Up(MigrationBuilder migrationBuilder) => migrationBuilder.DropTable(name: "T");
        }
        """;
        Assert.Empty(EfMigrationAnalyzer.Analyze("H.cs", source));
    }

    [Fact]
    public void NonMigrationBuilderReceiverIsIgnored()
    {
        var diagnostics = Analyze("otherBuilder.DropTable(name: \"T\");");
        Assert.False(Has(diagnostics, "EF002"));
    }

    [Theory]
    [InlineData("migrationBuilder.AddColumn<string>(name: \"A\", table: \"T\", nullable: false, maxLength: 50);")]
    [InlineData("migrationBuilder.AddColumn<string>(\"A\", \"T\", nullable: false, maxLength: 50);")]
    [InlineData("migrationBuilder.AddColumn<string>(\"A\", \"T\", \"nvarchar(50)\", true, 50, false, null, false);")]
    [InlineData("migrationBuilder.AddColumn<string>(\"A\", \"T\", nullable: false, defaultValue: null);")]
    public void RequiredAddColumnWithoutDefaultReportsEf005(string body)
    {
        Assert.True(Has(Analyze(body), "EF005"), body);
    }

    [Theory]
    [InlineData("migrationBuilder.AddColumn<string>(name: \"A\", table: \"T\", nullable: true, maxLength: 50);")]
    [InlineData("migrationBuilder.AddColumn<string>(name: \"A\", table: \"T\", nullable: false, maxLength: 50, defaultValue: \"x\");")]
    [InlineData("migrationBuilder.AddColumn<string>(\"A\", \"T\", \"nvarchar(50)\", false, 50, false, null, false, \"x\");")]
    [InlineData("migrationBuilder.AddColumn<string>(\"A\", \"T\", \"varchar(50)\", false, 50, false, null, true);")]
    [InlineData("migrationBuilder.AddColumn<string>(name: \"A\", table: \"T\", nullable: false, maxLength: 50, defaultValueSql: \"'x'\");")]
    public void SafeAddColumnDoesNotReportEf005(string body)
    {
        Assert.False(Has(Analyze(body), "EF005"), body);
    }

    [Theory]
    [InlineData("migrationBuilder.AlterColumn<string>(name: \"A\", table: \"T\", nullable: false, oldNullable: true, maxLength: 50);")]
    [InlineData("migrationBuilder.AlterColumn<string>(\"A\", \"T\", \"nvarchar(50)\", true, 50, false, null, false, null, null, null, typeof(string), \"nvarchar(100)\");")]
    [InlineData("migrationBuilder.AlterColumn<int>(\"A\", \"T\", null, null, null, false, null, false, null, null, null, typeof(int), null, null, null, false, true);")]
    [InlineData("migrationBuilder.AlterColumn<string>(\"A\", \"T\", maxLength: 50, oldMaxLength: 100);")]
    [InlineData("migrationBuilder.AlterColumn<string>(name: \"A\", table: \"T\", type: \"nvarchar(50)\", oldType: \"nvarchar(100)\", maxLength: 50, oldMaxLength: 100);")]
    public void NarrowingAlterColumnReportsEf006(string body)
    {
        Assert.True(Has(Analyze(body), "EF006"), body);
    }

    [Theory]
    [InlineData("int", "bigint", false)]
    [InlineData("smallint", "int", false)]
    [InlineData("float", "double", false)]
    [InlineData("nvarchar(100)", "NVARCHAR(200)", false)]
    [InlineData("bigint", "int", true)]
    [InlineData("nvarchar(100)", "varchar(200)", true)]
    [InlineData("int", "uuid", true)]
    public void TypeChangesStillCheckCompatibilityWhenNullabilityRelaxes(string before, string after, bool risk)
    {
        var findings = Analyze($"""migrationBuilder.AlterColumn<int>("A", "T", type: "{after}", oldType: "{before}", oldNullable: false, nullable: true);""");
        Assert.Equal(risk, Has(findings, "EF006"));
    }

    [Theory]
    [InlineData("long", "int", false)]
    [InlineData("int", "long", true)]
    [InlineData("Guid", "string", true)]
    public void ClrTypeChangesWithoutStoreTypes(string after, string before, bool risk)
    {
        Assert.Equal(risk, Has(Analyze($"""migrationBuilder.AlterColumn<{after}>("A", "T", oldClrType: typeof({before}));"""), "EF006"));
    }

    [Theory]
    [InlineData(SqlDialect.Auto, "character varying(256)", "text", false)]
    [InlineData(SqlDialect.Postgres, "varchar(256)", "text", false)]
    [InlineData(SqlDialect.Postgres, "text", "character varying(256)", true)]
    [InlineData(SqlDialect.SqlServer, "varchar(256)", "text", true)]
    public void PostgresTextRemovesTheLengthLimit(SqlDialect dialect, string before, string after, bool risk)
    {
        var findings = Analyze($"""
            migrationBuilder.AlterColumn<string>("Key", "Credentials", type: "{after}", oldType: "{before}", nullable: true);
            """, new() { Dialect = dialect });
        Assert.Equal(risk, Has(findings, "EF006"));
    }

    [Fact]
    public void ExplicitTextDoesNotImplySqlServerInAutoMode()
    {
        const string add = """migrationBuilder.AddColumn<string>("Note", "Orders", type: "TEXT", nullable: true);""";
        Assert.Empty(Analyze(add));
        Assert.True(Has(Analyze(add, new() { Dialect = SqlDialect.SqlServer }), "EF011"));
    }

    [Fact]
    public void WideningAlterColumnIsSafe()
    {
        var diagnostics = Analyze(
             "migrationBuilder.AlterColumn<string>(name: \"A\", table: \"T\", maxLength: 200, oldMaxLength: 50, nullable: true, oldNullable: true);");
        Assert.False(Has(diagnostics, "EF006"));
    }

    [Fact]
    public void VolatileDefaultValueSqlReportsEf009()
    {
        var diagnostics = Analyze(
            "migrationBuilder.AddColumn<DateTime>(name: \"A\", table: \"T\", nullable: false, defaultValueSql: \"GETUTCDATE()\");");
        Assert.True(Has(diagnostics, "EF009"));
        Assert.False(Has(diagnostics, "EF005"));
    }

    [Fact]
    public void ConstantDefaultValueSqlIsSafe()
    {
        var diagnostics = Analyze(
            "migrationBuilder.AddColumn<DateTime>(name: \"A\", table: \"T\", nullable: false, defaultValueSql: \"'2020-01-01'\");");
        Assert.False(Has(diagnostics, "EF009"));
    }

    [Theory]
    [InlineData("migrationBuilder.AddColumn<string>(name: \"A\", table: \"T\", type: \"nvarchar(max)\", nullable: true);")]
    [InlineData("migrationBuilder.AddColumn<string>(name: \"A\", table: \"T\", nullable: true);")]
    [InlineData("migrationBuilder.AddColumn<string>(\"A\", \"T\", \"varchar(max)\", true);")]
    public void UnboundedStringColumnReportsEf011(string body)
    {
        Assert.True(Has(Analyze(body), "EF011"), body);
    }

    [Theory]
    [InlineData("migrationBuilder.AddColumn<string>(name: \"A\", table: \"T\", type: \"nvarchar(200)\", nullable: true);")]
    [InlineData("migrationBuilder.AddColumn<string>(name: \"A\", table: \"T\", nullable: true, maxLength: 200);")]
    [InlineData("migrationBuilder.AddColumn<int>(name: \"A\", table: \"T\", nullable: true);")]
    public void BoundedOrNonStringColumnDoesNotReportEf011(string body)
    {
        Assert.False(Has(Analyze(body), "EF011"), body);
    }

    [Fact]
    public void Ef011DoesNotApplyToPostgres()
    {
        var diagnostics = Analyze(
            "migrationBuilder.AddColumn<string>(name: \"A\", table: \"T\", type: \"text\", nullable: true);",
            new EfVetConfig { Dialect = SqlDialect.Postgres });
        Assert.False(Has(diagnostics, "EF011"));
    }

    [Fact]
    public void EmptyDownWithUpSchemaOpsReportsEf013()
    {
        var source = """
        public class TestMigration : Migration
        {
            protected override void Up(MigrationBuilder migrationBuilder)
            {
                migrationBuilder.AddColumn<string>(name: "A", table: "T", nullable: true, maxLength: 50);
            }
            protected override void Down(MigrationBuilder migrationBuilder) { }
        }
        """;
        Assert.True(Has(EfMigrationAnalyzer.Analyze("M.cs", source), "EF013"));
    }

    [Fact]
    public void MissingDownReportsEf013()
    {
        var source = """
        public class TestMigration : Migration
        {
            protected override void Up(MigrationBuilder migrationBuilder)
            {
                migrationBuilder.AddColumn<string>(name: "A", table: "T", nullable: true, maxLength: 50);
            }
        }
        """;
        Assert.True(Has(EfMigrationAnalyzer.Analyze("M.cs", source), "EF013"));
    }

    [Fact]
    public void DownWithStatementsDoesNotReportEf013()
    {
        var diagnostics = Analyze("migrationBuilder.AddColumn<string>(name: \"A\", table: \"T\", nullable: true, maxLength: 50);");
        Assert.False(Has(diagnostics, "EF013"));
    }

    [Fact]
    public void MixingDestructiveAndAdditiveInUpReportsEf014Once()
    {
        var diagnostics = Analyze(
            "migrationBuilder.AddColumn<string>(name: \"A\", table: \"T\", nullable: true, maxLength: 50);" +
            "migrationBuilder.DropColumn(name: \"B\", table: \"T\");" +
            "migrationBuilder.DropTable(name: \"Old\");");
        Assert.Equal(1, Count(diagnostics, "EF014"));
    }

    [Fact]
    public void DestructiveInDownDoesNotTriggerEf014()
    {
        var diagnostics = Analyze("migrationBuilder.AddColumn<string>(name: \"A\", table: \"T\", nullable: true, maxLength: 50);");
        Assert.False(Has(diagnostics, "EF014"));
    }

    [Fact]
    public void RawSqlDestructiveReportsEf010()
    {
        var source = """"
        public class TestMigration : Migration
        {
            protected override void Up(MigrationBuilder migrationBuilder)
            {
                migrationBuilder.Sql("""
                    TRUNCATE TABLE Staging;
                    """);
            }
            protected override void Down(MigrationBuilder migrationBuilder) { }
        }
        """";
        var result = Assert.Single(EfMigrationAnalyzer.Analyze("M.cs", source), d => d.RuleId == "EF010");
        Assert.Equal((6, 13), (result.Line, result.Column));
    }

    [Fact]
    public void VerbatimSqlDestructiveReportsEf010()
    {
        var source = """
        public class TestMigration : Migration
        {
            protected override void Up(MigrationBuilder migrationBuilder)
            {
                migrationBuilder.Sql(@"DELETE FROM T");
            }
            protected override void Down(MigrationBuilder migrationBuilder) { }
        }
        """;
        Assert.True(Has(EfMigrationAnalyzer.Analyze("M.cs", source), "EF010"));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("UNIQUE ", ", suppressTransaction: false")]
    public void ConcurrentIndexRequiresTransactionSuppression(string unique, string option)
    {
        var result = Assert.Single(Analyze($"""migrationBuilder.Sql("CREATE {unique}INDEX CONCURRENTLY ix ON t (id)"{option});"""));
        Assert.Equal(("EF015", Severity.Warning), (result.RuleId, result.Severity));
        Assert.Contains("suppressTransaction: true", result.Suggestion);
    }

    [Fact]
    public void SuppressedAndStandaloneConcurrentIndexesNeedNoTransactionWarning()
    {
        const string sql = "CREATE UNIQUE INDEX CONCURRENTLY ix ON t (id)";
        Assert.Empty(Analyze($"""migrationBuilder.Sql("{sql}", true);"""));
        Assert.Empty(Analyze($"""migrationBuilder.Sql(suppressTransaction: true, sql: "{sql}");"""));
        Assert.Empty(SqlMigrationAnalyzer.Analyze("index.sql", sql));
    }

    [Fact]
    public void FilteredDeleteAndCreateIndexConcurrentlyAreSafe()
    {
        var source = """
        public class TestMigration : Migration
        {
            protected override void Up(MigrationBuilder migrationBuilder)
            {
                migrationBuilder.Sql("DELETE FROM T WHERE Id = 1;");
                migrationBuilder.Sql("CREATE INDEX CONCURRENTLY IX_T_A ON T (A);", suppressTransaction: true);
            }
            protected override void Down(MigrationBuilder migrationBuilder) { }
        }
        """;
        var diagnostics = EfMigrationAnalyzer.Analyze("M.cs", source,
            new EfVetConfig { Dialect = SqlDialect.Postgres });
        Assert.False(Has(diagnostics, "EF010"));
        Assert.False(Has(diagnostics, "EF007"));
    }

    [Fact]
    public void ReportsEveryDistinctStatementInOneSqlCall()
    {
        var diagnostics = Analyze("migrationBuilder.Sql(suppressTransaction: true, sql: \"DROP TABLE A; DROP TABLE B;\");");
        Assert.Equal(2, Count(diagnostics, "EF002"));
        Assert.Equal(2, Count(diagnostics, "EF010"));
    }

    [Fact]
    public void SuppressionOnPrecedingLineWorks()
    {
        var diagnostics = Analyze(
            "// efvet-ignore EF002\nmigrationBuilder.DropTable(name: \"T\");");
        Assert.False(Has(diagnostics, "EF002"));
    }

    [Fact]
    public void ExpressionBodiedRollbackAndNonDefaultBuilderName()
    {
        const string source = """
            class M : Migration {
                void Up(MigrationBuilder b) => b.CreateIndex("ix", "T", "c").Annotation("SqlServer:Online", true);
                void Down(MigrationBuilder b) => b.DropIndex("ix", "T");
            }
            """;
        Assert.Empty(EfMigrationAnalyzer.Analyze("M.cs", source));
    }

    [Fact]
    public void PositionalSqlDefaultIsNotMistakenForMissingDefault()
    {
        var findings = Analyze("migrationBuilder.AddColumn<Guid>(\"x\", \"t\", null, null, null, false, null, false, null, \"NEWID()\");");
        Assert.Equal("EF009", Assert.Single(findings).RuleId);
    }

    [Fact]
    public void InFileScriptsAreCheckedAtEachCallSite()
    {
        const string source = """
            class Scripts { public const string Delete = "DELETE FROM t"; }
            class M : Migration {
                static readonly string Index = "CREATE UNIQUE INDEX CONCURRENTLY ix ON t(id)";
                const string Clear = "TRUNCATE TABLE t";
                void Up(MigrationBuilder b) {
                    const string local = "UPDATE t " + "SET x = 0";
                    b.Sql(local);
                    b.Sql(Clear);
                    b.Sql(Scripts.Delete);
                    b.Sql(Index);
                    b.Sql(Index, true);
                }
                void Down(MigrationBuilder b) => b.DropIndex("ix");
            }
            """;
        var findings = EfMigrationAnalyzer.Analyze("M.cs", source);
        Assert.Equal([("EF010", 7), ("EF010", 8), ("EF010", 9), ("EF015", 10)],
            findings.Select(d => (d.RuleId, d.Line)).ToArray());
    }

    [Fact]
    public void EmbeddedSqlCommentsOnlySuppressTheirOwnStatement()
    {
        const string source = """
            class M : Migration {
                void Up(MigrationBuilder b) {
                    b.Sql(@"-- efvet-ignore EF010
                            DELETE FROM a;
                            DELETE FROM b;");
                }
            }
            """;
        var finding = Assert.Single(EfMigrationAnalyzer.Analyze("M.cs", source));
        Assert.Equal(("EF010", 5, 17), (finding.RuleId, finding.Line, finding.Column));
    }

    [Fact]
    public void LegacyMigrationCanCallOperationsDirectly()
    {
        const string source = """class M : DbMigration { void Up() => DropColumn("Table", "Column"); }""";
        Assert.Contains(EfMigrationAnalyzer.Analyze("M.cs", source), finding => finding.RuleId == "EF001");
    }

    [Fact]
    public void DiagnosticLocationsAreOneBased()
    {
        var result = Assert.Single(Analyze("migrationBuilder.DropTable(name: \"T\");"));
        Assert.Equal((6, 9), (result.Line, result.Column));
        Assert.Equal("TestMigration.cs", result.FilePath);
        Assert.Equal(Severity.Error, result.Severity);
    }
}
