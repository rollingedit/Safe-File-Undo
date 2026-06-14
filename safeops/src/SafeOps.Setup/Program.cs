using System.Diagnostics;
using System.ComponentModel;
using System.IO.Compression;
using System.Reflection;
using System.Windows.Forms;

const string PayloadResourceName = "SafeFileUndoPayload.zip";

SetupOptions options;
try
{
    options = SetupOptions.Parse(args);
}
catch (Exception ex)
{
    if (args.Any(arg => string.Equals(arg, "--quiet", StringComparison.OrdinalIgnoreCase)))
    {
        return 1;
    }

    ApplicationConfiguration.Initialize();
    using var failedForm = new SetupProgressForm();
    failedForm.Shown += (_, _) =>
    {
        failedForm.ExitCode = 1;
        failedForm.MarkFailed("Safe File Undo setup failed: " + ex.Message);
    };
    Application.Run(failedForm);
    return 1;
}

if (options.ShowHelp)
{
    if (options.Quiet)
    {
        return 0;
    }

    ApplicationConfiguration.Initialize();
    using var helpForm = new SetupProgressForm();
    helpForm.Shown += (_, _) =>
    {
        helpForm.ExitCode = 0;
        helpForm.MarkComplete(SetupOptions.HelpText);
    };
    Application.Run(helpForm);
    return 0;
}

if (options.SelfTestProgressUi)
{
    return SetupProgressForm.SelfTestContract() ? 0 : 1;
}

if (options.Quiet)
{
    try
    {
        return await RunSetupAsync(options, NullProgressReporter.Instance);
    }
    catch
    {
        return 1;
    }
}

ApplicationConfiguration.Initialize();
using var form = new SetupProgressForm();
form.Shown += async (_, _) =>
{
    try
    {
        form.ExitCode = await RunSetupAsync(options, form);
        form.MarkComplete("Safe File Undo installed.");
    }
    catch (Exception ex)
    {
        form.ExitCode = 1;
        form.MarkFailed("Safe File Undo setup failed: " + ex.Message);
    }
};

Application.Run(form);
return form.ExitCode;

static async Task<int> RunSetupAsync(SetupOptions options, ISetupProgress progress)
{
    string tempRoot = Path.Combine(Path.GetTempPath(), "SafeFileUndoSetup-" + Guid.NewGuid().ToString("N"));
    try
    {
        progress.Report(10, "Extracting Safe File Undo package...");
        Directory.CreateDirectory(tempRoot);
        string bundlePath = Path.Combine(tempRoot, "SafeFileUndoPayload.zip");
        ExtractEmbeddedPayload(bundlePath);
        ZipFile.ExtractToDirectory(bundlePath, tempRoot);

        string packageRoot = Directory
            .EnumerateDirectories(tempRoot, "Safe File Undo-win-x64", SearchOption.AllDirectories)
            .OrderBy(path => path.Length)
            .FirstOrDefault()
            ?? throw new InvalidOperationException("Safe File Undo setup payload did not contain the packaged app.");

        string installScript = Path.Combine(packageRoot, "tools", "install.ps1");
        if (!File.Exists(installScript))
        {
            throw new FileNotFoundException("Safe File Undo install script was not found in the setup payload.", installScript);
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

        progress.Report(45, "Installing Safe File Undo...");
        int exitCode = await RunPowerShellAsync(installArguments, line =>
        {
            if (line.Contains("Stopping old Safe File Undo", StringComparison.OrdinalIgnoreCase))
            {
                progress.Report(50, "Stopping old Safe File Undo...");
            }
            else if (line.Contains("Refreshing Safe File Undo registrations", StringComparison.OrdinalIgnoreCase))
            {
                progress.Report(55, "Refreshing old install...");
            }
            else if (line.Contains("Copying new Safe File Undo files", StringComparison.OrdinalIgnoreCase))
            {
                progress.Report(62, "Copying new files...");
            }
            else if (line.Contains("Removing old Safe File Undo files", StringComparison.OrdinalIgnoreCase))
            {
                progress.Report(70, "Removing old files...");
            }
            else if (line.Contains("Old Safe File Undo files are locked", StringComparison.OrdinalIgnoreCase))
            {
                progress.Report(72, "Moving locked old files aside...");
            }
            else if (line.Contains("Activating refreshed Safe File Undo install", StringComparison.OrdinalIgnoreCase))
            {
                progress.Report(78, "Activating refreshed install...");
            }
            else if (line.Contains("Safe File Undo tray started.", StringComparison.OrdinalIgnoreCase))
            {
                progress.Report(85, "Starting Safe File Undo tray...");
            }
            else if (line.Contains("Safe File Undo installed.", StringComparison.OrdinalIgnoreCase))
            {
                progress.Report(95, "Finishing install...");
            }
        });

        if (exitCode != 0)
        {
            throw new InvalidOperationException("The Safe File Undo install script failed with exit code " + exitCode + ".");
        }

        progress.Report(100, "Safe File Undo installed.");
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

static void ExtractEmbeddedPayload(string destination)
{
    using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(PayloadResourceName);
    if (stream is null)
    {
        throw new InvalidOperationException("Safe File Undo setup was built without an embedded payload.");
    }

    using FileStream output = File.Create(destination);
    stream.CopyTo(output);
}

static async Task<int> RunPowerShellAsync(IReadOnlyList<string> arguments, Action<string> onOutput)
{
    var startInfo = new ProcessStartInfo("powershell.exe")
    {
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true
    };

    startInfo.AddArguments(arguments);
    using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start PowerShell.");
    var error = new System.Text.StringBuilder();
    process.OutputDataReceived += (_, eventArgs) =>
    {
        if (!string.IsNullOrWhiteSpace(eventArgs.Data))
        {
            onOutput(eventArgs.Data);
        }
    };
    process.ErrorDataReceived += (_, eventArgs) =>
    {
        if (!string.IsNullOrWhiteSpace(eventArgs.Data))
        {
            error.AppendLine(eventArgs.Data);
        }
    };

    process.BeginOutputReadLine();
    process.BeginErrorReadLine();
    await process.WaitForExitAsync();
    process.WaitForExit();

    string errorText = error.ToString();
    if (!string.IsNullOrWhiteSpace(errorText))
    {
        throw new InvalidOperationException(errorText.Trim());
    }

    return process.ExitCode;
}

internal interface ISetupProgress
{
    void Report(int percent, string message);
}

internal sealed class NullProgressReporter : ISetupProgress
{
    public static readonly NullProgressReporter Instance = new();

    private NullProgressReporter()
    {
    }

    public void Report(int percent, string message)
    {
    }
}

internal sealed class SetupProgressForm : Form, ISetupProgress
{
    private readonly Label _title = new();
    private readonly Label _message = new();
    private readonly ProgressBar _progress = new();
    private readonly Button _close = new();

    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int ExitCode { get; set; }

    public SetupProgressForm()
    {
        Text = "Safe File Undo Setup";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new System.Drawing.Size(360, 146);

        _title.Text = "Installing Safe File Undo";
        _title.Font = new System.Drawing.Font(Font, System.Drawing.FontStyle.Bold);
        _title.SetBounds(16, 16, 320, 24);

        _message.Text = "Starting setup...";
        _message.SetBounds(16, 50, 320, 20);

        _progress.Minimum = 0;
        _progress.Maximum = 100;
        _progress.Value = 0;
        _progress.SetBounds(16, 78, 328, 20);

        _close.Text = "Close";
        _close.Enabled = false;
        _close.SetBounds(258, 110, 86, 26);
        _close.Click += (_, _) => Close();

        Controls.AddRange([_title, _message, _progress, _close]);
    }

    public void Report(int percent, string message)
    {
        if (InvokeRequired)
        {
            BeginInvoke(() => Report(percent, message));
            return;
        }

        _progress.Value = Math.Clamp(percent, _progress.Minimum, _progress.Maximum);
        _message.Text = message;
    }

    public void MarkComplete(string message)
    {
        Report(100, message);
        _title.Text = "Safe File Undo installed";
        _close.Enabled = true;
    }

    public void MarkFailed(string message)
    {
        Report(0, message);
        _title.Text = "Install failed";
        _close.Enabled = true;
    }

    public static bool SelfTestContract()
    {
        using var form = new SetupProgressForm();
        if (!string.Equals(form.Text, "Safe File Undo Setup", StringComparison.Ordinal) ||
            form.StartPosition != FormStartPosition.CenterScreen ||
            form.FormBorderStyle != FormBorderStyle.FixedDialog ||
            form.MaximizeBox ||
            form.MinimizeBox ||
            form.ClientSize.Width < 320 ||
            form.ClientSize.Height < 120 ||
            !string.Equals(form._title.Text, "Installing Safe File Undo", StringComparison.Ordinal) ||
            !string.Equals(form._message.Text, "Starting setup...", StringComparison.Ordinal) ||
            form._progress.Minimum != 0 ||
            form._progress.Maximum != 100 ||
            form._progress.Value != 0 ||
            form._close.Enabled)
        {
            return false;
        }

        form.Report(45, "Installing Safe File Undo...");
        if (form._progress.Value != 45 ||
            !string.Equals(form._message.Text, "Installing Safe File Undo...", StringComparison.Ordinal))
        {
            return false;
        }

        form.MarkComplete("Safe File Undo installed.");
        if (form._progress.Value != 100 ||
            !string.Equals(form._title.Text, "Safe File Undo installed", StringComparison.Ordinal) ||
            !form._close.Enabled)
        {
            return false;
        }

        using var failed = new SetupProgressForm();
        failed.MarkFailed("Safe File Undo setup failed: test");
        return failed._progress.Value == 0 &&
            string.Equals(failed._title.Text, "Install failed", StringComparison.Ordinal) &&
            failed._close.Enabled;
    }
}

internal sealed record SetupOptions(
    bool Quiet,
    bool ShowHelp,
    bool SelfTestProgressUi,
    string? InstallRoot,
    string? RegistryRoot,
    string? StartupRegistryRoot,
    string? StartMenuProgramsRoot,
    bool NoStartup,
    bool NoLaunch,
    bool RegisterSparsePackage)
{
    public const string HelpText = """
        Safe File Undo Setup.exe [options]

        Options:
          --quiet
          --install-root <path>
          --registry-root <HKCU path>
          --startup-registry-root <HKCU path>
          --start-menu-programs-root <path>
          --no-startup
          --no-launch
          --register-sparse-package
          --self-test-progress-ui
          --help
        """;

    public static SetupOptions Parse(string[] args)
    {
        bool quiet = false;
        bool help = false;
        bool selfTestProgressUi = false;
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
                case "--self-test-progress-ui":
                    selfTestProgressUi = true;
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
            selfTestProgressUi,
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
