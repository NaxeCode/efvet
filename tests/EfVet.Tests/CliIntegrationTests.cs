using System.Text.Json;
using EfVet.Cli;
using Xunit;

namespace EfVet.Tests;

public class CliIntegrationTests
{
    private static (int Exit, string Output, string Error) Run(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        return (Program.Run(args, output, error), output.ToString(), error.ToString());
    }

    [Fact]
    public void UncheckedOperationsAreVisibleWithoutFailingTheDefaultCheck()
    {
        using var dir = new TestDirectory();
        var file = dir.Write("Dynamic.cs", """
            class M : Migration {
                const string script = "DELETE FROM t";
                void Up(MigrationBuilder b) {
                    var script = Read();
                    b.Sql(script);
                    b.Sql($"DELETE FROM {table}");
                    b.Sql(BuildSql());
                    var alias = b;
                    alias.DropTable("T");
                    RunScript(b);
                }
            }
            """);
        var result = Run("check", file, "--format", "json");
        Assert.Equal(0, result.Exit);
        using var doc = JsonDocument.Parse(result.Output);
        var notes = doc.RootElement.EnumerateArray().ToArray();
        Assert.Equal([5, 6, 7, 8, 10], notes.Select(n => n.GetProperty("line").GetInt32()).ToArray());
        Assert.All(notes, n =>
        {
            Assert.Equal("EF000", n.GetProperty("ruleId").GetString());
            Assert.Equal("info", n.GetProperty("severity").GetString());
            Assert.Contains("not checked", n.GetProperty("message").GetString(), StringComparison.OrdinalIgnoreCase);
        });
        Assert.Equal(1, Run("check", file, "--fail-on", "info").Exit);
    }

    [Fact]
    public void RollbackNotesOnlyFailWhenIncluded()
    {
        using var dir = new TestDirectory();
        var file = dir.Write("Rollback.cs", """class M : Migration { void Down(MigrationBuilder b) => b.Sql("DELETE FROM t"); }""");
        var notes = Run("check", file, "--fail-on", "info", "--format", "json");
        Assert.Equal(0, notes.Exit);
        using var doc = JsonDocument.Parse(notes.Output);
        Assert.Equal("Down", doc.RootElement[0].GetProperty("direction").GetString());
        Assert.Equal("info", doc.RootElement[0].GetProperty("severity").GetString());
        Assert.Contains("info EF010 [Down]", Run("check", file).Output);
        Assert.Contains("::notice", Run("check", file, "--format", "github").Output);
        var enforced = Run("check", "--include-down", file);
        Assert.Equal(1, enforced.Exit);
        Assert.Contains("error EF010 [Down]", enforced.Output);
    }

    [Fact]
    public void SqliteIgnoresSchemaMovesButStillReportsRealRenames()
    {
        using var dir = new TestDirectory();
        var file = dir.Write("Move.cs", """
            class Move : Migration {
                void Up(MigrationBuilder b) {
                    b.RenameTable(name: "Orders", schema: "sales", newName: "Orders");
                    b.RenameTable("Items", "sales", "Products");
                }
                void Down(MigrationBuilder b) {
                    b.RenameTable(name: "Orders", newName: "Orders", newSchema: "sales");
                }
            }
            """);
        var result = Run("check", file, "--dialect", "sqlite", "--format", "json");
        Assert.Equal(1, result.Exit);
        using var json = JsonDocument.Parse(result.Output);
        var rename = Assert.Single(json.RootElement.EnumerateArray());
        Assert.Equal("EF004", rename.GetProperty("ruleId").GetString());
        Assert.Equal(4, rename.GetProperty("line").GetInt32());
        foreach (var provider in new[] { "auto", "sqlserver", "postgres" })
        {
            using var other = JsonDocument.Parse(Run("check", file, "--dialect", provider, "--format", "json").Output);
            Assert.Equal(3, other.RootElement.GetArrayLength());
        }
    }

    [Fact]
    public void RulesAndExplainUseTheSameCatalog()
    {
        var list = Run("rules");
        Assert.Equal(0, list.Exit);
        string[] lines = list.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains(lines, line => line.StartsWith("EF015", StringComparison.Ordinal));
        foreach (string line in lines)
        {
            string id = line[..5];
            var explanation = Run("explain", id);
            Assert.Equal(0, explanation.Exit);
            Assert.StartsWith(id, explanation.Output);
            Assert.Contains("Remediation:", explanation.Output);
        }
    }

    [Theory]
    [InlineData("explain EF099")]
    [InlineData("check --since")]
    [InlineData("check --format yaml")]
    [InlineData("check --fail-on low")]
    [InlineData("check --dialect mysql")]
    [InlineData("check --format --since HEAD")]
    [InlineData("check --since -p")]
    [InlineData("check --format text --format json")]
    [InlineData("check --include-down --include-down")]
    [InlineData("check a b")]
    public void InvalidArgumentsGoToStderr(string command)
    {
        var result = Run(command.Split(' '));
        Assert.Equal(2, result.Exit);
        Assert.Empty(result.Output);
        Assert.StartsWith("efvet:", result.Error);
    }

    [Theory]
    [InlineData("error", 0)]
    [InlineData("warning", 1)]
    [InlineData("info", 1)]
    [InlineData("off", 0)]
    public void ThresholdChangesExitCodeWithoutHidingWarnings(string level, int expected)
    {
        using var dir = new TestDirectory();
        string file = dir.Write("index.sql", "CREATE INDEX ix ON t (a);");
        var result = Run("check", file, "--fail-on", level, "--format", "json");
        Assert.Equal(expected, result.Exit);
        using var json = JsonDocument.Parse(result.Output);
        Assert.Equal("EF007", json.RootElement[0].GetProperty("ruleId").GetString());
        Assert.Equal("Sql", json.RootElement[0].GetProperty("direction").GetString());
    }

    [Fact]
    public void ExplicitSettingsOverrideConfigAndHandleSingleFile()
    {
        using var dir = new TestDirectory();
        string file = dir.Write("change.cs", "class C : Migration { void Up(MigrationBuilder b) { b.AddColumn<string>(\"s\", \"t\", nullable: true); } }");
        string config = dir.Write("settings.json", """{"dialect":"postgres","failOn":"error","rules":{"EF013":"off"}}""");
        var result = Run("check", "--config", config, file, "--dialect", "sqlserver", "--format", "github", "--fail-on", "info");
        Assert.Equal(1, result.Exit);
        Assert.Contains("::notice file=", result.Output);
        Assert.Contains("title=EF011", result.Output);
        Assert.DoesNotContain("EF013", result.Output);
        Assert.Empty(Run("check", file, "--config", config, "--format", "github").Output);
    }

    [Fact]
    public void SinceRestrictsResultsToChangedFilesUnderTarget()
    {
        using var dir = new TestDirectory();
        dir.Git("init", "-b", "base");
        dir.Write("src/stable.sql", "DROP TABLE t;");
        dir.Write("src/original.sql", "DELETE FROM t;");
        dir.Write("src/to-delete.sql", "DROP TABLE d;");
        dir.Snapshot("base");
        dir.Git("switch", "-c", "change");
        dir.Git("mv", "src/original.sql", "src/new name.sql");
        dir.Git("rm", "src/to-delete.sql");
        dir.Write("outside.sql", "DROP TABLE x;");
        dir.Write("src/added.sql", "TRUNCATE TABLE x;");
        dir.Snapshot("change");
        var result = Run("check", "--since", "base", Path.Combine(dir.Root, "src"), "--format", "json");
        Assert.Equal(1, result.Exit);
        using var doc = JsonDocument.Parse(result.Output);
        var files = doc.RootElement.EnumerateArray()
            .Select(d => Path.GetFileName(Assert.IsType<string>(d.GetProperty("filePath").GetString()))).ToArray();
        Assert.Equal(["added.sql", "new name.sql"], files);
        Assert.Equal(0, Run("check", dir.Root, "--since", "HEAD").Exit);
        Assert.Equal(2, Run("check", dir.Root, "--since", "bad-ref").Exit);
    }

    [Fact]
    public void SinceFallsBackWhenHistoriesHaveNoMergeBase()
    {
        using var dir = new TestDirectory();
        dir.Git("init", "-b", "base");
        dir.Write("original.sql", "SELECT 1;");
        dir.Snapshot("base");
        dir.Git("switch", "--orphan", "other");
        dir.Write("new.sql", "DELETE FROM t;");
        dir.Snapshot("independent history");
        var result = Run("check", dir.Root, "--since", "base");
        Assert.Equal(1, result.Exit);
        Assert.Contains("EF010", result.Output);
    }
}
