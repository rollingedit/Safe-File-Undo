using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;

const string payloadResourceName = "SafeOpsPayload.zip";

try
{
    SetupOptions options = SetupOptions.Parse(args);
    if (options.ShowHelp)
    {
        Console.WriteLine(SetupOptions.HelpText);
        return 0;
    }

    string tempRoot = Path.Combine(Path.GetTempPath(), "SafeOpsSetup-" + Guid.NewGuid().ToString("N"));
    try
    {
        if (!options.Quiet)
        {
            Console.WriteLine("SafeOps setup started.");
            Console.WriteLine("Extracting bundled package...");
        }

        Directory.CreateDirectory(tempRoot);
        string bundlePath = Path.Combine(tempRoot, "SafeOpsPayload.zip");
        ExtractEmbeddedPayload(bundlePath);
        ZipFile.ExtractToDirectory(bundlePath, tempRoot);

        string packageRoot = Directory
            .EnumerateDirectories(tempRoot, "SafeOps-win-x64", SearchOption.AllDirectories)
            .OrderBy(path => path.Length)
            .FirstOrDefault()
            ?? throw new InvalidOperationException("SafeOps setup payload did not contain SafeOps-win-x64.");

        string installScript = Path.Combine(packageRoot, "tools", "install.ps1");
        if (!File.Exists(installScript))
        {
            throw new FileNotFoundException("SafeOps install script was not found in the setup payload.", installScript);
        }

        List<string> installArguments =
        [
            "-NoProfile",
            "-ExecutionPolicy",
            "Bypass",
            "-File",
            installScript,
            "-PackageRoot",
            packageRoot,
            "-AllowUnsigned"
        ];
        options.AppendInstallArguments(installArguments);

        if (!options.Quiet)
        {
            Console.WriteLine("Installing SafeOps...");
        }

        int exitCode = RunPowerShell(installArguments, options.Quiet);
        if (exitCode != 0)
        {
            return exitCode;
        }

        if (!options.Quiet)
        {
            Console.WriteLine("SafeOps installed.");
        }

        return 0;
    }
    finally
    {
        if (Directory.Exists(tempRoot))
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }
}
catch (Exception ex)
{
    Console.Error.WriteLine("SafeOps setup failed: " + ex.Message);
    return 1;
}

static void ExtractEmbeddedPayload(string destination)
{
    using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(payloadResourceName);
    if (stream is null)
    {
        throw new InvalidOperationException("SafeOps setup was built without an embedded payload.");
    }

    using FileStream output = File.Create(destination);
    stream.CopyTo(output);
}

static int RunPowerShell(IReadOnlyList<string> arguments, bool quiet)
{
    var startInfo = new ProcessStartInfo("powershell.exe")
    {
        UseShellExecute = false,
        CreateNoWindow = quiet
    };

    if (quiet)
    {
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
    }

    startInfo.AddArguments(arguments);
    using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start PowerShell.");

    string output = quiet ? process.StandardOutput.ReadToEnd() : string.Empty;
    string error = quiet ? process.StandardError.ReadToEnd() : string.Empty;
    process.WaitForExit();

    if (quiet && !string.IsNullOrWhiteSpace(output))
    {
        Console.Write(output);
    }

    if (!string.IsNullOrWhiteSpace(error))
    {
        Console.Error.Write(error);
    }

    return process.ExitCode;
}

internal sealed record SetupOptions(
    bool Quiet,
    bool ShowHelp,
    string? InstallRoot,
    string? RegistryRoot,
    string? StartupRegistryRoot,
    string? StartMenuProgramsRoot,
    bool NoStartup,
    bool NoLaunch,
    bool RegisterSparsePackage)
{
    public const string HelpText = """
        SafeOpsSetup.exe [options]

        Options:
          --quiet
          --install-root <path>
          --registry-root <HKCU path>
          --startup-registry-root <HKCU path>
          --start-menu-programs-root <path>
          --no-startup
          --no-launch
          --register-sparse-package
          --help
        """;

    public static SetupOptions Parse(string[] args)
    {
        bool quiet = false;
        bool help = false;
        bool noStartup = false;
        bool noLaunch = false;
        bool registerSparsePackage = false;
        string? installRoot = null;
        string? registryRoot = null;
        string? startupRegistryRoot = null;
        string? startMenuProgramsRoot = null;

        for (int index = 0; index < args.Length; index++)
        {
            string arg = args[index];
            switch (arg)
            {
                case "--quiet":
                    quiet = true;
                    break;
                case "--help":
                case "-h":
                case "/?":
                    help = true;
                    break;
                case "--no-startup":
                    noStartup = true;
                    break;
                case "--no-launch":
                    noLaunch = true;
                    break;
                case "--register-sparse-package":
                    registerSparsePackage = true;
                    break;
                case "--install-root":
                    installRoot = ReadValue(args, ref index, arg);
                    break;
                case "--registry-root":
                    registryRoot = ReadValue(args, ref index, arg);
                    break;
                case "--startup-registry-root":
                    startupRegistryRoot = ReadValue(args, ref index, arg);
                    break;
                case "--start-menu-programs-root":
                    startMenuProgramsRoot = ReadValue(args, ref index, arg);
                    break;
                default:
                    throw new ArgumentException("Unknown setup option: " + arg);
            }
        }

        return new SetupOptions(
            quiet,
            help,
            installRoot,
            registryRoot,
            startupRegistryRoot,
            startMenuProgramsRoot,
            noStartup,
            noLaunch,
            registerSparsePackage);
    }

    public void AppendInstallArguments(List<string> arguments)
    {
        AppendPair(arguments, "-InstallRoot", InstallRoot);
        AppendPair(arguments, "-RegistryRoot", RegistryRoot);
        AppendPair(arguments, "-StartupRegistryRoot", StartupRegistryRoot);
        AppendPair(arguments, "-StartMenuProgramsRoot", StartMenuProgramsRoot);
        if (NoStartup)
        {
            arguments.Add("-NoStartup");
        }

        if (Quiet || NoLaunch)
        {
            arguments.Add("-NoLaunch");
        }

        if (RegisterSparsePackage)
        {
            arguments.Add("-RegisterSparsePackage");
        }
    }

    private static void AppendPair(List<string> arguments, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            arguments.Add(name);
            arguments.Add(value);
        }
    }

    private static string ReadValue(string[] args, ref int index, string name)
    {
        if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
        {
            throw new ArgumentException("Missing value for setup option: " + name);
        }

        index++;
        return args[index];
    }
}

internal static class ProcessStartInfoExtensions
{
    public static ProcessStartInfo AddArguments(this ProcessStartInfo startInfo, IEnumerable<string> arguments)
    {
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        return startInfo;
    }
}
