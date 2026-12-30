using Microsoft.CodeAnalysis.Text;

namespace EfVet.Core.Analyzers;

internal sealed class SuppressionParser(SourceText source)
{
    private readonly Dictionary<int, (bool Standalone, string[] Rules)> comments = [];

    public void AddComment(int offset, string text)
    {
        var line = source.Lines.GetLineFromPosition(offset);
        var standalone = source.ToString(TextSpan.FromBounds(line.Start, offset)).AsSpan().IsWhiteSpace();
        const string marker = "efvet-ignore";
        var body = text.AsSpan(2).TrimStart();
        string[] ids = [];
        if (body.StartsWith(marker, StringComparison.OrdinalIgnoreCase) &&
            body.Length > marker.Length && char.IsWhiteSpace(body[marker.Length]))
        {
            var rules = body[marker.Length..];
            int colon = rules.IndexOf(':');
            ids = (colon < 0 ? rules : rules[..colon]).ToString()
                .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        }
        comments[line.LineNumber] = (standalone, ids);
    }

    public bool Ignores(string ruleId, int line, int endLine)
    {
        if (comments.Count == 0) return false;
        for (int i = line; i <= endLine; i++)
            if (comments.TryGetValue(i, out var current) && current.Rules.Contains(ruleId, StringComparer.OrdinalIgnoreCase))
                return true;

        while (comments.TryGetValue(--line, out var previous) && previous.Standalone)
            if (previous.Rules.Contains(ruleId, StringComparer.OrdinalIgnoreCase)) return true;
        return false;
    }
}
