using Microsoft.Win32;
using SafeOps.Core;
using System.Runtime.Versioning;

internal static class WindowsIntegrationRepair
{
    public const string ShellClsid = "{0B0CDA3E-7A87-4F7D-9C36-DF42A717B6E5}";

    public static RepairResult RepairAdjacentInstall()
    {
        if (!OperatingSystem.IsWindows())
        {
            return new RepairResult("Integration", true, "Windows integration repair is not required on this platform.");
        }

        string? processPath = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(processPath))
        {
            return new RepairResult("Integration", false, "Safe File Undo executable path is unavailable.");
        }

        string classesRootSubKey = Environment.GetEnvironmentVariable("SAFEOPS_REPAIR_CLASSES_ROOT")
            ?? @"Software\Classes";
        string startupRootSubKey = Environment.GetEnvironmentVariable("SAFEOPS_REPAIR_STARTUP_ROOT")
            ?? @"Software\Microsoft\Windows\CurrentVersion\Run";

        Repair(processPath, classesRootSubKey, startupRootSubKey);
        return new RepairResult("Integration", true, "Protocol and startup registration were repaired.");
    }

    [SupportedOSPlatform("windows")]
    public static void Repair(
        string safeOpsExe,
        string classesRootSubKey = @"Software\Classes",
        string startupRootSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(safeOpsExe);
        ArgumentException.ThrowIfNullOrWhiteSpace(classesRootSubKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(startupRootSubKey);

        string safeOpsExePath = Path.GetFullPath(safeOpsExe);
        if (!File.Exists(safeOpsExePath))
        {
            throw new FileNotFoundException("Safe File Undo executable was not found.", safeOpsExePath);
        }

        using RegistryKey classesRoot = Registry.CurrentUser.CreateSubKey(classesRootSubKey, writable: true)
            ?? throw new InvalidOperationException("Safe File Undo could not open the current-user Classes registry root.");
        RemoveShellIntegration(classesRoot);
        RepairProtocol(classesRoot, safeOpsExePath);
        RepairStartup(safeOpsExePath, startupRootSubKey);
    }

    [SupportedOSPlatform("windows")]
    private static void RemoveShellIntegration(RegistryKey classesRoot)
    {
        foreach (string target in new[]
        {
            @"*\shell\Safe File Undo",
            @"Directory\shell\Safe File Undo",
            @"Directory\shellex\CopyHookHandlers\Safe File Undo",
            @"*\shellex\CopyHookHandlers\Safe File Undo",
            @"AllFilesystemObjects\shellex\CopyHookHandlers\Safe File Undo",
            $@"CLSID\{ShellClsid}"
        })
        {
            try
            {
                classesRoot.DeleteSubKeyTree(target, throwOnMissingSubKey: false);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static void RepairProtocol(RegistryKey classesRoot, string safeOpsExe)
    {
        using RegistryKey protocolRoot = classesRoot.CreateSubKey("safefileundo", writable: true)
            ?? throw new InvalidOperationException("Safe File Undo could not open protocol registry key.");
        protocolRoot.SetValue("", "URL:Safe File Undo", RegistryValueKind.String);
        protocolRoot.SetValue("URL Protocol", "", RegistryValueKind.String);

        using RegistryKey defaultIcon = protocolRoot.CreateSubKey("DefaultIcon", writable: true)
            ?? throw new InvalidOperationException("Safe File Undo could not open protocol icon registry key.");
        defaultIcon.SetValue("", $"\"{safeOpsExe}\",0", RegistryValueKind.String);

        using RegistryKey command = protocolRoot.CreateSubKey(@"shell\open\command", writable: true)
            ?? throw new InvalidOperationException("Safe File Undo could not open protocol command registry key.");
        command.SetValue("", $"\"{safeOpsExe}\" --ui --handle-notification \"%1\"", RegistryValueKind.String);
    }

    [SupportedOSPlatform("windows")]
    private static void RepairStartup(string safeOpsExe, string startupRootSubKey)
    {
        using RegistryKey startupRoot = Registry.CurrentUser.CreateSubKey(startupRootSubKey, writable: true)
            ?? throw new InvalidOperationException("Safe File Undo could not open startup registry key.");
        string installRoot = Path.GetDirectoryName(safeOpsExe) ?? "";
        string desktopExe = Path.Combine(installRoot, "Safe File Undo.Desktop.exe");
        if (!File.Exists(desktopExe))
        {
            throw new FileNotFoundException("Safe File Undo desktop startup executable was not found.", desktopExe);
        }

        startupRoot.SetValue("Safe File Undo", $"\"{desktopExe}\" --tray-ui", RegistryValueKind.String);
    }
}
