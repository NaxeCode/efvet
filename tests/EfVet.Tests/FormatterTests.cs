using System.Text.Json;
using EfVet.Core.Formatting;
using EfVet.Core.Models;
using Xunit;

namespace EfVet.Tests;

public class FormatterTests
{
    private static readonly Diagnostic Finding = new("EF011", Severity.Info, "src/A #1.cs", 8, 12,
        "Unbounded column", "Set maxLength", "b.AddColumn<string>()", Direction.Up);

    [Fact]
    public void SarifConnectsResultToDeclaredRuleAndEncodedLocation()
    {
        var output = new StringWriter();
        SarifFormatter.Write(output, [Finding]);
        using var document = JsonDocument.Parse(output.ToString());
        Assert.Equal("2.1.0", document.RootElement.GetProperty("version").GetString());
        var run = document.RootElement.GetProperty("runs")[0];
        var result = run.GetProperty("results")[0];
        var rules = run.GetProperty("tool").GetProperty("driver").GetProperty("rules");
        Assert.Contains(rules.EnumerateArray(), r => r.GetProperty("id").GetString() == result.GetProperty("ruleId").GetString());
        Assert.Equal("note", result.GetProperty("level").GetString());
        Assert.Equal("Up", result.GetProperty("properties").GetProperty("direction").GetString());
        var location = result.GetProperty("locations")[0].GetProperty("physicalLocation");
        Assert.Equal("src/A%20%231.cs", location.GetProperty("artifactLocation").GetProperty("uri").GetString());
        Assert.Equal(8, location.GetProperty("region").GetProperty("startLine").GetInt32());
        Assert.Equal(12, location.GetProperty("region").GetProperty("startColumn").GetInt32());
    }

    [Fact]
    public void GithubEscapesCommandPropertiesAndNewlines()
    {
        var output = new StringWriter();
        GitHubFormatter.Write(output, [Finding with { FilePath = "a,b:c%\n.cs", Message = "one\r\ntwo" }]);
        Assert.Equal("::notice file=a%2Cb%3Ac%25%0A.cs,line=8,col=12,title=EF011 [Up]::one%0D%0Atwo Set maxLength",
            output.ToString().TrimEnd());
    }

    [Fact]
    public void JsonKeepsSourceContextAndNamedSeverity()
    {
        var output = new StringWriter();
        JsonFormatter.Write(output, [Finding]);
        using var document = JsonDocument.Parse(output.ToString());
        var result = document.RootElement[0];
        Assert.Equal("info", result.GetProperty("severity").GetString());
        Assert.Equal(Finding.Snippet, result.GetProperty("snippet").GetString());
        Assert.Equal(Finding.Suggestion, result.GetProperty("suggestion").GetString());
    }

    [Fact]
    public void TextIncludesPositionHintAndCounts()
    {
        var output = new StringWriter();
        TextFormatter.Write(output, [Finding, Finding with { Severity = Severity.Warning }]);
        Assert.Contains("src/A #1.cs(8,12): info EF011 [Up]: Unbounded column", output.ToString());
        Assert.Contains("hint: Set maxLength", output.ToString());
        Assert.Contains("0 error(s), 1 warning(s), 1 info", output.ToString());
    }
}
