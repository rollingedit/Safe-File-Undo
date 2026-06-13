using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using SafeOps.Core;
using SafeOps.Notifications;
using Win32OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using WpfBrushes = System.Windows.Media.Brushes;
using WpfClipboard = System.Windows.Clipboard;
using WpfColor = System.Windows.Media.Color;
using WpfMessageBox = System.Windows.MessageBox;
using WpfSystemColors = System.Windows.SystemColors;

namespace SafeOps.Desktop;

public partial class MainWindow : Window
{
    private const string CtrlZTracePathEnvironmentVariable = "SAFEOPS_CTRLZ_TRACE";
    private readonly SafeOpsWorkspace _workspace;
    private readonly string[] _startupArgs;
    private readonly TaskCompletionSource<Guid> _notificationUndoCompletionForSelfTest = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private IReadOnlyList<TransactionRow> _historyRows = [];
    private Guid? _pendingNotificationUndo;

    public MainWindow(SafeOpsWorkspace workspace, string[] startupArgs)
    {
        _workspace = workspace;
        _startupArgs = startupArgs;
        InitializeComponent();
        Closed += (_, _) => _workspace.Dispose();
        Loaded += MainWindow_Loaded;
        RefreshAll();
        ApplyStartupArgs();
    }

    private void ApplyStartupArgs()
    {
        if (_startupArgs.Length == 0)
        {
            return;
        }

        FooterText.Text = "Started with: " + string.Join(" ", _startupArgs);
        if (_startupArgs.Length == 3 &&
            string.Equals(_startupArgs[0], "--from-explorer", StringComparison.Ordinal) &&
            string.Equals(_startupArgs[1], "--manifest", StringComparison.Ordinal) &&
            File.Exists(_startupArgs[2]))
        {
            string manifest = _startupArgs[2];
            SourcePathText.Text = string.Join("; ", ReadExplorerManifest(manifest, consume: true));
            MainTabs.SelectedIndex = 1;
            return;
        }

        if (_startupArgs.Length == 2 &&
            string.Equals(_startupArgs[0], "--handle-notification", StringComparison.Ordinal))
        {
            ApplyNotificationRoute(_startupArgs[1]);
        }
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (_pendingNotificationUndo is Guid transactionId)
        {
            _pendingNotificationUndo = null;
            await RunNotificationUndoAsync(transactionId);
        }
    }

    private void ApplyNotificationRoute(string routeText)
    {
        MainTabs.SelectedIndex = 2;
        if (!SafeOpsNotificationRouteParser.TryParse(routeText, out NotificationRoute route))
        {
            TransactionDetailText.Text = "SafeOps notification action was not recognized.";
            return;
        }

        SelectTransaction(route.TransactionId);
        if (route.Kind == NotificationRouteKind.Undo)
        {
            _pendingNotificationUndo = route.TransactionId;
            TransactionDetailText.Text = $"SafeOps undo requested for transaction {route.TransactionId:D}.";
        }
    }

    private async Task RunNotificationUndoAsync(Guid transactionId)
    {
        BrokerResult result = await RunBrokerWithProgressAsync(
            ["--undo", transactionId.ToString("D")],
            "Running SafeOps undo",
            $"SafeOps is undoing transaction {transactionId:D}.");
        RefreshAll();
        SelectTransaction(transactionId);
        TransactionDetailText.Text = FormatBrokerResult(result) + Environment.NewLine + TransactionDetailText.Text;
        _notificationUndoCompletionForSelfTest.TrySetResult(transactionId);
    }

    public static IReadOnlyList<string> ReadExplorerManifest(string manifestPath, bool consume)
    {
        string[] paths = File.ReadAllLines(manifestPath)
            .Where(line => !string.IsNullOrWhiteSpace(line))
            .ToArray();
        if (consume)
        {
            File.Delete(manifestPath);
        }

        return paths;
    }

    internal bool IsTransactionSelectedForSelfTest(Guid transactionId)
    {
        return MainTabs.SelectedIndex == 2 &&
            HistoryList.SelectedItem is TransactionRow row &&
            row.Id == transactionId &&
            TransactionDetailText.Text.Contains($"Transaction: {transactionId:D}", StringComparison.Ordinal);
    }

    internal Task<Guid> NotificationUndoCompletionForSelfTest => _notificationUndoCompletionForSelfTest.Task;

    internal bool IsTransactionUndoneForSelfTest(Guid transactionId)
    {
        return MainTabs.SelectedIndex == 2 &&
            HistoryList.SelectedItem is TransactionRow row &&
            row.Id == transactionId &&
            string.Equals(row.Undo, UndoStatus.Undone.ToString(), StringComparison.Ordinal) &&
            TransactionDetailText.Text.Contains("Undo: Undone", StringComparison.Ordinal);
    }

    internal async Task RunExplorerCtrlZUndoAsync(OwnedUndoPreview preview, bool requireConfirmation)
    {
        TraceCtrlZ("main-window-run-start");
        MainTabs.SelectedIndex = 2;
        RefreshAll();
        SelectTransaction(preview.TransactionId);
        TransactionDetailText.Text =
            "Explorer Ctrl+Z is showing the SafeOps-owned undo stack." +
            Environment.NewLine +
            preview.Message +
            Environment.NewLine +
            Environment.NewLine +
            "Recorded file operation steps:" +
            Environment.NewLine +
            preview.Details +
            Environment.NewLine +
            Environment.NewLine +
            TransactionDetailText.Text;

        if (requireConfirmation)
        {
            TraceCtrlZ("ctrl-z-dialog-show");
            bool confirmed = CtrlZUndoDialog.Confirm(this, preview);
            TraceCtrlZ($"ctrl-z-dialog-result={confirmed}");
            if (!confirmed)
            {
                return;
            }
        }

        await RunNotificationUndoAsync(preview.TransactionId);
    }

    private static void TraceCtrlZ(string message)
    {
        string? tracePath = Environment.GetEnvironmentVariable(CtrlZTracePathEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(tracePath))
        {
            return;
        }

        try
        {
            File.AppendAllText(tracePath, $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
        }
    }

    internal bool ValidateLayoutForSelfTest()
    {
        UpdateLayout();

        string[] expectedTabs = ["Status", "Operate", "History", "Storage", "Settings", "Repair"];
        if (MainTabs.Items.Count != expectedTabs.Length)
        {
            return false;
        }

        for (int index = 0; index < expectedTabs.Length; index++)
        {
            if (MainTabs.Items[index] is not TabItem tab ||
                !string.Equals(tab.Header?.ToString(), expectedTabs[index], StringComparison.Ordinal))
            {
                return false;
            }
        }

        if (ActualWidth < MinWidth ||
            ActualHeight < MinHeight ||
            string.IsNullOrWhiteSpace(StatusSummaryText.Text) ||
            string.IsNullOrWhiteSpace(StatusLogText.Text) ||
            string.IsNullOrWhiteSpace(DatabasePathText.Text) ||
            string.IsNullOrWhiteSpace(PayloadPathText.Text) ||
            string.IsNullOrWhiteSpace(StorageText.Text) ||
            HealthList.Items.Count == 0 ||
            OperationCombo.Items.Count != 6)
        {
            return false;
        }

        FrameworkElement[] namedControls =
        [
            HealthList,
            StatusLogText,
            OperationCombo,
            SourcePathText,
            DestinationPathText,
            PreviewText,
            HistoryList,
            TransactionDetailText,
            StorageText,
            ThemeCombo,
            RepairText
        ];

        if (namedControls.Any(control => string.IsNullOrWhiteSpace(AutomationProperties.GetName(control))))
        {
            return false;
        }

        foreach (TabItem tab in MainTabs.Items.OfType<TabItem>())
        {
            tab.IsSelected = true;
            tab.UpdateLayout();
            if (tab.ActualWidth <= 0 || tab.ActualHeight <= 0)
            {
                return false;
            }
        }

        MainTabs.SelectedIndex = 0;
        return true;
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e) => RefreshAll();

    private void PreviewButton_Click(object sender, RoutedEventArgs e)
    {
        string[] arguments = BuildBrokerArguments(preview: true);
        if (arguments.Length == 0)
        {
            PreviewText.Text = "Source and destination fields are required for this operation.";
            return;
        }

        BrokerResult result = _workspace.RunBroker(arguments);
        PreviewText.Text = FormatBrokerResult(result);
    }

    private async void RunOperationButton_Click(object sender, RoutedEventArgs e)
    {
        string[] arguments = BuildBrokerArguments(preview: false);
        if (arguments.Length == 0)
        {
            PreviewText.Text = "Source and destination fields are required for this operation.";
            return;
        }

        MessageBoxResult confirmation = WpfMessageBox.Show(
            this,
            "Run this SafeOps operation now?",
            "SafeOps",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Question,
            MessageBoxResult.Cancel);
        if (confirmation != MessageBoxResult.OK)
        {
            return;
        }

        BrokerResult result = await RunBrokerWithProgressAsync(arguments, "Running SafeOps operation", "SafeOps is executing the selected operation.");
        PreviewText.Text = FormatBrokerResult(result);
        RefreshAll();
    }

    private void BrowseSourceButton_Click(object sender, RoutedEventArgs e)
    {
        string? selected = PickPath();
        if (selected is not null)
        {
            SourcePathText.Text = selected;
        }
    }

    private void BrowseDestinationButton_Click(object sender, RoutedEventArgs e)
    {
        string? selected = PickPath();
        if (selected is not null)
        {
            DestinationPathText.Text = selected;
        }
    }

    private void CopyPreviewButton_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(PreviewText.Text))
        {
            WpfClipboard.SetText(PreviewText.Text);
        }
    }

    private void HistoryList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (HistoryList.SelectedItem is TransactionRow row)
        {
            TransactionDetailText.Text = _workspace.GetTransactionDetail(row.Id);
        }
    }

    private void SelectTransaction(Guid transactionId)
    {
        TransactionRow? row = _historyRows.FirstOrDefault(candidate => candidate.Id == transactionId);
        if (row is null)
        {
            TransactionDetailText.Text = $"SafeOps transaction was not found: {transactionId:D}";
            return;
        }

        HistoryList.SelectedItem = row;
        HistoryList.ScrollIntoView(row);
        TransactionDetailText.Text = _workspace.GetTransactionDetail(transactionId);
    }

    private void CopyDetailButton_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(TransactionDetailText.Text))
        {
            WpfClipboard.SetText(TransactionDetailText.Text);
        }
    }

    private async void UndoSelectedButton_Click(object sender, RoutedEventArgs e)
    {
        if (HistoryList.SelectedItem is not TransactionRow row)
        {
            TransactionDetailText.Text = "Select a transaction first.";
            return;
        }

        MessageBoxResult confirmation = WpfMessageBox.Show(
            this,
            $"Undo transaction {row.Id:D}?",
            "SafeOps",
            MessageBoxButton.OKCancel,
            MessageBoxImage.Question,
            MessageBoxResult.Cancel);
        if (confirmation != MessageBoxResult.OK)
        {
            return;
        }

        BrokerResult result = await RunBrokerWithProgressAsync(["--undo", row.Id.ToString("D")], "Running SafeOps undo", $"SafeOps is undoing transaction {row.Id:D}.");
        TransactionDetailText.Text = FormatBrokerResult(result);
        RefreshAll();
    }

    private void RepairButton_Click(object sender, RoutedEventArgs e)
    {
        RepairText.Text = string.Join(Environment.NewLine, _workspace.RunRepair().Select(result =>
            $"{(result.Repaired ? "Repaired" : "Failed")}: {result.Component}: {result.Message}"));
        RefreshAll();
    }

    private void OpenDataButton_Click(object sender, RoutedEventArgs e) => OpenDirectory(_workspace.Root);

    private void OpenToolsButton_Click(object sender, RoutedEventArgs e)
    {
        string tools = Path.Combine(AppContext.BaseDirectory, "tools");
        OpenDirectory(Directory.Exists(tools) ? tools : AppContext.BaseDirectory);
    }

    private void ThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded)
        {
            return;
        }

        ApplyTheme(ThemeCombo.SelectedIndex);
    }

    private void RefreshAll()
    {
        IReadOnlyList<HealthCheckResult> health = _workspace.RunHealth();
        HealthList.ItemsSource = health;
        StatusSummaryText.Text = health.Any(result => result.Status == HealthCheckStatus.Failed)
            ? "Health check failed"
            : health.Any(result => result.Status == HealthCheckStatus.Warning)
                ? "Health check warning"
                : "Health check passed";
        StatusLogText.Text = string.Join(Environment.NewLine, health.Select(result => $"{result.Status}: {result.Component}: {result.Message}"));

        _historyRows = _workspace.ListHistory(100);
        HistoryList.ItemsSource = _historyRows;
        if (_historyRows.Count > 0 && HistoryList.SelectedItem is null)
        {
            HistoryList.SelectedIndex = 0;
        }

        DatabasePathText.Text = $"Database:{Environment.NewLine}{_workspace.DatabasePath}";
        PayloadPathText.Text = $"Payloads:{Environment.NewLine}{_workspace.PayloadRoot}";
        RetentionText.Text = $"Retention:{Environment.NewLine}{RetentionSettings.Default.PayloadRetention.TotalDays:N0} days, {FormatBytes(RetentionSettings.Default.PayloadQuotaBytes)} quota";
        PayloadRetentionSettingText.Text = $"{RetentionSettings.Default.PayloadRetention.TotalDays:N0} days";
        PayloadQuotaSettingText.Text = FormatBytes(RetentionSettings.Default.PayloadQuotaBytes);
        StorageText.Text = _workspace.GetStorageSummary();
        FooterText.Text = $"Data root: {_workspace.Root}";
    }

    private string[] BuildBrokerArguments(bool preview)
    {
        string operation = ((ComboBoxItem)OperationCombo.SelectedItem).Tag?.ToString() ?? "";
        string source = SourcePathText.Text.Trim();
        string destination = DestinationPathText.Text.Trim();

        return operation switch
        {
            "delete" when !string.IsNullOrWhiteSpace(source) => [preview ? "--preview-delete" : "--safe-delete", source],
            "move" when !string.IsNullOrWhiteSpace(source) && !string.IsNullOrWhiteSpace(destination) => [preview ? "--preview-move" : "--safe-move", source, destination],
            "copy" when !string.IsNullOrWhiteSpace(source) && !string.IsNullOrWhiteSpace(destination) => [preview ? "--preview-copy" : "--safe-copy", source, destination],
            "replace" when !string.IsNullOrWhiteSpace(source) && !string.IsNullOrWhiteSpace(destination) => [preview ? "--preview-replace" : "--safe-replace", source, destination],
            "rename" when !string.IsNullOrWhiteSpace(source) && !string.IsNullOrWhiteSpace(destination) => [preview ? "--preview-rename" : "--safe-rename", source, destination],
            "folder-merge" when !string.IsNullOrWhiteSpace(source) && !string.IsNullOrWhiteSpace(destination) => [preview ? "--preview-folder-merge" : "--safe-folder-merge", source, destination],
            _ => []
        };
    }

    private static string FormatBrokerResult(BrokerResult result)
    {
        var builder = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(result.Output))
        {
            builder.AppendLine(result.Output.TrimEnd());
        }

        if (!string.IsNullOrWhiteSpace(result.Error))
        {
            builder.AppendLine(result.Error.TrimEnd());
        }

        builder.AppendLine(CultureInfo.InvariantCulture, $"ExitCode: {result.ExitCode}");
        return builder.ToString();
    }

    private async Task<BrokerResult> RunBrokerWithProgressAsync(string[] arguments, string title, string detail)
    {
        IsEnabled = false;
        var progress = new ProgressWindow(title, detail)
        {
            Owner = this
        };
        progress.Show();

        try
        {
            return await Task.Run(() => _workspace.RunBroker(arguments));
        }
        finally
        {
            progress.Close();
            IsEnabled = true;
            Activate();
        }
    }

    private static string? PickPath()
    {
        var dialog = new Win32OpenFileDialog
        {
            CheckFileExists = false,
            CheckPathExists = false,
            Multiselect = false,
            Title = "Select a SafeOps path"
        };

        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    private static void OpenDirectory(string directory)
    {
        Directory.CreateDirectory(directory);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{directory}\"") { UseShellExecute = true });
    }

    private void ApplyTheme(int selectedIndex)
    {
        ResourceDictionary resources = Resources;
        resources.Clear();

        switch (selectedIndex)
        {
            case 1:
                Background = WpfBrushes.White;
                Foreground = WpfBrushes.Black;
                break;
            case 2:
                Background = new SolidColorBrush(WpfColor.FromRgb(31, 35, 39));
                Foreground = WpfBrushes.WhiteSmoke;
                break;
            case 3:
                Background = WpfSystemColors.WindowBrush;
                Foreground = WpfSystemColors.WindowTextBrush;
                break;
            default:
                Background = WpfSystemColors.ControlBrush;
                Foreground = WpfSystemColors.ControlTextBrush;
                break;
        }
    }

    private static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = bytes;
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return $"{value:N1} {units[unit]}";
    }
}

public sealed record TransactionRow(
    Guid Id,
    string Created,
    string Operation,
    string Status,
    string Undo,
    string Summary)
{
    public static TransactionRow FromRecord(TransactionRecord record)
    {
        return new TransactionRow(
            record.Id,
            record.CreatedAtUtc.LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture),
            record.OperationType.ToString(),
            record.Status.ToString(),
            record.UndoStatus.ToString(),
            SummaryText(record.Summary));
    }

    public static string SummaryText(string summary)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(summary);
            if (document.RootElement.TryGetProperty("text", out JsonElement text))
            {
                return text.GetString() ?? summary;
            }
        }
        catch (JsonException)
        {
        }

        return summary;
    }
}

public sealed record OwnedUndoPreview(
    Guid TransactionId,
    string Operation,
    string Summary,
    string Message,
    string Details);
