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
            return new RepairResult("Integration", false, "SafeOps executable path is unavailable.");
        }

        string installRoot = Path.GetDirectoryName(processPath) ?? "";
        string shellDll = Path.Combine(installRoot, "SafeOps.ShellExt.dll");
        if (!File.Exists(shellDll))
        {
            return new RepairResult("Integration", true, "No adjacent shell extension DLL was found for integration repair.");
        }

        string classesRootSubKey = Environment.GetEnvironmentVariable("SAFEOPS_REPAIR_CLASSES_ROOT")
            ?? @"Software\Classes";
        string startupRootSubKey = Environment.GetEnvironmentVariable("SAFEOPS_REPAIR_STARTUP_ROOT")
            ?? @"Software\Microsoft\Windows\CurrentVersion\Run";

        Repair(processPath, shellDll, classesRootSubKey, startupRootSubKey);
        return new RepairResult("Integration", true, "Shell, protocol, and startup registration were repaired.");
    }

    [SupportedOSPlatform("windows")]
    public static void Repair(
        string safeOpsExe,
        string shellDll,
        string classesRootSubKey = @"Software\Classes",
        string startupRootSubKey = @"Software\Microsoft\Windows\CurrentVersion\Run")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(safeOpsExe);
        ArgumentException.ThrowIfNullOrWhiteSpace(shellDll);
        ArgumentException.ThrowIfNullOrWhiteSpace(classesRootSubKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(startupRootSubKey);

        string safeOpsExePath = Path.GetFullPath(safeOpsExe);
        string shellDllPath = Path.GetFullPath(shellDll);
        if (!File.Exists(safeOpsExePath))
        {
            throw new FileNotFoundException("SafeOps executable was not found.", safeOpsExePath);
        }

        if (!File.Exists(shellDllPath))
        {
            throw new FileNotFoundException("SafeOps shell extension DLL was not found.", shellDllPath);
        }

        using RegistryKey classesRoot = Registry.CurrentUser.CreateSubKey(classesRootSubKey, writable: true)
            ?? throw new InvalidOperationException("SafeOps could not open the current-user Classes registry root.");
        RepairShell(classesRoot, safeOpsExePath, shellDllPath);
        RepairProtocol(classesRoot, safeOpsExePath);
        RepairStartup(safeOpsExePath, startupRootSubKey);
    }

    [SupportedOSPlatform("windows")]
    private static void RepairShell(RegistryKey classesRoot, string safeOpsExe, string shellDll)
    {
        using RegistryKey clsidRoot = classesRoot.CreateSubKey($@"CLSID\{ShellClsid}", writable: true)
            ?? throw new InvalidOperationException("SafeOps could not open shell CLSID registry key.");
        clsidRoot.SetValue("", "SafeOps Explorer Command", RegistryValueKind.String);

        using RegistryKey inproc = clsidRoot.CreateSubKey("InprocServer32", writable: true)
            ?? throw new InvalidOperationException("SafeOps could not open shell InprocServer32 registry key.");
        inproc.SetValue("", shellDll, RegistryValueKind.String);
        inproc.SetValue("ThreadingModel", "Apartment", RegistryValueKind.String);

        foreach (string target in new[] { @"*\shell\SafeOps", @"Directory\shell\SafeOps" })
        {
            using RegistryKey command = classesRoot.CreateSubKey(target, writable: true)
                ?? throw new InvalidOperationException("SafeOps could not open Explorer command registry key.");
            command.SetValue("MUIVerb", "SafeOps...", RegistryValueKind.String);
            command.SetValue("ExplorerCommandHandler", ShellClsid, RegistryValueKind.String);
            command.SetValue("SafeOpsExe", safeOpsExe, RegistryValueKind.String);
        }

        foreach (string copyHookTarget in new[]
        {
            @"Directory\shellex\CopyHookHandlers\SafeOps",
            @"*\shellex\CopyHookHandlers\SafeOps",
            @"AllFilesystemObjects\shellex\CopyHookHandlers\SafeOps"
        })
        {
            using RegistryKey copyHook = classesRoot.CreateSubKey(copyHookTarget, writable: true)
                ?? throw new InvalidOperationException("SafeOps could not open Explorer copy hook registry key.");
            copyHook.SetValue("", ShellClsid, RegistryValueKind.String);
        }
    }

    [SupportedOSPlatform("windows")]
    private static void RepairProtocol(RegistryKey classesRoot, string safeOpsExe)
    {
        using RegistryKey protocolRoot = classesRoot.CreateSubKey("safeops", writable: true)
            ?? throw new InvalidOperationException("SafeOps could not open protocol registry key.");
        protocolRoot.SetValue("", "URL:SafeOps", RegistryValueKind.String);
        protocolRoot.SetValue("URL Protocol", "", RegistryValueKind.String);

        using RegistryKey defaultIcon = protocolRoot.CreateSubKey("DefaultIcon", writable: true)
            ?? throw new InvalidOperationException("SafeOps could not open protocol icon registry key.");
        defaultIcon.SetValue("", $"\"{safeOpsExe}\",0", RegistryValueKind.String);

        using RegistryKey command = protocolRoot.CreateSubKey(@"shell\open\command", writable: true)
            ?? throw new InvalidOperationException("SafeOps could not open protocol command registry key.");
        command.SetValue("", $"\"{safeOpsExe}\" --ui --handle-notification \"%1\"", RegistryValueKind.String);
    }

    [SupportedOSPlatform("windows")]
    private static void RepairStartup(string safeOpsExe, string startupRootSubKey)
    {
        using RegistryKey startupRoot = Registry.CurrentUser.CreateSubKey(startupRootSubKey, writable: true)
            ?? throw new InvalidOperationException("SafeOps could not open startup registry key.");
        startupRoot.SetValue("SafeOps", $"\"{safeOpsExe}\" --ui --tray-ui", RegistryValueKind.String);
    }
}
