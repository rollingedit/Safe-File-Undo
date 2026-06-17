# Safe File Undo

Safe File Undo adds a confirmation step to destructive File Explorer undo actions. Keep using Explorer normally. When `Ctrl+Z` would change files, Safe File Undo shows what is about to happen and lets you approve or reject it.

File Explorer has a powerful native undo stack, but it is easy to trigger accidentally. A single `Ctrl+Z` can remove copied files, move folders back across locations, undo a rename, or restore deleted items without showing a clear "this is what will happen" checkpoint first.

Safe File Undo exists for that moment.

It watches normal File Explorer file operations in the background, remembers the exact operation, and owns Explorer filesystem `Ctrl+Z` / `Ctrl+Shift+Z` with a compact confirmation prompt:

```text
Safe File Undo Ctrl+Z

Undo move?
Action  Move back
Item    Project Folder
From    ...\Archive
To      ...\Desktop

[Reject] [Approve]
```

Normal copy, cut, paste, delete, rename, drag/drop, context menu, command bar, and keyboard workflows stay normal. Safe File Undo does not interrupt them. It only steps in when File Explorer undo or redo would mutate files.

## Contents

- [How To Use](#how-to-use)
- [What It Does](#what-it-does)
- [Why It Exists](#why-it-exists)
- [Supported Explorer Operations](#supported-explorer-operations)
- [How Ctrl+Z Works](#how-ctrlz-works)
- [Safety Model](#safety-model)
- [Validation](#validation)
- [Privacy](#privacy)
- [Requirements](#requirements)
- [Limits](#limits)
- [Development](#development)
- [License](#license)

## How To Use

1. Go to the latest GitHub release.
2. Download `Safe File Undo Setup.exe`.
3. Run the setup.
4. Keep using File Explorer normally.
5. Press `Ctrl+Z` in File Explorer when you want to undo a file operation.
6. Review the Safe File Undo prompt.
7. Choose `Approve` to run the undo or `Reject` to leave files unchanged.

After install, Safe File Undo runs quietly in the background/tray. It does not open a main window when you copy, move, rename, or delete files.

## What It Does

- Shows an `Approve` / `Reject` confirmation before supported Explorer `Ctrl+Z` file changes.
- Shows the operation type, affected item count, key file/folder names, and short source/destination paths.
- Supports single-item and multi-item operations.
- Supports generated copy names such as `file - Copy.txt`, `file - Copy (2).txt`, and `file (1).txt`.
- Supports folder operations, including large folder moves.
- Supports `Ctrl+Shift+Z` redo for Safe File Undo-owned undo actions.
- Runs as a quiet tray/background app after install.
- Keeps normal Explorer workflows uninterrupted.
- Keeps operation details local on your machine.

## Why It Exists

File Explorer undo is useful, but it is not explicit enough for high-value folders.

Common examples:

- You copy a batch of files, then `Ctrl+Z` removes the copied files.
- You cut and paste a folder into another location, then `Ctrl+Z` moves it back.
- You delete several files, then `Ctrl+Z` restores them.
- You rename a batch, then `Ctrl+Z` rolls the names back.

Those are real filesystem mutations. Safe File Undo treats them like operations worth confirming.

The goal is not to replace File Explorer. The goal is to make Explorer's file undo path understandable before it changes anything.

## Supported Explorer Operations

Safe File Undo is designed around normal Windows File Explorer file operations:

- Copy and paste.
- Cut and paste / move.
- Drag/drop move.
- Delete to Recycle Bin.
- Rename.
- Multi-file and multi-folder batches.
- Generated duplicate-copy names.
- Folder copy, move, delete, and rename.
- Safe File Undo-owned redo with `Ctrl+Shift+Z`.

It is intentionally scoped to File Explorer filesystem undo/redo. It does not take over `Ctrl+Z` in editors, browsers, terminals, text fields, dialogs, or other apps.

## How Ctrl+Z Works

Safe File Undo tracks Explorer operations as they happen and stores enough information to describe the next exact undo action.

When you press `Ctrl+Z` in File Explorer:

1. Safe File Undo checks whether File Explorer is the active filesystem window.
2. It looks for the exact tracked undo action.
3. If it has one, it shows the compact confirmation prompt.
4. If you reject, no file changes are made.
5. If you approve, Safe File Undo performs the undo and verifies the expected filesystem result.

The prompt is deliberately small. For large batches, it shows a summary first and lets you expand the affected item list.

## Safety Model

Safe File Undo is built around exactness:

- It should show a prompt only when it knows the exact operation.
- It should not ask users to approve an unknown action.
- It should not report success unless the expected files/folders actually reached the expected state.
- It should not interrupt normal Explorer copy, cut, paste, delete, rename, or drag/drop actions.

For delete and replace-style operations, Safe File Undo uses local controlled restore storage when needed. Storage is bounded and local; it is not uploaded.

## Validation

Safe File Undo is held to a stricter standard than "the shortcut usually works."

The release build is validated against real File Explorer behavior, not only mocked filesystem calls. The test harness installs the packaged app, drives Explorer through normal user paths, verifies the visible Safe File Undo prompt, clicks both `Reject` and `Approve`, and checks the resulting filesystem state.

Validation covers:

- Single-file and multi-file copy, move, delete, rename, and redo flows.
- Folder operations, including large folder moves.
- Drag/drop moves, command-bar actions, context-menu-style Explorer operations, and keyboard workflows.
- Generated duplicate-copy names such as `Copy`, `Copy (2)`, and numbered Explorer variants.
- Repeated stress batches, large sparse files, mixed file sets, and rapid undo/redo cycles.
- Cross-location moves, including separate local drive roots where available.
- Installer repair/reinstall behavior so stale installed files are replaced by the current build.
- Visual prompt confirmation so tests cannot pass only because a background log says they did.

The core release constraint is simple: if Safe File Undo supports an Explorer undo/redo action, it must show the exact operation before changing files, and `Reject` must leave the filesystem unchanged. Silent failure, stale prompts, partial batch undo, and unknown-operation prompts are treated as release blockers.

## Privacy

Safe File Undo is local-only by design.

- No account.
- No telemetry.
- No cloud service.
- No upload of filenames, paths, logs, or file contents.
- Local diagnostic logs do not contain file contents.

## Requirements

- Windows 10 or Windows 11.
- File Explorer.
- Local files and folders on local Windows filesystems such as NTFS/ReFS.

The release installer is self-contained. Normal users should not need to install .NET, an MSIX package, a ZIP bundle, or command-line tools manually.

## Limits

Safe File Undo is for local File Explorer filesystem operations.

Not currently supported:

- Network shares.
- MTP/PTP devices such as many phones and cameras.
- ZIP folders and virtual shell folders.
- Offline cloud placeholders that are not available locally.
- Reparse points, symbolic links, and junctions where link identity would matter.
- Non-Explorer apps that create, move, rename, or delete files.

If Explorer itself has lost its native undo/redo state, Safe File Undo cannot guarantee that a matching Explorer undo action still exists.

## Development

The codebase is a Windows desktop application built with .NET and a small native Windows integration layer.

Developer entry points:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File safeops/tools/build/verify.ps1
```

Package release artifacts are built under `artifacts/`. The consumer-facing release artifact is:

```text
Safe File Undo Setup.exe
```

## License

See [LICENSE](LICENSE).
