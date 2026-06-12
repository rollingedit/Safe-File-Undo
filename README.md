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
- Tests covering core state, storage, and real temp-directory filesystem operations.
- A developer smoke command for real file-operation execution.

The native Windows shell extension, WinUI app, installer, signing, startup integration, repair flow, and full crash recovery are not complete yet.

## Build and Test

```powershell
dotnet build safeops/SafeOps.sln
dotnet test safeops/SafeOps.sln --no-build
dotnet run --project safeops/src/SafeOps.App/SafeOps.App.csproj --no-build -- --self-test-file-ops
```

## Privacy

SafeOps is designed for local operation by default: no telemetry, no account, no cloud uploads of file paths, filenames, logs, or file contents.
