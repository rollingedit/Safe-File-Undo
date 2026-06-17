using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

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
        DetailsExpander.Header = BuildDetailsHeader(preview);
        DetailsExpander.Visibility = preview.AffectedItems.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        DetailsText.Text = BuildAffectedItemsText(preview);
    }

    public static bool Confirm(IntPtr ownerWindow, OwnedUndoPreview preview, Action<string>? trace = null)
    {
        return NativeCtrlZUndoDialog.Confirm(ownerWindow, preview, trace);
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
                VisibleItemLineIsValid(visibleText, preview) &&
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

    internal static bool SelfTestMultiItemContract()
    {
        var preview = new OwnedUndoPreview(
            Guid.NewGuid(),
            "Move",
            "Move grouped files",
            "Move back grouped files.",
            "Undo move?",
            "Move back",
            "first.txt",
            @"C:\Users\PC\Desktop\Source",
            @"C:\Users\PC\Desktop\Destination",
            "internal details must not render",
            [
                new AffectedItemPreview("first.txt", @"C:\Users\PC\Desktop\Destination", "File"),
                new AffectedItemPreview("second.txt", @"C:\Users\PC\Desktop\Destination", "File"),
                new AffectedItemPreview("third.txt", @"C:\Users\PC\Desktop\Other", "File")
            ]);
        var dialog = new CtrlZUndoDialog(preview);
        try
        {
            string visibleText = dialog.MessageText.Text;
            string groupedText = dialog.DetailsText.Text;
            return dialog.DetailsExpander.Visibility == Visibility.Visible &&
                !dialog.DetailsExpander.IsExpanded &&
                string.Equals(dialog.DetailsExpander.Header?.ToString(), "Show 3 files", StringComparison.Ordinal) &&
                visibleText.Contains("Items: 3 files", StringComparison.Ordinal) &&
                !visibleText.Contains("Item: first.txt", StringComparison.Ordinal) &&
                groupedText.Contains("...\\PC\\Desktop\\Destination", StringComparison.Ordinal) &&
                groupedText.Contains("- first.txt", StringComparison.Ordinal) &&
                groupedText.Contains("- second.txt", StringComparison.Ordinal) &&
                groupedText.Contains("...\\PC\\Desktop\\Other", StringComparison.Ordinal) &&
                groupedText.Contains("- third.txt", StringComparison.Ordinal) &&
                !groupedText.Contains("internal details", StringComparison.Ordinal) &&
                !groupedText.Contains(preview.TransactionId.ToString("D"), StringComparison.OrdinalIgnoreCase) &&
                !groupedText.Contains("Payload", StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            dialog.Close();
        }
    }

    internal static bool SelfTestNativeMultiItemLayout()
    {
        return SelfTestNativeMultiItemLayout(out _);
    }

    internal static bool SelfTestNativeMultiItemLayout(out string diagnostic)
    {
        var preview = new OwnedUndoPreview(
            Guid.NewGuid(),
            "Move",
            "Move grouped files",
            "Move back grouped files.",
            "Undo move?",
            "Move 3 items back",
            "first.txt",
            @"C:\Users\PC\Desktop\Source",
            @"C:\Users\PC\Desktop\Destination",
            "internal details must not render",
            [
                new AffectedItemPreview("first.txt", @"C:\Users\PC\Desktop\Destination", "File"),
                new AffectedItemPreview("second.txt", @"C:\Users\PC\Desktop\Destination", "File"),
                new AffectedItemPreview("third.txt", @"C:\Users\PC\Desktop\Other", "File")
            ]);

        return NativeCtrlZUndoDialog.SelfTestMultiItemLayout(preview, out diagnostic);
    }

    internal static bool SelfTestNativeThemeContract()
    {
        var preview = new OwnedUndoPreview(
            Guid.NewGuid(),
            "Copy",
            "Copy file",
            "Remove copied file.",
            "Undo copy?",
            "Remove copied file",
            "file.txt",
            null,
            @"C:\Users\PC\Desktop\file.txt",
            "file.txt",
            [new AffectedItemPreview("file.txt", @"C:\Users\PC\Desktop\file.txt", "File")]);

        return NativeCtrlZUndoDialog.SelfTestThemeContract(preview);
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
            $"Action: {preview.Action}"
        };

        if (preview.AffectedItems.Count > 1)
        {
            lines.Add($"Items: {BuildItemCountText(preview.AffectedItems)}");
        }
        else
        {
            lines.Add($"Item: {preview.Item}");
        }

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

    private static string BuildDetailsHeader(OwnedUndoPreview preview)
    {
        return preview.AffectedItems.Count > 1
            ? $"Show {BuildItemCountText(preview.AffectedItems)}"
            : "Affected item";
    }

    private static string BuildAffectedItemsText(OwnedUndoPreview preview)
    {
        if (preview.AffectedItems.Count == 0)
        {
            return string.Empty;
        }

        var groups = preview.AffectedItems
            .GroupBy(item => string.IsNullOrWhiteSpace(item.ParentPath) ? "(unknown folder)" : ShortenPath(item.ParentPath))
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var lines = new List<string>();
        foreach (IGrouping<string, AffectedItemPreview> group in groups)
        {
            if (lines.Count > 0)
            {
                lines.Add(string.Empty);
            }

            lines.Add(group.Key);
            foreach (AffectedItemPreview item in group.OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase))
            {
                lines.Add($"- {item.Name}");
            }
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static string BuildItemCountText(IReadOnlyCollection<AffectedItemPreview> items)
    {
        int fileCount = items.Count(item => string.Equals(item.ItemKind, "File", StringComparison.OrdinalIgnoreCase));
        int folderCount = items.Count(item => string.Equals(item.ItemKind, "Directory", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(item.ItemKind, "Folder", StringComparison.OrdinalIgnoreCase));
        int otherCount = items.Count - fileCount - folderCount;
        if (folderCount == 0 && otherCount == 0)
        {
            return $"{fileCount} {(fileCount == 1 ? "file" : "files")}";
        }

        if (fileCount == 0 && otherCount == 0)
        {
            return $"{folderCount} {(folderCount == 1 ? "folder" : "folders")}";
        }

        if (fileCount == 0 && folderCount == 0)
        {
            return $"{otherCount} {(otherCount == 1 ? "item" : "items")}";
        }

        return $"{items.Count} items";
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

    private static bool VisibleItemLineIsValid(string visibleText, OwnedUndoPreview preview)
    {
        if (preview.AffectedItems.Count > 1)
        {
            return visibleText.Split(Environment.NewLine, StringSplitOptions.None)
                .Any(line => line.StartsWith("Items: ", StringComparison.Ordinal));
        }

        return visibleText.Contains($"Item: {preview.Item}", StringComparison.Ordinal);
    }

    private static bool ShouldShortenPath(string? value)
    {
        return !string.IsNullOrWhiteSpace(value) &&
            Path.IsPathFullyQualified(value) &&
            value.IndexOfAny(['\\', '/']) >= 0;
    }

    private static string ShortenPath(string value)
    {
        if (!Path.IsPathFullyQualified(value))
        {
            return value;
        }

        char[] separators = ['\\', '/'];
        string[] parts = value.Split(separators, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length <= 1)
        {
            return value;
        }

        string separator = value.Contains('\\', StringComparison.Ordinal) ? "\\" : "/";
        return "..." + separator + string.Join(separator, parts.Skip(1).TakeLast(3));
    }

    private static void ConfigureOwnerAndPosition(Window dialog, IntPtr ownerWindow, Action<string>? trace)
    {
        if (ownerWindow == IntPtr.Zero || !IsWindow(ownerWindow) || !IsWindowVisible(ownerWindow))
        {
            trace?.Invoke($"dialog-owner-skip owner={ownerWindow}");
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return;
        }

        if (TryCenterOverWindow(dialog, ownerWindow))
        {
            trace?.Invoke($"dialog-positioned-over-owner owner={ownerWindow}");
        }
        else
        {
            trace?.Invoke($"dialog-owner-position-failed owner={ownerWindow}");
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        dialog.SourceInitialized += (_, _) => trace?.Invoke("dialog-source-initialized");
    }

    private static bool TryCenterOverWindow(Window dialog, IntPtr ownerWindow)
    {
        if (!GetWindowRect(ownerWindow, out RECT ownerRect))
        {
            return false;
        }

        const double estimatedHeight = 150;
        dialog.WindowStartupLocation = WindowStartupLocation.Manual;
        dialog.Left = ownerRect.Left + ((ownerRect.Right - ownerRect.Left) - CompactWidth) / 2;
        dialog.Top = ownerRect.Top + ((ownerRect.Bottom - ownerRect.Top) - estimatedHeight) / 2;
        return true;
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

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int attributeValue, int attributeSize);

    private sealed class NativeCtrlZUndoDialog : Forms.Form
    {
        private const int DialogWidth = 280;
        private readonly Forms.LinkLabel? _detailsLink;
        private readonly Forms.TextBox? _detailsBox;
        private readonly string? _collapsedDetailsText;
        private bool _detailsVisible;

        private NativeCtrlZUndoDialog(OwnedUndoPreview preview)
        {
            Text = "Safe File Undo Ctrl+Z";
            StartPosition = Forms.FormStartPosition.Manual;
            FormBorderStyle = Forms.FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            Width = DialogWidth;
            AutoSize = true;
            AutoSizeMode = Forms.AutoSizeMode.GrowAndShrink;
            Padding = new Forms.Padding(8);
            Font = new Drawing.Font("Segoe UI", 8.25f);

            var root = new Forms.TableLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = Forms.AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                Dock = Forms.DockStyle.Fill,
                Margin = Forms.Padding.Empty
            };
            Controls.Add(root);

            var title = new Forms.Label
            {
                AutoSize = false,
                Width = DialogWidth - 34,
                Text = preview.Title,
                Font = new Drawing.Font(Font, Drawing.FontStyle.Bold),
                Margin = new Forms.Padding(0, 0, 0, 5)
            };
            title.Height = GetTextHeight(title.Text, title.Font, title.Width);
            root.Controls.Add(title);

            AddSummaryRows(root, preview);

            if (preview.AffectedItems.Count > 1)
            {
                _collapsedDetailsText = BuildDetailsHeader(preview);
                _detailsLink = new Forms.LinkLabel
                {
                    AutoSize = true,
                    Text = BuildDetailsLinkText(expanded: false),
                    AccessibleName = _collapsedDetailsText,
                    LinkBehavior = Forms.LinkBehavior.HoverUnderline,
                    LinkColor = Drawing.SystemColors.ControlText,
                    ActiveLinkColor = Drawing.SystemColors.ControlText,
                    VisitedLinkColor = Drawing.SystemColors.ControlText,
                    Margin = new Forms.Padding(0, 0, 0, 5)
                };
                _detailsLink.Click += (_, _) => ToggleDetails();
                root.Controls.Add(_detailsLink);

                _detailsBox = new Forms.TextBox
                {
                    Multiline = true,
                    ReadOnly = true,
                    ScrollBars = Forms.ScrollBars.Vertical,
                    Width = DialogWidth - 34,
                    Height = 120,
                    Text = BuildAffectedItemsText(preview),
                    Visible = false,
                    TabStop = false,
                    Margin = new Forms.Padding(0, 0, 0, 7)
                };
                root.Controls.Add(_detailsBox);
            }

            var buttons = new Forms.FlowLayoutPanel
            {
                FlowDirection = Forms.FlowDirection.LeftToRight,
                AutoSize = true,
                Anchor = Forms.AnchorStyles.None,
                Margin = new Forms.Padding(0, 2, 0, 0)
            };
            root.Controls.Add(buttons);

            var reject = new Forms.Button
            {
                Text = "Reject",
                AccessibleName = "Reject Safe File Undo Ctrl+Z undo",
                DialogResult = Forms.DialogResult.Cancel,
                Width = 74,
                Height = 24,
                Margin = new Forms.Padding(0)
            };
            buttons.Controls.Add(reject);

            var approve = new Forms.Button
            {
                Text = "Approve",
                AccessibleName = "Approve Safe File Undo Ctrl+Z undo",
                DialogResult = Forms.DialogResult.OK,
                Width = 74,
                Height = 24,
                Margin = new Forms.Padding(8, 0, 0, 0)
            };
            buttons.Controls.Add(approve);

            AcceptButton = approve;
            CancelButton = reject;
            ApplyNativeTheme();
        }

        private void AddSummaryRows(Forms.TableLayoutPanel root, OwnedUndoPreview preview)
        {
            var summary = new Forms.TableLayoutPanel
            {
                AutoSize = true,
                AutoSizeMode = Forms.AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                Width = DialogWidth - 34,
                Margin = new Forms.Padding(0, 0, 0, 5)
            };
            summary.ColumnStyles.Add(new Forms.ColumnStyle(Forms.SizeType.Absolute, 43));
            summary.ColumnStyles.Add(new Forms.ColumnStyle(Forms.SizeType.Percent, 100));
            root.Controls.Add(summary);

            AddSummaryRow(summary, "Action:", preview.Action);
            AddSummaryRow(
                summary,
                preview.AffectedItems.Count > 1 ? "Items:" : "Item:",
                preview.AffectedItems.Count > 1 ? BuildItemCountText(preview.AffectedItems) : preview.Item);
            if (!string.IsNullOrWhiteSpace(preview.FromPath))
            {
                AddSummaryRow(summary, "From:", ShortenPath(preview.FromPath));
            }

            if (!string.IsNullOrWhiteSpace(preview.ToPath))
            {
                AddSummaryRow(summary, "To:", ShortenPath(preview.ToPath));
            }
        }

        private void AddSummaryRow(Forms.TableLayoutPanel summary, string label, string value)
        {
            int row = summary.RowCount++;
            summary.RowStyles.Add(new Forms.RowStyle(Forms.SizeType.AutoSize));

            var labelControl = new Forms.Label
            {
                AutoSize = true,
                Text = label,
                Font = new Drawing.Font(Font, Drawing.FontStyle.Bold),
                Margin = new Forms.Padding(0, 0, 2, 1)
            };
            summary.Controls.Add(labelControl, 0, row);

            var valueControl = new Forms.Label
            {
                AutoSize = false,
                Width = DialogWidth - 77,
                Text = value,
                Margin = new Forms.Padding(0, 0, 0, 1)
            };
            valueControl.Height = GetTextHeight(valueControl.Text, valueControl.Font, valueControl.Width);
            summary.Controls.Add(valueControl, 1, row);
        }

        internal static bool SelfTestMultiItemLayout(OwnedUndoPreview preview)
        {
            return SelfTestMultiItemLayout(preview, out _);
        }

        internal static bool SelfTestMultiItemLayout(OwnedUndoPreview preview, out string diagnostic)
        {
            using var dialog = new NativeCtrlZUndoDialog(preview);
            dialog.CreateControl();
            dialog.PerformLayout();
            Forms.Control[] controls = EnumerateControls(dialog).ToArray();
            Forms.LinkLabel? detailsLink = controls
                .OfType<Forms.LinkLabel>()
                .FirstOrDefault();
            Forms.TextBox? detailsBox = controls
                .OfType<Forms.TextBox>()
                .FirstOrDefault();
            Forms.Button[] buttons = controls
                .OfType<Forms.Button>()
                .ToArray();
            Forms.TableLayoutPanel? summary = controls
                .OfType<Forms.TableLayoutPanel>()
                .FirstOrDefault(panel => panel.ColumnCount == 2);
            Forms.FlowLayoutPanel? buttonPanel = buttons.FirstOrDefault()?.Parent as Forms.FlowLayoutPanel;
            bool hasBoldLabels = summary?.Controls
                .OfType<Forms.Label>()
                .Where(label => label.Text is "Action:" or "Items:" or "From:" or "To:")
                .All(label => label.Font.Bold) == true;
            bool hasExpectedLabels = summary?.Controls
                .OfType<Forms.Label>()
                .Count(label => label.Text is "Action:" or "Items:" or "From:" or "To:") == 4;
            bool compactWidth = dialog.Width >= DialogWidth - 16 &&
                dialog.Width <= DialogWidth + 24 &&
                summary?.Width <= DialogWidth &&
                detailsLink?.Width <= DialogWidth - 34;
            bool expandsAndCollapses = false;
            if (detailsLink is not null && detailsBox is not null)
            {
                bool initiallyCollapsed = !dialog._detailsVisible && detailsLink.Text == "> Show 3 files";
                dialog.ToggleDetails();
                dialog.PerformLayout();
                bool expanded = dialog._detailsVisible && detailsLink.Text == "v Hide files";
                dialog.ToggleDetails();
                dialog.PerformLayout();
                bool collapsedAgain = !dialog._detailsVisible && detailsLink.Text == "> Show 3 files";
                expandsAndCollapses = initiallyCollapsed && expanded && collapsedAgain;
            }

            bool passed = compactWidth &&
                detailsLink is not null &&
                detailsLink.Left <= 10 &&
                detailsBox is not null &&
                buttons.Length == 2 &&
                buttons[0].Text == "Reject" &&
                buttons[1].Text == "Approve" &&
                buttons.All(button => button.Width == 74) &&
                buttonPanel is { Anchor: Forms.AnchorStyles.None } &&
                hasBoldLabels &&
                hasExpectedLabels &&
                expandsAndCollapses;
            diagnostic =
                $"width={dialog.Width} compact={compactWidth} " +
                $"linkText={detailsLink?.Text ?? "<null>"} linkLeft={detailsLink?.Left.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "<null>"} " +
                $"detailsBox={(detailsBox is not null)} buttons={buttons.Length} buttonPanelAnchor={buttonPanel?.Anchor.ToString() ?? "<null>"} " +
                $"bold={hasBoldLabels} labels={hasExpectedLabels} expandCollapse={expandsAndCollapses}";
            return passed;
        }

        internal static bool SelfTestThemeContract(OwnedUndoPreview preview)
        {
            using var dialog = new NativeCtrlZUndoDialog(preview);
            if (!IsWindowsAppDarkTheme())
            {
                return dialog.BackColor == Drawing.SystemColors.Control;
            }

            return dialog.BackColor == Drawing.Color.FromArgb(32, 32, 32) &&
                dialog.ForeColor == Drawing.Color.FromArgb(245, 245, 245) &&
                EnumerateControls(dialog).OfType<Forms.Label>().All(label => label.ForeColor == dialog.ForeColor);
        }

        private static IEnumerable<Forms.Control> EnumerateControls(Forms.Control root)
        {
            foreach (Forms.Control child in root.Controls)
            {
                yield return child;
                foreach (Forms.Control descendant in EnumerateControls(child))
                {
                    yield return descendant;
                }
            }
        }

        public static bool Confirm(IntPtr ownerWindow, OwnedUndoPreview preview, Action<string>? trace)
        {
            trace?.Invoke("native-dialog-construct-start");
            using var dialog = new NativeCtrlZUndoDialog(preview);
            trace?.Invoke("native-dialog-construct-end");
            PositionDialog(dialog, ownerWindow, trace);
            dialog.Shown += (_, _) =>
            {
                trace?.Invoke("native-dialog-content-rendered");
                dialog.Activate();
            };

            trace?.Invoke("native-dialog-show-start");
            try
            {
                Forms.DialogResult result = dialog.ShowDialog(new WindowHandleOwner(ownerWindow));
                bool confirmed = result == Forms.DialogResult.OK;
                trace?.Invoke($"native-dialog-show-end confirmed={confirmed}");
                return confirmed;
            }
            catch (Exception ex)
            {
                trace?.Invoke($"native-dialog-show-failed {ex.GetType().Name}: {ex.Message}");
                throw;
            }
        }

        private static void PositionDialog(Forms.Form dialog, IntPtr ownerWindow, Action<string>? trace)
        {
            dialog.StartPosition = Forms.FormStartPosition.Manual;
            if (ownerWindow != IntPtr.Zero &&
                IsWindow(ownerWindow) &&
                IsWindowVisible(ownerWindow) &&
                GetWindowRect(ownerWindow, out RECT ownerRect))
            {
                int ownerWidth = ownerRect.Right - ownerRect.Left;
                int ownerHeight = ownerRect.Bottom - ownerRect.Top;
                int estimatedHeight = 150;
                dialog.Location = new Drawing.Point(
                    ownerRect.Left + Math.Max(0, (ownerWidth - DialogWidth) / 2),
                    ownerRect.Top + Math.Max(0, (ownerHeight - estimatedHeight) / 2));
                trace?.Invoke($"native-dialog-positioned-over-owner owner={ownerWindow}");
                return;
            }

            Drawing.Rectangle workArea = Forms.Screen.PrimaryScreen?.WorkingArea ?? new Drawing.Rectangle(0, 0, 1024, 768);
            dialog.Location = new Drawing.Point(
                workArea.Left + Math.Max(0, (workArea.Width - DialogWidth) / 2),
                workArea.Top + Math.Max(0, (workArea.Height - 150) / 2));
            trace?.Invoke($"native-dialog-owner-skip owner={ownerWindow}");
        }

        private static int GetTextHeight(string text, Drawing.Font font, int width)
        {
            Drawing.Size proposed = new(width, 0);
            Drawing.Size size = Forms.TextRenderer.MeasureText(text, font, proposed, Forms.TextFormatFlags.WordBreak);
            return Math.Max(size.Height + 2, font.Height + 4);
        }

        private void ToggleDetails()
        {
            if (_detailsLink is null || _detailsBox is null)
            {
                return;
            }

            _detailsVisible = !_detailsVisible;
            _detailsBox.Visible = _detailsVisible;
            _detailsLink.Text = BuildDetailsLinkText(_detailsVisible);
        }

        private string BuildDetailsLinkText(bool expanded)
        {
            return expanded ? "v Hide files" : $"> {_collapsedDetailsText}";
        }

        private void ApplyNativeTheme()
        {
            if (!IsWindowsAppDarkTheme())
            {
                return;
            }

            Drawing.Color background = Drawing.Color.FromArgb(32, 32, 32);
            Drawing.Color foreground = Drawing.Color.FromArgb(245, 245, 245);
            Drawing.Color secondary = Drawing.Color.FromArgb(222, 222, 222);
            Drawing.Color buttonBackground = Drawing.Color.FromArgb(48, 48, 48);
            Drawing.Color buttonBorder = Drawing.Color.FromArgb(120, 120, 120);

            BackColor = background;
            ForeColor = foreground;
            ApplyNativeThemeToControls(this, background, foreground, secondary, buttonBackground, buttonBorder);
            HandleCreated += (_, _) => TrySetDarkTitleBar(Handle);
        }

        private static void ApplyNativeThemeToControls(
            Forms.Control root,
            Drawing.Color background,
            Drawing.Color foreground,
            Drawing.Color secondary,
            Drawing.Color buttonBackground,
            Drawing.Color buttonBorder)
        {
            foreach (Forms.Control control in root.Controls)
            {
                switch (control)
                {
                    case Forms.Button button:
                        button.BackColor = buttonBackground;
                        button.ForeColor = foreground;
                        button.FlatStyle = Forms.FlatStyle.Flat;
                        button.FlatAppearance.BorderColor = buttonBorder;
                        break;
                    case Forms.LinkLabel link:
                        link.BackColor = background;
                        link.ForeColor = secondary;
                        link.LinkColor = secondary;
                        link.ActiveLinkColor = foreground;
                        link.VisitedLinkColor = secondary;
                        break;
                    case Forms.TextBox textBox:
                        textBox.BackColor = Drawing.Color.FromArgb(24, 24, 24);
                        textBox.ForeColor = secondary;
                        textBox.BorderStyle = Forms.BorderStyle.FixedSingle;
                        break;
                    default:
                        control.BackColor = background;
                        control.ForeColor = foreground;
                        break;
                }

                ApplyNativeThemeToControls(control, background, foreground, secondary, buttonBackground, buttonBorder);
            }
        }
    }

    private sealed class WindowHandleOwner : Forms.IWin32Window
    {
        public WindowHandleOwner(IntPtr handle)
        {
            Handle = handle;
        }

        public IntPtr Handle { get; }
    }
}
