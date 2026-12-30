namespace EfVet.Core.Models;

public enum Severity { Info, Warning, Error, Off }
public enum Direction { Up, Down, Sql }

public sealed record Diagnostic(
    string RuleId, Severity Severity, string FilePath, int Line, int Column,
    string Message, string Suggestion, string Snippet, Direction Direction);
