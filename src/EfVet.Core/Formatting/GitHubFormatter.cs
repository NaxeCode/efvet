using EfVet.Core.Models;

namespace EfVet.Core.Formatting;

public static class GitHubFormatter
{
    public static void Write(TextWriter output, IReadOnlyList<Diagnostic> diagnostics)
    {
        foreach (var item in diagnostics)
        {
            string level = item.Severity switch
            {
                Severity.Error => "error",
                Severity.Warning => "warning",
                _ => "notice"
            };
            string path = Escape(item.FilePath).Replace(":", "%3A").Replace(",", "%2C");
            output.WriteLine($"::{level} file={path},line={item.Line},col={item.Column},title={item.RuleId} [{item.Direction}]::{Escape(item.Message)} {Escape(item.Suggestion)}");
        }
    }

    private static string Escape(string value) => value.Replace("%", "%25").Replace("\r", "%0D").Replace("\n", "%0A");
}
