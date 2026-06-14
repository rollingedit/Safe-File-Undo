using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace SafeOps.Desktop;

public partial class CtrlZUndoDialog : Window
{
    private const double CompactWidth = 280;

    public CtrlZUndoDialog(OwnedUndoPreview preview)
    {
        InitializeComponent();
        ApplyTheme();
        OperationText.Text = preview.Title;
        MessageText.Text = BuildVisibleText(preview);
        DetailsText.Text = preview.Details;
    }

    public static bool Confirm(IntPtr ownerWindow, OwnedUndoPreview preview)
    {
        var dialog = new CtrlZUndoDialog(preview);
        ConfigureOwnerAndPosition(dialog, ownerWindow);

        return dialog.ShowDialog() == true;
    }

    internal static bool SelfTestCompactContract(OwnedUndoPreview preview)
    {
        var dialog = new CtrlZUndoDialog(preview);
        try
        {
            string visibleText = dialog.MessageText.Text;
            bool fromPathShouldBeShortened = ShouldShortenPath(preview.FromPath);
            bool toPathShouldBeShortened = ShouldShortenPath(preview.ToPath);
            return Math.Abs(dialog.Width - CompactWidth) < 0.1 &&
                dialog.SizeToContent == SizeToContent.Height &&
                dialog.ResizeMode == ResizeMode.NoResize &&
                !dialog.DetailsExpander.IsExpanded &&
                string.Equals(dialog.RejectButton.Content?.ToString(), "_Reject", StringComparison.Ordinal) &&
                string.Equals(dialog.RunUndoButton.Content?.ToString(), "_Approve", StringComparison.Ordinal) &&
                string.Equals(dialog.OperationText.Text, preview.Title, StringComparison.Ordinal) &&
                visibleText.Contains($"Action: {preview.Action}", StringComparison.Ordinal) &&
                visibleText.Contains($"Item: {preview.Item}", StringComparison.Ordinal) &&
                PathLineIsValid(visibleText, "From:", preview.FromPath) &&
                PathLineIsValid(visibleText, "To:", preview.ToPath) &&
                (!fromPathShouldBeShortened || !visibleText.Contains(preview.FromPath!, StringComparison.Ordinal)) &&
                (!toPathShouldBeShortened || !visibleText.Contains(preview.ToPath!, StringComparison.Ordinal)) &&
                !visibleText.Contains(preview.TransactionId.ToString("D"), StringComparison.OrdinalIgnoreCase) &&
                !visibleText.Contains("Transaction:", StringComparison.OrdinalIgnoreCase) &&
                !visibleText.Contains("Payload", StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            dialog.Close();
        }
    }

    private void RejectButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    private void RunUndoButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }

    private static string BuildVisibleText(OwnedUndoPreview preview)
    {
        var lines = new List<string>
        {
            $"Action: {preview.Action}",
            $"Item: {preview.Item}"
        };

        if (!string.IsNullOrWhiteSpace(preview.FromPath))
        {
            lines.Add($"From: {ShortenPath(preview.FromPath)}");
        }

        if (!string.IsNullOrWhiteSpace(preview.ToPath))
        {
            lines.Add($"To: {ShortenPath(preview.ToPath)}");
        }

        return string.Join(Environment.NewLine, lines);
    }

    private void ApplyTheme()
    {
        if (!IsWindowsAppDarkTheme())
        {
            return;
        }

        var background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(32, 32, 32));
        var foreground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(245, 245, 245));
        var secondary = new SolidColorBrush(System.Windows.Media.Color.FromRgb(222, 222, 222));
        var buttonBackground = new SolidColorBrush(System.Windows.Media.Color.FromRgb(48, 48, 48));
        var buttonBorder = new SolidColorBrush(System.Windows.Media.Color.FromRgb(120, 120, 120));

        Background = background;
        Foreground = foreground;
        RootGrid.Background = background;
        OperationText.Foreground = foreground;
        MessageText.Foreground = secondary;
        DetailsExpander.Foreground = secondary;
        DetailsText.Foreground = secondary;
        RejectButton.Background = buttonBackground;
        RejectButton.Foreground = foreground;
        RejectButton.BorderBrush = buttonBorder;
        RunUndoButton.Background = buttonBackground;
        RunUndoButton.Foreground = foreground;
        RunUndoButton.BorderBrush = buttonBorder;

        SourceInitialized += (_, _) => TrySetDarkTitleBar(new WindowInteropHelper(this).Handle);
    }

    private static bool IsWindowsAppDarkTheme()
    {
        try
        {
            object? value = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize")
                ?.GetValue("AppsUseLightTheme");
            return value is int appsUseLightTheme && appsUseLightTheme == 0;
        }
        catch (Exception ex) when (ex is ObjectDisposedException or SecurityException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void TrySetDarkTitleBar(IntPtr window)
    {
        if (window == IntPtr.Zero)
        {
            return;
        }

        int enabled = 1;
        _ = DwmSetWindowAttribute(window, 20, ref enabled, sizeof(int));
        _ = DwmSetWindowAttribute(window, 19, ref enabled, sizeof(int));
    }

    private static bool PathLineIsValid(string visibleText, string label, string? path)
    {
        bool hasLine = visibleText.Split(Environment.NewLine, StringSplitOptions.None)
            .Any(line => line.StartsWith(label + " ", StringComparison.Ordinal));
        if (string.IsNullOrWhiteSpace(path))
        {
            return !hasLine;
        }

        return visibleText.Contains($"{label} {ShortenPath(path)}", StringComparison.Ordinal);
    }

    private static bool ShouldShortenPath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            !Path.IsPathFullyQualified(value))
        {
            return false;
        }

        char[] separators = ['\\', '/'];
        return value.Split(separators, StringSplitOptions.RemoveEmptyEntries).Length > 4;
    }

    private static string ShortenPath(string value)
    {
        if (!Path.IsPathFullyQualified(value))
        {
            return value;
        }

        char[] separators = ['\\', '/'];
        string[] parts = value.Split(separators, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length <= 4)
        {
            return value;
        }

        string separator = value.Contains('\\', StringComparison.Ordinal) ? "\\" : "/";
        return "..." + separator + string.Join(separator, parts.TakeLast(3));
    }

    private static void ConfigureOwnerAndPosition(Window dialog, IntPtr ownerWindow)
    {
        if (ownerWindow == IntPtr.Zero)
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return;
        }

        var helper = new WindowInteropHelper(dialog)
        {
            Owner = ownerWindow
        };
        dialog.SourceInitialized += (_, _) =>
        {
            dialog.UpdateLayout();
            CenterOverWindow(dialog, ownerWindow);
        };
    }

    private static void CenterOverWindow(Window dialog, IntPtr ownerWindow)
    {
        if (!GetWindowRect(ownerWindow, out RECT ownerRect))
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return;
        }

        dialog.Left = ownerRect.Left + ((ownerRect.Right - ownerRect.Left) - dialog.ActualWidth) / 2;
        dialog.Top = ownerRect.Top + ((ownerRect.Bottom - ownerRect.Top) - dialog.ActualHeight) / 2;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int attributeValue, int attributeSize);
}
