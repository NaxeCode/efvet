using System.Text.Json;
using System.Text.Json.Serialization;
using EfVet.Core.Models;
using EfVet.Core.Rules;

namespace EfVet.Core.Config;

public static class ConfigLoader
{
    private sealed record Settings(string? Dialect, string? FailOn, string[]? Exclude, Dictionary<string, string>? Rules);

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false
    };

    public static EfVetConfig Load(string target, string? configPath = null)
    {
        string root = Path.GetFullPath(target);
        if (File.Exists(root)) root = Path.GetDirectoryName(root)!;
        if (configPath is null)
        {
            for (var dir = new DirectoryInfo(root); dir != null; dir = dir.Parent)
            {
                string candidate = Path.Combine(dir.FullName, ".efvet.json");
                if (!File.Exists(candidate)) continue;
                configPath = candidate;
                break;
            }
        }
        if (configPath is null) return new() { BaseDirectory = root };

        try
        {
            var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(configPath), Options)
                ?? throw new JsonException("Expected a configuration object.");
            var rules = new Dictionary<string, Severity>(StringComparer.OrdinalIgnoreCase);
            foreach (var (id, level) in settings.Rules ?? [])
            {
                var rule = RuleCatalog.Find(id) ?? throw new ArgumentException($"Unknown rule '{id}'.");
                rules.Add(rule.Id, ParseSeverity(level));
            }
            if (settings.Exclude?.Any(string.IsNullOrWhiteSpace) == true)
                throw new ArgumentException("Exclude patterns must be nonempty strings.");
            return new()
            {
                BaseDirectory = Path.GetDirectoryName(Path.GetFullPath(configPath))!,
                Dialect = ParseDialect(settings.Dialect ?? "auto"),
                FailOn = ParseSeverity(settings.FailOn ?? "error"),
                Exclude = settings.Exclude ?? [],
                Rules = rules
            };
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            throw new InvalidDataException($"{configPath}: {ex.Message}", ex);
        }
    }

    public static SqlDialect ParseDialect(string value) => value.ToLowerInvariant() switch
    {
        "auto" => SqlDialect.Auto,
        "postgres" => SqlDialect.Postgres,
        "sqlserver" => SqlDialect.SqlServer,
        "sqlite" => SqlDialect.Sqlite,
        _ => throw new ArgumentException($"Unknown SQL dialect '{value}'. Use auto, sqlserver, postgres or sqlite.")
    };

    public static Severity ParseSeverity(string value) => value?.ToLowerInvariant() switch
    {
        "error" => Severity.Error,
        "warning" => Severity.Warning,
        "info" => Severity.Info,
        "off" or "none" => Severity.Off,
        _ => throw new ArgumentException($"Unknown severity '{value}'. Use error, warning, info or off.")
    };
}
