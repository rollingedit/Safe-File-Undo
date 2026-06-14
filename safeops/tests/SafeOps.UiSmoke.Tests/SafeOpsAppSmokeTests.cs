using System.Diagnostics;

namespace SafeOps.UiSmoke.Tests;

public sealed class SafeOpsAppSmokeTests
{
    [Fact]
    public void DefaultLaunch_CompletesWithStatusOutput()
    {
        CommandResult result = RunApp([]);

        Assert.Equal(0, result.ExitCode);
        Assert.Contains("Safe File Undo developer launch completed.", result.Output, StringComparison.Ordinal);
        Assert.Contains("Safe File Undo status mode completed.", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public void NotificationRoute_WithUnknownRoute_ReturnsCleanError()
    {
        CommandResult result = RunApp(["--handle-notification", "safefileundo://delete/00000000-0000-0000-0000-000000000001"]);

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("Safe File Undo notification action was not recognized.", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("Exception", result.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ExplorerActivation_ConsumesManifestAndPrintsSelectedPaths()
    {
        string manifest = Path.Combine(Path.GetTempPath(), $"safeops-ui-smoke-{Guid.NewGuid():N}.txt");
        string first = Path.Combine(Path.GetTempPath(), "safeops-ui-smoke-a.txt");
        string second = Path.Combine(Path.GetTempPath(), "safeops-ui-smoke-b.txt");
        File.WriteAllLines(manifest, [first, second]);

        try
        {
            CommandResult result = RunApp(["--from-explorer", "--manifest", manifest]);

            Assert.Equal(0, result.ExitCode);
            Assert.Contains("Safe File Undo Explorer activation: 2 selected item(s).", result.Output, StringComparison.Ordinal);
            Assert.Contains($"Selected: {first}", result.Output, StringComparison.Ordinal);
            Assert.Contains($"Selected: {second}", result.Output, StringComparison.Ordinal);
            Assert.Contains("DefaultAction: None", result.Output, StringComparison.Ordinal);
            Assert.Contains("ExactUndo: Unavailable", result.Output, StringComparison.Ordinal);
            Assert.False(File.Exists(manifest));
        }
        finally
        {
            if (File.Exists(manifest))
            {
                File.Delete(manifest);
            }
        }
    }

    private static CommandResult RunApp(string[] arguments)
    {
        string repoRoot = FindRepoRoot();
        string appProject = Path.Combine(repoRoot, "safeops", "src", "SafeOps.App", "SafeOps.App.csproj");
        string argumentText = $"run --project \"{appProject}\"";
        if (arguments.Length > 0)
        {
            argumentText += " -- " + string.Join(" ", arguments.Select(QuoteArgument));
        }

        using var process = Process.Start(new ProcessStartInfo("dotnet", argumentText)
        {
            WorkingDirectory = repoRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        }) ?? throw new InvalidOperationException("Failed to start dotnet.");

        Task<string> outputTask = process.StandardOutput.ReadToEndAsync();
        Task<string> errorTask = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromSeconds(30)))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("SafeOps app smoke command timed out.");
        }

        string output = outputTask.GetAwaiter().GetResult();
        string error = errorTask.GetAwaiter().GetResult();
        return new CommandResult(process.ExitCode, output, error);
    }

    private static string QuoteArgument(string value)
    {
        return value.Contains(' ', StringComparison.Ordinal) || value.Contains('"', StringComparison.Ordinal)
            ? "\"" + value.Replace("\"", "\\\"", StringComparison.Ordinal) + "\""
            : value;
    }

    private static string FindRepoRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "safeops", "SafeOps.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("Could not find SafeOps repository root.");
    }

    private sealed record CommandResult(int ExitCode, string Output, string Error);
}
