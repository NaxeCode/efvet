using EfVet.Core.Analyzers;
using EfVet.Core.Config;
using EfVet.Core.Models;
using Xunit;

namespace EfVet.Tests;

public class SuppressionAndConfigTests
{
    [Fact]
    public void PrecedingBlockSuppressesOnlyListedRules()
    {
        const string source = """
            class Cleanup : Migration {
                protected override void Up(MigrationBuilder m) {
                    // efvet-ignore EF001, EF002: old release drained
                    // Archived last week
                    m.DropColumn(
                        name: "Old", table: "Accounts");
                    m.DropTable("Other");
                }
            }
            """;
        var findings = EfMigrationAnalyzer.Analyze("Cleanup.cs", source);
        Assert.DoesNotContain(findings, d => d.RuleId == "EF001");
        Assert.Contains(findings, d => d.RuleId == "EF002");
        Assert.Contains(findings, d => d.RuleId == "EF013");
    }

    [Fact]
    public void TrailingIgnoreDoesNotLeakToNextLine()
    {
        var results = SqlMigrationAnalyzer.Analyze("a.sql", "DROP TABLE t; -- efvet-ignore EF010, EF002\nDROP TABLE u;");
        Assert.Equal(["EF002", "EF010"], results.Select(d => d.RuleId).Order().ToArray());
        Assert.All(results, d => Assert.Equal(2, d.Line));
    }

    [Fact]
    public void QuotedCommentAndDetachedDirectiveDoNotSuppress()
    {
        const string sql = "SELECT '-- efvet-ignore EF010';\nDELETE FROM t;\n-- efvet-ignore EF010\n\nDELETE FROM u;";
        Assert.Equal([2, 5], SqlMigrationAnalyzer.Analyze("a.sql", sql).Select(d => d.Line).ToArray());
    }

    [Fact]
    public void SqlDirectivePreservesIndependentDropRule()
    {
        var result = Assert.Single(SqlMigrationAnalyzer.Analyze("a.sql", "-- efvet-ignore EF010: reviewed\nDROP TABLE t;"));
        Assert.Equal("EF002", result.RuleId);
    }

    [Fact]
    public void GlobsResolveAtDiscoveredConfigAndOverridesReachTheScanner()
    {
        using var dir = new TestDirectory();
        dir.Write(".efvet.json", """
            {"dialect":"postgres", "failOn":"warning", "exclude":["**/Migrations/Legacy/**", "App/*.bak.sql"],
             "rules":{"EF007":"error", "EF010":"off"}}
            """);
        dir.Write("App/Migrations/Legacy/2020/drop.sql", "DROP TABLE t;");
        dir.Write("App/one.bak.sql", "DROP TABLE t;");
        dir.Write("App/current.sql", "CREATE INDEX ix ON t (id); DELETE FROM t;");
        string target = Path.Combine(dir.Root, "App");
        var config = ConfigLoader.Load(target);
        Assert.Equal(SqlDialect.Postgres, config.Dialect);
        Assert.Equal(Severity.Warning, config.FailOn);
        var result = Assert.Single(MigrationScanner.Scan(target, config));
        Assert.Equal("EF007", result.RuleId);
        Assert.Equal(Severity.Error, result.Severity);
    }

    [Theory]
    [InlineData("{\"rules\":{\"EF099\":\"off\"}}")]
    [InlineData("{\"rules\":{\"EF010\":\"disabled\"}}")]
    [InlineData("{\"failOn\":\"never\"}")]
    [InlineData("{\"exclude\":[null]}")]
    [InlineData("{\"dialect\":\"mysql\"}")]
    [InlineData("{\"exlude\":[]}")]
    [InlineData("{")]
    public void RejectsBrokenConfigurationWithFilename(string json)
    {
        using var dir = new TestDirectory();
        string path = dir.Write("custom.json", json);
        var error = Assert.Throws<InvalidDataException>(() => ConfigLoader.Load(dir.Root, path));
        Assert.Contains(path, error.Message);
    }

    [Fact]
    public void ScannerSkipsGeneratedSourcesAndBuildTrees()
    {
        using var dir = new TestDirectory();
        const string source = "class A : Migration { void Up(MigrationBuilder b) => b.DropTable(\"T\"); }";
        dir.Write("a.Designer.cs", source);
        dir.Write("DbModelSnapshot.cs", source);
        foreach (string folder in new[] { "bin", "obj", ".git" })
            dir.Write($"nested/{folder}/a.sql", "DROP TABLE x;");
        dir.Write("live.sql", "TRUNCATE TABLE x;");
        Assert.EndsWith("live.sql", Assert.Single(MigrationScanner.Scan(dir.Root, new())).FilePath);
    }
}
