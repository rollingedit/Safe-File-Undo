using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace SafeOps.Desktop;

public partial class CtrlZUndoDialog : Window
{
    private const double CompactWidth = 280;

    public CtrlZUndoDialog(OwnedUndoPreview preview)
    {
        InitializeComponent();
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
            return Math.Abs(dialog.Width - CompactWidth) < 0.1 &&
                dialog.SizeToContent == SizeToContent.Height &&
                dialog.ResizeMode == ResizeMode.NoResize &&
                !dialog.DetailsExpander.IsExpanded &&
                string.Equals(dialog.RejectButton.Content?.ToString(), "_Reject", StringComparison.Ordinal) &&
                string.Equals(dialog.RunUndoButton.Content?.ToString(), "_Approve", StringComparison.Ordinal) &&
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
}
