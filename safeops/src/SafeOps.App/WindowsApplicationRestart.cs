using System.Runtime.InteropServices;

internal static class WindowsApplicationRestart
{
    public static void Register(string commandLine)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Application restart registration requires Windows.");
        }

        int result = RegisterApplicationRestart(commandLine, 0);
        if (result < 0)
        {
            Marshal.ThrowExceptionForHR(result);
        }
    }

    public static void Unregister()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("Application restart registration requires Windows.");
        }

        int result = UnregisterApplicationRestart();
        if (result < 0)
        {
            Marshal.ThrowExceptionForHR(result);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegisterApplicationRestart(string? pwzCommandline, int dwFlags);

    [DllImport("kernel32.dll")]
    private static extern int UnregisterApplicationRestart();
}
