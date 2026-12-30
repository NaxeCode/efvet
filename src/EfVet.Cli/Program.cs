using System.ComponentModel;
using EfVet.Core.Analyzers;
using EfVet.Core.Config;
using EfVet.Core.Formatting;
using EfVet.Core.Models;
using EfVet.Core.Rules;

namespace EfVet.Cli;

public static class Program
{
    private const string Usage = """
        Usage: efvet check [path] [options]
               efvet rules | explain <id> | --version | --help

        Check a migration file or directory (default: current directory).
          --since <git-ref>                      Scan files changed since the merge base
          --config <path>                        Use this file instead of finding .efvet.json
          --dialect auto|sqlserver|postgres|sqlite  Override SQL dialect
          --format text|json|github|sarif        Output format (default: text)
          --fail-on error|warning|info|off       Minimum failing severity (default: error)
          --include-down                         Apply the threshold to rollback findings too

        Exit codes: 0 success, 1 findings at or above threshold, 2 usage or scan error.
        """;

    public static int Main(string[] args) => Run(args, Console.Out, Console.Error);

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        try
        {
            switch (args)
            {
                case [] or ["--help" or "-h" or "help"] or ["check", "--help" or "-h"]:
                    output.WriteLine(Usage);
                    return 0;
                case ["--version" or "-v"]:
                    output.WriteLine(typeof(Program).Assembly.GetName().Version!.ToString(3));
                    return 0;
                case ["rules"]:
                    foreach (var rule in RuleCatalog.All)
                        output.WriteLine($"{rule.Id}  {rule.DefaultSeverity,-7}  {rule.Title}");
                    return 0;
                case ["explain", var id]:
                    var definition = RuleCatalog.Find(id) ?? throw new ArgumentException($"Unknown rule '{id}'.");
                    output.WriteLine($"{definition.Id} ({definition.DefaultSeverity}): {definition.Title}");
                    output.WriteLine(definition.Description);
                    output.WriteLine($"Remediation: {definition.Remediation}");
                    return 0;
                case ["check", ..]:
                    return Check(args.AsSpan(1), output);
                default:
                    throw new ArgumentException("Invalid command. Run efvet --help for usage.");
            }
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or InvalidDataException or
            UnauthorizedAccessException or InvalidOperationException or Win32Exception)
        {
            error.WriteLine($"efvet: {ex.Message}");
            return 2;
        }
    }

    private static int Check(ReadOnlySpan<string> args, TextWriter output)
    {
        string? target = null, since = null, configPath = null;
        SqlDialect? dialect = null;
        Severity? failOn = null;
        Action<TextWriter, IReadOnlyList<Diagnostic>> format = TextFormatter.Write;
        var seen = new HashSet<string>();
        for (int i = 0; i < args.Length; i++)
        {
            string option = args[i];
            if (!option.StartsWith('-'))
            {
                if (target != null) throw new ArgumentException("Specify only one path.");
                target = option;
                continue;
            }
            if (!seen.Add(option)) throw new ArgumentException($"Duplicate option '{option}'.");
            if (option == "--include-down") continue;
            if (option is not ("--dialect" or "--fail-on" or "--format" or "--since" or "--config"))
                throw new ArgumentException($"Unknown option '{option}'.");
            if (++i >= args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith('-'))
                throw new ArgumentException($"Expected a value for {option}.");
            string value = args[i];
            switch (option)
            {
                case "--config": configPath = value; break;
                case "--since": since = value; break;
                case "--dialect": dialect = ConfigLoader.ParseDialect(value); break;
                case "--fail-on": failOn = ConfigLoader.ParseSeverity(value); break;
                case "--format":
                    format = value switch
                    {
                        "text" => TextFormatter.Write,
                        "json" => JsonFormatter.Write,
                        "github" => GitHubFormatter.Write,
                        "sarif" => SarifFormatter.Write,
                        _ => throw new ArgumentException($"Unknown format '{value}'.")
                    };
                    break;
            }
        }
        target ??= ".";
        var config = ConfigLoader.Load(target, configPath);
        config = config with
        {
            Dialect = dialect ?? config.Dialect,
            FailOn = failOn ?? config.FailOn,
            IncludeDown = seen.Contains("--include-down")
        };
        var changed = since == null ? null : GitDiffResolver.Resolve(target, since);
        var findings = MigrationScanner.Scan(target, config, changed);
        format(output, findings);
        return findings.Any(item => (config.IncludeDown || item.Direction != Direction.Down) &&
            item.Severity >= config.FailOn) ? 1 : 0;
    }
}
