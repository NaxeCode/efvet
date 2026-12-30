using System.Text.Json;
using EfVet.Core.Models;
using EfVet.Core.Rules;

namespace EfVet.Core.Formatting;

public static class SarifFormatter
{
    private static string Level(Severity severity) => severity switch
    {
        Severity.Error => "error",
        Severity.Warning => "warning",
        _ => "note"
    };

    public static void Write(TextWriter output, IReadOnlyList<Diagnostic> diagnostics)
    {
        var driver = new
        {
            name = "efvet",
            informationUri = "https://github.com/NaxeCode/efvet",
            rules = RuleCatalog.All.Select(rule => new
            {
                id = rule.Id,
                shortDescription = new { text = rule.Title },
                fullDescription = new { text = rule.Description },
                defaultConfiguration = new { level = Level(rule.DefaultSeverity) },
                help = new { text = rule.Remediation }
            })
        };
        var results = diagnostics.Select(item => new
        {
            ruleId = item.RuleId,
            level = Level(item.Severity),
            properties = new { item.Direction },
            message = new { text = $"[{item.Direction}] {item.Message} {item.Suggestion}" },
            locations = new[]
            {
                new
                {
                    physicalLocation = new
                    {
                        artifactLocation = new { uri = string.Join('/', item.FilePath.Split('/').Select(Uri.EscapeDataString)) },
                        region = new { startLine = item.Line, startColumn = item.Column }
                    }
                }
            }
        });
        var log = new Dictionary<string, object>
        {
            ["$schema"] = "https://json.schemastore.org/sarif-2.1.0.json",
            ["version"] = "2.1.0",
            ["runs"] = new[] { new { tool = new { driver }, columnKind = "utf16CodeUnits", results } }
        };
        output.WriteLine(JsonSerializer.Serialize(log, JsonFormatter.Options));
    }
}
