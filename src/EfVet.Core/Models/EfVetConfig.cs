namespace EfVet.Core.Models;

public sealed record EfVetConfig
{
    public SqlDialect Dialect { get; init; } = SqlDialect.Auto;
    public Severity FailOn { get; init; } = Severity.Error;
    public bool IncludeDown { get; init; }
    public IReadOnlyList<string> Exclude { get; init; } = [];
    public IReadOnlyDictionary<string, Severity> Rules { get; init; } = new Dictionary<string, Severity>();
    public string BaseDirectory { get; init; } = Directory.GetCurrentDirectory();
}
