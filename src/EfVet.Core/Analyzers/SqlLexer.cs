namespace EfVet.Core.Analyzers;

internal readonly record struct SqlToken(string Text, int Offset);

internal static class SqlLexer
{
    // Fold bare words only. Quoted names keep their delimiters; strings remain opaque.
    public static List<SqlToken> Tokenize(string sql, Action<int, string>? comment = null)
    {
        var tokens = new List<SqlToken>();
        int i = 0;
        while (i < sql.Length)
        {
            int start = i;
            char c = sql[i++];
            if (char.IsWhiteSpace(c)) continue;
            if (c == '-' && i < sql.Length && sql[i] == '-')
            {
                while (i < sql.Length && sql[i] is not ('\r' or '\n')) i++;
                comment?.Invoke(start, sql[start..i]);
                continue;
            }
            if (c == '/' && i < sql.Length && sql[i] == '*')
            {
                i++;
                int depth = 1;
                while (i < sql.Length && depth > 0)
                {
                    char current = sql[i++];
                    if (i == sql.Length) break;
                    if (current == '/' && sql[i] == '*') { i++; depth++; }
                    else if (current == '*' && sql[i] == '/') { i++; depth--; }
                }
                continue;
            }
            if (c is '\'' or '"' or '[' or '`')
            {
                char end = c == '[' ? ']' : c;
                bool escaped = c == '\'' && start > 0 && sql[start - 1] is 'e' or 'E' &&
                    (start == 1 || !char.IsLetterOrDigit(sql[start - 2]));
                while (i < sql.Length)
                {
                    char next = sql[i++];
                    if (escaped && next == '\\' && i < sql.Length) { i++; continue; }
                    if (next != end) continue;
                    if (i == sql.Length || sql[i] != end) break;
                    i++;
                }
                tokens.Add(new(c == '\'' ? "''" : sql[start..i], start));
                continue;
            }
            if (c == '$')
            {
                int tag = i;
                while (tag < sql.Length && (char.IsLetterOrDigit(sql[tag]) || sql[tag] == '_')) tag++;
                if (tag < sql.Length && sql[tag] == '$')
                {
                    string delimiter = sql[start..(tag + 1)];
                    int end = sql.IndexOf(delimiter, tag + 1, StringComparison.Ordinal);
                    i = end < 0 ? sql.Length : end + delimiter.Length;
                    tokens.Add(new("''", start));
                    continue;
                }
            }
            if (char.IsLetterOrDigit(c) || c is '_' or '#')
            {
                while (i < sql.Length && (char.IsLetterOrDigit(sql[i]) || sql[i] is '_' or '#' or '$')) i++;
                tokens.Add(new(sql[start..i].ToUpperInvariant(), start));
            }
            else tokens.Add(new(c.ToString(), start));
        }
        return tokens;
    }
}
