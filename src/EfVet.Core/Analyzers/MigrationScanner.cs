using System.Text.RegularExpressions;
using EfVet.Core.Models;

namespace EfVet.Core.Analyzers;

public static class MigrationScanner
{
    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase) { ".git", "bin", "obj" };

    public static IReadOnlyList<Diagnostic> Scan(string target, EfVetConfig config, IReadOnlySet<string>? changed = null)
    {
        string root = Path.GetFullPath(target);
        bool file = File.Exists(root);
        if (!file && !Directory.Exists(root)) throw new DirectoryNotFoundException($"Path not found: {target}");
        if (file && !Supported(root)) throw new ArgumentException("Expected a .cs or .sql file.");

        var excludes = config.Exclude.Select(Glob).ToArray();
        bool Excluded(string path) => excludes.Length > 0 &&
            excludes.Any(pattern => pattern.IsMatch(Path.GetRelativePath(config.BaseDirectory, path).Replace('\\', '/')));

        IEnumerable<string> Walk(string directory)
        {
            foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                if (entry is DirectoryInfo)
                {
                    if (Skipped.Contains(entry.Name) || Excluded(entry.FullName + Path.DirectorySeparatorChar)) continue;
                    foreach (string nested in Walk(entry.FullName)) yield return nested;
                }
                else if (Supported(entry.Name)) yield return entry.FullName;
            }
        }

        var findings = new List<Diagnostic>();
        IEnumerable<string> files = file ? [root] : Walk(root);
        foreach (string path in files)
        {
            if (changed != null && !changed.Contains(path)) continue;
            string name = Path.GetFileName(path);
            if (name.EndsWith(".Designer.cs", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith("ModelSnapshot.cs", StringComparison.OrdinalIgnoreCase) || Excluded(path)) continue;
            string display = Path.GetRelativePath(Directory.GetCurrentDirectory(), path).Replace('\\', '/');
            string source = File.ReadAllText(path);
            findings.AddRange(path.EndsWith(".sql", StringComparison.OrdinalIgnoreCase)
                ? SqlMigrationAnalyzer.Analyze(display, source, config)
                : EfMigrationAnalyzer.Analyze(display, source, config));
        }
        findings.Sort((a, b) =>
        {
            int result = string.CompareOrdinal(a.FilePath, b.FilePath);
            if (result == 0) result = a.Line.CompareTo(b.Line);
            if (result == 0) result = a.Column.CompareTo(b.Column);
            return result != 0 ? result : string.CompareOrdinal(a.RuleId, b.RuleId);
        });
        return findings;
    }

    private static bool Supported(string path) => path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".sql", StringComparison.OrdinalIgnoreCase);

    private static Regex Glob(string pattern)
    {
        string escaped = Regex.Escape(pattern.Replace('\\', '/').TrimStart('/'))
            .Replace(@"\*\*/", "(?:.*/)?").Replace(@"\*\*", ".*")
            .Replace(@"\*", "[^/]*").Replace(@"\?", "[^/]");
        return new(@"\A" + escaped + @"\z", RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);
    }
}
