using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using Microsoft.Data.Sqlite;
using SafeOps.Core;
using SafeOps.FileSystem;
using SafeOps.Storage;

namespace SafeOps.Desktop;

public sealed class SafeOpsWorkspace : IDisposable
{
    private const string AppDataRootEnvironmentVariable = "SAFEOPS_APPDATA_ROOT";
    private const string NativeExplorerSessionId = "native-explorer";

    private readonly SafeOpsDatabase _database;
    private readonly SqliteTransactionRepository _transactions;
    private readonly SqliteTransactionStepRepository _steps;
    private readonly SqlitePayloadRepository _payloads;
    private readonly SqliteTransactionItemRepository _items;
    private readonly SqliteHealthEventRepository _healthEvents;
    private long _activeSequence;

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
        _items = new SqliteTransactionItemRepository(_database);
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
            "Safe File Undo");
        return new SafeOpsWorkspace(root);
    }

    public static SafeOpsWorkspace Open(string root) => new(root);

    public IReadOnlyList<HealthCheckResult> RunHealth()
    {
        return new SafeOpsHealthChecker(_database, _healthEvents, _transactions, PayloadRoot).Run(DateTimeOffset.UtcNow);
    }

    public int RunRetentionSweep()
    {
        var retention = new RetentionManager(_payloads, _transactions);
        DateTimeOffset nowUtc = DateTimeOffset.UtcNow;
        HashSet<Guid> activeTransactions = ListActiveUndoTransactionIds().ToHashSet();
        int expired = retention.ExpireDuePayloads(nowUtc).Count;
        expired += retention.EnforcePayloadQuota(RetentionSettings.Default, activeTransactions, nowUtc).Count;
        retention.PurgeExpiredPayloadFiles();
        return expired;
    }

    public IReadOnlyList<RepairResult> RunRepair()
    {
        return new SafeOpsRepairService(_database, PayloadRoot).Repair();
    }

    public IReadOnlyList<TransactionRow> ListHistory(int limit)
    {
        return _transactions.ListRecent(limit).Select(TransactionRow.FromRecord).ToArray();
    }

    public Guid RecordObservedCopy(string sourcePath, string destinationPath)
    {
        return RecordObservedCopyBatch([new ObservedPathPair(sourcePath, destinationPath)]);
    }

    public Guid RecordObservedMove(string sourcePath, string destinationPath)
    {
        return RecordObservedMoveBatch([new ObservedPathPair(sourcePath, destinationPath)]);
    }

    public Guid RecordObservedRename(string sourcePath, string destinationPath)
    {
        return RecordObservedRenameBatch([new ObservedPathPair(sourcePath, destinationPath)]);
    }

    public Guid RecordObservedCopyBatch(IReadOnlyList<ObservedPathPair> pairs, DateTimeOffset? observedAtUtc = null)
    {
        return RecordObservedBatch(OperationType.Copy, "Copy", pairs, observedAtUtc);
    }

    public Guid RecordObservedMoveBatch(IReadOnlyList<ObservedPathPair> pairs, DateTimeOffset? observedAtUtc = null)
    {
        return RecordObservedBatch(OperationType.Move, "Move", pairs, observedAtUtc);
    }

    public Guid RecordObservedRenameBatch(IReadOnlyList<ObservedPathPair> pairs, DateTimeOffset? observedAtUtc = null)
    {
        return RecordObservedBatch(OperationType.Rename, "Rename", pairs, observedAtUtc);
    }

    public Guid RecordObservedDeleteFromPayload(string originalPath, string observedPayloadPath)
    {
        return RecordObservedDeleteBatchFromPayloads([new ObservedDeletePayload(originalPath, observedPayloadPath)]);
    }

    public Guid RecordObservedCreate(string createdPath)
    {
        return RecordObservedCreateBatch([createdPath]);
    }

    public Guid RecordObservedCreateBatch(IReadOnlyList<string> createdPaths, DateTimeOffset? observedAtUtc = null)
    {
        string[] normalizedPaths = createdPaths
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (normalizedPaths.Length == 0)
        {
            throw new InvalidOperationException("Observed create requires at least one path.");
        }

        foreach (string path in normalizedPaths)
        {
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                throw new InvalidOperationException("Observed create requires existing created paths.");
            }
        }

        DateTimeOffset now = NormalizeObservedUtc(observedAtUtc);
        Guid transactionId = Guid.NewGuid();
        string summary = normalizedPaths.Length == 1
            ? $$"""{"text":"Create {{EscapeJson(normalizedPaths[0])}}"}"""
            : $$"""{"text":"Create {{normalizedPaths.Length}} items"}""";
        var transaction = new TransactionRecord(
            transactionId,
            now,
            now,
            OperationType.Create,
            SafeOps.Core.TransactionStatus.Completed,
            SafeOps.Core.UndoStatus.Available,
            summary);
        _transactions.Upsert(transaction);

        int order = 1;
        foreach (string createdPath in normalizedPaths)
        {
            string payloadPath = new PayloadStoreManager(PayloadRoot)
                .SelectStore(createdPath)
                .CreatePayloadPath(transactionId, createdPath);
            Directory.CreateDirectory(Path.GetDirectoryName(payloadPath)!);
            CopyPathForRedo(createdPath, payloadPath);

            bool isDirectory = Directory.Exists(createdPath);
            FileInfo? fileInfo = isDirectory ? null : new FileInfo(createdPath);
            long bytes = GetPathBytes(createdPath);
            _steps.Add(new TransactionStepRecord(
                Guid.NewGuid(),
                transactionId,
                order++,
                "Create",
                "Completed",
                null,
                createdPath,
                payloadPath));
            _payloads.Upsert(new PayloadRecord(
                Guid.NewGuid(),
                transactionId,
                payloadPath,
                bytes,
                now,
                now.Add(RetentionSettings.Default.PayloadRetention),
                false,
                "Active"));
            _items.Add(new TransactionItemRecord(
                Guid.NewGuid(),
                transactionId,
                isDirectory ? "Directory" : "File",
                null,
                createdPath,
                null,
                createdPath,
                payloadPath,
                true,
                false,
                null,
                fileInfo?.Length,
                null,
                null,
                fileInfo is null ? null : new DateTimeOffset(fileInfo.LastWriteTimeUtc, TimeSpan.Zero),
                null,
                null,
                null,
                null,
                null,
                "Completed",
                null));
        }

        RegisterActiveUndo(transactionId, now);
        return transactionId;
    }

    public Guid RecordObservedDeleteBatchFromPayloads(IReadOnlyList<ObservedDeletePayload> deletes, DateTimeOffset? observedAtUtc = null)
    {
        ObservedDeletePayload[] normalizedDeletes = deletes
            .Select(delete => new ObservedDeletePayload(Path.GetFullPath(delete.OriginalPath), Path.GetFullPath(delete.PayloadPath)))
            .DistinctBy(delete => delete.OriginalPath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (normalizedDeletes.Length == 0)
        {
            throw new InvalidOperationException("Observed delete requires at least one payload.");
        }

        foreach (ObservedDeletePayload delete in normalizedDeletes)
        {
            if (!File.Exists(delete.PayloadPath) && !Directory.Exists(delete.PayloadPath))
            {
                throw new InvalidOperationException("Observed delete requires an existing payload file or folder.");
            }
        }

        DateTimeOffset now = NormalizeObservedUtc(observedAtUtc);
        Guid transactionId = Guid.NewGuid();
        var transaction = new TransactionRecord(
            transactionId,
            now,
            now,
            OperationType.Delete,
            SafeOps.Core.TransactionStatus.Completed,
            SafeOps.Core.UndoStatus.Available,
            normalizedDeletes.Length == 1
                ? $$"""{"text":"Delete {{EscapeJson(normalizedDeletes[0].OriginalPath)}}"}"""
                : $$"""{"text":"Delete {{normalizedDeletes.Length}} items"}""");
        _transactions.Upsert(transaction);

        int order = 1;
        foreach (ObservedDeletePayload delete in normalizedDeletes)
        {
            string payloadPath = new PayloadStoreManager(PayloadRoot)
                .SelectStore(delete.PayloadPath)
                .CreatePayloadPath(transactionId, delete.OriginalPath);
            Directory.CreateDirectory(Path.GetDirectoryName(payloadPath)!);
            if (File.Exists(payloadPath) || Directory.Exists(payloadPath))
            {
                throw new IOException($"Payload path already exists: {payloadPath}");
            }

            if (Directory.Exists(delete.PayloadPath))
            {
                Directory.Move(delete.PayloadPath, payloadPath);
            }
            else
            {
                File.Move(delete.PayloadPath, payloadPath);
            }

            bool isDirectory = Directory.Exists(payloadPath);
            FileInfo? payloadInfo = isDirectory ? null : new FileInfo(payloadPath);
            long bytes = GetPathBytes(payloadPath);
            _steps.Add(new TransactionStepRecord(
                Guid.NewGuid(),
                transactionId,
                order++,
                "MoveToPayload",
                "Completed",
                delete.OriginalPath,
                null,
                payloadPath));
            _payloads.Upsert(new PayloadRecord(
                Guid.NewGuid(),
                transactionId,
                payloadPath,
                bytes,
                now,
                now.Add(RetentionSettings.Default.PayloadRetention),
                false,
                "Active"));
            _items.Add(new TransactionItemRecord(
                Guid.NewGuid(),
                transactionId,
                isDirectory ? "Directory" : "File",
                delete.OriginalPath,
                null,
                delete.OriginalPath,
                payloadPath,
                payloadPath,
                true,
                false,
                bytes,
                null,
                null,
                payloadInfo is null ? null : new DateTimeOffset(payloadInfo.LastWriteTimeUtc, TimeSpan.Zero),
                null,
                null,
                null,
                null,
                null,
                null,
                "Completed",
                null));
        }

        RegisterActiveUndo(transactionId, now);
        return transactionId;
    }

    public Guid RecordObservedReplaceFromPayload(string sourcePath, string destinationPath, string observedPayloadPath)
    {
        string source = Path.GetFullPath(sourcePath);
        string destination = Path.GetFullPath(destinationPath);
        string observedPayload = Path.GetFullPath(observedPayloadPath);
        if ((!File.Exists(source) && !Directory.Exists(source)) ||
            (!File.Exists(destination) && !Directory.Exists(destination)) ||
            (!File.Exists(observedPayload) && !Directory.Exists(observedPayload)))
        {
            throw new InvalidOperationException("Observed replace requires existing source, destination, and preserved payload paths.");
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid transactionId = Guid.NewGuid();
        string payloadPath = new PayloadStore(Path.Combine(PayloadRoot, "ObservedReplaces"))
            .CreatePayloadPath(transactionId, destination);
        Directory.CreateDirectory(Path.GetDirectoryName(payloadPath)!);
        if (File.Exists(payloadPath) || Directory.Exists(payloadPath))
        {
            throw new IOException($"Payload path already exists: {payloadPath}");
        }

        if (Directory.Exists(observedPayload))
        {
            Directory.Move(observedPayload, payloadPath);
        }
        else
        {
            File.Move(observedPayload, payloadPath);
        }

        bool isDirectory = Directory.Exists(destination);
        FileInfo? destinationInfo = isDirectory ? null : new FileInfo(destination);
        long payloadBytes = GetPathBytes(payloadPath);
        var transaction = new TransactionRecord(
            transactionId,
            now,
            now,
            OperationType.Replace,
            SafeOps.Core.TransactionStatus.Completed,
            SafeOps.Core.UndoStatus.Available,
            $$"""{"text":"Replace {{EscapeJson(destination)}} with {{EscapeJson(source)}}"}""");
        _transactions.Upsert(transaction);
        _steps.Add(new TransactionStepRecord(
            Guid.NewGuid(),
            transactionId,
            1,
            "PreserveDestination",
            "Completed",
            destination,
            null,
            payloadPath));
        _steps.Add(new TransactionStepRecord(
            Guid.NewGuid(),
            transactionId,
            2,
            "Replace",
            "Completed",
            source,
            destination,
            null));
        _payloads.Upsert(new PayloadRecord(
            Guid.NewGuid(),
            transactionId,
            payloadPath,
            payloadBytes,
            now,
            now.Add(RetentionSettings.Default.PayloadRetention),
            false,
            "Active"));
        _items.Add(new TransactionItemRecord(
            Guid.NewGuid(),
            transactionId,
            isDirectory ? "Directory" : "File",
            source,
            destination,
            destination,
            destination,
            payloadPath,
            true,
            true,
            payloadBytes,
            destinationInfo?.Length,
            null,
            null,
            destinationInfo is null ? null : new DateTimeOffset(destinationInfo.LastWriteTimeUtc, TimeSpan.Zero),
            null,
            null,
            null,
            null,
            null,
            "Completed",
            null));
        RegisterActiveUndo(transactionId, now);
        return transactionId;
    }

    private Guid RecordObservedCopyLike(
        OperationType operationType,
        string stepType,
        string sourcePath,
        string destinationPath,
        bool destinationExistedBefore,
        string? payloadPath)
    {
        string source = Path.GetFullPath(sourcePath);
        string destination = Path.GetFullPath(destinationPath);
        if ((!File.Exists(source) && !Directory.Exists(source)) ||
            (!File.Exists(destination) && !Directory.Exists(destination)))
        {
            throw new InvalidOperationException("Observed copy requires an existing source and destination file.");
        }

        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Observed copy source and destination must be different.");
        }

        bool isDirectory = Directory.Exists(destination);
        FileInfo? destinationInfo = isDirectory ? null : new FileInfo(destination);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid transactionId = Guid.NewGuid();
        var transaction = new TransactionRecord(
            transactionId,
            now,
            now,
            operationType,
            SafeOps.Core.TransactionStatus.Completed,
            SafeOps.Core.UndoStatus.Available,
            $$"""{"text":"{{stepType}} {{EscapeJson(source)}} to {{EscapeJson(destination)}}"}""");
        _transactions.Upsert(transaction);
        _steps.Add(new TransactionStepRecord(
            Guid.NewGuid(),
            transactionId,
            1,
            stepType,
            "Completed",
            source,
            destination,
            payloadPath));
        _items.Add(new TransactionItemRecord(
            Guid.NewGuid(),
            transactionId,
            isDirectory ? "Directory" : "File",
            source,
            destination,
            source,
            destination,
            payloadPath,
            true,
            destinationExistedBefore,
            null,
            destinationInfo?.Length,
            null,
            null,
            destinationInfo is null ? null : new DateTimeOffset(destinationInfo.LastWriteTimeUtc, TimeSpan.Zero),
            null,
            null,
            null,
            null,
            null,
            "Completed",
            null));
        RegisterActiveUndo(transactionId, now);
        return transactionId;
    }

    private Guid RecordObservedBatch(OperationType operationType, string stepType, IReadOnlyList<ObservedPathPair> pairs, DateTimeOffset? observedAtUtc = null)
    {
        ObservedPathPair[] normalizedPairs = pairs
            .Select(pair => new ObservedPathPair(Path.GetFullPath(pair.SourcePath), Path.GetFullPath(pair.DestinationPath)))
            .DistinctBy(pair => pair.DestinationPath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (normalizedPairs.Length == 0)
        {
            throw new InvalidOperationException("Observed batch requires at least one path pair.");
        }

        foreach (ObservedPathPair pair in normalizedPairs)
        {
            if (!File.Exists(pair.DestinationPath) && !Directory.Exists(pair.DestinationPath))
            {
                throw new InvalidOperationException("Observed batch requires existing destination paths.");
            }

            if (operationType == OperationType.Copy &&
                !File.Exists(pair.SourcePath) &&
                !Directory.Exists(pair.SourcePath))
            {
                throw new InvalidOperationException("Observed copy batch requires existing source paths.");
            }

            if (string.Equals(pair.SourcePath, pair.DestinationPath, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Observed batch source and destination must be different.");
            }
        }

        DateTimeOffset now = NormalizeObservedUtc(observedAtUtc);
        Guid transactionId = Guid.NewGuid();
        string summary = normalizedPairs.Length == 1
            ? $$"""{"text":"{{stepType}} {{EscapeJson(normalizedPairs[0].SourcePath)}} to {{EscapeJson(normalizedPairs[0].DestinationPath)}}"}"""
            : $$"""{"text":"{{stepType}} {{normalizedPairs.Length}} items"}""";
        var transaction = new TransactionRecord(
            transactionId,
            now,
            now,
            operationType,
            SafeOps.Core.TransactionStatus.Completed,
            SafeOps.Core.UndoStatus.Available,
            summary);
        _transactions.Upsert(transaction);

        int order = 1;
        foreach (ObservedPathPair pair in normalizedPairs)
        {
            bool isDirectory = Directory.Exists(pair.DestinationPath);
            FileInfo? destinationInfo = isDirectory ? null : new FileInfo(pair.DestinationPath);
            _steps.Add(new TransactionStepRecord(
                Guid.NewGuid(),
                transactionId,
                order++,
                stepType,
                "Completed",
                pair.SourcePath,
                pair.DestinationPath,
                null));
            _items.Add(new TransactionItemRecord(
                Guid.NewGuid(),
                transactionId,
                isDirectory ? "Directory" : "File",
                pair.SourcePath,
                pair.DestinationPath,
                pair.SourcePath,
                pair.DestinationPath,
                null,
                true,
                false,
                null,
                destinationInfo?.Length,
                null,
                null,
                destinationInfo is null ? null : new DateTimeOffset(destinationInfo.LastWriteTimeUtc, TimeSpan.Zero),
                null,
                null,
                null,
                null,
                null,
                "Completed",
                null));
        }

        RegisterActiveUndo(transactionId, now);
        return transactionId;
    }

    private Guid RecordObservedMoveLike(
        OperationType operationType,
        string stepType,
        string sourcePath,
        string destinationPath,
        bool destinationExistedBefore,
        string? payloadPath)
    {
        string source = Path.GetFullPath(sourcePath);
        string destination = Path.GetFullPath(destinationPath);
        if (!File.Exists(destination) && !Directory.Exists(destination))
        {
            throw new InvalidOperationException("Observed move requires an existing destination.");
        }

        if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Observed move source and destination must be different.");
        }

        bool isDirectory = Directory.Exists(destination);
        FileInfo? destinationInfo = isDirectory ? null : new FileInfo(destination);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        Guid transactionId = Guid.NewGuid();
        var transaction = new TransactionRecord(
            transactionId,
            now,
            now,
            operationType,
            SafeOps.Core.TransactionStatus.Completed,
            SafeOps.Core.UndoStatus.Available,
            $$"""{"text":"{{stepType}} {{EscapeJson(source)}} to {{EscapeJson(destination)}}"}""");
        _transactions.Upsert(transaction);
        _steps.Add(new TransactionStepRecord(
            Guid.NewGuid(),
            transactionId,
            1,
            stepType,
            "Completed",
            source,
            destination,
            payloadPath));
        _items.Add(new TransactionItemRecord(
            Guid.NewGuid(),
            transactionId,
            isDirectory ? "Directory" : "File",
            source,
            destination,
            source,
            destination,
            payloadPath,
            true,
            destinationExistedBefore,
            null,
            destinationInfo?.Length,
            null,
            null,
            destinationInfo is null ? null : new DateTimeOffset(destinationInfo.LastWriteTimeUtc, TimeSpan.Zero),
            null,
            null,
            null,
            null,
            null,
            "Completed",
            null));
        RegisterActiveUndo(transactionId, now);
        return transactionId;
    }

    private static long GetPathBytes(string path)
    {
        if (File.Exists(path))
        {
            return new FileInfo(path).Length;
        }

        if (!Directory.Exists(path))
        {
            return 0;
        }

        return Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories)
            .Sum(file => new FileInfo(file).Length);
    }

    private static void CopyPathForRedo(string source, string destination)
    {
        if (File.Exists(destination) || Directory.Exists(destination))
        {
            throw new IOException($"Redo destination already exists: {destination}");
        }

        string? parent = Path.GetDirectoryName(destination);
        if (!string.IsNullOrWhiteSpace(parent))
        {
            Directory.CreateDirectory(parent);
        }

        if (Directory.Exists(source))
        {
            CopyDirectoryForRedo(source, destination);
            return;
        }

        if (!File.Exists(source))
        {
            throw new FileNotFoundException("Redo source is missing.", source);
        }

        File.Copy(source, destination);
    }

    private static void CopyDirectoryForRedo(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Combine(destination, Path.GetRelativePath(source, directory)));
        }

        foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    private static void MovePathForRedo(string source, string destination)
    {
        if (File.Exists(destination) || Directory.Exists(destination))
        {
            throw new IOException($"Redo destination already exists: {destination}");
        }

        string? parent = Path.GetDirectoryName(destination);
        if (!string.IsNullOrWhiteSpace(parent))
        {
            Directory.CreateDirectory(parent);
        }

        if (Directory.Exists(source))
        {
            Directory.Move(source, destination);
            return;
        }

        if (!File.Exists(source))
        {
            throw new FileNotFoundException("Redo source is missing.", source);
        }

        File.Move(source, destination);
    }

    public OwnedUndoPreview? FindMostRecentAvailableUndoPreview()
    {
        foreach (Guid transactionId in ListActiveUndoTransactionIds())
        {
            TransactionRecord? transaction = _transactions.Get(transactionId);
            if (transaction is null)
            {
                RemoveActiveUndo(transactionId);
                TraceWorkspace($"active-cleanup transaction={transactionId:D} reason=missing");
                continue;
            }

            if (CleanupPoisonActiveCandidate(transaction))
            {
                continue;
            }

            OwnedUndoPreview? preview = TryCreateOwnedUndoPreview(transaction);
            if (preview is not null)
            {
                return preview;
            }
        }

        return null;
    }

    public OwnedUndoPreview? FindMostRecentAvailableRedoPreview()
    {
        foreach (Guid transactionId in ListActiveUndoTransactionIds())
        {
            TransactionRecord? transaction = _transactions.Get(transactionId);
            if (transaction is null)
            {
                RemoveActiveUndo(transactionId);
                TraceWorkspace($"active-cleanup transaction={transactionId:D} reason=missing");
                continue;
            }

            if (CleanupPoisonActiveCandidate(transaction))
            {
                continue;
            }

            OwnedUndoPreview? preview = TryCreateOwnedRedoPreview(transaction);
            if (preview is not null)
            {
                return preview;
            }
        }

        return null;
    }

    public BrokerResult RunRedo(Guid transactionId)
    {
        TransactionRecord transaction = _transactions.Get(transactionId)
            ?? throw new InvalidOperationException($"Transaction was not found: {transactionId:D}");
        if (TryRunBatchRedo(transaction, out Guid batchRedoTransactionId))
        {
            RegisterExistingActiveUndo(batchRedoTransactionId);
            return new BrokerResult(0, $"Transaction: {batchRedoTransactionId:D}{Environment.NewLine}", "");
        }

        BrokerResult result = RunBroker(BuildRedoBrokerArguments(transaction));
        if (result.ExitCode != 0)
        {
            return result;
        }

        if (!TryParseBrokerTransactionId(result.Output, out Guid redoTransactionId))
        {
            return new BrokerResult(1, result.Output, "Safe File Undo redo did not return a transaction id.");
        }

        RegisterExistingActiveUndo(redoTransactionId);
        return result;
    }

    private bool TryRunBatchRedo(TransactionRecord transaction, out Guid redoTransactionId)
    {
        redoTransactionId = Guid.Empty;
        if (transaction.Status != TransactionStatus.Undone ||
            transaction.UndoStatus != UndoStatus.Undone)
        {
            return false;
        }

        IReadOnlyList<TransactionStepRecord> steps = _steps
            .List(transaction.Id)
            .Where(step => string.Equals(step.Status, "Completed", StringComparison.Ordinal))
            .OrderBy(step => step.StepOrder)
            .ToArray();
        if (steps.Count <= 1 && transaction.OperationType != OperationType.Create)
        {
            return false;
        }

        switch (transaction.OperationType)
        {
            case OperationType.Copy:
                redoTransactionId = RedoCopyBatch(steps);
                return true;
            case OperationType.Create:
                redoTransactionId = RedoCreateBatch(steps);
                return true;
            case OperationType.Move:
                redoTransactionId = RedoMoveLikeBatch(OperationType.Move, steps);
                return true;
            case OperationType.Rename:
                redoTransactionId = RedoMoveLikeBatch(OperationType.Rename, steps);
                return true;
            case OperationType.Delete:
                redoTransactionId = RedoDeleteBatch(steps);
                return true;
            default:
                return false;
        }
    }

    private Guid RedoCopyBatch(IReadOnlyList<TransactionStepRecord> steps)
    {
        ObservedPathPair[] pairs = steps
            .Where(step => string.Equals(step.StepType, "Copy", StringComparison.Ordinal))
            .Select(step => new ObservedPathPair(
                step.FromPath ?? throw new InvalidOperationException("Redo copy batch is missing a source path."),
                step.ToPath ?? throw new InvalidOperationException("Redo copy batch is missing a destination path.")))
            .ToArray();
        if (pairs.Length == 0)
        {
            throw new InvalidOperationException("Redo copy batch is missing copy steps.");
        }

        foreach (ObservedPathPair pair in pairs)
        {
            CopyPathForRedo(pair.SourcePath, pair.DestinationPath);
        }

        return RecordObservedCopyBatch(pairs);
    }

    private Guid RedoCreateBatch(IReadOnlyList<TransactionStepRecord> steps)
    {
        TransactionStepRecord[] createSteps = steps
            .Where(step => string.Equals(step.StepType, "Create", StringComparison.Ordinal))
            .ToArray();
        if (createSteps.Length == 0)
        {
            throw new InvalidOperationException("Redo create batch is missing create steps.");
        }

        var createdPaths = new List<string>();
        foreach (TransactionStepRecord step in createSteps)
        {
            string payloadPath = step.PayloadPath ?? throw new InvalidOperationException("Redo create batch is missing payload paths.");
            string createdPath = step.ToPath ?? throw new InvalidOperationException("Redo create batch is missing created paths.");
            CopyPathForRedo(payloadPath, createdPath);
            createdPaths.Add(createdPath);
        }

        return RecordObservedCreateBatch(createdPaths);
    }

    private Guid RedoMoveLikeBatch(OperationType operationType, IReadOnlyList<TransactionStepRecord> steps)
    {
        string stepType = operationType == OperationType.Rename ? "Rename" : "Move";
        ObservedPathPair[] pairs = steps
            .Where(step => string.Equals(step.StepType, stepType, StringComparison.Ordinal))
            .Select(step => new ObservedPathPair(
                step.FromPath ?? throw new InvalidOperationException($"Redo {stepType} batch is missing a source path."),
                step.ToPath ?? throw new InvalidOperationException($"Redo {stepType} batch is missing a destination path.")))
            .ToArray();
        if (pairs.Length == 0)
        {
            throw new InvalidOperationException($"Redo {stepType} batch is missing steps.");
        }

        foreach (ObservedPathPair pair in pairs)
        {
            MovePathForRedo(pair.SourcePath, pair.DestinationPath);
        }

        return operationType == OperationType.Rename
            ? RecordObservedRenameBatch(pairs)
            : RecordObservedMoveBatch(pairs);
    }

    private Guid RedoDeleteBatch(IReadOnlyList<TransactionStepRecord> steps)
    {
        TransactionStepRecord[] deleteSteps = steps
            .Where(step => string.Equals(step.StepType, "MoveToPayload", StringComparison.Ordinal))
            .ToArray();
        if (deleteSteps.Length == 0)
        {
            throw new InvalidOperationException("Redo delete batch is missing delete steps.");
        }

        string tempRoot = Path.Combine(Root, "RedoDeletePayloads", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        var deletes = new List<ObservedDeletePayload>();
        foreach (TransactionStepRecord step in deleteSteps)
        {
            string original = step.FromPath ?? throw new InvalidOperationException("Redo delete batch is missing an original path.");
            string payload = Path.Combine(tempRoot, Path.GetFileName(original.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)));
            MovePathForRedo(original, payload);
            deletes.Add(new ObservedDeletePayload(original, payload));
        }

        return RecordObservedDeleteBatchFromPayloads(deletes);
    }

    public void ResetActiveUndoSession()
    {
        // Historical compatibility shim for old tests/callers. The active Explorer ledger must
        // not be cleared by app startup or tray toggles because Explorer may still offer undo/redo.
        _activeSequence = GetMaxActiveSequence();
    }

    public void RegisterExistingActiveUndo(Guid transactionId)
    {
        TransactionRecord transaction = _transactions.Get(transactionId)
            ?? throw new InvalidOperationException($"Transaction was not found: {transactionId:D}");
        if (transaction.Status != TransactionStatus.Completed ||
            transaction.UndoStatus != UndoStatus.Available)
        {
            throw new InvalidOperationException($"Transaction is not active-undo eligible: {transaction.Id:D} {transaction.Status}/{transaction.UndoStatus}.");
        }

        RegisterActiveUndo(transactionId, transaction.CreatedAtUtc);
    }

    public void RemoveActiveUndo(Guid transactionId)
    {
        using SqliteConnection connection = _database.OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            DELETE FROM active_undo_entries
            WHERE session_id = $sessionId AND transaction_id = $transactionId;
            """;
        command.Parameters.AddWithValue("$sessionId", NativeExplorerSessionId);
        command.Parameters.AddWithValue("$transactionId", transactionId.ToString("D"));
        command.ExecuteNonQuery();
    }

    public void InvalidateUndo(Guid transactionId)
    {
        RemoveActiveUndo(transactionId);
        TransactionRecord? transaction = _transactions.Get(transactionId);
        if (transaction is null || transaction.UndoStatus == UndoStatus.Invalidated)
        {
            return;
        }

        TransactionRecord invalidated = transaction.Status switch
        {
            TransactionStatus.Completed when TransactionStateMachine.CanTransition(transaction.Status, TransactionStatus.Invalidated) =>
                TransactionStateMachine.Transition(transaction, TransactionStatus.Invalidated, DateTimeOffset.UtcNow),
            _ => transaction with
            {
                UndoStatus = UndoStatus.Invalidated,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            }
        };
        _transactions.Upsert(invalidated);
        TraceWorkspace($"active-invalidated transaction={transactionId:D} status={transaction.Status}->{invalidated.Status} undo={transaction.UndoStatus}->{invalidated.UndoStatus}");
    }

    private bool CleanupPoisonActiveCandidate(TransactionRecord transaction)
    {
        if (transaction.UndoStatus == UndoStatus.Invalidated ||
            transaction.Status is TransactionStatus.Failed or TransactionStatus.Invalidated)
        {
            InvalidateUndo(transaction.Id);
            TraceWorkspace($"active-cleanup transaction={transaction.Id:D} reason=poison status={transaction.Status} undo={transaction.UndoStatus}");
            return true;
        }

        if (transaction.UndoStatus == UndoStatus.Available &&
            transaction.Status != TransactionStatus.Completed)
        {
            InvalidateUndo(transaction.Id);
            TraceWorkspace($"active-cleanup transaction={transaction.Id:D} reason=available-but-not-completed status={transaction.Status}");
            return true;
        }

        return false;
    }

    internal IReadOnlyList<Guid> ListActiveUndoTransactionIdsForSelfTest(int limit) => ListActiveUndoTransactionIds(limit);

    private void RegisterActiveUndo(Guid transactionId, DateTimeOffset createdAtUtc)
    {
        using SqliteConnection connection = _database.OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO active_undo_entries (session_id, transaction_id, sequence, created_at_utc)
            VALUES ($sessionId, $transactionId, $sequence, $createdAtUtc)
            ON CONFLICT(session_id, transaction_id) DO UPDATE SET
                sequence = excluded.sequence,
                created_at_utc = excluded.created_at_utc;
            """;
        command.Parameters.AddWithValue("$sessionId", NativeExplorerSessionId);
        command.Parameters.AddWithValue("$transactionId", transactionId.ToString("D"));
        _activeSequence = Math.Max(_activeSequence, GetMaxActiveSequence()) + 1;
        command.Parameters.AddWithValue("$sequence", _activeSequence);
        command.Parameters.AddWithValue("$createdAtUtc", createdAtUtc.ToString("O"));
        command.ExecuteNonQuery();
    }

    private IReadOnlyList<Guid> ListActiveUndoTransactionIds(int? limit = null)
    {
        if (limit is <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), "Limit must be positive.");
        }

        using SqliteConnection connection = _database.OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = limit is null
            ? """
            SELECT transaction_id
            FROM active_undo_entries
            WHERE session_id = $sessionId
            ORDER BY created_at_utc DESC, sequence DESC;
            """
            : """
            SELECT transaction_id
            FROM active_undo_entries
            WHERE session_id = $sessionId
            ORDER BY created_at_utc DESC, sequence DESC
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$sessionId", NativeExplorerSessionId);
        if (limit is not null)
        {
            command.Parameters.AddWithValue("$limit", limit.Value);
        }

        var transactionIds = new List<Guid>();
        using SqliteDataReader reader = command.ExecuteReader();
        while (reader.Read())
        {
            transactionIds.Add(Guid.Parse(reader.GetString(0)));
        }

        return transactionIds;
    }

    private long GetMaxActiveSequence()
    {
        using SqliteConnection connection = _database.OpenConnection();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT COALESCE(MAX(sequence), 0)
            FROM active_undo_entries
            WHERE session_id = $sessionId;
            """;
        command.Parameters.AddWithValue("$sessionId", NativeExplorerSessionId);
        object? value = command.ExecuteScalar();
        return value is long sequence ? sequence : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    private static DateTimeOffset NormalizeObservedUtc(DateTimeOffset? observedAtUtc)
    {
        return (observedAtUtc ?? DateTimeOffset.UtcNow).ToUniversalTime();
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

        if (!RequiredPayloadsAreAvailable(transaction.Id, completedSteps))
        {
            InvalidateUndo(transaction.Id);
            return null;
        }

        if (!UndoFilesystemStateIsFeasible(transaction.OperationType, completedSteps))
        {
            InvalidateUndo(transaction.Id);
            return null;
        }

        UndoPromptText? prompt = transaction.OperationType switch
        {
            OperationType.Delete => BuildDeleteUndoPrompt(completedSteps),
            OperationType.Create => BuildCreateUndoPrompt(completedSteps),
            OperationType.Move => BuildSinglePathUndoPrompt(
                completedSteps,
                "Move",
                "Undo move?",
                "Move back",
                fromStep => fromStep.ToPath,
                toStep => toStep.FromPath),
            OperationType.Rename => BuildSinglePathUndoPrompt(
                completedSteps,
                "Rename",
                "Undo rename?",
                "Rename back",
                fromStep => fromStep.ToPath,
                toStep => toStep.FromPath),
            OperationType.Copy => BuildCopyUndoPrompt(completedSteps),
            OperationType.Replace => BuildReplaceUndoPrompt(completedSteps),
            OperationType.FolderMerge => BuildFolderMergeUndoPrompt(completedSteps),
            _ => null
        };

        if (prompt is null)
        {
            return null;
        }

        string details = string.Join(Environment.NewLine, completedSteps.Select(FormatStep));
        if (string.IsNullOrWhiteSpace(details))
        {
            return null;
        }
        IReadOnlyList<AffectedItemPreview> affectedItems = BuildAffectedItems(transaction, completedSteps, prompt);

        return new OwnedUndoPreview(
            transaction.Id,
            transaction.OperationType.ToString(),
            TransactionRow.SummaryText(transaction.Summary),
            prompt.Message,
            prompt.Title,
            prompt.Action,
            prompt.Item,
            prompt.FromPath,
            prompt.ToPath,
            details,
            affectedItems);
    }

    private OwnedUndoPreview? TryCreateOwnedRedoPreview(TransactionRecord transaction)
    {
        if (transaction.Status != TransactionStatus.Undone ||
            transaction.UndoStatus != UndoStatus.Undone)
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

        UndoPromptText? prompt = transaction.OperationType switch
        {
            OperationType.Delete => BuildRedoDeletePrompt(completedSteps),
            OperationType.Create => BuildRedoCreatePrompt(completedSteps),
            OperationType.Move => BuildSinglePathUndoPrompt(
                completedSteps,
                "Move",
                "Redo move?",
                "Move again",
                step => step.FromPath,
                step => step.ToPath),
            OperationType.Rename => BuildSinglePathUndoPrompt(
                completedSteps,
                "Rename",
                "Redo rename?",
                "Rename again",
                step => step.FromPath,
                step => step.ToPath),
            OperationType.Copy => BuildRedoCopyPrompt(completedSteps),
            OperationType.Replace => BuildRedoReplacePrompt(completedSteps),
            OperationType.FolderMerge => BuildRedoFolderMergePrompt(transaction.Id),
            _ => null
        };

        if (prompt is null)
        {
            return null;
        }

        string details = string.Join(Environment.NewLine, completedSteps.Select(FormatStep));
        if (string.IsNullOrWhiteSpace(details))
        {
            return null;
        }
        IReadOnlyList<AffectedItemPreview> affectedItems = BuildAffectedItems(transaction, completedSteps, prompt);

        return new OwnedUndoPreview(
            transaction.Id,
            transaction.OperationType.ToString(),
            TransactionRow.SummaryText(transaction.Summary),
            prompt.Message,
            prompt.Title,
            prompt.Action,
            prompt.Item,
            prompt.FromPath,
            prompt.ToPath,
            details,
            affectedItems);
    }

    private IReadOnlyList<AffectedItemPreview> BuildAffectedItems(
        TransactionRecord transaction,
        IReadOnlyList<TransactionStepRecord> completedSteps,
        UndoPromptText prompt)
    {
        IReadOnlyList<AffectedItemPreview> affectedItems = transaction.OperationType == OperationType.FolderMerge
            ? BuildFolderMergeAffectedItems(completedSteps)
            : BuildTopLevelAffectedItems(transaction);
        if (affectedItems.Count > 0)
        {
            return affectedItems;
        }

        string? fallbackPath = prompt.ToPath ?? prompt.FromPath;
        if (string.IsNullOrWhiteSpace(fallbackPath))
        {
            return [];
        }

        return [CreateAffectedItem(fallbackPath, "Item")];
    }

    private IReadOnlyList<AffectedItemPreview> BuildTopLevelAffectedItems(TransactionRecord transaction)
    {
        return _items
            .List(transaction.Id)
            .Where(item => string.Equals(item.Status, "Completed", StringComparison.Ordinal))
            .Select(item => CreateAffectedItem(ChooseDisplayPath(transaction.OperationType, item), item.ItemKind))
            .Where(item => !string.IsNullOrWhiteSpace(item.Name))
            .DistinctBy(item => (item.ParentPath?.ToUpperInvariant(), item.Name.ToUpperInvariant(), item.ItemKind.ToUpperInvariant()))
            .ToArray();
    }

    private static IReadOnlyList<AffectedItemPreview> BuildFolderMergeAffectedItems(IReadOnlyList<TransactionStepRecord> completedSteps)
    {
        return completedSteps
            .Where(step => step.StepType.StartsWith("FolderMerge:", StringComparison.Ordinal))
            .Select(step => CreateAffectedItem(step.ToPath ?? step.FromPath, FolderMergeItemKind(step)))
            .Where(item => !string.IsNullOrWhiteSpace(item.Name))
            .DistinctBy(item => (item.ParentPath?.ToUpperInvariant(), item.Name.ToUpperInvariant(), item.ItemKind.ToUpperInvariant()))
            .ToArray();
    }

    private static string? ChooseDisplayPath(OperationType operationType, TransactionItemRecord item)
    {
        return operationType switch
        {
            OperationType.Delete => item.OriginalPath ?? item.SourcePath ?? item.CurrentPath,
            OperationType.Create => item.DestinationPath ?? item.CurrentPath,
            OperationType.Copy => item.DestinationPath ?? item.CurrentPath ?? item.SourcePath,
            OperationType.Replace => item.DestinationPath ?? item.CurrentPath ?? item.SourcePath,
            OperationType.Move => item.CurrentPath ?? item.DestinationPath ?? item.SourcePath,
            OperationType.Rename => item.CurrentPath ?? item.DestinationPath ?? item.SourcePath,
            _ => item.CurrentPath ?? item.DestinationPath ?? item.OriginalPath ?? item.SourcePath
        };
    }

    private static string FolderMergeItemKind(TransactionStepRecord step)
    {
        return step.StepType.EndsWith("CreateDirectory", StringComparison.Ordinal) ? "Directory" : "File";
    }

    private static AffectedItemPreview CreateAffectedItem(string? path, string itemKind)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return new AffectedItemPreview(string.Empty, null, itemKind);
        }

        string name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (string.IsNullOrWhiteSpace(name))
        {
            name = path;
        }

        return new AffectedItemPreview(name, Path.GetDirectoryName(path), itemKind);
    }

    private bool RequiredPayloadsAreAvailable(Guid transactionId, IReadOnlyList<TransactionStepRecord> completedSteps)
    {
        bool requiresPayload = completedSteps.Any(step => !string.IsNullOrWhiteSpace(step.PayloadPath));
        if (!requiresPayload)
        {
            return true;
        }

        IReadOnlyList<PayloadRecord> payloads = _payloads.ListByTransaction(transactionId);
        if (payloads.Count == 0)
        {
            return false;
        }

        foreach (PayloadRecord payload in payloads)
        {
            if (!string.Equals(payload.Status, "Active", StringComparison.Ordinal) ||
                (!File.Exists(payload.Path) && !Directory.Exists(payload.Path)))
            {
                return false;
            }
        }

        foreach (TransactionStepRecord step in completedSteps)
        {
            if (string.IsNullOrWhiteSpace(step.PayloadPath))
            {
                continue;
            }

            if (!payloads.Any(payload => string.Equals(payload.Path, step.PayloadPath, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
        }

        return true;
    }

    private static bool UndoFilesystemStateIsFeasible(OperationType operationType, IReadOnlyList<TransactionStepRecord> completedSteps)
    {
        return operationType switch
        {
            OperationType.Copy => RequiredStepPathsExist(completedSteps, "Copy", step => step.ToPath),
            OperationType.Create => RequiredStepPathsExist(completedSteps, "Create", step => step.ToPath),
            OperationType.Move => RequiredStepPathsExist(completedSteps, "Move", step => step.ToPath),
            OperationType.Rename => RequiredStepPathsExist(completedSteps, "Rename", step => step.ToPath),
            OperationType.Delete => DeleteUndoStateIsFeasible(completedSteps),
            OperationType.Replace => ReplaceUndoStateIsFeasible(completedSteps),
            OperationType.FolderMerge => true,
            _ => false
        };
    }

    private static bool RequiredStepPathsExist(
        IReadOnlyList<TransactionStepRecord> completedSteps,
        string stepType,
        Func<TransactionStepRecord, string?> pathSelector)
    {
        TransactionStepRecord[] matchingSteps = completedSteps
            .Where(step => string.Equals(step.StepType, stepType, StringComparison.Ordinal))
            .ToArray();
        return matchingSteps.Length > 0 &&
            matchingSteps.All(step => PathExists(pathSelector(step)));
    }

    private static bool DeleteUndoStateIsFeasible(IReadOnlyList<TransactionStepRecord> completedSteps)
    {
        TransactionStepRecord[] deleteSteps = completedSteps
            .Where(step => string.Equals(step.StepType, "MoveToPayload", StringComparison.Ordinal))
            .ToArray();
        return deleteSteps.Length > 0 &&
            deleteSteps.All(step =>
                PathExists(step.PayloadPath) &&
                !PathExists(step.FromPath));
    }

    private static bool ReplaceUndoStateIsFeasible(IReadOnlyList<TransactionStepRecord> completedSteps)
    {
        TransactionStepRecord? replaceStep = completedSteps.FirstOrDefault(step => string.Equals(step.StepType, "Replace", StringComparison.Ordinal));
        TransactionStepRecord? preserveStep = completedSteps.FirstOrDefault(step => string.Equals(step.StepType, "PreserveDestination", StringComparison.Ordinal));
        return replaceStep is not null &&
            preserveStep is not null &&
            PathExists(replaceStep.ToPath) &&
            PathExists(preserveStep.PayloadPath);
    }

    private static bool PathExists(string? path)
    {
        return !string.IsNullOrWhiteSpace(path) &&
            (File.Exists(path) || Directory.Exists(path));
    }

    private void TraceWorkspace(string message)
    {
        try
        {
            Directory.CreateDirectory(Root);
            string tracePath = Path.Combine(Root, "workspace-operation-trace.log");
            RotateTraceIfNeeded(tracePath, 2 * 1024 * 1024);
            File.AppendAllText(tracePath, $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
        }
    }

    private static void RotateTraceIfNeeded(string tracePath, long maxBytes)
    {
        var file = new FileInfo(tracePath);
        if (!file.Exists || file.Length < maxBytes)
        {
            return;
        }

        string rotatedPath = tracePath + ".1";
        try
        {
            if (File.Exists(rotatedPath))
            {
                File.Delete(rotatedPath);
            }

            File.Move(tracePath, rotatedPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
        }
    }

    private static UndoPromptText? BuildSinglePathUndoPrompt(
        IReadOnlyList<TransactionStepRecord> steps,
        string stepType,
        string title,
        string action,
        Func<TransactionStepRecord, string?> sourcePath,
        Func<TransactionStepRecord, string?> targetPath)
    {
        TransactionStepRecord[] matchingSteps = steps
            .Where(candidate => string.Equals(candidate.StepType, stepType, StringComparison.Ordinal))
            .ToArray();
        if (matchingSteps.Length == 0)
        {
            return null;
        }

        if (matchingSteps.Length > 1)
        {
            string[] sourcePaths = matchingSteps.Select(sourcePath).Where(path => !string.IsNullOrWhiteSpace(path)).Cast<string>().ToArray();
            string[] targetPaths = matchingSteps.Select(targetPath).Where(path => !string.IsNullOrWhiteSpace(path)).Cast<string>().ToArray();
            if (sourcePaths.Length != matchingSteps.Length || targetPaths.Length != matchingSteps.Length)
            {
                return null;
            }

            return new UndoPromptText(
                title,
                action.EndsWith("back", StringComparison.OrdinalIgnoreCase) ? action.Replace("back", $"{matchingSteps.Length} items back", StringComparison.OrdinalIgnoreCase) : $"{action} {matchingSteps.Length} items",
                $"{matchingSteps.Length} items",
                CommonParent(sourcePaths),
                CommonParent(targetPaths),
                $"{action} {matchingSteps.Length} items.");
        }

        TransactionStepRecord step = matchingSteps[0];
        string? source = sourcePath(step);
        string? target = targetPath(step);
        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(target))
        {
            return null;
        }

        return new UndoPromptText(
            title,
            action,
            Path.GetFileName(source),
            source,
            target,
            $"{action} \"{Path.GetFileName(source)}\" from \"{source}\" to \"{target}\".");
    }

    private static UndoPromptText? BuildDeleteUndoPrompt(IReadOnlyList<TransactionStepRecord> steps)
    {
        TransactionStepRecord[] deleteSteps = steps
            .Where(candidate => string.Equals(candidate.StepType, "MoveToPayload", StringComparison.Ordinal))
            .ToArray();
        if (deleteSteps.Length == 0 ||
            deleteSteps.Any(step => string.IsNullOrWhiteSpace(step.FromPath) || string.IsNullOrWhiteSpace(step.PayloadPath)))
        {
            return null;
        }

        if (deleteSteps.Length > 1)
        {
            return new UndoPromptText(
                "Undo delete?",
                "Restore deleted items",
                $"{deleteSteps.Length} items",
                null,
                CommonParent(deleteSteps.Select(step => step.FromPath!).ToArray()),
                $"Restore {deleteSteps.Length} deleted items.");
        }

        TransactionStepRecord step = deleteSteps[0];
        string fromPath = step.FromPath!;
        return new UndoPromptText(
            "Undo delete?",
            "Restore deleted item",
            Path.GetFileName(fromPath) ?? fromPath,
            null,
            fromPath,
            $"Restore \"{Path.GetFileName(fromPath)}\" to \"{fromPath}\".");
    }

    private static UndoPromptText? BuildRedoDeletePrompt(IReadOnlyList<TransactionStepRecord> steps)
    {
        TransactionStepRecord[] deleteSteps = steps
            .Where(candidate => string.Equals(candidate.StepType, "MoveToPayload", StringComparison.Ordinal))
            .ToArray();
        if (deleteSteps.Length == 0 || deleteSteps.Any(step => string.IsNullOrWhiteSpace(step.FromPath)))
        {
            return null;
        }

        if (deleteSteps.Length > 1)
        {
            return new UndoPromptText(
                "Redo delete?",
                "Delete items again",
                $"{deleteSteps.Length} items",
                CommonParent(deleteSteps.Select(step => step.FromPath!).ToArray()),
                null,
                $"Delete {deleteSteps.Length} items again.");
        }

        TransactionStepRecord step = deleteSteps[0];
        string fromPath = step.FromPath!;
        return new UndoPromptText(
            "Redo delete?",
            "Delete again",
            Path.GetFileName(fromPath) ?? fromPath,
            fromPath,
            null,
            $"Delete \"{Path.GetFileName(fromPath)}\" again.");
    }

    private static UndoPromptText? BuildCreateUndoPrompt(IReadOnlyList<TransactionStepRecord> steps)
    {
        TransactionStepRecord[] createSteps = steps
            .Where(candidate => string.Equals(candidate.StepType, "Create", StringComparison.Ordinal))
            .ToArray();
        if (createSteps.Length == 0 || createSteps.Any(step => string.IsNullOrWhiteSpace(step.ToPath)))
        {
            return null;
        }

        if (createSteps.Length > 1)
        {
            return new UndoPromptText(
                "Undo create?",
                "Remove created items",
                $"{createSteps.Length} items",
                null,
                CommonParent(createSteps.Select(step => step.ToPath!).ToArray()),
                $"Remove {createSteps.Length} created items.");
        }

        string createdPath = createSteps[0].ToPath!;
        return new UndoPromptText(
            "Undo create?",
            "Remove created item",
            Path.GetFileName(createdPath) ?? createdPath,
            null,
            createdPath,
            $"Remove created item \"{Path.GetFileName(createdPath)}\" at \"{createdPath}\".");
    }

    private static UndoPromptText? BuildRedoCreatePrompt(IReadOnlyList<TransactionStepRecord> steps)
    {
        TransactionStepRecord[] createSteps = steps
            .Where(candidate => string.Equals(candidate.StepType, "Create", StringComparison.Ordinal))
            .ToArray();
        if (createSteps.Length == 0 || createSteps.Any(step => string.IsNullOrWhiteSpace(step.ToPath)))
        {
            return null;
        }

        if (createSteps.Length > 1)
        {
            return new UndoPromptText(
                "Redo create?",
                "Create items again",
                $"{createSteps.Length} items",
                null,
                CommonParent(createSteps.Select(step => step.ToPath!).ToArray()),
                $"Create {createSteps.Length} items again.");
        }

        string createdPath = createSteps[0].ToPath!;
        return new UndoPromptText(
            "Redo create?",
            "Create again",
            Path.GetFileName(createdPath) ?? createdPath,
            null,
            createdPath,
            $"Create \"{Path.GetFileName(createdPath)}\" again.");
    }

    private static UndoPromptText? BuildCopyUndoPrompt(IReadOnlyList<TransactionStepRecord> steps)
    {
        TransactionStepRecord[] copySteps = steps
            .Where(step => string.Equals(step.StepType, "Copy", StringComparison.Ordinal))
            .ToArray();
        if (copySteps.Length == 0 || copySteps.Any(step => string.IsNullOrWhiteSpace(step.ToPath)))
        {
            return null;
        }

        TransactionStepRecord? preserveStep = steps.FirstOrDefault(step => string.Equals(step.StepType, "PreserveDestination", StringComparison.Ordinal));
        if (copySteps.Length > 1)
        {
            return new UndoPromptText(
                "Undo copy?",
                "Remove copied items",
                $"{copySteps.Length} items",
                CommonParent(copySteps.Select(step => step.FromPath).Where(path => !string.IsNullOrWhiteSpace(path)).Cast<string>()),
                CommonParent(copySteps.Select(step => step.ToPath!).ToArray()),
                $"Remove {copySteps.Length} copied items.");
        }

        TransactionStepRecord copyStep = copySteps[0];
        string copyToPath = copyStep.ToPath!;
        string action = preserveStep is not null && !string.IsNullOrWhiteSpace(preserveStep.FromPath)
            ? "Remove copied file and restore previous item"
            : "Remove copied file";
        return new UndoPromptText(
            "Undo copy?",
            action,
            Path.GetFileName(copyToPath) ?? copyToPath,
            null,
            copyToPath,
            preserveStep is not null && !string.IsNullOrWhiteSpace(preserveStep.FromPath)
                ? $"{action} \"{Path.GetFileName(copyToPath)}\" at \"{copyToPath}\"."
                : $"{action} \"{Path.GetFileName(copyToPath)}\" at \"{copyToPath}\".");
    }

    private static UndoPromptText? BuildRedoCopyPrompt(IReadOnlyList<TransactionStepRecord> steps)
    {
        TransactionStepRecord[] copySteps = steps
            .Where(step => string.Equals(step.StepType, "Copy", StringComparison.Ordinal))
            .ToArray();
        if (copySteps.Length == 0 || copySteps.Any(step => string.IsNullOrWhiteSpace(step.FromPath) || string.IsNullOrWhiteSpace(step.ToPath)))
        {
            return null;
        }

        if (copySteps.Length > 1)
        {
            return new UndoPromptText(
                "Redo copy?",
                "Copy items again",
                $"{copySteps.Length} items",
                CommonParent(copySteps.Select(step => step.FromPath!).ToArray()),
                CommonParent(copySteps.Select(step => step.ToPath!).ToArray()),
                $"Copy {copySteps.Length} items again.");
        }

        TransactionStepRecord copyStep = copySteps[0];
        string redoFromPath = copyStep.FromPath!;
        string redoToPath = copyStep.ToPath!;
        return new UndoPromptText(
            "Redo copy?",
            "Copy again",
            Path.GetFileName(redoToPath) ?? redoToPath,
            redoFromPath,
            redoToPath,
            $"Copy \"{Path.GetFileName(redoFromPath)}\" to \"{redoToPath}\" again.");
    }

    private static UndoPromptText? BuildReplaceUndoPrompt(IReadOnlyList<TransactionStepRecord> steps)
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

        return new UndoPromptText(
            "Undo replace?",
            "Restore replaced item",
            Path.GetFileName(preserveStep.FromPath),
            null,
            replaceStep.ToPath,
            $"Restore previous \"{Path.GetFileName(preserveStep.FromPath)}\" to \"{replaceStep.ToPath}\".");
    }

    private static UndoPromptText? BuildRedoReplacePrompt(IReadOnlyList<TransactionStepRecord> steps)
    {
        TransactionStepRecord? replaceStep = steps.FirstOrDefault(step => string.Equals(step.StepType, "Replace", StringComparison.Ordinal));
        if (replaceStep is null || string.IsNullOrWhiteSpace(replaceStep.FromPath) || string.IsNullOrWhiteSpace(replaceStep.ToPath))
        {
            return null;
        }

        return new UndoPromptText(
            "Redo replace?",
            "Replace again",
            Path.GetFileName(replaceStep.ToPath),
            replaceStep.FromPath,
            replaceStep.ToPath,
            $"Replace \"{Path.GetFileName(replaceStep.ToPath)}\" with \"{Path.GetFileName(replaceStep.FromPath)}\" again.");
    }

    private static UndoPromptText? BuildFolderMergeUndoPrompt(IReadOnlyList<TransactionStepRecord> steps)
    {
        TransactionStepRecord[] mergeSteps = steps
            .Where(step => step.StepType.StartsWith("FolderMerge:", StringComparison.Ordinal))
            .Where(step => !string.IsNullOrWhiteSpace(step.FromPath) || !string.IsNullOrWhiteSpace(step.ToPath))
            .ToArray();
        if (mergeSteps.Length == 0)
        {
            return null;
        }

        return new UndoPromptText(
            "Undo folder merge?",
            $"Reverse {mergeSteps.Length} folder change(s)",
            Path.GetFileName(mergeSteps[0].ToPath ?? mergeSteps[0].FromPath ?? "folder"),
            mergeSteps[0].FromPath,
            mergeSteps[0].ToPath,
            $"Reverse {mergeSteps.Length} recorded folder item change(s).");
    }

    private UndoPromptText? BuildRedoFolderMergePrompt(Guid transactionId)
    {
        TransactionItemRecord? root = _items
            .List(transactionId)
            .FirstOrDefault(item => string.Equals(item.ItemKind, "FolderMergeRoot", StringComparison.Ordinal));
        if (root is null || string.IsNullOrWhiteSpace(root.OriginalPath) || string.IsNullOrWhiteSpace(root.CurrentPath))
        {
            return null;
        }

        return new UndoPromptText(
            "Redo folder merge?",
            "Merge again",
            Path.GetFileName(root.CurrentPath),
            root.OriginalPath,
            root.CurrentPath,
            $"Merge \"{Path.GetFileName(root.OriginalPath)}\" into \"{root.CurrentPath}\" again.");
    }

    private sealed record UndoPromptText(
        string Title,
        string Action,
        string Item,
        string? FromPath,
        string? ToPath,
        string Message);

    private static string? CommonParent(IEnumerable<string> paths)
    {
        string[] parents = paths
            .Select(path => Path.GetDirectoryName(path))
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return parents.Length == 1 ? parents[0] : null;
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
            builder.Append(" using Safe File Undo storage");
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
            return new BrokerResult(1, "", "Safe File Undo broker executable was not found next to the desktop app.");
        }

        string argumentText = string.Join(" ", arguments.Select(QuoteArgument));
        var startInfo = new ProcessStartInfo(broker, argumentText)
        {
            WorkingDirectory = AppContext.BaseDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.Environment[AppDataRootEnvironmentVariable] = Root;

        using Process process = Process.Start(startInfo) ?? throw new InvalidOperationException("Failed to start Safe File Undo broker.");

        string output = process.StandardOutput.ReadToEnd();
        string error = process.StandardError.ReadToEnd();
        if (!process.WaitForExit(TimeSpan.FromMinutes(5)))
        {
            process.Kill(entireProcessTree: true);
            return new BrokerResult(1, output, "Safe File Undo broker command timed out.");
        }

        return new BrokerResult(process.ExitCode, output, error);
    }

    private string[] BuildRedoBrokerArguments(TransactionRecord transaction)
    {
        if (transaction.Status != TransactionStatus.Undone ||
            transaction.UndoStatus != UndoStatus.Undone)
        {
            throw new InvalidOperationException($"Redo is not available for this transaction: {transaction.Id:D} {transaction.Status}/{transaction.UndoStatus}.");
        }

        IReadOnlyList<TransactionStepRecord> steps = _steps.List(transaction.Id);
        return transaction.OperationType switch
        {
            OperationType.Delete => BuildRedoDeleteArguments(steps),
            OperationType.Move => BuildRedoMoveArguments(steps),
            OperationType.Rename => BuildRedoRenameArguments(steps),
            OperationType.Copy => BuildRedoCopyArguments(steps),
            OperationType.Replace => BuildRedoReplaceArguments(steps),
            OperationType.FolderMerge => BuildRedoFolderMergeArguments(transaction.Id),
            _ => throw new NotSupportedException($"Redo is not available for {transaction.OperationType}.")
        };
    }

    private static string[] BuildRedoDeleteArguments(IReadOnlyList<TransactionStepRecord> steps)
    {
        TransactionStepRecord step = steps.FirstOrDefault(candidate => candidate.StepType == "MoveToPayload" && candidate.Status == "Completed")
            ?? throw new InvalidOperationException("Redo delete is missing its original delete step.");
        if (string.IsNullOrWhiteSpace(step.FromPath))
        {
            throw new InvalidOperationException("Redo delete is missing the original path.");
        }

        return ["--safe-delete", step.FromPath];
    }

    private static string[] BuildRedoMoveArguments(IReadOnlyList<TransactionStepRecord> steps)
    {
        TransactionStepRecord step = steps.FirstOrDefault(candidate => candidate.StepType == "Move" && candidate.Status == "Completed")
            ?? throw new InvalidOperationException("Redo move is missing its original move step.");
        if (string.IsNullOrWhiteSpace(step.FromPath) || string.IsNullOrWhiteSpace(step.ToPath))
        {
            throw new InvalidOperationException("Redo move is missing exact paths.");
        }

        return ["--safe-move", step.FromPath, step.ToPath];
    }

    private static string[] BuildRedoRenameArguments(IReadOnlyList<TransactionStepRecord> steps)
    {
        TransactionStepRecord step = steps.FirstOrDefault(candidate => candidate.StepType == "Rename" && candidate.Status == "Completed")
            ?? throw new InvalidOperationException("Redo rename is missing its original rename step.");
        if (string.IsNullOrWhiteSpace(step.FromPath) || string.IsNullOrWhiteSpace(step.ToPath))
        {
            throw new InvalidOperationException("Redo rename is missing exact paths.");
        }

        string newName = Path.GetFileName(step.ToPath);
        if (string.IsNullOrWhiteSpace(newName))
        {
            throw new InvalidOperationException("Redo rename is missing the new item name.");
        }

        return ["--safe-rename", step.FromPath, newName];
    }

    private static string[] BuildRedoCopyArguments(IReadOnlyList<TransactionStepRecord> steps)
    {
        TransactionStepRecord step = steps.FirstOrDefault(candidate => candidate.StepType == "Copy" && candidate.Status == "Completed")
            ?? throw new InvalidOperationException("Redo copy is missing its original copy step.");
        if (string.IsNullOrWhiteSpace(step.FromPath) || string.IsNullOrWhiteSpace(step.ToPath))
        {
            throw new InvalidOperationException("Redo copy is missing exact paths.");
        }

        return ["--safe-copy", step.FromPath, step.ToPath];
    }

    private static string[] BuildRedoReplaceArguments(IReadOnlyList<TransactionStepRecord> steps)
    {
        TransactionStepRecord step = steps.FirstOrDefault(candidate => candidate.StepType == "Replace" && candidate.Status == "Completed")
            ?? throw new InvalidOperationException("Redo replace is missing its original replace step.");
        if (string.IsNullOrWhiteSpace(step.FromPath) || string.IsNullOrWhiteSpace(step.ToPath))
        {
            throw new InvalidOperationException("Redo replace is missing exact paths.");
        }

        return ["--safe-replace", step.FromPath, step.ToPath];
    }

    private string[] BuildRedoFolderMergeArguments(Guid transactionId)
    {
        TransactionItemRecord root = _items
            .List(transactionId)
            .FirstOrDefault(item => string.Equals(item.ItemKind, "FolderMergeRoot", StringComparison.Ordinal))
            ?? throw new InvalidOperationException("Redo folder merge is missing its root metadata.");
        if (string.IsNullOrWhiteSpace(root.OriginalPath) || string.IsNullOrWhiteSpace(root.CurrentPath))
        {
            throw new InvalidOperationException("Redo folder merge is missing exact root paths.");
        }

        return ["--safe-folder-merge", root.OriginalPath, root.CurrentPath];
    }

    private static bool TryParseBrokerTransactionId(string output, out Guid transactionId)
    {
        foreach (string line in output.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries))
        {
            const string prefix = "Transaction: ";
            if (line.StartsWith(prefix, StringComparison.Ordinal) &&
                Guid.TryParse(line[prefix.Length..].Trim(), out transactionId))
            {
                return true;
            }
        }

        transactionId = Guid.Empty;
        return false;
    }

    public void Dispose()
    {
        _database.Dispose();
    }

    private static string? FindBroker()
    {
        string safeOpsExe = Path.Combine(AppContext.BaseDirectory, "Safe File Undo.exe");
        if (File.Exists(safeOpsExe))
        {
            return safeOpsExe;
        }

        string appExe = Path.Combine(AppContext.BaseDirectory, "Safe File Undo.App.exe");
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
                "Safe File Undo.App.exe");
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

    private static string EscapeJson(string value)
    {
        return value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal);
    }
}

public sealed record BrokerResult(int ExitCode, string Output, string Error);
