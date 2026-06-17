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
    return SetupProgressForm.SelfTestContract() && SetupMaintenanceForm.SelfTestContract() ? 0 : 1;
}

if (options.SelfTestMaintenanceActions)
{
    return SetupOptions.SelfTestMaintenanceRoutingContract() && SetupMaintenanceForm.SelfTestContract() ? 0 : 1;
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
if (options.ShouldShowMaintenanceChoice && IsInstalledAtDefaultRoot())
{
    using var maintenance = new SetupMaintenanceForm();
    DialogResult choice = maintenance.ShowDialog();
    if (choice == DialogResult.Cancel)
    {
        return 0;
    }

    using var maintenanceProgress = new SetupProgressForm();
    maintenanceProgress.Shown += async (_, _) =>
    {
        try
        {
            if (choice == DialogResult.No)
            {
                maintenanceProgress.ExitCode = await RunUninstallAsync(options, maintenanceProgress);
                maintenanceProgress.MarkComplete("Safe File Undo uninstalled.", "Safe File Undo uninstalled");
            }
            else
            {
                maintenanceProgress.ExitCode = await RunSetupAsync(options, maintenanceProgress);
                maintenanceProgress.MarkComplete("Safe File Undo reinstalled.");
            }
        }
        catch (Exception ex)
        {
            maintenanceProgress.ExitCode = 1;
            maintenanceProgress.MarkFailed("Safe File Undo setup failed: " + ex.Message);
        }
    };
    Application.Run(maintenanceProgress);
    return maintenanceProgress.ExitCode;
}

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

static bool IsInstalledAtDefaultRoot()
{
    string installRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs",
        "Safe File Undo");
    return File.Exists(Path.Combine(installRoot, "Safe File Undo.exe")) ||
        File.Exists(Path.Combine(installRoot, "tools", "uninstall.ps1")) ||
        File.Exists(Path.Combine(installRoot, "INSTALL_RECEIPT.json"));
}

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

static async Task<int> RunUninstallAsync(SetupOptions options, ISetupProgress progress)
{
    string installRoot = options.InstallRoot ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Programs",
        "Safe File Undo");
    string uninstallScript = Path.Combine(installRoot, "tools", "uninstall.ps1");
    if (!File.Exists(uninstallScript))
    {
        throw new FileNotFoundException("Safe File Undo uninstall script was not found in the existing install.", uninstallScript);
    }

    progress.Report(20, "Stopping Safe File Undo...");
    StopInstalledSafeFileUndoProcesses(installRoot);

    List<string> uninstallArguments =
    [
        "-NoProfile",
        "-ExecutionPolicy",
        "Bypass",
        "-File",
        uninstallScript
    ];
    options.AppendUninstallArguments(uninstallArguments);

    progress.Report(45, "Uninstalling Safe File Undo...");
    int exitCode = await RunPowerShellAsync(uninstallArguments, line =>
    {
        if (line.Contains("startup registration removed", StringComparison.OrdinalIgnoreCase))
        {
            progress.Report(60, "Removing startup registration...");
        }
        else if (line.Contains("protocol registration removed", StringComparison.OrdinalIgnoreCase))
        {
            progress.Report(70, "Removing protocol registration...");
        }
        else if (line.Contains("shell extension", StringComparison.OrdinalIgnoreCase))
        {
            progress.Report(80, "Removing Explorer integration...");
        }
        else if (line.Contains("Safe File Undo uninstalled.", StringComparison.OrdinalIgnoreCase))
        {
            progress.Report(95, "Finishing uninstall...");
        }
    });

    if (exitCode != 0)
    {
        throw new InvalidOperationException("The Safe File Undo uninstall script failed with exit code " + exitCode + ".");
    }

    progress.Report(100, "Safe File Undo uninstalled.");
    return 0;
}

static void StopInstalledSafeFileUndoProcesses(string installRoot)
{
    string root = Path.GetFullPath(installRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
    foreach (Process process in Process.GetProcesses())
    {
        try
        {
            string? path = process.MainModule?.FileName;
            if (!string.IsNullOrWhiteSpace(path) &&
                Path.GetFullPath(path).StartsWith(root, StringComparison.OrdinalIgnoreCase))
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        {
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
    private readonly RichTextBox _message = new();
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
        ClientSize = new System.Drawing.Size(390, 235);

        _title.Text = "Installing Safe File Undo";
        _title.Font = new System.Drawing.Font(Font, System.Drawing.FontStyle.Bold);
        _title.SetBounds(16, 16, 350, 24);

        _message.Text = "Starting setup...";
        _message.BorderStyle = BorderStyle.None;
        _message.BackColor = BackColor;
        _message.ReadOnly = true;
        _message.TabStop = false;
        _message.ScrollBars = RichTextBoxScrollBars.None;
        _message.SetBounds(16, 50, 358, 108);

        _progress.Minimum = 0;
        _progress.Maximum = 100;
        _progress.Value = 0;
        _progress.SetBounds(16, 168, 358, 20);

        _close.Text = "Close";
        _close.Enabled = false;
        _close.SetBounds(288, 198, 86, 26);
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

    public void MarkComplete(string message, string title = "Safe File Undo installed")
    {
        Report(100, BuildCompletionMessage(message, title));
        _title.Text = title;
        _close.Text = IsInstallCompletion(message, title) ? "Finish" : "Close";
        if (IsInstallCompletion(message, title))
        {
            _message.Rtf = BuildCompletionRtf();
        }

        _close.Enabled = true;
    }

    public void MarkFailed(string message)
    {
        Report(0, message);
        _title.Text = "Install failed";
        _close.Text = "Close";
        _close.Enabled = true;
    }

    private static string BuildCompletionMessage(string message, string title)
    {
        if (!IsInstallCompletion(message, title))
        {
            return message;
        }

        return "Safe File Undo is running." + Environment.NewLine +
            Environment.NewLine +
            "Ctrl+Z: approve or reject an undo." + Environment.NewLine +
            "Ctrl+Shift+Z: approve or reject a redo." + Environment.NewLine +
            Environment.NewLine +
            "Deleted items remain recoverable up to 10 minutes after undo.";
    }

    private static string BuildCompletionRtf() =>
        @"{\rtf1\ansi Safe File Undo is running.\par\par\b Ctrl+Z\b0: approve or reject an undo.\par\b Ctrl+Shift+Z\b0: approve or reject a redo.\par\par Deleted items remain recoverable up to 10 minutes after undo.}";

    private bool CommandSpanIsBold(string command)
    {
        if (!_message.IsHandleCreated)
        {
            _message.CreateControl();
        }

        int index = _message.Text.IndexOf(command, StringComparison.Ordinal);
        if (index < 0)
        {
            return false;
        }

        _message.Select(index, command.Length);
        bool isBold = _message.SelectionFont?.Bold == true;
        _message.Select(0, 0);
        return isBold;
    }

    private static bool IsInstallCompletion(string message, string title)
    {
        return string.Equals(title, "Safe File Undo installed", StringComparison.Ordinal) &&
            (string.Equals(message, "Safe File Undo installed.", StringComparison.Ordinal) ||
                string.Equals(message, "Safe File Undo reinstalled.", StringComparison.Ordinal));
    }

    public static bool SelfTestContract()
    {
        static bool Fail(string reason)
        {
            try
            {
                File.WriteAllText(Path.Combine(Path.GetTempPath(), "SafeFileUndoSetupSelfTestFailure.txt"), reason);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }

            return false;
        }

        static string NormalizeLines(string text)
        {
            return text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\r", "\n", StringComparison.Ordinal);
        }

        using var form = new SetupProgressForm();
        if (!string.Equals(form.Text, "Safe File Undo Setup", StringComparison.Ordinal) ||
            form.StartPosition != FormStartPosition.CenterScreen ||
            form.FormBorderStyle != FormBorderStyle.FixedDialog ||
            form.MaximizeBox ||
            form.MinimizeBox ||
            form.ClientSize.Width < 320 ||
            form.ClientSize.Height < 220 ||
            !string.Equals(form._title.Text, "Installing Safe File Undo", StringComparison.Ordinal) ||
            !string.Equals(form._message.Text, "Starting setup...", StringComparison.Ordinal) ||
            form._progress.Minimum != 0 ||
            form._progress.Maximum != 100 ||
            form._progress.Value != 0 ||
            form._close.Enabled)
        {
            return Fail("initial contract failed");
        }

        form.Report(45, "Installing Safe File Undo...");
        if (form._progress.Value != 45 ||
            !string.Equals(form._message.Text, "Installing Safe File Undo...", StringComparison.Ordinal))
        {
            return Fail("report contract failed");
        }

        form.MarkComplete("Safe File Undo installed.");
        string completionText = NormalizeLines(form._message.Text);
        if (form._progress.Value != 100) return Fail("complete progress failed");
        if (!string.Equals(form._title.Text, "Safe File Undo installed", StringComparison.Ordinal)) return Fail("complete title failed");
        if (!string.Equals(form._close.Text, "Finish", StringComparison.Ordinal)) return Fail("finish button text failed");
        if (!completionText.Contains("running.\n\nCtrl+Z", StringComparison.Ordinal)) return Fail("running spacing failed: " + completionText.Replace("\n", "\\n", StringComparison.Ordinal));
        if (!completionText.Contains("Ctrl+Z: approve or reject an undo.", StringComparison.Ordinal)) return Fail("ctrl z wording failed");
        if (!completionText.Contains("Ctrl+Shift+Z: approve or reject a redo.", StringComparison.Ordinal)) return Fail("ctrl shift z wording failed");
        if (!completionText.Contains("\n\nDeleted items remain recoverable up to 10 minutes after undo.", StringComparison.Ordinal)) return Fail("deleted spacing failed: " + completionText.Replace("\n", "\\n", StringComparison.Ordinal));
        if (completionText.Contains("storage", StringComparison.OrdinalIgnoreCase)) return Fail("storage wording leaked");
        if (!form.CommandSpanIsBold("Ctrl+Z")) return Fail("ctrl z bold failed");
        if (!form.CommandSpanIsBold("Ctrl+Shift+Z")) return Fail("ctrl shift z bold failed");
        if (!form._close.Enabled) return Fail("finish button disabled");

        using var failed = new SetupProgressForm();
        failed.MarkFailed("Safe File Undo setup failed: test");
        return failed._progress.Value == 0 &&
            string.Equals(failed._title.Text, "Install failed", StringComparison.Ordinal) &&
            string.Equals(failed._close.Text, "Close", StringComparison.Ordinal) &&
            failed._close.Enabled ||
            Fail("failed state contract failed");
    }
}

internal sealed class SetupMaintenanceForm : Form
{
    private readonly Label _title = new();
    private readonly Label _message = new();
    private readonly Button _repair = new();
    private readonly Button _uninstall = new();
    private readonly Button _cancel = new();

    public SetupMaintenanceForm()
    {
        Text = "Safe File Undo Setup";
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new System.Drawing.Size(420, 172);

        _title.Text = "Safe File Undo is already installed";
        _title.Font = new System.Drawing.Font(Font, System.Drawing.FontStyle.Bold);
        _title.SetBounds(16, 16, 380, 24);

        _message.Text = "Choose what to do with the existing install.";
        _message.SetBounds(16, 50, 380, 20);

        _repair.Text = "Repair / Reinstall";
        _repair.SetBounds(16, 96, 126, 30);
        _repair.DialogResult = DialogResult.Yes;

        _uninstall.Text = "Uninstall";
        _uninstall.SetBounds(150, 96, 126, 30);
        _uninstall.DialogResult = DialogResult.No;

        _cancel.Text = "Cancel";
        _cancel.SetBounds(284, 96, 120, 30);
        _cancel.DialogResult = DialogResult.Cancel;

        AcceptButton = _repair;
        CancelButton = _cancel;
        Controls.AddRange([_title, _message, _repair, _uninstall, _cancel]);
    }

    public static bool SelfTestContract()
    {
        using var form = new SetupMaintenanceForm();
        return string.Equals(form.Text, "Safe File Undo Setup", StringComparison.Ordinal) &&
            form.StartPosition == FormStartPosition.CenterScreen &&
            form.FormBorderStyle == FormBorderStyle.FixedDialog &&
            !form.MaximizeBox &&
            !form.MinimizeBox &&
            string.Equals(form._title.Text, "Safe File Undo is already installed", StringComparison.Ordinal) &&
            string.Equals(form._repair.Text, "Repair / Reinstall", StringComparison.Ordinal) &&
            string.Equals(form._uninstall.Text, "Uninstall", StringComparison.Ordinal) &&
            string.Equals(form._cancel.Text, "Cancel", StringComparison.Ordinal) &&
            form._repair.DialogResult == DialogResult.Yes &&
            form._uninstall.DialogResult == DialogResult.No &&
            form._cancel.DialogResult == DialogResult.Cancel;
    }
}

internal sealed record SetupOptions(
    bool Quiet,
    bool ShowHelp,
    bool SelfTestProgressUi,
    bool SelfTestMaintenanceActions,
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
        bool selfTestMaintenanceActions = false;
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
                case "--self-test-maintenance-actions":
                    selfTestMaintenanceActions = true;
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
            selfTestMaintenanceActions,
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

        if (NoLaunch)
        {
            arguments.Add("-NoLaunch");
        }

        if (RegisterSparsePackage)
        {
            arguments.Add("-RegisterSparsePackage");
        }
    }

    public void AppendUninstallArguments(List<string> arguments)
    {
        AppendPair(arguments, "-InstallRoot", InstallRoot);
        AppendPair(arguments, "-RegistryRoot", RegistryRoot);
        AppendPair(arguments, "-StartupRegistryRoot", StartupRegistryRoot);
        AppendPair(arguments, "-StartMenuProgramsRoot", StartMenuProgramsRoot);
    }

    public bool ShouldShowMaintenanceChoice =>
        !Quiet &&
        string.IsNullOrWhiteSpace(InstallRoot) &&
        string.IsNullOrWhiteSpace(RegistryRoot) &&
        string.IsNullOrWhiteSpace(StartupRegistryRoot) &&
        string.IsNullOrWhiteSpace(StartMenuProgramsRoot) &&
        !NoStartup &&
        !NoLaunch &&
        !RegisterSparsePackage;

    public static bool SelfTestMaintenanceRoutingContract()
    {
        static SetupOptions Options(
            bool quiet = false,
            string? installRoot = null,
            string? registryRoot = null,
            string? startupRegistryRoot = null,
            string? startMenuProgramsRoot = null,
            bool noStartup = false,
            bool noLaunch = false,
            bool registerSparsePackage = false) => new(
                quiet,
                ShowHelp: false,
                SelfTestProgressUi: false,
                SelfTestMaintenanceActions: false,
                installRoot,
                registryRoot,
                startupRegistryRoot,
                startMenuProgramsRoot,
                noStartup,
                noLaunch,
                registerSparsePackage);

        var quietInstallArguments = new List<string>();
        Options(quiet: true).AppendInstallArguments(quietInstallArguments);
        var explicitNoLaunchArguments = new List<string>();
        Options(noLaunch: true).AppendInstallArguments(explicitNoLaunchArguments);

        return Options().ShouldShowMaintenanceChoice &&
            !Options(quiet: true).ShouldShowMaintenanceChoice &&
            !Options(installRoot: @"C:\Temp\Safe File Undo").ShouldShowMaintenanceChoice &&
            !Options(registryRoot: @"HKCU:\Software\Classes\Test").ShouldShowMaintenanceChoice &&
            !Options(startupRegistryRoot: @"HKCU:\Software\Test\Run").ShouldShowMaintenanceChoice &&
            !Options(startMenuProgramsRoot: @"C:\Temp\StartMenu").ShouldShowMaintenanceChoice &&
            !Options(noStartup: true).ShouldShowMaintenanceChoice &&
            !Options(noLaunch: true).ShouldShowMaintenanceChoice &&
            !Options(registerSparsePackage: true).ShouldShowMaintenanceChoice &&
            !quietInstallArguments.Contains("-NoLaunch", StringComparer.Ordinal) &&
            explicitNoLaunchArguments.Contains("-NoLaunch", StringComparer.Ordinal);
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
