using EfVet.Core.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace EfVet.Core.Analyzers;

public static partial class EfMigrationAnalyzer
{
    static partial void InspectSql(InvocationExpressionSyntax call, LiteralExpressionSyntax literal,
        bool isDefault, AnalysisContext context, SqlDialect dialect, ref bool schema)
    {
        if (!literal.IsKind(SyntaxKind.StringLiteralExpression)) return;
        var token = literal.Token;
        string sql = token.ValueText;
        if (isDefault)
        {
            if (SqlMigrationAnalyzer.HasVolatileDefault(sql)) context.Report("EF009", call.SpanStart, call.Span.End - 1);
            return;
        }

        var decoded = SourceText.From(sql);
        var ignores = new SuppressionParser(decoded);
        schema |= SqlMigrationAnalyzer.Scan(sql, dialect, ignores.AddComment, (id, offset, start, end) =>
        {
            if (ignores.Ignores(id, decoded.Lines.IndexOf(start), decoded.Lines.IndexOf(end))) return;
            int location = SourceOffset(token, context.Text, decoded, offset);
            context.Report(id, location, call.Span.End - 1, call.SpanStart);
        });
    }

    private static int SourceOffset(SyntaxToken token, SourceText source, SourceText decoded, int offset)
    {
        if (token.IsKind(SyntaxKind.MultiLineRawStringLiteralToken))
        {
            // Roslyn strips the closing delimiter's indent and both outer line breaks.
            var line = decoded.Lines.GetLineFromPosition(offset);
            int index = source.Lines.IndexOf(token.SpanStart) + 1 + line.LineNumber;
            if (index >= source.Lines.Count) return token.SpanStart;
            var original = source.Lines[index];
            return original.End - (line.End - offset);
        }
        string text = token.Text;
        if (token.IsKind(SyntaxKind.SingleLineRawStringLiteralToken))
            return token.SpanStart + (text.Length - decoded.Length) / 2 + offset;

        bool verbatim = text.StartsWith("@\"", StringComparison.Ordinal);
        int pos = verbatim ? 2 : 1;
        for (int i = 0; i < offset && pos < text.Length; i++)
        {
            char ch = text[pos++];
            if (verbatim && ch == '"') pos++;
            if (verbatim || ch != '\\' || pos == text.Length) continue;
            char escape = text[pos++];
            if (escape == 'u') pos += 4;
            if (escape == 'U')
            {
                if (char.IsHighSurrogate(decoded[i])) i++;
                pos += 8;
            }
            if (escape == 'x')
                for (int j = 0; j < 4 && pos < text.Length && char.IsAsciiHexDigit(text[pos]); j++) pos++;
        }
        return token.SpanStart + Math.Min(pos, text.Length);
    }
}
