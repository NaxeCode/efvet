using System.Diagnostics;

namespace EfVet.Cli;

internal static class GitDiffResolver
{
    public static IReadOnlySet<string> Resolve(string target, string reference)
    {
        if (string.IsNullOrWhiteSpace(reference) || reference.StartsWith('-'))
            throw new ArgumentException("Expected a Git ref after --since.");
        string directory = Path.GetFullPath(target);
        if (File.Exists(directory)) directory = Path.GetDirectoryName(directory)!;
        if (!Directory.Exists(directory)) throw new DirectoryNotFoundException($"Path not found: {target}");

        var diff = Diff(directory, $"{reference}...HEAD");
        if (diff.ExitCode != 0) diff = Diff(directory, reference);
        if (diff.ExitCode != 0) throw new InvalidOperationException($"git diff: {diff.Error.Trim()}");

        var paths = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (string path in diff.Output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
            paths.Add(Path.GetFullPath(path, directory));
        return paths;
    }

    private static (int ExitCode, string Output, string Error) Diff(string directory, string revision)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            ArgumentList = { "diff", "--name-only", "--diff-filter=ACMR", "--relative", "-z", revision, "--" }
        };
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output, error.GetAwaiter().GetResult());
    }
}
