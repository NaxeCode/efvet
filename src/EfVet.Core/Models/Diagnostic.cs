namespace EfVet.Core.Models;

public enum Severity { Info, Warning, Error, Off }

public sealed record Diagnostic(
    string RuleId, Severity Severity, string FilePath, int Line, int Column,
    string Message, string Suggestion, string Snippet);
