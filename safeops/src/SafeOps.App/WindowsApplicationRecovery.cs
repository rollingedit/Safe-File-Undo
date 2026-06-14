using System.Runtime.InteropServices;

internal static class WindowsApplicationRecovery
{
    private static readonly ApplicationRecoveryCallback RecoveryCallback = OnRecovery;

    public static void Register()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Application recovery callback registration requires Windows.");
        }

        int result = RegisterApplicationRecoveryCallback(RecoveryCallback, IntPtr.Zero, 5000, 0);
        if (result < 0)
        {
            Marshal.ThrowExceptionForHR(result);
        }
    }

    public static void Unregister()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Application recovery callback registration requires Windows.");
        }

        int result = UnregisterApplicationRecoveryCallback();
        if (result < 0)
        {
            Marshal.ThrowExceptionForHR(result);
        }
    }

    private static int OnRecovery(IntPtr parameter)
    {
        bool success = false;
        try
        {
            int progressResult = ApplicationRecoveryInProgress(out bool canceled);
            if (progressResult >= 0 && !canceled)
            {
                string directory = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Safe File Undo",
                    "Recovery");
                Directory.CreateDirectory(directory);
                File.WriteAllText(Path.Combine(directory, "last-callback.txt"), DateTimeOffset.UtcNow.ToString("O"));
                success = true;
            }
        }
        finally
        {
            ApplicationRecoveryFinished(success);
        }

        return 0;
    }

    private delegate int ApplicationRecoveryCallback(IntPtr parameter);

    [DllImport("kernel32.dll")]
    private static extern int RegisterApplicationRecoveryCallback(
        ApplicationRecoveryCallback pRecoveryCallback,
        IntPtr pvParameter,
        uint dwPingInterval,
        uint dwFlags);

    [DllImport("kernel32.dll")]
    private static extern int UnregisterApplicationRecoveryCallback();

    [DllImport("kernel32.dll")]
    private static extern int ApplicationRecoveryInProgress([MarshalAs(UnmanagedType.Bool)] out bool pbCanceled);

    [DllImport("kernel32.dll")]
    private static extern void ApplicationRecoveryFinished([MarshalAs(UnmanagedType.Bool)] bool bSuccess);
}
