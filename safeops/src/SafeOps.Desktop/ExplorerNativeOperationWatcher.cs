using System.Collections.Specialized;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using WpfClipboard = System.Windows.Clipboard;

namespace SafeOps.Desktop;

public sealed class ExplorerNativeOperationWatcher : IDisposable
{
    private const string TracePathEnvironmentVariable = "SAFEOPS_OWNED_INPUT_TRACE";
    private readonly SafeOpsWorkspace _workspace;
    private readonly Dispatcher _dispatcher;
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly HashSet<string> _recordedDestinations = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _clipboardTimer;
    private ClipboardSnapshot _clipboardSnapshot = ClipboardSnapshot.Empty;
    private bool _disposed;

    public ExplorerNativeOperationWatcher(SafeOpsWorkspace workspace, Dispatcher dispatcher)
    {
        _workspace = workspace;
        _dispatcher = dispatcher;
        foreach (string root in GetWatchRoots())
        {
            try
            {
                var watcher = new FileSystemWatcher(root)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.Size | NotifyFilters.LastWrite,
                    InternalBufferSize = 64 * 1024,
                    EnableRaisingEvents = true
                };
                watcher.Created += OnCreated;
                watcher.Renamed += OnRenamed;
                watcher.Deleted += OnDeleted;
                _watchers.Add(watcher);
                Trace($"native watcher root={root}");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                Trace($"native watcher root unavailable {root}: {ex.GetType().Name} {ex.Message}");
            }
        }

        _clipboardTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        _clipboardTimer.Tick += (_, _) => RefreshClipboardSnapshot();
        _clipboardTimer.Start();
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
            watcher.Renamed -= OnRenamed;
            watcher.Deleted -= OnDeleted;
            watcher.Dispose();
        }

        _clipboardTimer.Stop();
        _watchers.Clear();
        _disposed = true;
    }

    private void OnCreated(object sender, FileSystemEventArgs args)
    {
        if (_disposed || IsWorkspacePath(args.FullPath))
        {
            return;
        }

        _dispatcher.BeginInvoke(async () =>
        {
            await Task.Delay(250).ConfigureAwait(true);
            TryRecordObservedClipboardOperation(args.FullPath);
        });
    }

    private void OnRenamed(object sender, RenamedEventArgs args)
    {
        if (_disposed || IsWorkspacePath(args.OldFullPath) || IsWorkspacePath(args.FullPath))
        {
            return;
        }

        _dispatcher.BeginInvoke(async () =>
        {
            await Task.Delay(200).ConfigureAwait(true);
            TryRecordObservedRenameOrMove(args.OldFullPath, args.FullPath);
        });
    }

    private void OnDeleted(object sender, FileSystemEventArgs args)
    {
        if (_disposed || IsWorkspacePath(args.FullPath))
        {
            return;
        }

        Trace($"native delete ignored reason=no-predelete-payload path={args.FullPath}");
    }

    private void TryRecordObservedClipboardOperation(string destinationPath)
    {
        try
        {
            if (_disposed ||
                (!File.Exists(destinationPath) && !Directory.Exists(destinationPath)) ||
                IsWorkspacePath(destinationPath) ||
                !_recordedDestinations.Add(Path.GetFullPath(destinationPath)))
            {
                return;
            }

            string? source = FindClipboardSourceForDestination(destinationPath, _clipboardSnapshot);
            if (string.IsNullOrWhiteSpace(source))
            {
                Trace($"native clipboard operation ignored reason=no-clipboard-source destination={destinationPath}");
                return;
            }

            bool sourceStillExists = File.Exists(source) || Directory.Exists(source);
            Guid transactionId;
            if (_clipboardSnapshot.Move && !sourceStillExists)
            {
                transactionId = _workspace.RecordObservedMove(source, destinationPath);
                Trace($"native observed move transaction={transactionId:D} source={source} destination={destinationPath}");
            }
            else
            {
                transactionId = _workspace.RecordObservedCopy(source, destinationPath);
                Trace($"native observed copy transaction={transactionId:D} source={source} destination={destinationPath}");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ExternalException)
        {
            Trace($"native observed clipboard operation unavailable {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void TryRecordObservedRenameOrMove(string oldPath, string newPath)
    {
        try
        {
            if (_disposed ||
                (!File.Exists(newPath) && !Directory.Exists(newPath)) ||
                IsWorkspacePath(oldPath) ||
                IsWorkspacePath(newPath) ||
                !_recordedDestinations.Add(Path.GetFullPath(newPath)))
            {
                return;
            }

            bool sameParent = string.Equals(
                Path.GetDirectoryName(oldPath),
                Path.GetDirectoryName(newPath),
                StringComparison.OrdinalIgnoreCase);
            Guid transactionId = sameParent
                ? _workspace.RecordObservedRename(oldPath, newPath)
                : _workspace.RecordObservedMove(oldPath, newPath);
            Trace(sameParent
                ? $"native observed rename transaction={transactionId:D} old={oldPath} new={newPath}"
                : $"native observed move transaction={transactionId:D} old={oldPath} new={newPath}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ExternalException)
        {
            Trace($"native observed rename/move unavailable {ex.GetType().Name}: {ex.Message}");
        }
    }

    private void RefreshClipboardSnapshot()
    {
        try
        {
            _clipboardSnapshot = ReadClipboardSnapshot();
        }
        catch (Exception ex) when (ex is ExternalException or ThreadStateException or InvalidOperationException)
        {
            Trace($"native clipboard snapshot unavailable {ex.GetType().Name}: {ex.Message}");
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
            .Where(path => File.Exists(path) || Directory.Exists(path))
            .Select(Path.GetFullPath)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (paths.Length == 0)
        {
            return ClipboardSnapshot.Empty;
        }

        return new ClipboardSnapshot(paths, ReadPreferredDropEffectMove());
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

        string destinationName = Path.GetFileName(destinationPath);
        foreach (string source in clipboard.Paths)
        {
            if (string.Equals(source, destinationPath, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Path.GetFileName(source), destinationName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return source;
        }

        return null;
    }

    private bool IsWorkspacePath(string path)
    {
        string fullPath = Path.GetFullPath(path);
        string root = Path.GetFullPath(_workspace.Root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return fullPath.Equals(root, StringComparison.OrdinalIgnoreCase) ||
            fullPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> GetWatchRoots()
    {
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (Environment.SpecialFolder folder in new[]
        {
            Environment.SpecialFolder.DesktopDirectory,
            Environment.SpecialFolder.MyDocuments,
            Environment.SpecialFolder.MyPictures,
            Environment.SpecialFolder.MyMusic,
            Environment.SpecialFolder.MyVideos,
            Environment.SpecialFolder.CommonDesktopDirectory,
            Environment.SpecialFolder.CommonDocuments,
            Environment.SpecialFolder.CommonPictures,
            Environment.SpecialFolder.CommonMusic,
            Environment.SpecialFolder.CommonVideos
        })
        {
            AddRoot(roots, Environment.GetFolderPath(folder));
        }

        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        AddRoot(roots, Path.Combine(userProfile, "Downloads"));

        foreach (string root in roots.OrderBy(root => root, StringComparer.OrdinalIgnoreCase))
        {
            yield return root;
        }
    }

    private static void AddRoot(HashSet<string> roots, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        try
        {
            string fullPath = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (Directory.Exists(fullPath))
            {
                roots.Add(fullPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
        }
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
            File.AppendAllText(tracePath, $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
        }
    }

    private sealed record ClipboardSnapshot(string[] Paths, bool Move)
    {
        public static ClipboardSnapshot Empty { get; } = new([], false);
    }
}
