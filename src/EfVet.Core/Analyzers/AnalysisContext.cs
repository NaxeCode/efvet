using EfVet.Core.Models;
using EfVet.Core.Rules;
using Microsoft.CodeAnalysis.Text;

namespace EfVet.Core.Analyzers;

internal sealed class AnalysisContext
{
    private readonly string path;
    private readonly EfVetConfig config;
    private readonly SuppressionParser suppressions;
    private readonly List<Diagnostic> diagnostics = [];

    public SourceText Text { get; }
    public Direction Direction { get; set; } = Direction.Sql;
    public IReadOnlyList<Diagnostic> Diagnostics => diagnostics;

    public AnalysisContext(string path, string source, EfVetConfig config)
    {
        this.path = path;
        this.config = config;
        Text = SourceText.From(source);
        suppressions = new(Text);
    }

    public void AddComment(int offset, string text) => suppressions.AddComment(offset, text);

    public void Report(string ruleId, int offset, int? endOffset = null, int? startOffset = null, string? message = null)
    {
        var rule = RuleCatalog.Find(ruleId) ?? throw new ArgumentException("Unknown rule", nameof(ruleId));
        var severity = config.Rules.GetValueOrDefault(rule.Id, rule.DefaultSeverity);
        if (severity == Severity.Off) return;
        if (Direction == Direction.Down && !config.IncludeDown) severity = Severity.Info;
        var line = Text.Lines.GetLineFromPosition(offset);
        int endLine = endOffset is int end ? Text.Lines.IndexOf(end) : line.LineNumber;
        int startLine = startOffset is int start ? Text.Lines.IndexOf(start) : line.LineNumber;
        if (suppressions.Ignores(rule.Id, startLine, endLine)) return;
        diagnostics.Add(new(rule.Id, severity, path, line.LineNumber + 1, offset - line.Start + 1,
            message ?? rule.Description, rule.Remediation, line.ToString().Trim(), Direction));
    }
}
