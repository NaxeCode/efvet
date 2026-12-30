using EfVet.Core.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Diagnostic = EfVet.Core.Models.Diagnostic;

namespace EfVet.Core.Analyzers;

public static partial class EfMigrationAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(string path, string source, EfVetConfig? config = null)
    {
        config ??= new();
        var context = new AnalysisContext(path, source, config);
        var root = CSharpSyntaxTree.ParseText(context.Text, path: path).GetRoot();
        foreach (var trivia in root.DescendantTrivia())
            if (trivia.IsKind(SyntaxKind.SingleLineCommentTrivia))
                context.AddComment(trivia.SpanStart, trivia.ToString());

        SemanticModel? model = null;
        foreach (var type in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
        {
            var migration = type.BaseList?.Types.Select(b => TypeName(b.Type))
                .FirstOrDefault(name => name is "Migration" or "DbMigration");
            if (migration is null) continue;
            var methods = type.Members.OfType<MethodDeclarationSyntax>();
            var down = methods.FirstOrDefault(m => m.Identifier.ValueText == "Down");
            bool emptyDown = down?.ExpressionBody is null && !(down?.Body?.Statements.Count > 0);
            foreach (var method in methods)
                if (method.Identifier.ValueText is "Up" or "Down")
                    InspectMethod(method, migration == "DbMigration", emptyDown, context, config.Dialect, ref model);
        }
        return context.Diagnostics;
    }

    private static string? TypeName(TypeSyntax? type) => type switch
    {
        SimpleNameSyntax simple => simple.Identifier.ValueText,
        QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
        AliasQualifiedNameSyntax alias => alias.Name.Identifier.ValueText,
        PredefinedTypeSyntax predefined => predefined.Keyword.ValueText,
        NullableTypeSyntax nullable => TypeName(nullable.ElementType),
        _ => null
    };

    private static void InspectMethod(MethodDeclarationSyntax method, bool legacy, bool emptyDown,
        AnalysisContext context, SqlDialect dialect, ref SemanticModel? model)
    {
        context.Direction = method.Identifier.ValueText == "Up" ? Direction.Up : Direction.Down;
        var builder = method.ParameterList.Parameters.FirstOrDefault(p => TypeName(p.Type) == "MigrationBuilder");
        bool additive = false, destructive = false, schema = false;
        HashSet<(string Name, string? Schema, SyntaxNode Scope)>? created = null;
        foreach (var node in method.DescendantNodes())
        {
            if (node is IdentifierNameSyntax identifier && identifier.Identifier.ValueText == builder?.Identifier.ValueText)
            {
                ExpressionSyntax use = identifier;
                while (use.Parent is ParenthesizedExpressionSyntax or CastExpressionSyntax)
                    use = (ExpressionSyntax)use.Parent;
                if (use.Parent is EqualsValueClauseSyntax or ArgumentSyntax ||
                    use.Parent is AssignmentExpressionSyntax assignment && assignment.Right == use)
                    context.Report("EF000", use.SpanStart, message: "Builder alias or helper not checked.");
            }
            if (node is not InvocationExpressionSyntax call) continue;
            SimpleNameSyntax? member = call.Expression switch
            {
                MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax receiver } access
                    when receiver.Identifier.ValueText == builder?.Identifier.ValueText => access.Name,
                MemberAccessExpressionSyntax { Expression: ThisExpressionSyntax } access when legacy => access.Name,
                SimpleNameSyntax direct when legacy => direct,
                _ => null
            };
            if (member is null) continue;
            string name = member.Identifier.ValueText;
            var args = new Arguments(call.ArgumentList.Arguments);
            void Report(string id) => context.Report(id, call.SpanStart, call.Span.End - 1);
            switch (name)
            {
                case "DropColumn": destructive = true; Report("EF001"); break;
                case "DropTable": destructive = true; Report("EF002"); break;
                case "RenameColumn": destructive = true; Report("EF003"); break;
                case "RenameTable":
                    // SQLite has no schemas. Its provider emits SQL only for a name change.
                    if (dialect == SqlDialect.Sqlite && (args.Get("newName", 2) is null ||
                        args.Value("name", 0) is string from && args.Value("newName", 2) is string to && from == to))
                        continue;
                    destructive = true;
                    Report("EF004");
                    break;
                case "CreateTable":
                    additive = true;
                    if (context.Direction == Direction.Up && args.Table("name", 0, 2) is { } table &&
                        call.Parent is ExpressionStatementSyntax { Parent: BlockSyntax block })
                        (created ??= []).Add((table.Name, table.Schema, block));
                    break;
                case "AddColumn":
                    additive = true;
                    var defaultSql = args.Get("defaultValueSql", 9);
                    if (args.Value("nullable", 7) is false && args.Get("defaultValue", 8) is null &&
                        (defaultSql is null || defaultSql is LiteralExpressionSyntax literal &&
                         string.IsNullOrWhiteSpace(literal.Token.ValueText))) Report("EF005");
                    if (defaultSql is LiteralExpressionSyntax { Token.Value: string value } &&
                        SqlMigrationAnalyzer.HasVolatileDefault(value)) Report("EF009");
                    if (dialect is SqlDialect.Auto or SqlDialect.SqlServer && member is GenericNameSyntax generic &&
                        generic.TypeArgumentList.Arguments is [var column] && TypeName(column) is "string" or "String" &&
                        IsUnbounded(args, dialect)) Report("EF011");
                    break;
                case "AlterColumn":
                    if (args.Value("nullable", 7) is false && args.Value("oldNullable", 16) is true ||
                        args.Value("maxLength", 4) is int length && args.Value("oldMaxLength", 14) is int oldLength && length < oldLength ||
                        RiskyConversion(args, member, dialect)) Report("EF006");
                    break;
                case "CreateIndex":
                    if (created != null && args.Table("table", 1, 3) is { } target &&
                        call.Ancestors().OfType<BlockSyntax>().Any(b => created.Contains((target.Name, target.Schema, b)))) break;
                    if (!HasOnlineAnnotation(call, dialect)) Report("EF007");
                    break;
                case "AddForeignKey" or "AddCheckConstraint": Report("EF008"); break;
                case "DropPrimaryKey" or "DropUniqueConstraint": Report("EF012"); break;
                case "Sql":
                    if (args.Get("sql", 0) is { } expression && ResolveSql(expression, ref model) is string sql)
                        schema |= InspectSql(call, expression, sql, context, dialect);
                    else context.Report("EF000", call.SpanStart, call.Span.End - 1, message: "Dynamic SQL not checked.");
                    continue;
                case "AddPrimaryKey" or "AddUniqueConstraint" or "DropIndex" or "RenameIndex" or "DropForeignKey"
                    or "DropCheckConstraint" or "EnsureSchema" or "DropSchema" or "AlterTable" or "CreateSequence"
                    or "DropSequence" or "AlterSequence" or "RenameSequence" or "RestartSequence" or "AlterDatabase":
                    break;
                default: continue;
            }
            schema = true;
        }
        if (method.Identifier.ValueText != "Up") return;
        if (schema && emptyDown) context.Report("EF013", method.SpanStart);
        if (additive && destructive) context.Report("EF014", method.SpanStart);
    }

    private static bool RiskyConversion(Arguments args, SimpleNameSyntax member, SqlDialect dialect)
    {
        if (args.Value("type", 2) is string type && args.Value("oldType", 12) is string oldType)
            return !Compatible(oldType, type, dialect);
        return member is GenericNameSyntax { TypeArgumentList.Arguments: [var current] } &&
            args.Get("oldClrType", 11) is TypeOfExpressionSyntax previous &&
            TypeName(previous.Type) is string before && TypeName(current) is string after &&
            !Compatible(before, after, dialect);
    }

    private static bool Compatible(string before, string after, SqlDialect dialect)
    {
        if (before.Equals(after, StringComparison.OrdinalIgnoreCase)) return true;
        static string Normalize(string type) => type.Trim().ToLowerInvariant() switch
        {
            "short" or "int16" => "smallint",
            "integer" or "int32" => "int",
            "long" or "int64" => "bigint",
            "single" or "real" => "float",
            "double precision" => "double",
            var other => other
        };
        string from = Normalize(before), to = Normalize(after);
        if (from == to || (from, to) is ("smallint", "int" or "bigint") or ("int", "bigint") or ("float", "double"))
            return true;

        int open = from.IndexOf('(');
        if (open < 0 || !from.EndsWith(')')) return false;
        if (to == "text" && (dialect is SqlDialect.Auto or SqlDialect.Postgres && from[..open] == "character varying" ||
                             dialect == SqlDialect.Postgres && from[..open] == "varchar"))
            return int.TryParse(from.AsSpan(open + 1, from.Length - open - 2), out _);
        if (to.IndexOf('(') != open || !to.EndsWith(')') ||
            from[..open] is not ("nvarchar" or "varchar" or "character varying" or "varbinary") ||
            !from.AsSpan(0, open).SequenceEqual(to.AsSpan(0, open))) return false;
        var size = to.AsSpan(open + 1, to.Length - open - 2).Trim();
        return int.TryParse(from.AsSpan(open + 1, from.Length - open - 2), out int oldSize) &&
            (size.SequenceEqual("max") || int.TryParse(size, out int newSize) && newSize >= oldSize);
    }

    private static bool IsUnbounded(Arguments args, SqlDialect dialect)
    {
        if (args.Value("type", 2) is string type)
        {
            if (dialect == SqlDialect.Auto && type.Trim().Equals("text", StringComparison.OrdinalIgnoreCase)) return false;
            int open = type.IndexOf('('), close = type.IndexOf(')');
            if (open > 0 && close > open)
            {
                var size = type.AsSpan(open + 1, close - open - 1).Trim();
                if (int.TryParse(size, out _)) return false;
                if (size.Equals("max", StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        return args.Get("maxLength", 4) is null;
    }

    private static bool HasOnlineAnnotation(InvocationExpressionSyntax call, SqlDialect dialect)
    {
        while (call.Parent is MemberAccessExpressionSyntax
            {
                Name.Identifier.ValueText: "Annotation",
                Parent: InvocationExpressionSyntax annotation
            })
        {
            var args = new Arguments(annotation.ArgumentList.Arguments);
            if (args.Value("value", 1) is true && args.Value("name", 0) is string key &&
                (key == "SqlServer:Online" && dialect is SqlDialect.Auto or SqlDialect.SqlServer ||
                 key == "Npgsql:CreatedConcurrently" && dialect is SqlDialect.Auto or SqlDialect.Postgres)) return true;
            call = annotation;
        }
        return false;
    }

    // Positions follow MigrationBuilder.AddColumn<T> and AlterColumn<T> in EF Core 10.
    private readonly struct Arguments(SeparatedSyntaxList<ArgumentSyntax> arguments)
    {
        public ExpressionSyntax? Get(string name, int position)
        {
            foreach (var argument in arguments)
                if (argument.NameColon?.Name.Identifier.ValueText == name) return NonNull(argument.Expression);
            return position < arguments.Count && arguments[position].NameColon is null
                ? NonNull(arguments[position].Expression) : null;
        }

        private static ExpressionSyntax? NonNull(ExpressionSyntax expression) =>
            expression.IsKind(SyntaxKind.NullLiteralExpression) ? null : expression;

        public object? Value(string name, int position) => (Get(name, position) as LiteralExpressionSyntax)?.Token.Value;

        public (string Name, string? Schema)? Table(string name, int position, int schemaPosition)
        {
            if (Value(name, position) is not string table) return null;
            return Get("schema", schemaPosition) switch
            {
                null => (table, null),
                LiteralExpressionSyntax { Token.Value: string schema } => (table, schema),
                _ => null
            };
        }
    }
}
