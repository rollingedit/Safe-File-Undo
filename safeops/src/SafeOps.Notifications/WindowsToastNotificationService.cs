using System.Runtime.InteropServices;
using System.Security;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace SafeOps.Notifications;

public sealed class WindowsToastNotificationService
{
    public const string AppUserModelId = "SafeFileUndo.Desktop";

    public NotificationDeliveryResult Show(NotificationRequest request, string executablePath)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (string.IsNullOrWhiteSpace(executablePath))
        {
            throw new ArgumentException("Executable path is required.", nameof(executablePath));
        }

        string fullExecutablePath = Path.GetFullPath(executablePath);
        if (!File.Exists(fullExecutablePath))
        {
            throw new FileNotFoundException("Safe File Undo executable was not found.", fullExecutablePath);
        }

        string shortcutPath = WindowsToastShortcut.Ensure(AppUserModelId, fullExecutablePath);
        XmlDocument xml = new();
        xml.LoadXml(BuildToastXml(request));

        ToastNotification notification = new(xml);
        ToastNotificationManager.CreateToastNotifier(AppUserModelId).Show(notification);

        return new NotificationDeliveryResult(
            true,
            AppUserModelId,
            shortcutPath,
            "Windows toast notification submitted.");
    }

    public static string BuildToastXml(NotificationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        string launch = request.Actions.FirstOrDefault(action => action.Kind == NotificationActionKind.View)?.Arguments
            ?? request.Actions.FirstOrDefault()?.Arguments
            ?? "safefileundo://";
        string actions = string.Concat(request.Actions.Select(action =>
            $"""<action content="{Escape(action.Label)}" arguments="{Escape(action.Arguments)}" activationType="protocol" />"""));

        return
            $"""
            <toast launch="{Escape(launch)}" activationType="protocol">
              <visual>
                <binding template="ToastGeneric">
                  <text>{Escape(request.Title)}</text>
                  <text>{Escape(request.Body)}</text>
                </binding>
              </visual>
              <actions>
                {actions}
              </actions>
            </toast>
            """;
    }

    private static string Escape(string value)
    {
        return SecurityElement.Escape(value) ?? string.Empty;
    }
}

internal static class WindowsToastShortcut
{
    private static readonly PropertyKey AppUserModelIdKey = new(
        new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"),
        5);

    public static string Ensure(string appUserModelId, string executablePath)
    {
        for (int attempt = 1; attempt <= 5; attempt++)
        {
            try
            {
                return EnsureOnce(appUserModelId, executablePath);
            }
            catch (Exception ex) when (IsSharingViolation(ex) && attempt < 5)
            {
                Thread.Sleep(TimeSpan.FromMilliseconds(150 * attempt));
            }
        }

        return EnsureOnce(appUserModelId, executablePath);
    }

    private static string EnsureOnce(string appUserModelId, string executablePath)
    {
        string programs = Environment.GetFolderPath(Environment.SpecialFolder.StartMenu);
        string shortcutPath = Path.Combine(programs, "Programs", "Safe File Undo.lnk");
        Directory.CreateDirectory(Path.GetDirectoryName(shortcutPath)!);

        object shellLink = new ShellLink();
        IShellLinkW link = (IShellLinkW)shellLink;
        link.SetPath(executablePath);
        link.SetArguments(string.Empty);
        link.SetDescription("Safe File Undo");
        link.SetWorkingDirectory(Path.GetDirectoryName(executablePath) ?? string.Empty);
        link.SetIconLocation(executablePath, 0);

        IPersistFile persistFile = (IPersistFile)link;
        persistFile.Save(shortcutPath, true);

        Guid propertyStoreId = typeof(IPropertyStore).GUID;
        int result = SHGetPropertyStoreFromParsingName(shortcutPath, nint.Zero, 2, ref propertyStoreId, out IPropertyStore propertyStore);
        Marshal.ThrowExceptionForHR(result);
        PropertyKey appUserModelIdKey = AppUserModelIdKey;
        PropVariant appId = PropVariant.FromString(appUserModelId);
        try
        {
            propertyStore.SetValue(ref appUserModelIdKey, ref appId);
            propertyStore.Commit();
        }
        finally
        {
            appId.Dispose();
        }

        return shortcutPath;
    }

    private static bool IsSharingViolation(Exception exception)
    {
        const int SharingViolation = unchecked((int)0x80070020);
        return exception.HResult == SharingViolation;
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private sealed class ShellLink;

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath(nint pszFile, int cchMaxPath, nint pfd, uint fFlags);
        void GetIDList(out nint ppidl);
        void SetIDList(nint pidl);
        void GetDescription(nint pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory(nint pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments(nint pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation(nint pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(nint hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("0000010b-0000-0000-C000-000000000046")]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        void IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99")]
    private interface IPropertyStore
    {
        void GetCount(out uint cProps);
        void GetAt(uint iProp, out PropertyKey pkey);
        void GetValue(ref PropertyKey key, out PropVariant pv);
        void SetValue(ref PropertyKey key, ref PropVariant propvar);
        void Commit();
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct PropertyKey(Guid formatId, uint propertyId)
    {
        private Guid formatId = formatId;
        private uint propertyId = propertyId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PropVariant : IDisposable
    {
        private ushort valueType;
        private ushort reserved1;
        private ushort reserved2;
        private ushort reserved3;
        private nint value;
        private nint value2;

        public static PropVariant FromString(string value)
        {
            return new PropVariant
            {
                valueType = 31,
                value = Marshal.StringToCoTaskMemUni(value)
            };
        }

        public void Dispose()
        {
            _ = PropVariantClear(ref this);
            GC.SuppressFinalize(this);
        }
    }

    [DllImport("ole32.dll")]
    private static extern int PropVariantClear(ref PropVariant pvar);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetPropertyStoreFromParsingName(
        [MarshalAs(UnmanagedType.LPWStr)] string pszPath,
        nint pbc,
        uint flags,
        ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IPropertyStore ppv);
}
