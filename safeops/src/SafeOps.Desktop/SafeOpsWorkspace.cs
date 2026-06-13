using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using SafeOps.Core;
using SafeOps.Storage;

namespace SafeOps.Desktop;

public sealed class SafeOpsWorkspace : IDisposable
{
    private const string AppDataRootEnvironmentVariable = "SAFEOPS_APPDATA_ROOT";

    private readonly SafeOpsDatabase _database;
    private readonly SqliteTransactionRepository _transactions;
    private readonly SqliteTransactionStepRepository _steps;
    private readonly SqlitePayloadRepository _payloads;
    private readonly SqliteHealthEventRepository _healthEvents;

    private SafeOpsWorkspace(string root)
    {
        Root = root;
        DatabasePath = Path.Combine(root, StorageConstants.DatabaseFileName);
        PayloadRoot = Path.Combine(root, "Payloads");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(PayloadRoot);
        _database = new SafeOpsDatabase(DatabasePath);
        _database.Migrate();
        _transactions = new SqliteTransactionRepository(_database);
        _steps = new SqliteTransactionStepRepository(_database);
        _payloads = new SqlitePayloadRepository(_database);
        _healthEvents = new SqliteHealthEventRepository(_database);
    }

    public string Root { get; }

    public string DatabasePath { get; }

    public string PayloadRoot { get; }

    public static SafeOpsWorkspace OpenDefault()
    {
        string? overrideRoot = Environment.GetEnvironmentVariable(AppDataRootEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(overrideRoot))
        {
            return new SafeOpsWorkspace(Path.GetFullPath(overrideRoot));
        }

        string root = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SafeOps");
        return new SafeOpsWorkspace(root);
    }

    public static SafeOpsWorkspace Open(string root) => new(root);

    public IReadOnlyList<HealthCheckResult> RunHealth()
    {
        return new SafeOpsHealthChecker(_database, _healthEvents, _transactions, PayloadRoot).Run(DateTimeOffset.UtcNow);
    }

    public IReadOnlyList<RepairResult> RunRepair()
    {
        return new SafeOpsRepairService(_database, PayloadRoot).Repair();
    }

    public IReadOnlyList<TransactionRow> ListHistory(int limit)
    {
        return _transactions.ListRecent(limit).Select(TransactionRow.FromRecord).ToArray();
    }

    public OwnedUndoPreview? FindMostRecentAvailableUndoPreview()
    {
        foreach (TransactionRecord transaction in _transactions.ListRecent(100))
        {
            OwnedUndoPreview? preview = TryCreateOwnedUndoPreview(transaction);
            if (preview is not null)
            {
                return preview;
            }
        }

        return null;
    }

    public string GetTransactionDetail(Guid id)
    {
        TransactionRecord? transaction = _transactions.Get(id);
        if (transaction is null)
        {
            return "Transaction was not found.";
        }

        var builder = new StringBuilder();
        builder.AppendLine(CultureInfo.InvariantCulture, $"Transaction: {transaction.Id:D}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"Created: {transaction.CreatedAtUtc.LocalDateTime:yyyy-MM-dd HH:mm:ss}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"Updated: {transaction.UpdatedAtUtc.LocalDateTime:yyyy-MM-dd HH:mm:ss}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"Operation: {transaction.OperationType}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"Status: {transaction.Status}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"Undo: {transaction.UndoStatus}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"Summary: {TransactionRow.SummaryText(transaction.Summary)}");
        builder.AppendLine();
        builder.AppendLine("Steps:");
        foreach (TransactionStepRecord step in _steps.List(id))
        {
            builder.AppendLine(CultureInfo.InvariantCulture, $"- {step.StepOrder}: {step.StepType} [{step.Status}]");
            if (!string.IsNullOrWhiteSpace(step.FromPath))
            {
                builder.AppendLine(CultureInfo.InvariantCulture, $"  From: {step.FromPath}");
            }

            if (!string.IsNullOrWhiteSpace(step.ToPath))
            {
                builder.AppendLine(CultureInfo.InvariantCulture, $"  To: {step.ToPath}");
            }

            if (!string.IsNullOrWhiteSpace(step.PayloadPath))
            {
                builder.AppendLine(CultureInfo.InvariantCulture, $"  Payload: {step.PayloadPath}");
            }
        }

        builder.AppendLine();
        builder.AppendLine("Payloads:");
        IReadOnlyList<PayloadRecord> payloads = _payloads.ListByTransaction(id);
        if (payloads.Count == 0)
        {
            builder.AppendLine("- None");
        }
        else
        {
            foreach (PayloadRecord payload in payloads)
            {
                builder.AppendLine(CultureInfo.InvariantCulture, $"- {payload.Status}: {payload.Path} ({payload.Bytes} bytes)");
            }
        }

        return builder.ToString();
    }

    private OwnedUndoPreview? TryCreateOwnedUndoPreview(TransactionRecord transaction)
    {
        if (transaction.Status != TransactionStatus.Completed ||
            transaction.UndoStatus != UndoStatus.Available)
        {
            return null;
        }

        IReadOnlyList<TransactionStepRecord> completedSteps = _steps
            .List(transaction.Id)
            .Where(step => string.Equals(step.Status, "Completed", StringComparison.Ordinal))
            .OrderBy(step => step.StepOrder)
            .ToArray();
        if (completedSteps.Count == 0)
        {
            return null;
        }

        string? message = transaction.OperationType switch
        {
            OperationType.Delete => BuildDeleteUndo(completedSteps),
            OperationType.Move => BuildSinglePathUndo(
                completedSteps,
                "Move",
                "Undo Safe Move",
                "move back",
                fromStep => fromStep.ToPath,
                toStep => toStep.FromPath),
            OperationType.Rename => BuildSinglePathUndo(
                completedSteps,
                "Rename",
                "Undo Safe Rename",
                "rename back",
                fromStep => fromStep.ToPath,
                toStep => toStep.FromPath),
            OperationType.Copy => BuildCopyUndo(completedSteps),
            OperationType.Replace => BuildReplaceUndo(completedSteps),
            OperationType.FolderMerge => BuildFolderMergeUndo(completedSteps),
            _ => null
        };

        if (string.IsNullOrWhiteSpace(message))
        {
            return null;
        }

        string details = string.Join(Environment.NewLine, completedSteps.Select(FormatStep));
        if (string.IsNullOrWhiteSpace(details))
        {
            return null;
        }

        return new OwnedUndoPreview(
            transaction.Id,
            transaction.OperationType.ToString(),
            TransactionRow.SummaryText(transaction.Summary),
            message,
            details);
    }

    private static string? BuildSinglePathUndo(
        IReadOnlyList<TransactionStepRecord> steps,
        string stepType,
        string title,
        string verb,
        Func<TransactionStepRecord, string?> sourcePath,
        Func<TransactionStepRecord, string?> targetPath)
    {
        TransactionStepRecord? step = steps.FirstOrDefault(candidate => string.Equals(candidate.StepType, stepType, StringComparison.Ordinal));
        if (step is null)
        {
            return null;
        }

        string? source = sourcePath(step);
        string? target = targetPath(step);
        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(target))
        {
            return null;
        }

        return $"{title}: {verb} \"{Path.GetFileName(source)}\" from \"{source}\" to \"{target}\".";
    }

    private static string? BuildDeleteUndo(IReadOnlyList<TransactionStepRecord> steps)
    {
        TransactionStepRecord? step = steps.FirstOrDefault(candidate => string.Equals(candidate.StepType, "MoveToPayload", StringComparison.Ordinal));
        if (step is null || string.IsNullOrWhiteSpace(step.FromPath) || string.IsNullOrWhiteSpace(step.PayloadPath))
        {
            return null;
        }

        return $"Undo Safe Delete: restore \"{Path.GetFileName(step.FromPath)}\" from SafeOps storage to \"{step.FromPath}\".";
    }

    private static string? BuildCopyUndo(IReadOnlyList<TransactionStepRecord> steps)
    {
        TransactionStepRecord? copyStep = steps.FirstOrDefault(step => string.Equals(step.StepType, "Copy", StringComparison.Ordinal));
        if (copyStep is null || string.IsNullOrWhiteSpace(copyStep.ToPath))
        {
            return null;
        }

        TransactionStepRecord? preserveStep = steps.FirstOrDefault(step => string.Equals(step.StepType, "PreserveDestination", StringComparison.Ordinal));
        return preserveStep is not null && !string.IsNullOrWhiteSpace(preserveStep.FromPath)
            ? $"Undo Safe Copy: remove copied \"{Path.GetFileName(copyStep.ToPath)}\" at \"{copyStep.ToPath}\" and restore the previous destination from SafeOps storage to \"{preserveStep.FromPath}\"."
            : $"Undo Safe Copy: remove copied \"{Path.GetFileName(copyStep.ToPath)}\" at \"{copyStep.ToPath}\".";
    }

    private static string? BuildReplaceUndo(IReadOnlyList<TransactionStepRecord> steps)
    {
        TransactionStepRecord? replaceStep = steps.FirstOrDefault(step => string.Equals(step.StepType, "Replace", StringComparison.Ordinal));
        TransactionStepRecord? preserveStep = steps.FirstOrDefault(step => string.Equals(step.StepType, "PreserveDestination", StringComparison.Ordinal));
        if (replaceStep is null ||
            preserveStep is null ||
            string.IsNullOrWhiteSpace(replaceStep.ToPath) ||
            string.IsNullOrWhiteSpace(preserveStep.FromPath))
        {
            return null;
        }

        return $"Undo Safe Replace: restore the previous \"{Path.GetFileName(preserveStep.FromPath)}\" from SafeOps storage to \"{replaceStep.ToPath}\".";
    }

    private static string? BuildFolderMergeUndo(IReadOnlyList<TransactionStepRecord> steps)
    {
        TransactionStepRecord[] mergeSteps = steps
            .Where(step => step.StepType.StartsWith("FolderMerge:", StringComparison.Ordinal))
            .Where(step => !string.IsNullOrWhiteSpace(step.FromPath) || !string.IsNullOrWhiteSpace(step.ToPath))
            .ToArray();
        if (mergeSteps.Length == 0)
        {
            return null;
        }

        string sample = FormatStep(mergeSteps[0]);
        return $"Undo Safe Folder Merge: reverse {mergeSteps.Length} recorded folder item change(s). First change: {sample}";
    }

    private static string FormatStep(TransactionStepRecord step)
    {
        var builder = new StringBuilder();
        builder.Append(CultureInfo.InvariantCulture, $"{step.StepOrder}. {step.StepType}");
        if (!string.IsNullOrWhiteSpace(step.FromPath))
        {
            builder.Append(CultureInfo.InvariantCulture, $" from \"{step.FromPath}\"");
        }

        if (!string.IsNullOrWhiteSpace(step.ToPath))
        {
            builder.Append(CultureInfo.InvariantCulture, $" to \"{step.ToPath}\"");
        }

        if (!string.IsNullOrWhiteSpace(step.PayloadPath))
        {
            builder.Append(" using SafeOps storage");
        }

        return builder.ToString();
    }

    public string GetStorageSummary()
    {
        var builder = new StringBuilder();
        builder.AppendLine(CultureInfo.InvariantCulture, $"Database: {DatabasePath}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"Payload root: {PayloadRoot}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"Schema version: {_database.GetCurrentSchemaVersion()}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"Recent transactions: {_transactions.ListRecent(100).Count}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"Health events: {_healthEvents.ListRecent(50).Count}");
        builder.AppendLine(CultureInfo.InvariantCulture, $"Default retention: {RetentionSettings.Default.PayloadRetention.TotalDays:N0} days");
        builder.AppendLine(CultureInfo.InvariantCulture, $"Default payload quota: {RetentionSettings.Default.PayloadQuotaBytes:N0} bytes");
        return builder.ToString();
    }

    public BrokerResult RunBroker(string[] arguments)
    {
        string? broker = FindBroker();
        if (broker is null)
        {
            return new BrokerResult(1, "", "SafeOps broker executable was not found next to the desktop app.");
        }

        string argumentText = string.Join(" ", arguments.Select(QuoteArgument));
        using Process process = Process.Start(new ProcessStartInfo(broker, argumentText)
        {
            WorkingDirectory = AppContext.BaseDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        }) ?? throw new InvalidOperationException("Failed to start SafeOps broker.");

        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        if (!process.WaitForExit(TimeSpan.FromMinutes(5)))
        {
            process.Kill(entireProcessTree: true);
            return new BrokerResult(1, output, "SafeOps broker command timed out.");
        }

        return new BrokerResult(process.ExitCode, output, error);
    }

    public void Dispose()
    {
    }

    private static string? FindBroker()
    {
        string safeOpsExe = Path.Combine(AppContext.BaseDirectory, "SafeOps.exe");
        if (File.Exists(safeOpsExe))
        {
            return safeOpsExe;
        }

        string appExe = Path.Combine(AppContext.BaseDirectory, "SafeOps.App.exe");
        if (File.Exists(appExe))
        {
            return appExe;
        }

        DirectoryInfo? outputDirectory = new(AppContext.BaseDirectory);
        string configuration = outputDirectory.Parent?.Name ?? "Debug";
        DirectoryInfo? sourceDirectory = outputDirectory.Parent?.Parent?.Parent?.Parent;
        if (sourceDirectory is not null)
        {
            string development = Path.Combine(
                sourceDirectory.FullName,
                "SafeOps.App",
                "bin",
                configuration,
                "net10.0-windows10.0.19041.0",
                "SafeOps.App.exe");
            if (File.Exists(development))
            {
                return development;
            }
        }

        return null;
    }

    private static string QuoteArgument(string value)
    {
        return value.Contains(' ', StringComparison.Ordinal) || value.Contains('"', StringComparison.Ordinal)
            ? "\"" + value.Replace("\"", "\\\"", StringComparison.Ordinal) + "\""
            : value;
    }
}

public sealed record BrokerResult(int ExitCode, string Output, string Error);
