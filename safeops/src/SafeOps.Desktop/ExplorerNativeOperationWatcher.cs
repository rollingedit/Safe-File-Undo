using System.Collections.Specialized;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Microsoft.CSharp.RuntimeBinder;
using WpfClipboard = System.Windows.Clipboard;

namespace SafeOps.Desktop;

public sealed class ExplorerNativeOperationWatcher : IDisposable
{
    private const string TracePathEnvironmentVariable = "SAFEOPS_OWNED_INPUT_TRACE";
    private static readonly TimeSpan ClipboardSnapshotTtl = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan RecordedPathTtl = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan ConsumedClipboardBatchTtl = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan PreOverwriteSnapshotTtl = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan OverwriteSnapshotScanBudget = TimeSpan.FromMilliseconds(75);
    private const int MaxOverwriteSnapshotPaths = 1;
    private const int MaxOverwriteSnapshotCandidates = 32;
    private const int MaxTraceMessageLength = 4096;
    private const int WmClipboardUpdate = 0x031D;
    private static readonly TimeSpan PendingClipboardBatchDelay = TimeSpan.FromMilliseconds(650);
    private static readonly TimeSpan PendingRenameBatchDelay = TimeSpan.FromMilliseconds(450);
    private static readonly TimeSpan PendingDeleteBatchDelay = TimeSpan.FromMilliseconds(2500);
    private static readonly TimeSpan RecycleRecoveryBatchWindow = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan RecycleRecoveryContiguousGap = TimeSpan.FromSeconds(5);
    private readonly SafeOpsWorkspace _workspace;
    private readonly Dispatcher _dispatcher;
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly HashSet<string> _watcherRoots = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _recordedDestinations = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PendingClipboardBatch> _pendingClipboardBatches = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, DateTimeOffset> _consumedClipboardBatchKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PendingPathPairBatch> _pendingMoveBatches = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PendingPathPairBatch> _pendingRenameBatches = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PendingDeleteBatch> _pendingDeleteBatches = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PreOverwriteSnapshot> _preOverwriteSnapshots = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _watchRootTimer;
    private readonly ClipboardNotificationWindow _clipboardWindow;
    private ClipboardSnapshot _clipboardSnapshot = ClipboardSnapshot.Empty;
    private string _lastSnapshotKey = string.Empty;
    private int _selfOperationSuppressionDepth;
    private DateTimeOffset _selfOperationSuppressedUntilUtc = DateTimeOffset.MinValue;
    private bool _disposed;

    public ExplorerNativeOperationWatcher(SafeOpsWorkspace workspace, Dispatcher dispatcher)
    {
        _workspace = workspace;
        _dispatcher = dispatcher;
        PrunePreOverwriteSnapshotDirectory();
        foreach (string root in GetInitialWatchRoots())
        {
            AddWatcherRoot(root);
        }

        _watchRootTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _watchRootTimer.Tick += (_, _) => RefreshExplorerWindowWatchRoots();
        _watchRootTimer.Start();
        _clipboardWindow = new ClipboardNotificationWindow(this);
        RefreshExplorerWindowWatchRoots();
        RefreshClipboardSnapshot();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        foreach (FileSystemWatcher watcher in _watchers)
        {
            watcher.EnableRaisingEvents = false;
            watcher.Created -= OnCreated;
            watcher.Changed -= OnChanged;
            watcher.Renamed -= OnRenamed;
            watcher.Deleted -= OnDeleted;
            watcher.Error -= OnWatcherError;
            watcher.Dispose();
        }

        _watchRootTimer.Stop();
        _clipboardWindow.Dispose();
        _watchers.Clear();
        _disposed = true;
    }

    public void FlushPendingOperations()
    {
        if (_disposed)
        {
            return;
        }

        RefreshExplorerWindowWatchRoots();
        RefreshClipboardSnapshot();
        ReconcileClipboardSnapshotInFocusedExplorerFolder();
        FlushPendingClipboardBatches(force: true);
        FlushPendingMoveBatches(force: true);
        FlushPendingRenameBatches(force: true);
        RecoverFocusedRecycleBinDeletesForActiveExplorerUndo();
        FlushPendingDeleteBatches(force: true);
    }

    public IDisposable SuppressSelfOperationTracking()
    {
        if (_disposed)
        {
            return new SelfOperationSuppression(this);
        }

        _selfOperationSuppressionDepth++;
        _selfOperationSuppressedUntilUtc = DateTimeOffset.UtcNow.AddSeconds(3);
        ClearPendingObservedBatches();
        Trace("native self-operation suppression entered");
        return new SelfOperationSuppression(this);
    }

    private void EndSelfOperationSuppression()
    {
        if (_selfOperationSuppressionDepth > 0)
        {
            _selfOperationSuppressionDepth--;
        }

        _selfOperationSuppressedUntilUtc = DateTimeOffset.UtcNow.AddSeconds(3);
        ClearPendingObservedBatches();
        Trace("native self-operation suppression exited");
    }

    private bool IsSelfOperationSuppressed()
    {
        return _selfOperationSuppressionDepth > 0 || DateTimeOffset.UtcNow <= _selfOperationSuppressedUntilUtc;
    }

    private void ClearPendingObservedBatches()
    {
        _pendingClipboardBatches.Clear();
        _pendingMoveBatches.Clear();
        _pendingRenameBatches.Clear();
        _pendingDeleteBatches.Clear();
    }

    private void AddWatcherRoot(string root)
    {
        try
        {
            string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!Directory.Exists(fullRoot) ||
                IsIgnoredNoisePath(fullRoot) ||
                _watcherRoots.Contains(fullRoot))
            {
                return;
            }

            var watcher = new FileSystemWatcher(fullRoot)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite,
                InternalBufferSize = 64 * 1024,
                EnableRaisingEvents = true
            };
            watcher.Created += OnCreated;
            watcher.Changed += OnChanged;
            watcher.Renamed += OnRenamed;
            watcher.Deleted += OnDeleted;
            watcher.Error += OnWatcherError;
            _watchers.Add(watcher);
            _watcherRoots.Add(fullRoot);
            Trace($"native watcher root={fullRoot}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Trace($"native watcher root unavailable {root}: {ex.GetType().Name} {ex.Message}");
        }
    }

    private void RemoveWatcherRoot(string root)
    {
        FileSystemWatcher? watcher = _watchers.FirstOrDefault(candidate =>
            string.Equals(candidate.Path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), root, StringComparison.OrdinalIgnoreCase));
        if (watcher is null)
        {
            _watcherRoots.Remove(root);
            return;
        }

        watcher.EnableRaisingEvents = false;
        watcher.Created -= OnCreated;
        watcher.Changed -= OnChanged;
        watcher.Renamed -= OnRenamed;
        watcher.Deleted -= OnDeleted;
        watcher.Error -= OnWatcherError;
        watcher.Dispose();
        _watchers.Remove(watcher);
        _watcherRoots.Remove(root);
    }

    private void OnCreated(object sender, FileSystemEventArgs args)
    {
        if (_disposed || !IsExplorerUserActionContext(allowTextInputFocus: false) || IsWorkspacePath(args.FullPath) || IsIgnoredNoisePath(args.FullPath))
        {
            return;
        }

        BeginDelayedRecord(() => TryRecordObservedClipboardOperation(args.FullPath), 100, "created");
    }

    private void OnChanged(object sender, FileSystemEventArgs args)
    {
        if (_disposed || !IsExplorerUserActionContext(allowTextInputFocus: false) || IsWorkspacePath(args.FullPath) || IsIgnoredNoisePath(args.FullPath))
        {
            return;
        }

        if (!HasPreOverwriteSnapshot(args.FullPath))
        {
            return;
        }

        BeginDelayedRecord(() => TryRecordObservedReplace(args.FullPath), 175, "changed");
    }

    private void OnRenamed(object sender, RenamedEventArgs args)
    {
        if (_disposed ||
            !IsExplorerUserActionContext(allowTextInputFocus: true) ||
            IsWorkspacePath(args.OldFullPath) ||
            IsWorkspacePath(args.FullPath) ||
            IsIgnoredNoisePath(args.OldFullPath) ||
            IsIgnoredNoisePath(args.FullPath))
        {
            return;
        }

        BeginDelayedRecord(() => TryRecordObservedRenameOrMove(args.OldFullPath, args.FullPath), 100, "renamed");
    }

    private void OnDeleted(object sender, FileSystemEventArgs args)
    {
        if (_disposed || !IsExplorerUserActionContext(allowTextInputFocus: false) || IsWorkspacePath(args.FullPath) || IsIgnoredNoisePath(args.FullPath))
        {
            return;
        }

        BeginDelayedRecord(() => TryRecordObservedDelete(args.FullPath), 125, "deleted");
        BeginDelayedRecord(() => TryRecordObservedDelete(args.FullPath), 600, "deleted-retry");
    }

    private void OnWatcherError(object sender, ErrorEventArgs args)
    {
        Exception exception = args.GetException();
        Trace($"native watcher error {exception.GetType().Name}: {exception.Message}");
        RefreshExplorerWindowWatchRoots();
    }

    private void BeginDelayedRecord(Action record, int delayMilliseconds, string context)
    {
        _dispatcher.BeginInvoke(new Action(async () =>
        {
            try
            {
                await Task.Delay(delayMilliseconds).ConfigureAwait(true);
                if (!_disposed)
                {
                    record();
                }
            }
            catch (Exception ex) when (IsRecoverableWatcherException(ex))
            {
                Trace($"native {context} delayed record skipped {ex.GetType().Name}: {ex.Message}");
            }
        }));
    }

    private void TryRecordObservedClipboardOperation(string destinationPath)
    {
        try
        {
            RefreshClipboardSnapshotIfNeededForFileEvent();
            if (_disposed ||
                IsSelfOperationSuppressed() ||
                (!File.Exists(destinationPath) && !Directory.Exists(destinationPath)) ||
                IsWorkspacePath(destinationPath))
            {
                return;
            }

            string? source = FindClipboardSourceForDestination(destinationPath, _clipboardSnapshot);
            if (string.IsNullOrWhiteSpace(source))
            {
                if (TryRecordObservedCreate(destinationPath))
                {
                    return;
                }

                Trace($"native clipboard operation ignored reason=no-clipboard-source destination={destinationPath}");
                return;
            }

            QueueClipboardBatch(source, destinationPath, _clipboardSnapshot);
        }
        catch (Exception ex) when (IsRecoverableWatcherException(ex))
        {
            Trace($"native observed clipboard operation unavailable {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void RefreshClipboardSnapshotIfNeededForFileEvent()
    {
        if (_clipboardSnapshot.Paths.Length == 0 ||
            DateTimeOffset.UtcNow - _clipboardSnapshot.CapturedAtUtc > ClipboardSnapshotTtl)
        {
            RefreshClipboardSnapshot();
        }
    }

    private bool TryRecordObservedCreate(string createdPath)
    {
        try
        {
            if (!ExplorerCtrlZBridge.IsFileExplorerFileSystemWindowFocused(allowTextInputFocus: true) ||
                !TryMarkRecorded(Path.GetFullPath(createdPath)))
            {
                return false;
            }

            Guid transactionId = _workspace.RecordObservedCreate(createdPath);
            Trace($"native observed create transaction={transactionId:D} path={createdPath}");
            return true;
        }
        catch (Exception ex) when (IsRecoverableWatcherException(ex))
        {
            Trace($"native observed create unavailable {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    private void TryRecordObservedReplace(string destinationPath)
    {
        try
        {
            if (_disposed ||
                IsSelfOperationSuppressed() ||
                IsWorkspacePath(destinationPath) ||
                (!File.Exists(destinationPath) && !Directory.Exists(destinationPath)) ||
                !_preOverwriteSnapshots.Remove(Path.GetFullPath(destinationPath), out PreOverwriteSnapshot? snapshot))
            {
                return;
            }

            if (!File.Exists(snapshot.SourcePath) && !Directory.Exists(snapshot.SourcePath))
            {
                Trace($"native replace ignored reason=missing-source source={snapshot.SourcePath} destination={destinationPath}");
                TryDeletePath(snapshot.PayloadPath);
                return;
            }

            if (!TryMarkRecorded(Path.GetFullPath(destinationPath)))
            {
                TryDeletePath(snapshot.PayloadPath);
                return;
            }

            Guid transactionId = _workspace.RecordObservedReplaceFromPayload(snapshot.SourcePath, destinationPath, snapshot.PayloadPath);
            Trace($"native observed replace transaction={transactionId:D} source={snapshot.SourcePath} destination={destinationPath} payload={snapshot.PayloadPath}");
        }
        catch (Exception ex) when (IsRecoverableWatcherException(ex))
        {
            Trace($"native observed replace unavailable {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void TryRecordObservedRenameOrMove(string oldPath, string newPath)
    {
        try
        {
            if (_disposed ||
                IsSelfOperationSuppressed() ||
                (!File.Exists(newPath) && !Directory.Exists(newPath)) ||
                IsWorkspacePath(oldPath) ||
                IsWorkspacePath(newPath) ||
                !TryMarkRecorded(Path.GetFullPath(newPath)))
            {
                return;
            }

            bool sameParent = string.Equals(
                Path.GetDirectoryName(oldPath),
                Path.GetDirectoryName(newPath),
                StringComparison.OrdinalIgnoreCase);
            if (sameParent)
            {
                QueueRenameBatch(oldPath, newPath);
            }
            else
            {
                QueueMoveBatch(oldPath, newPath);
            }
        }
        catch (Exception ex) when (IsRecoverableWatcherException(ex))
        {
            Trace($"native observed rename/move unavailable {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void TryRecordObservedDelete(string deletedPath)
    {
        try
        {
            if (_disposed ||
                IsSelfOperationSuppressed() ||
                IsWorkspacePath(deletedPath))
            {
                return;
            }

            RecycleBinPayload? payload = TryFindRecycleBinPayload(deletedPath);
            if (payload is null)
            {
                Trace($"native delete ignored reason=no-recycle-payload path={deletedPath}");
                return;
            }

            if (!TryMarkRecorded(Path.GetFullPath(deletedPath)))
            {
                return;
            }

            QueueDeleteBatch(deletedPath, payload);
        }
        catch (Exception ex) when (IsRecoverableWatcherException(ex))
        {
            Trace($"native observed delete unavailable {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void RefreshClipboardSnapshot()
    {
        try
        {
            RefreshExplorerWindowWatchRoots();
            ClipboardSnapshot snapshot = ReadClipboardSnapshotWithRetry();
            if (snapshot.Paths.Length > 0 ||
                DateTimeOffset.UtcNow - _clipboardSnapshot.CapturedAtUtc > ClipboardSnapshotTtl)
            {
                _clipboardSnapshot = snapshot;
                SnapshotOverwriteCandidates(snapshot);
            }

            FlushPendingClipboardBatches(force: false);
            FlushPendingMoveBatches(force: false);
            FlushPendingRenameBatches(force: false);
            FlushPendingDeleteBatches(force: false);
            PruneRecordedDestinations();
            PruneConsumedClipboardBatches();
            PrunePreOverwriteSnapshots();
        }
        catch (Exception ex) when (IsRecoverableWatcherException(ex) || ex is ThreadStateException)
        {
            Trace($"native clipboard snapshot unavailable {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void OnClipboardChanged()
    {
        if (_disposed)
        {
            return;
        }

        _dispatcher.BeginInvoke(new Action(RefreshClipboardSnapshot), DispatcherPriority.Background);
    }

    private void ReconcileClipboardSnapshotInFocusedExplorerFolder()
    {
        if (_clipboardSnapshot.Paths.Length == 0 ||
            DateTimeOffset.UtcNow - _clipboardSnapshot.CapturedAtUtc > ClipboardSnapshotTtl)
        {
            return;
        }

        string? destinationParent = TryGetFocusedExplorerFolderPath();
        if (string.IsNullOrWhiteSpace(destinationParent) || IsWorkspacePath(destinationParent))
        {
            return;
        }

        AddWatcherRoot(destinationParent);
        foreach (string source in _clipboardSnapshot.Paths)
        {
            string itemName = Path.GetFileName(source);
            if (string.IsNullOrWhiteSpace(itemName))
            {
                continue;
            }

            string destination = Path.Combine(destinationParent, itemName);
            if ((File.Exists(destination) || Directory.Exists(destination)) &&
                !string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
            {
                if (IsClipboardBatchConsumed(_clipboardSnapshot, destinationParent))
                {
                    Trace($"native clipboard reconcile skipped reason=consumed destinationParent={destinationParent}");
                    return;
                }

                QueueClipboardBatch(source, destination, _clipboardSnapshot);
                Trace($"native clipboard reconciled source={source} destination={destination}");
            }
        }
    }

    private static bool IsExplorerUserActionContext(bool allowTextInputFocus)
    {
        try
        {
            return ExplorerCtrlZBridge.IsFileExplorerFileSystemWindowFocused(allowTextInputFocus);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ExternalException or COMException)
        {
            Trace($"native explorer context unavailable {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    private void SnapshotOverwriteCandidates(ClipboardSnapshot snapshot)
    {
        PrunePreOverwriteSnapshots();
        if (snapshot.Paths.Length == 0)
        {
            _lastSnapshotKey = string.Empty;
            return;
        }

        string snapshotKey = string.Join("|", snapshot.Paths.OrderBy(path => path, StringComparer.OrdinalIgnoreCase)) + $"|{snapshot.Move}";
        if (string.Equals(snapshotKey, _lastSnapshotKey, StringComparison.Ordinal))
        {
            return;
        }

        _lastSnapshotKey = snapshotKey;
        if (snapshot.Paths.Length > MaxOverwriteSnapshotPaths)
        {
            Trace($"native pre-overwrite snapshot skipped reason=multi-source count={snapshot.Paths.Length}");
            return;
        }

        DateTimeOffset deadline = DateTimeOffset.UtcNow + OverwriteSnapshotScanBudget;
        int candidatesSeen = 0;
        foreach (string source in snapshot.Paths)
        {
            string itemName = Path.GetFileName(source);
            if (string.IsNullOrWhiteSpace(itemName))
            {
                continue;
            }

            foreach (string root in _watcherRoots.ToArray())
            {
                foreach (string candidate in EnumerateCandidateDestinations(root, itemName))
                {
                    if (DateTimeOffset.UtcNow >= deadline ||
                        candidatesSeen >= MaxOverwriteSnapshotCandidates)
                    {
                        Trace($"native pre-overwrite snapshot stopped reason=budget candidates={candidatesSeen}");
                        return;
                    }

                    candidatesSeen++;
                    TrySnapshotOverwriteCandidate(source, candidate);
                }
            }
        }
    }

    private void TrySnapshotOverwriteCandidate(string sourcePath, string destinationPath)
    {
        try
        {
            string source = Path.GetFullPath(sourcePath);
            string destination = Path.GetFullPath(destinationPath);
            if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase) ||
                IsWorkspacePath(destination) ||
                IsIgnoredNoisePath(destination) ||
                _preOverwriteSnapshots.ContainsKey(destination))
            {
                return;
            }

            string snapshotRoot = Path.Combine(_workspace.Root, "PreOverwriteSnapshots", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(snapshotRoot);
            string payloadPath = Path.Combine(snapshotRoot, Path.GetFileName(destination));
            CopyPath(destination, payloadPath);
            _preOverwriteSnapshots[destination] = new PreOverwriteSnapshot(source, payloadPath, DateTimeOffset.UtcNow);
            Trace($"native pre-overwrite snapshot source={source} destination={destination} payload={payloadPath}");
        }
        catch (Exception ex) when (IsRecoverableWatcherException(ex))
        {
            Trace($"native pre-overwrite snapshot unavailable {ex.GetType().Name}: {ex.Message}");
        }
    }

    private bool HasPreOverwriteSnapshot(string path)
    {
        try
        {
            PrunePreOverwriteSnapshots();
            return _preOverwriteSnapshots.ContainsKey(Path.GetFullPath(path));
        }
        catch (Exception ex) when (IsRecoverableWatcherException(ex))
        {
            Trace($"native pre-overwrite snapshot lookup skipped {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    private void PrunePreOverwriteSnapshots()
    {
        DateTimeOffset cutoff = DateTimeOffset.UtcNow - PreOverwriteSnapshotTtl;
        foreach ((string destination, PreOverwriteSnapshot snapshot) in _preOverwriteSnapshots.ToArray())
        {
            if (snapshot.CapturedAtUtc >= cutoff)
            {
                continue;
            }

            _preOverwriteSnapshots.Remove(destination);
            TryDeletePath(snapshot.PayloadPath);
            TryDeleteEmptyParent(snapshot.PayloadPath);
            Trace($"native pre-overwrite snapshot pruned destination={destination} payload={snapshot.PayloadPath}");
        }
    }

    private void PrunePreOverwriteSnapshotDirectory()
    {
        try
        {
            string root = Path.Combine(_workspace.Root, "PreOverwriteSnapshots");
            if (!Directory.Exists(root))
            {
                return;
            }

            DateTime cutoff = DateTime.UtcNow - PreOverwriteSnapshotTtl;
            foreach (string directory in Directory.EnumerateDirectories(root))
            {
                try
                {
                    if (Directory.GetLastWriteTimeUtc(directory) < cutoff)
                    {
                        Directory.Delete(directory, recursive: true);
                        Trace($"native pre-overwrite snapshot directory pruned path={directory}");
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    Trace($"native pre-overwrite snapshot directory prune skipped {ex.GetType().Name}: {ex.Message}");
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            Trace($"native pre-overwrite snapshot directory prune unavailable {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static ClipboardSnapshot ReadClipboardSnapshot()
    {
        if (!WpfClipboard.ContainsFileDropList())
        {
            return ClipboardSnapshot.Empty;
        }

        StringCollection dropList = WpfClipboard.GetFileDropList();
        string[] paths = dropList.Cast<string>()
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (paths.Length == 0)
        {
            return ClipboardSnapshot.Empty;
        }

        return new ClipboardSnapshot(paths, ReadPreferredDropEffectMove(), DateTimeOffset.UtcNow);
    }

    private static ClipboardSnapshot ReadClipboardSnapshotWithRetry()
    {
        Exception? lastException = null;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                return ReadClipboardSnapshot();
            }
            catch (Exception ex) when (ex is ExternalException or InvalidOperationException or ThreadStateException)
            {
                lastException = ex;
                Thread.Sleep(35);
            }
        }

        throw lastException ?? new InvalidOperationException("Clipboard snapshot could not be read.");
    }

    private static bool ReadPreferredDropEffectMove()
    {
        System.Windows.IDataObject? dataObject = WpfClipboard.GetDataObject();
        if (dataObject is null || !dataObject.GetDataPresent("Preferred DropEffect"))
        {
            return false;
        }

        object? data = dataObject.GetData("Preferred DropEffect");
        if (data is MemoryStream stream && stream.Length >= sizeof(int))
        {
            Span<byte> buffer = stackalloc byte[sizeof(int)];
            stream.Position = 0;
            if (stream.Read(buffer) == sizeof(int))
            {
                int effect = BitConverter.ToInt32(buffer);
                return (effect & 2) == 2;
            }
        }

        return false;
    }

    private static string? FindClipboardSourceForDestination(string destinationPath, ClipboardSnapshot clipboard)
    {
        if (clipboard.Paths.Length == 0)
        {
            return null;
        }

        if (DateTimeOffset.UtcNow - clipboard.CapturedAtUtc > ClipboardSnapshotTtl)
        {
            return null;
        }

        string destinationName = Path.GetFileName(destinationPath);
        foreach (string source in clipboard.Paths)
        {
            if (string.Equals(source, destinationPath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string sourceName = Path.GetFileName(source);
            if (string.Equals(sourceName, destinationName, StringComparison.OrdinalIgnoreCase))
            {
                return source;
            }
        }

        foreach (string source in clipboard.Paths)
        {
            if (string.Equals(source, destinationPath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string sourceName = Path.GetFileName(source);
            if (IsExplorerGeneratedCopyName(sourceName, destinationName))
            {
                return source;
            }
        }

        string? inferredSource = TryInferClipboardSourceForSiblingDestination(destinationPath, clipboard);
        if (!string.IsNullOrWhiteSpace(inferredSource))
        {
            return inferredSource;
        }

        return null;
    }

    private static string? TryInferClipboardSourceForSiblingDestination(string destinationPath, ClipboardSnapshot clipboard)
    {
        string? sourceParent = null;
        foreach (string source in clipboard.Paths)
        {
            string? parent = Path.GetDirectoryName(source);
            if (string.IsNullOrWhiteSpace(parent))
            {
                return null;
            }

            if (sourceParent is null)
            {
                sourceParent = parent;
                continue;
            }

            if (!string.Equals(sourceParent, parent, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }

        if (string.IsNullOrWhiteSpace(sourceParent))
        {
            return null;
        }

        string destinationName = Path.GetFileName(destinationPath);
        if (string.IsNullOrWhiteSpace(destinationName))
        {
            return null;
        }

        string inferredSource = Path.Combine(sourceParent, destinationName);
        if (string.Equals(inferredSource, destinationPath, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        if (clipboard.Move || File.Exists(inferredSource) || Directory.Exists(inferredSource))
        {
            return inferredSource;
        }

        return null;
    }

    internal static bool IsExplorerGeneratedCopyNameForSelfTest(string sourceName, string destinationName)
    {
        return IsExplorerGeneratedCopyName(sourceName, destinationName);
    }

    internal static string? FindClipboardSourceForDestinationForSelfTest(string destinationPath, string[] clipboardPaths, bool move)
    {
        return FindClipboardSourceForDestination(
            destinationPath,
            new ClipboardSnapshot(clipboardPaths, move, DateTimeOffset.UtcNow));
    }

    private static bool IsExplorerGeneratedCopyName(string sourceName, string destinationName)
    {
        if (string.IsNullOrWhiteSpace(sourceName) || string.IsNullOrWhiteSpace(destinationName))
        {
            return false;
        }

        string sourceExtension = Path.GetExtension(sourceName);
        string destinationExtension = Path.GetExtension(destinationName);
        if (!string.Equals(sourceExtension, destinationExtension, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string sourceStem = Path.GetFileNameWithoutExtension(sourceName);
        string destinationStem = Path.GetFileNameWithoutExtension(destinationName);
        if (string.IsNullOrWhiteSpace(sourceStem) || string.IsNullOrWhiteSpace(destinationStem))
        {
            return false;
        }

        if (destinationStem.Equals(sourceStem + " - Copy", StringComparison.OrdinalIgnoreCase) ||
            destinationStem.StartsWith(sourceStem + " - Copy (", StringComparison.OrdinalIgnoreCase) ||
            destinationStem.StartsWith(sourceStem + " (", StringComparison.OrdinalIgnoreCase))
        {
            return HasNumericCopySuffix(sourceStem, destinationStem) ||
                destinationStem.Equals(sourceStem + " - Copy", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private static bool HasNumericCopySuffix(string sourceStem, string destinationStem)
    {
        string[] prefixes = [sourceStem + " - Copy (", sourceStem + " ("];
        foreach (string prefix in prefixes)
        {
            if (!destinationStem.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                !destinationStem.EndsWith(")", StringComparison.Ordinal))
            {
                continue;
            }

            string numberText = destinationStem[prefix.Length..^1];
            if (int.TryParse(numberText, NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number > 0)
            {
                return true;
            }
        }

        return false;
    }

    private void QueueClipboardBatch(string sourcePath, string destinationPath, ClipboardSnapshot snapshot)
    {
        string source = Path.GetFullPath(sourcePath);
        string destination = Path.GetFullPath(destinationPath);
        string destinationParent = Path.GetDirectoryName(destination) ?? destination;
        if (IsClipboardBatchConsumed(snapshot, destinationParent))
        {
            Trace($"native clipboard batch ignored reason=consumed source={source} destination={destination}");
            return;
        }

        if (!TryMarkRecorded(destination))
        {
            return;
        }

        string batchKey = BuildClipboardBatchKey(snapshot, destinationParent);
        if (!_pendingClipboardBatches.TryGetValue(batchKey, out PendingClipboardBatch? batch))
        {
            batch = new PendingClipboardBatch(snapshot, destinationParent, DateTimeOffset.UtcNow);
            _pendingClipboardBatches[batchKey] = batch;
            BeginDelayedRecord(() => FlushPendingClipboardBatch(batchKey, batch), (int)PendingClipboardBatchDelay.TotalMilliseconds, "clipboard-batch");
        }

        batch.Pairs[destination] = source;
        batch.LastUpdatedUtc = DateTimeOffset.UtcNow;
        Trace($"native clipboard batch queued key={batchKey} source={source} destination={destination} count={batch.Pairs.Count}/{snapshot.Paths.Length}");
    }

    private void FlushPendingClipboardBatches(bool force)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach ((string key, PendingClipboardBatch batch) in _pendingClipboardBatches.ToArray())
        {
            if (ShouldFlushPendingClipboardBatch(force, now - batch.LastUpdatedUtc))
            {
                FlushPendingClipboardBatch(key, batch);
            }
        }
    }

    internal static bool ShouldFlushPendingClipboardBatchForSelfTest(bool force, TimeSpan idleTime)
    {
        return ShouldFlushPendingClipboardBatch(force, idleTime);
    }

    internal static bool IsIgnoredNoisePathForSelfTest(string path)
    {
        return IsIgnoredNoisePath(path);
    }

    private static bool ShouldFlushPendingClipboardBatch(bool force, TimeSpan idleTime)
    {
        return force || idleTime >= PendingClipboardBatchDelay;
    }

    private void FlushPendingClipboardBatch(string key, PendingClipboardBatch batch)
    {
        _pendingClipboardBatches.Remove(key);
        if (IsSelfOperationSuppressed())
        {
            return;
        }

        SupplementClipboardBatchPairs(batch);
        if (batch.Pairs.Count == 0)
        {
            return;
        }

        try
        {
            ObservedPathPair[] rawPairs = batch.Pairs
                .Select(pair => new ObservedPathPair(pair.Value, pair.Key))
                .Where(pair => !string.Equals(pair.SourcePath, pair.DestinationPath, StringComparison.OrdinalIgnoreCase))
                .Where(pair => File.Exists(pair.DestinationPath) || Directory.Exists(pair.DestinationPath))
                .ToArray();
            bool isMove = batch.Snapshot.Move || rawPairs.Any(pair => !File.Exists(pair.SourcePath) && !Directory.Exists(pair.SourcePath));
            IReadOnlyList<ObservedPathPair> pairs = isMove
                ? rawPairs
                    .GroupBy(pair => pair.SourcePath, StringComparer.OrdinalIgnoreCase)
                    .Select(ChooseBestDestinationForSource)
                    .ToArray()
                : rawPairs;
            if (pairs.Count == 0)
            {
                return;
            }

            Guid transactionId = isMove
                ? _workspace.RecordObservedMoveBatch(pairs, batch.LastUpdatedUtc)
                : _workspace.RecordObservedCopyBatch(pairs, batch.LastUpdatedUtc);
            MarkClipboardBatchConsumed(batch.Snapshot, batch.DestinationParent);
            Trace(isMove
                ? $"native observed move batch transaction={transactionId:D} count={pairs.Count}"
                : $"native observed copy batch transaction={transactionId:D} count={pairs.Count}");
        }
        catch (Exception ex) when (IsRecoverableWatcherException(ex))
        {
            Trace($"native observed clipboard batch unavailable {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static ObservedPathPair ChooseBestDestinationForSource(IEnumerable<ObservedPathPair> candidates)
    {
        return candidates
            .OrderByDescending(pair => GetPathCreationTimeUtc(pair.DestinationPath))
            .ThenByDescending(pair => Path.GetFileName(pair.DestinationPath).Length)
            .First();
    }

    private static DateTime GetPathCreationTimeUtc(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                return Directory.GetCreationTimeUtc(path);
            }

            if (File.Exists(path))
            {
                return File.GetCreationTimeUtc(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
        }

        return DateTime.MinValue;
    }

    private void QueueRenameBatch(string oldPath, string newPath)
    {
        string source = Path.GetFullPath(oldPath);
        string destination = Path.GetFullPath(newPath);
        string parent = Path.GetDirectoryName(destination) ?? destination;
        string batchKey = parent;
        if (!_pendingRenameBatches.TryGetValue(batchKey, out PendingPathPairBatch? batch))
        {
            batch = new PendingPathPairBatch(parent, DateTimeOffset.UtcNow);
            _pendingRenameBatches[batchKey] = batch;
        }

        batch.Pairs[destination] = source;
        batch.LastUpdatedUtc = DateTimeOffset.UtcNow;
        Trace($"native rename batch queued key={batchKey} old={source} new={destination} count={batch.Pairs.Count}");
    }

    private void QueueMoveBatch(string oldPath, string newPath)
    {
        string source = Path.GetFullPath(oldPath);
        string destination = Path.GetFullPath(newPath);
        string sourceParent = Path.GetDirectoryName(source) ?? source;
        string destinationParent = Path.GetDirectoryName(destination) ?? destination;
        string batchKey = $"{sourceParent}|{destinationParent}";
        if (!_pendingMoveBatches.TryGetValue(batchKey, out PendingPathPairBatch? batch))
        {
            batch = new PendingPathPairBatch(destinationParent, DateTimeOffset.UtcNow);
            _pendingMoveBatches[batchKey] = batch;
        }

        batch.Pairs[destination] = source;
        batch.LastUpdatedUtc = DateTimeOffset.UtcNow;
        Trace($"native move batch queued key={batchKey} old={source} new={destination} count={batch.Pairs.Count}");
    }

    private void FlushPendingMoveBatches(bool force)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach ((string key, PendingPathPairBatch batch) in _pendingMoveBatches.ToArray())
        {
            if (force || now - batch.LastUpdatedUtc >= PendingClipboardBatchDelay)
            {
                FlushPendingMoveBatch(key, batch);
            }
        }
    }

    private void FlushPendingMoveBatch(string key, PendingPathPairBatch batch)
    {
        _pendingMoveBatches.Remove(key);
        if (IsSelfOperationSuppressed())
        {
            return;
        }

        SupplementMoveBatchPairs(key, batch);
        if (batch.Pairs.Count == 0)
        {
            return;
        }

        try
        {
            IReadOnlyList<ObservedPathPair> pairs = batch.Pairs
                .Select(pair => new ObservedPathPair(pair.Value, pair.Key))
                .Where(pair => File.Exists(pair.DestinationPath) || Directory.Exists(pair.DestinationPath))
                .ToArray();
            if (pairs.Count == 0)
            {
                return;
            }

            Guid transactionId = _workspace.RecordObservedMoveBatch(pairs, batch.LastUpdatedUtc);
            MarkMatchingMoveClipboardBatchConsumed(key, batch);
            Trace($"native observed move batch transaction={transactionId:D} count={pairs.Count}");
        }
        catch (Exception ex) when (IsRecoverableWatcherException(ex))
        {
            Trace($"native observed move batch unavailable {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static void SupplementClipboardBatchPairs(PendingClipboardBatch batch)
    {
        if (DateTimeOffset.UtcNow - batch.Snapshot.CapturedAtUtc > ClipboardSnapshotTtl)
        {
            return;
        }

        foreach (string source in batch.Snapshot.Paths)
        {
            string itemName = Path.GetFileName(source);
            if (string.IsNullOrWhiteSpace(itemName))
            {
                continue;
            }

            string destination = Path.Combine(batch.DestinationParent, itemName);
            if (!batch.Pairs.ContainsKey(destination) &&
                !string.Equals(source, destination, StringComparison.OrdinalIgnoreCase) &&
                (File.Exists(destination) || Directory.Exists(destination)))
            {
                batch.Pairs[destination] = source;
            }
        }
    }

    private void SupplementMoveBatchPairs(string key, PendingPathPairBatch batch)
    {
        if (!_clipboardSnapshot.Move ||
            DateTimeOffset.UtcNow - _clipboardSnapshot.CapturedAtUtc > ClipboardSnapshotTtl)
        {
            return;
        }

        string[] keyParts = key.Split('|', 2);
        if (keyParts.Length != 2)
        {
            return;
        }

        string sourceParent = keyParts[0];
        string destinationParent = keyParts[1];
        if (IsClipboardBatchConsumed(_clipboardSnapshot, destinationParent))
        {
            Trace($"native move batch supplement skipped reason=consumed destinationParent={destinationParent}");
            return;
        }

        foreach (string source in _clipboardSnapshot.Paths)
        {
            if (!string.Equals(Path.GetDirectoryName(source), sourceParent, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string itemName = Path.GetFileName(source);
            if (string.IsNullOrWhiteSpace(itemName))
            {
                continue;
            }

            string destination = Path.Combine(destinationParent, itemName);
            if (!batch.Pairs.ContainsKey(destination) &&
                (File.Exists(destination) || Directory.Exists(destination)))
            {
                batch.Pairs[destination] = source;
                Trace($"native move batch supplemented source={source} destination={destination} count={batch.Pairs.Count}");
            }
        }
    }

    private static string BuildClipboardBatchKey(ClipboardSnapshot snapshot, string destinationParent)
    {
        string normalizedDestinationParent = Path.GetFullPath(destinationParent);
        return string.Join("|", snapshot.Paths.OrderBy(path => path, StringComparer.OrdinalIgnoreCase)) +
            $"|{snapshot.Move}|{normalizedDestinationParent}";
    }

    private bool IsClipboardBatchConsumed(ClipboardSnapshot snapshot, string destinationParent)
    {
        if (snapshot.Paths.Length == 0)
        {
            return false;
        }

        PruneConsumedClipboardBatches();
        return _consumedClipboardBatchKeys.ContainsKey(BuildClipboardBatchKey(snapshot, destinationParent));
    }

    private void MarkClipboardBatchConsumed(ClipboardSnapshot snapshot, string destinationParent)
    {
        if (snapshot.Paths.Length == 0)
        {
            return;
        }

        string key = BuildClipboardBatchKey(snapshot, destinationParent);
        _consumedClipboardBatchKeys[key] = DateTimeOffset.UtcNow;
        _pendingClipboardBatches.Remove(key);
        Trace($"native clipboard batch consumed key={key}");
    }

    private void MarkMatchingMoveClipboardBatchConsumed(string moveBatchKey, PendingPathPairBatch batch)
    {
        if (!_clipboardSnapshot.Move ||
            DateTimeOffset.UtcNow - _clipboardSnapshot.CapturedAtUtc > ClipboardSnapshotTtl)
        {
            return;
        }

        string[] keyParts = moveBatchKey.Split('|', 2);
        if (keyParts.Length != 2)
        {
            return;
        }

        string sourceParent = keyParts[0];
        string destinationParent = keyParts[1];
        bool matchesClipboard = _clipboardSnapshot.Paths.Length > 0 &&
            _clipboardSnapshot.Paths.All(source =>
                string.Equals(Path.GetDirectoryName(source), sourceParent, StringComparison.OrdinalIgnoreCase) &&
                batch.Pairs.ContainsKey(Path.Combine(destinationParent, Path.GetFileName(source))));
        if (matchesClipboard)
        {
            MarkClipboardBatchConsumed(_clipboardSnapshot, destinationParent);
        }
    }

    private void FlushPendingRenameBatches(bool force)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach ((string key, PendingPathPairBatch batch) in _pendingRenameBatches.ToArray())
        {
            if (force || now - batch.LastUpdatedUtc >= PendingRenameBatchDelay)
            {
                FlushPendingRenameBatch(key, batch);
            }
        }
    }

    private void FlushPendingRenameBatch(string key, PendingPathPairBatch batch)
    {
        _pendingRenameBatches.Remove(key);
        if (IsSelfOperationSuppressed())
        {
            return;
        }

        if (batch.Pairs.Count == 0)
        {
            return;
        }

        try
        {
            IReadOnlyList<ObservedPathPair> pairs = batch.Pairs
                .Select(pair => new ObservedPathPair(pair.Value, pair.Key))
                .Where(pair => File.Exists(pair.DestinationPath) || Directory.Exists(pair.DestinationPath))
                .ToArray();
            if (pairs.Count == 0)
            {
                return;
            }

            Guid transactionId = _workspace.RecordObservedRenameBatch(pairs, batch.LastUpdatedUtc);
            Trace($"native observed rename batch transaction={transactionId:D} count={pairs.Count}");
        }
        catch (Exception ex) when (IsRecoverableWatcherException(ex))
        {
            Trace($"native observed rename batch unavailable {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void QueueDeleteBatch(string deletedPath, RecycleBinPayload payload)
    {
        string source = Path.GetFullPath(deletedPath);
        string parent = Path.GetDirectoryName(source) ?? source;
        string batchKey = parent;
        if (!_pendingDeleteBatches.TryGetValue(batchKey, out PendingDeleteBatch? batch))
        {
            batch = new PendingDeleteBatch(parent, DateTimeOffset.UtcNow);
            _pendingDeleteBatches[batchKey] = batch;
        }

        batch.Deletes[source] = payload;
        batch.LastUpdatedUtc = DateTimeOffset.UtcNow;
        Trace($"native delete batch queued key={batchKey} source={source} payload={payload.ResourcePath} count={batch.Deletes.Count}");
    }

    private void FlushPendingDeleteBatches(bool force)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        foreach ((string key, PendingDeleteBatch batch) in _pendingDeleteBatches.ToArray())
        {
            if (force || now - batch.LastUpdatedUtc >= PendingDeleteBatchDelay)
            {
                FlushPendingDeleteBatch(key, batch);
            }
        }
    }

    private void FlushPendingDeleteBatch(string key, PendingDeleteBatch batch)
    {
        _pendingDeleteBatches.Remove(key);
        if (IsSelfOperationSuppressed())
        {
            return;
        }

        if (batch.Deletes.Count == 0)
        {
            return;
        }

        try
        {
            IReadOnlyList<ObservedDeletePayload> deletes = batch.Deletes
                .Select(delete => new ObservedDeletePayload(delete.Key, delete.Value.ResourcePath))
                .Where(delete => File.Exists(delete.PayloadPath) || Directory.Exists(delete.PayloadPath))
                .ToArray();
            if (deletes.Count == 0)
            {
                return;
            }

            Guid transactionId = _workspace.RecordObservedDeleteBatchFromPayloads(deletes, batch.LastUpdatedUtc);
            foreach (RecycleBinPayload payload in batch.Deletes.Values)
            {
                TryDeleteFile(payload.InfoPath);
            }

            Trace($"native observed delete batch transaction={transactionId:D} count={deletes.Count}");
        }
        catch (Exception ex) when (IsRecoverableWatcherException(ex))
        {
            Trace($"native observed delete batch unavailable {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void RecoverFocusedRecycleBinDeletesForActiveExplorerUndo()
    {
        if (_disposed || IsSelfOperationSuppressed())
        {
            return;
        }

        try
        {
            if (!ExplorerCtrlZBridge.IsExplorerUndoSignalActive())
            {
                return;
            }

            string? focusedFolder = TryGetFocusedExplorerFolderPath();
            if (string.IsNullOrWhiteSpace(focusedFolder) ||
                IsWorkspacePath(focusedFolder) ||
                IsIgnoredNoisePath(focusedFolder))
            {
                return;
            }

            AddWatcherRoot(focusedFolder);
            RecycleBinPayload[] candidates = EnumerateRecentRecycleBinPayloadsForOriginalParent(focusedFolder)
                .Where(payload => File.Exists(payload.ResourcePath) || Directory.Exists(payload.ResourcePath))
                .OrderByDescending(payload => payload.InfoLastWriteUtc)
                .ToArray();
            if (candidates.Length == 0)
            {
                Trace($"native recycle recovery skipped reason=no-candidates folder={focusedFolder}");
                return;
            }

            Trace($"native recycle recovery candidates count={candidates.Length} folder={focusedFolder} latest={candidates[0].InfoLastWriteUtc:O}");
            RecycleBinPayload[] latestBatch = SelectLatestRecycleRecoveryBatch(candidates)
                .OrderBy(payload => payload.OriginalPath, StringComparer.OrdinalIgnoreCase)
                .ToArray();

            int queued = 0;
            foreach (RecycleBinPayload payload in latestBatch)
            {
                if (!TryMarkRecorded(payload.OriginalPath))
                {
                    Trace($"native recycle recovery skipped reason=already-recorded original={payload.OriginalPath} payload={payload.ResourcePath}");
                    continue;
                }

                QueueDeleteBatch(payload.OriginalPath, payload);
                queued++;
            }

            if (queued > 0)
            {
                FlushPendingDeleteBatches(force: true);
                Trace($"native recycle recovery queued count={queued} batchCandidates={latestBatch.Length} folder={focusedFolder} windowSeconds={RecycleRecoveryBatchWindow.TotalSeconds}");
            }
            else
            {
                Trace($"native recycle recovery skipped reason=no-new-candidates batchCandidates={latestBatch.Length} folder={focusedFolder}");
            }
        }
        catch (Exception ex) when (IsRecoverableWatcherException(ex))
        {
            Trace($"native recycle recovery unavailable {ex.GetType().Name}: {ex.Message}");
        }
    }

    private bool TryMarkRecorded(string path)
    {
        PruneRecordedDestinations();
        string fullPath = Path.GetFullPath(path);
        if (_recordedDestinations.TryGetValue(fullPath, out DateTimeOffset recordedAt) &&
            DateTimeOffset.UtcNow - recordedAt < RecordedPathTtl)
        {
            return false;
        }

        _recordedDestinations[fullPath] = DateTimeOffset.UtcNow;
        return true;
    }

    private static IReadOnlyList<RecycleBinPayload> SelectLatestRecycleRecoveryBatch(IReadOnlyList<RecycleBinPayload> candidates)
    {
        if (candidates.Count == 0)
        {
            return [];
        }

        var selected = new List<RecycleBinPayload> { candidates[0] };
        DateTime latest = candidates[0].InfoLastWriteUtc;
        DateTime previous = latest;
        foreach (RecycleBinPayload payload in candidates.Skip(1))
        {
            if (latest - payload.InfoLastWriteUtc > RecycleRecoveryBatchWindow ||
                previous - payload.InfoLastWriteUtc > RecycleRecoveryContiguousGap)
            {
                break;
            }

            selected.Add(payload);
            previous = payload.InfoLastWriteUtc;
        }

        return selected;
    }

    private void PruneRecordedDestinations()
    {
        DateTimeOffset cutoff = DateTimeOffset.UtcNow - RecordedPathTtl;
        foreach ((string path, DateTimeOffset recordedAt) in _recordedDestinations.ToArray())
        {
            if (recordedAt < cutoff)
            {
                _recordedDestinations.Remove(path);
            }
        }
    }

    private void PruneConsumedClipboardBatches()
    {
        DateTimeOffset cutoff = DateTimeOffset.UtcNow - ConsumedClipboardBatchTtl;
        foreach ((string key, DateTimeOffset consumedAt) in _consumedClipboardBatchKeys.ToArray())
        {
            if (consumedAt < cutoff)
            {
                _consumedClipboardBatchKeys.Remove(key);
            }
        }
    }

    private static IEnumerable<string> EnumerateCandidateDestinations(string root, string itemName)
    {
        IEnumerator<string> entries;
        try
        {
            entries = Directory.EnumerateFileSystemEntries(root, itemName, SearchOption.AllDirectories).GetEnumerator();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Trace($"native overwrite candidate scan skipped {root}: {ex.GetType().Name} {ex.Message}");
            yield break;
        }

        using (entries)
        {
            while (true)
            {
                bool hasEntry;
                try
                {
                    hasEntry = entries.MoveNext();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                    Trace($"native overwrite candidate scan stopped {root}: {ex.GetType().Name} {ex.Message}");
                    yield break;
                }

                if (!hasEntry)
                {
                    yield break;
                }

                yield return entries.Current;
            }
        }
    }

    private static void CopyPath(string source, string destination)
    {
        if (Directory.Exists(source))
        {
            CopyDirectory(source, destination);
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        File.Copy(source, destination, overwrite: false);
    }

    private static void CopyDirectory(string source, string destination)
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
            File.Copy(file, target, overwrite: false);
        }
    }

    private static RecycleBinPayload? TryFindRecycleBinPayload(string deletedPath)
    {
        string fullDeletedPath = Path.GetFullPath(deletedPath);
        return EnumerateRecentRecycleBinPayloadsForRoot(fullDeletedPath)
            .FirstOrDefault(payload => string.Equals(payload.OriginalPath, fullDeletedPath, StringComparison.OrdinalIgnoreCase));
    }

    private static IEnumerable<RecycleBinPayload> EnumerateRecentRecycleBinPayloadsForOriginalParent(string originalParent)
    {
        string fullParent = Path.GetFullPath(originalParent).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return EnumerateRecentRecycleBinPayloadsForRoot(fullParent)
            .Where(payload =>
            {
                string? parent = Path.GetDirectoryName(payload.OriginalPath);
                return !string.IsNullOrWhiteSpace(parent) &&
                    string.Equals(
                        Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                        fullParent,
                        StringComparison.OrdinalIgnoreCase);
            });
    }

    private static IEnumerable<RecycleBinPayload> EnumerateRecentRecycleBinPayloadsForRoot(string path)
    {
        var payloads = new List<RecycleBinPayload>();
        string fullPath = Path.GetFullPath(path);
        string? pathRoot = Path.GetPathRoot(fullPath);
        if (string.IsNullOrWhiteSpace(pathRoot))
        {
            return payloads;
        }

        string recycleRoot = Path.Combine(pathRoot, "$Recycle.Bin");
        if (!Directory.Exists(recycleRoot))
        {
            return payloads;
        }

        DateTime cutoff = DateTime.UtcNow.AddMinutes(-5);
        foreach (string infoPath in EnumerateRecycleBinInfoFiles(recycleRoot)
                     .OrderByDescending(File.GetLastWriteTimeUtc))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(infoPath) < cutoff)
                {
                    break;
                }

                string? originalPath = TryReadRecycleBinOriginalPath(infoPath);
                if (string.IsNullOrWhiteSpace(originalPath))
                {
                    continue;
                }

                string fileName = Path.GetFileName(infoPath);
                if (fileName.Length < 3 || !fileName.StartsWith("$I", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string resourcePath = Path.Combine(
                    Path.GetDirectoryName(infoPath)!,
                    "$R" + fileName[2..]);
                if (File.Exists(resourcePath) || Directory.Exists(resourcePath))
                {
                    payloads.Add(new RecycleBinPayload(infoPath, resourcePath, Path.GetFullPath(originalPath), File.GetLastWriteTimeUtc(infoPath)));
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                Trace($"native recycle payload probe unavailable {ex.GetType().Name}: {ex.Message}");
            }
        }

        return payloads;
    }

    private static IEnumerable<string> EnumerateRecycleBinInfoFiles(string recycleRoot)
    {
        IEnumerable<string> directories;
        try
        {
            directories = Directory.EnumerateDirectories(recycleRoot).Prepend(recycleRoot).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Trace($"native recycle root unavailable {ex.GetType().Name}: {ex.Message}");
            yield break;
        }

        foreach (string directory in directories)
        {
            string[] infoFiles;
            try
            {
                infoFiles = Directory.EnumerateFiles(directory, "$I*", SearchOption.TopDirectoryOnly).ToArray();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            {
                Trace($"native recycle directory skipped {ex.GetType().Name}: {ex.Message}");
                continue;
            }

            foreach (string infoFile in infoFiles)
            {
                yield return infoFile;
            }
        }
    }

    private static string? TryReadRecycleBinOriginalPath(string infoPath)
    {
        byte[] bytes = File.ReadAllBytes(infoPath);
        foreach (int offset in new[] { 28, 24 })
        {
            string? path = TryReadNullTerminatedUnicode(bytes, offset);
            if (!string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path))
            {
                return Path.GetFullPath(path);
            }
        }

        return null;
    }

    private static string? TryReadNullTerminatedUnicode(byte[] bytes, int offset)
    {
        if (bytes.Length <= offset + 1)
        {
            return null;
        }

        int length = 0;
        for (int index = offset; index + 1 < bytes.Length; index += 2)
        {
            if (bytes[index] == 0 && bytes[index + 1] == 0)
            {
                break;
            }

            length += 2;
        }

        if (length == 0)
        {
            return null;
        }

        return System.Text.Encoding.Unicode.GetString(bytes, offset, length);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Trace($"native recycle info cleanup skipped {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static void TryDeletePath(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
            else if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Trace($"native payload cleanup skipped {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static void TryDeleteEmptyParent(string path)
    {
        try
        {
            string? parent = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(parent) &&
                Directory.Exists(parent) &&
                !Directory.EnumerateFileSystemEntries(parent).Any())
            {
                Directory.Delete(parent);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            Trace($"native payload parent cleanup skipped {ex.GetType().Name}: {ex.Message}");
        }
    }

    private bool IsWorkspacePath(string path)
    {
        string fullPath = Path.GetFullPath(path);
        string root = Path.GetFullPath(_workspace.Root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return fullPath.Equals(root, StringComparison.OrdinalIgnoreCase) ||
            fullPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsIgnoredNoisePath(string path)
    {
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return true;
        }

        string? root = Path.GetPathRoot(fullPath);
        if (!string.IsNullOrWhiteSpace(root))
        {
            string recycleRoot = Path.Combine(root, "$Recycle.Bin").TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (fullPath.Equals(recycleRoot, StringComparison.OrdinalIgnoreCase) ||
                fullPath.StartsWith(recycleRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (HasPathComponent(fullPath, ".safe-file-undo"))
        {
            return true;
        }

        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string commonAppData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        foreach (string noiseRoot in new[] { windows, programFiles, programFilesX86, commonAppData })
        {
            if (IsUnder(fullPath, noiseRoot))
            {
                return true;
            }
        }

        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roamingAppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string localLow = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "AppData",
            "LocalLow");
        return IsUnder(fullPath, localAppData) ||
            IsUnder(fullPath, roamingAppData) ||
            IsUnder(fullPath, localLow);
    }

    private static bool IsUnder(string fullPath, string root)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return false;
        }

        string normalizedRoot;
        try
        {
            normalizedRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }

        return fullPath.Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase) ||
            fullPath.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasPathComponent(string fullPath, string component)
    {
        return fullPath
            .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries)
            .Any(part => string.Equals(part, component, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsSameOrParent(string parent, string child)
    {
        string normalizedParent = Path.GetFullPath(parent).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string normalizedChild = Path.GetFullPath(child).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return normalizedChild.Equals(normalizedParent, StringComparison.OrdinalIgnoreCase) ||
            normalizedChild.StartsWith(normalizedParent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private void RefreshExplorerWindowWatchRoots()
    {
        foreach (string folder in EnumerateOpenExplorerFolderPaths())
        {
            AddWatcherRoot(folder);
        }
    }

    private static IEnumerable<string> EnumerateOpenExplorerFolderPaths()
    {
        Type? shellType = Type.GetTypeFromProgID("Shell.Application");
        if (shellType is null)
        {
            yield break;
        }

        dynamic? shell = null;
        try
        {
            shell = Activator.CreateInstance(shellType);
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            Trace($"native shell folders unavailable {ex.GetType().Name}: {ex.Message}");
            yield break;
        }

        if (shell is null)
        {
            yield break;
        }

        foreach (dynamic window in shell.Windows())
        {
            string? path = null;
            try
            {
                path = Convert.ToString(window.Document.Folder.Self.Path);
            }
            catch (Exception ex) when (ex is COMException or RuntimeBinderException or MissingMemberException or InvalidCastException or InvalidOperationException)
            {
                Trace($"native shell folder skipped {ex.GetType().Name}: {ex.Message}");
            }

            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                continue;
            }

            if (Directory.Exists(fullPath))
            {
                yield return fullPath;
            }
        }
    }

    private static string? TryGetFocusedExplorerFolderPath()
    {
        IntPtr focusedExplorer = ExplorerCtrlZBridge.GetFocusedExplorerRootWindow();
        if (focusedExplorer == IntPtr.Zero)
        {
            return null;
        }

        Type? shellType = Type.GetTypeFromProgID("Shell.Application");
        if (shellType is null)
        {
            return null;
        }

        try
        {
            dynamic shell = Activator.CreateInstance(shellType)!;
            foreach (dynamic window in shell.Windows())
            {
                try
                {
                    IntPtr shellWindow = new(Convert.ToInt64(window.HWND));
                    if (shellWindow != focusedExplorer)
                    {
                        continue;
                    }

                    string? path = Convert.ToString(window.Document.Folder.Self.Path);
                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    }
                }
                catch (Exception ex) when (ex is COMException or RuntimeBinderException or InvalidCastException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
                {
                }
            }
        }
        catch (Exception ex) when (ex is COMException or RuntimeBinderException or InvalidCastException or InvalidOperationException)
        {
            Trace($"native focused shell folder unavailable {ex.GetType().Name}: {ex.Message}");
        }

        return null;
    }

    private static IEnumerable<string> GetInitialWatchRoots()
    {
        yield break;
    }

    private static void Trace(string message)
    {
        string? tracePath = Environment.GetEnvironmentVariable(TracePathEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(tracePath))
        {
            return;
        }

        try
        {
            if (message.Length > MaxTraceMessageLength)
            {
                message = message[..MaxTraceMessageLength] + "...<truncated>";
            }

            File.AppendAllText(tracePath, $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
        }
    }

    private static bool IsRecoverableWatcherException(Exception ex)
    {
        return ex is IOException or UnauthorizedAccessException or InvalidOperationException or ExternalException or ArgumentException or NotSupportedException or MissingMemberException;
    }

    private sealed record ClipboardSnapshot(string[] Paths, bool Move, DateTimeOffset CapturedAtUtc)
    {
        public static ClipboardSnapshot Empty { get; } = new([], false, DateTimeOffset.MinValue);
    }

    private sealed class ClipboardNotificationWindow : System.Windows.Forms.NativeWindow, IDisposable
    {
        private readonly ExplorerNativeOperationWatcher _owner;
        private bool _registered;

        public ClipboardNotificationWindow(ExplorerNativeOperationWatcher owner)
        {
            _owner = owner;
            CreateHandle(new System.Windows.Forms.CreateParams());
            _registered = AddClipboardFormatListener(Handle);
            Trace(_registered ? "native clipboard listener registered" : "native clipboard listener unavailable");
        }

        public void Dispose()
        {
            if (_registered)
            {
                RemoveClipboardFormatListener(Handle);
                _registered = false;
            }

            DestroyHandle();
        }

        protected override void WndProc(ref System.Windows.Forms.Message message)
        {
            if (message.Msg == WmClipboardUpdate)
            {
                _owner.OnClipboardChanged();
            }

            base.WndProc(ref message);
        }
    }

    private sealed record RecycleBinPayload(string InfoPath, string ResourcePath, string OriginalPath, DateTime InfoLastWriteUtc);

    private sealed record PreOverwriteSnapshot(string SourcePath, string PayloadPath, DateTimeOffset CapturedAtUtc);

    private sealed class PendingClipboardBatch(ClipboardSnapshot snapshot, string destinationParent, DateTimeOffset createdAtUtc)
    {
        public ClipboardSnapshot Snapshot { get; } = snapshot;

        public string DestinationParent { get; } = destinationParent;

        public DateTimeOffset CreatedAtUtc { get; } = createdAtUtc;

        public DateTimeOffset LastUpdatedUtc { get; set; } = createdAtUtc;

        public Dictionary<string, string> Pairs { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class PendingPathPairBatch(string parent, DateTimeOffset createdAtUtc)
    {
        public string Parent { get; } = parent;

        public DateTimeOffset CreatedAtUtc { get; } = createdAtUtc;

        public DateTimeOffset LastUpdatedUtc { get; set; } = createdAtUtc;

        public Dictionary<string, string> Pairs { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class PendingDeleteBatch(string parent, DateTimeOffset createdAtUtc)
    {
        public string Parent { get; } = parent;

        public DateTimeOffset CreatedAtUtc { get; } = createdAtUtc;

        public DateTimeOffset LastUpdatedUtc { get; set; } = createdAtUtc;

        public Dictionary<string, RecycleBinPayload> Deletes { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    private sealed class SelfOperationSuppression(ExplorerNativeOperationWatcher owner) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            owner.EndSelfOperationSuppression();
            _disposed = true;
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
}
