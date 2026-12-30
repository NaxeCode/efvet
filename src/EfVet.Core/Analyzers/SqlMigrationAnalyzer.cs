using System.Runtime.InteropServices;
using EfVet.Core.Models;
using Tokens = System.ReadOnlySpan<EfVet.Core.Analyzers.SqlToken>;

namespace EfVet.Core.Analyzers;

public static class SqlMigrationAnalyzer
{
    public static IReadOnlyList<Diagnostic> Analyze(string path, string source, EfVetConfig? config = null)
    {
        config ??= new();
        var context = new AnalysisContext(path, source, config);
        Scan(source, config.Dialect, context.AddComment,
            (id, offset, start, end) => context.Report(id, offset, end, start));
        return context.Diagnostics;
    }

    internal delegate void Report(string id, int offset, int start, int end);

    internal static bool Scan(string sql, SqlDialect dialect, Action<int, string> comment, Report report,
        bool migrationTransaction = false)
    {
        Tokens tokens = CollectionsMarshal.AsSpan(SqlLexer.Tokenize(sql, comment));
        bool schema = false;
        HashSet<string>? temporaryTables = null;
        while (!tokens.IsEmpty)
        {
            int length = StatementLength(tokens);
            var statement = tokens[..length];
            tokens = tokens[length..];
            int start = statement[0].Offset, end = statement[^1].Offset;
            void Emit(string rule) => report(rule, start, start, end);
            switch (statement[0].Text)
            {
                case "DROP":
                    schema = true;
                    if (temporaryTables is { Count: > 0 } && At(statement, 1) == "TABLE")
                    {
                        int name = At(statement, 2) == "IF" && At(statement, 3) == "EXISTS" ? 4 : 2;
                        if (Find(statement, ",") >= 0 || At(statement, name) is "TEMP" or "PG_TEMP")
                            temporaryTables.Clear();
                        else if (At(statement, name) is string table && At(statement, name + 1) != "." &&
                                 temporaryTables.Remove(table) && At(statement, name + 1) is null or ";")
                            break;
                    }
                    if (At(statement, 1) == "TABLE") Emit("EF002");
                    if (At(statement, 1) is "TABLE" or "DATABASE" or "COLUMN") Emit("EF010");
                    if (DropsKey(statement)) Emit("EF012");
                    break;
                case "ALTER" when At(statement, 1) == "TABLE":
                    schema = true;
                    if (temporaryTables != null && Find(statement, "RENAME") >= 0) temporaryTables.Clear();
                    InspectAlter(statement, dialect, report);
                    break;
                case "CREATE":
                    schema = true;
                    if (At(statement, 1) is "TEMP" or "TEMPORARY" && At(statement, 2) == "TABLE" &&
                        At(statement, 3) is string nameToken && At(statement, 4) is "(" or "AS")
                        (temporaryTables ??= []).Add(nameToken);
                    int index = At(statement, 1) == "UNIQUE" ? 2 : 1;
                    if (At(statement, index) is "CLUSTERED" or "NONCLUSTERED") index++;
                    if (At(statement, index) != "INDEX") break;
                    if (dialect is SqlDialect.Auto or SqlDialect.Postgres && At(statement, index + 1) == "CONCURRENTLY")
                    {
                        if (migrationTransaction) Emit("EF015");
                    }
                    else if (dialect is SqlDialect.Postgres or SqlDialect.Sqlite || !Contains(statement, "ONLINE", "=", "ON")) Emit("EF007");
                    break;
                case "ROLLBACK" or "COMMIT" or "END" or "ABORT" or "DISCARD":
                    temporaryTables?.Clear();
                    break;
                case "TRUNCATE": Emit("EF010"); break;
                case "DELETE" when At(statement, 1) == "FROM":
                case "UPDATE" when Find(statement, "SET") >= 0:
                    if (Find(statement, "WHERE") < 0) Emit("EF010");
                    break;
                case "SP_RENAME":
                case "EXEC" or "EXECUTE" when Find(statement, "SP_RENAME") >= 0:
                    schema = true;
                    Emit("EF003");
                    break;
            }
        }
        return schema;
    }

    // Keep ALTER TABLE clauses and subqueries together, including in T-SQL batches
    // where the next command can begin without a terminating semicolon.
    private static int StatementLength(Tokens tokens)
    {
        int depth = 0;
        for (int i = 0; i < tokens.Length; i++)
        {
            string word = tokens[i].Text;
            if (word == "(") depth++;
            if (word == ")" && depth > 0) depth--;
            if (depth != 0) continue;
            if (word == ";") return i + 1;
            if (i == 0) continue;
            if (word == "UPDATE" && tokens[i - 1].Text == "DO" && At(tokens, i + 1) == "SET" &&
                Contains(tokens[..i], "ON", "CONFLICT")) continue;
            if (word is "GO" or "CREATE" or "TRUNCATE" or "EXEC" or "EXECUTE" or "INSERT" or "SELECT" ||
                word == "ALTER" && At(tokens, i + 1) == "TABLE" ||
                word == "DROP" && (At(tokens, i + 1) is "TABLE" or "DATABASE" || tokens[0].Text != "ALTER") ||
                word is "UPDATE" or "DELETE" && tokens[i - 1].Text is not ("ON" or "FOR")) return i;
        }
        return tokens.Length;
    }

    private static void InspectAlter(Tokens statement, SqlDialect dialect, Report report)
    {
        int first = 2;
        if (At(statement, first) == "IF" && At(statement, first + 1) == "EXISTS") first += 2;
        if (At(statement, first) == "ONLY") first++;
        first++;
        while (At(statement, first) == ".") first += 2;
        while (first < statement.Length)
        {
            var remaining = statement[first..];
            int comma = Find(remaining, ",");
            var action = comma < 0 ? remaining : remaining[..comma];
            if (!action.IsEmpty)
                InspectAction(action, dialect, statement[first - 1].Text != "," ? statement[0].Offset : action[0].Offset, report);
            if (comma < 0) break;
            first += comma + 1;
        }
    }

    private static void InspectAction(Tokens action, SqlDialect dialect, int start, Report report)
    {
        bool noCheck = At(action, 0) == "WITH" && At(action, 1) == "NOCHECK";
        if (At(action, 0) == "WITH" && action.Length > 2) action = action[2..];
        int offset = action[0].Offset, end = action[^1].Offset;
        void Emit(string id) => report(id, offset, start, end);
        switch (action[0].Text)
        {
            case "DROP" when At(action, 1) == "COLUMN": Emit("EF001"); Emit("EF010"); break;
            case "DROP" when DropsKey(action): Emit("EF012"); break;
            case "RENAME" when At(action, 1) == "COLUMN": Emit("EF003"); break;
            case "RENAME" when At(action, 1) == "TO": Emit("EF004"); break;
            case "ALTER" when At(action, 1) == "COLUMN":
                if (At(action, 3) == "TYPE" || Contains(action, "SET", "NOT", "NULL") || Contains(action, "SET", "DATA", "TYPE") ||
                    dialect is SqlDialect.Auto or SqlDialect.SqlServer && At(action, 3) is not (null or "SET" or "DROP" or ";")) Emit("EF006");
                break;
            case "ADD":
                if ((Contains(action, "FOREIGN", "KEY") || Find(action, "CHECK") >= 0) &&
                    !(dialect is SqlDialect.Auto or SqlDialect.SqlServer && noCheck) &&
                    !(dialect is SqlDialect.Auto or SqlDialect.Postgres && Contains(action, "NOT", "VALID"))) Emit("EF008");
                int defaultIndex = Find(action, "DEFAULT");
                if (defaultIndex < 0 && Contains(action, "NOT", "NULL")) Emit("EF005");
                if (defaultIndex >= 0 && Volatile(action[(defaultIndex + 1)..])) Emit("EF009");
                if (dialect is SqlDialect.Auto or SqlDialect.SqlServer && (Contains(action, "VARCHAR", "(", "MAX") ||
                    Contains(action, "NVARCHAR", "(", "MAX"))) Emit("EF011");
                break;
        }
    }

    private static bool DropsKey(Tokens tokens)
    {
        if (At(tokens, 1) == "PRIMARY" && At(tokens, 2) == "KEY") return true;
        if (At(tokens, 1) != "CONSTRAINT") return false;
        int name = At(tokens, 2) == "IF" && At(tokens, 3) == "EXISTS" ? 4 : 2;
        return At(tokens, name)?.TrimStart('[', '"', '`').StartsWith("PK_", StringComparison.OrdinalIgnoreCase) == true;
    }

    internal static bool HasVolatileDefault(string expression) =>
        Volatile(CollectionsMarshal.AsSpan(SqlLexer.Tokenize(expression)));

    private static bool Volatile(Tokens tokens)
    {
        for (int i = 0; i < tokens.Length; i++)
        {
            if (tokens[i].Text == "CURRENT_TIMESTAMP") return true;
            if (At(tokens, i + 1) == "(" && tokens[i].Text is "NEWID" or "NEWSEQUENTIALID" or "GETDATE"
                or "GETUTCDATE" or "SYSDATETIME" or "NOW" or "GEN_RANDOM_UUID" or "RANDOM" or "CLOCK_TIMESTAMP") return true;
        }
        return false;
    }

    private static string? At(Tokens tokens, int i) => i < tokens.Length ? tokens[i].Text : null;

    private static bool Contains(Tokens tokens, string a, string b, string? c = null)
    {
        for (int i = 0; i + 1 < tokens.Length; i++)
            if (tokens[i].Text == a && tokens[i + 1].Text == b && (c == null || At(tokens, i + 2) == c)) return true;
        return false;
    }

    private static int Find(Tokens tokens, string word)
    {
        int depth = 0;
        for (int i = 0; i < tokens.Length; i++)
        {
            if (tokens[i].Text == "(") depth++;
            else if (tokens[i].Text == ")") depth--;
            else if (depth == 0 && tokens[i].Text == word) return i;
        }
        return -1;
    }
}
