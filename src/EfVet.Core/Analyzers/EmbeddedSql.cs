using EfVet.Core.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace EfVet.Core.Analyzers;

public static partial class EfMigrationAnalyzer
{
    private static readonly Lazy<MetadataReference> CoreLibrary = new(() =>
        MetadataReference.CreateFromFile(typeof(string).Assembly.Location));

    private static string? ResolveSql(ExpressionSyntax expression, ref SemanticModel? model)
    {
        if (expression is LiteralExpressionSyntax literal) return literal.Token.Value as string;
        if (expression is InterpolatedStringExpressionSyntax or InvocationExpressionSyntax) return null;

        // Bind only files that reference a script. Roslyn handles lexical scope and constant folding.
        var tree = expression.SyntaxTree;
        model ??= CSharpCompilation.Create("Migration", [tree], [CoreLibrary.Value]).GetSemanticModel(tree);
        if (model.GetConstantValue(expression) is { HasValue: true, Value: string sql }) return sql;
        if (model.GetSymbolInfo(expression).Symbol is IFieldSymbol
            { IsStatic: true, IsReadOnly: true, Type.SpecialType: SpecialType.System_String } field &&
            field.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is VariableDeclaratorSyntax
            { Initializer.Value: var initializer } &&
            model.GetConstantValue(initializer) is { HasValue: true, Value: string script }) return script;
        return null;
    }

    private static bool InspectSql(InvocationExpressionSyntax call, ExpressionSyntax expression, string sql,
        AnalysisContext context, SqlDialect dialect)
    {
        var decoded = SourceText.From(sql);
        var ignores = new SuppressionParser(decoded);
        return SqlMigrationAnalyzer.Scan(sql, dialect, ignores.AddComment, (id, offset, start, end) =>
        {
            if (ignores.Ignores(id, decoded.Lines.IndexOf(start), decoded.Lines.IndexOf(end))) return;
            int location = expression is LiteralExpressionSyntax literal
                ? SourceOffset(literal.Token, context.Text, decoded, offset) : expression.SpanStart;
            context.Report(id, location, call.Span.End - 1, call.SpanStart);
        }, migrationTransaction: new Arguments(call.ArgumentList.Arguments).Value("suppressTransaction", 1) is not true);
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
