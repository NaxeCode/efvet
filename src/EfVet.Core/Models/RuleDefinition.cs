namespace EfVet.Core.Models;

public sealed record RuleDefinition(
    string Id, string Title, Severity DefaultSeverity, string Description, string Remediation);
