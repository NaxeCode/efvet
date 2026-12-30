using System.Text.Json;
using System.Text.Json.Serialization;
using EfVet.Core.Models;

namespace EfVet.Core.Formatting;

public static class JsonFormatter
{
    internal static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter<Severity>(JsonNamingPolicy.CamelCase), new JsonStringEnumConverter<Direction>() }
    };

    public static void Write(TextWriter output, IReadOnlyList<Diagnostic> diagnostics) =>
        output.WriteLine(JsonSerializer.Serialize(diagnostics, Options));
}
