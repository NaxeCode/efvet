using EfVet.Core.Models;

namespace EfVet.Core.Formatting;

public static class TextFormatter
{
    public static void Write(TextWriter output, IReadOnlyList<Diagnostic> diagnostics)
    {
        int errors = 0, warnings = 0, info = 0;
        foreach (var item in diagnostics)
        {
            switch (item.Severity)
            {
                case Severity.Error: errors++; break;
                case Severity.Warning: warnings++; break;
                case Severity.Info: info++; break;
            }
            output.WriteLine($"{item.FilePath}({item.Line},{item.Column}): {item.Severity.ToString().ToLowerInvariant()} {item.RuleId} [{item.Direction}]: {item.Message}");
            output.WriteLine($"  hint: {item.Suggestion}");
        }
        output.WriteLine($"{errors} error(s), {warnings} warning(s), {info} info");
    }
}
