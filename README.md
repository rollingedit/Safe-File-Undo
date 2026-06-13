# SafeOps

SafeOps is a Windows utility for exact, previewable, reversible file operations.

SafeOps does not inspect or replace File Explorer Ctrl+Z. It only guarantees exact undo for operations that SafeOps owns before they run.

## Contract

SafeOps must show the exact undo state before and after each operation.

Every SafeOps operation must be one of:

- Exact undo available.
- Exact undo unavailable, with an exact reason.
- Deliberately run without exact undo.

## Current Developer Status

This repository currently contains the managed foundation:

- Core transaction and undo state contracts.
- SQLite schema, migration bootstrap, transaction storage, and transaction step storage.
- Real filesystem implementations for safe delete, move, rename, copy, and replace.
- Developer CLI commands for SafeOps-owned delete, move, copy, replace, rename, and folder-merge operations.
- Native Explorer command handler and developer shell registration tooling.
- Developer package install/uninstall scripts with per-user Explorer and startup registration.
- Notification request contracts for operation completion, Undo, and View actions.
- WPF desktop UI fallback with status, operation chooser/preview, history, transaction detail, settings, storage, and repair surfaces.
- Documented Windows 11 x64, .NET, SQLite, C++20, and UI platform constraints.
- Tests covering core state, storage, and real temp-directory filesystem operations.
- A developer smoke command for real file-operation execution.

The final signed installer, production signing, rich tray UI, live Explorer validation, asynchronous progress UI, and Windows Sandbox release validation are not complete yet.

## Build and Test

```powershell
dotnet build safeops/SafeOps.sln
dotnet test safeops/SafeOps.sln --no-build
dotnet run --project safeops/src/SafeOps.App/SafeOps.App.csproj --no-build
dotnet run --project safeops/src/SafeOps.App/SafeOps.App.csproj --no-build -- --self-test-cli-operations
dotnet run --project safeops/src/SafeOps.App/SafeOps.App.csproj --no-build -- --self-test-tray-background
dotnet run --project safeops/src/SafeOps.App/SafeOps.App.csproj --no-build -- --self-test-explorer-chooser
dotnet run --project safeops/src/SafeOps.App/SafeOps.App.csproj --no-build -- --self-test-notification-actions
dotnet run --project safeops/src/SafeOps.App/SafeOps.App.csproj --no-build -- --self-test-toast
dotnet run --project safeops/src/SafeOps.App/SafeOps.App.csproj --no-build -- --self-test-application-recovery
dotnet run --project safeops/src/SafeOps.App/SafeOps.App.csproj --no-build -- --self-test-integration-repair
dotnet run --project safeops/src/SafeOps.App/SafeOps.App.csproj --no-build -- --self-test-operation-recovery
dotnet run --project safeops/src/SafeOps.App/SafeOps.App.csproj --no-build -- --self-test-preview
dotnet run --project safeops/src/SafeOps.App/SafeOps.App.csproj --no-build -- --self-test-file-ops
dotnet run --project safeops/src/SafeOps.Desktop/SafeOps.Desktop.csproj --no-build -- --self-test-desktop
```

Developer operation commands:

```powershell
dotnet run --project safeops/src/SafeOps.App/SafeOps.App.csproj -- --preview-delete <path>
dotnet run --project safeops/src/SafeOps.App/SafeOps.App.csproj -- --preview-move <source> <destination>
dotnet run --project safeops/src/SafeOps.App/SafeOps.App.csproj -- --preview-copy <source> <destination>
dotnet run --project safeops/src/SafeOps.App/SafeOps.App.csproj -- --preview-replace <replacement> <destination>
dotnet run --project safeops/src/SafeOps.App/SafeOps.App.csproj -- --preview-rename <path> <new-name>
dotnet run --project safeops/src/SafeOps.App/SafeOps.App.csproj -- --preview-folder-merge <source-directory> <destination-directory>
dotnet run --project safeops/src/SafeOps.App/SafeOps.App.csproj -- --safe-delete <path>
dotnet run --project safeops/src/SafeOps.App/SafeOps.App.csproj -- --safe-move <source> <destination>
dotnet run --project safeops/src/SafeOps.App/SafeOps.App.csproj -- --safe-copy <source> <destination>
dotnet run --project safeops/src/SafeOps.App/SafeOps.App.csproj -- --safe-replace <replacement> <destination>
dotnet run --project safeops/src/SafeOps.App/SafeOps.App.csproj -- --safe-rename <path> <new-name>
dotnet run --project safeops/src/SafeOps.App/SafeOps.App.csproj -- --safe-folder-merge <source-directory> <destination-directory>
dotnet run --project safeops/src/SafeOps.App/SafeOps.App.csproj -- --undo <transaction-id>
dotnet run --project safeops/src/SafeOps.App/SafeOps.App.csproj -- --retention-sweep
```

Preview commands print the exact source, destination, payload path, undo state, and unsupported reason before any operation is executed.
Append `--export <path>` to any preview command to write the same preview text to a file.

`--undo` supports persisted Safe Delete, Safe Move, Safe Copy, Safe Replace, Safe Rename, and Folder Merge transactions.

## Privacy

SafeOps is designed for local operation by default: no telemetry, no account, no cloud uploads of file paths, filenames, logs, or file contents.
