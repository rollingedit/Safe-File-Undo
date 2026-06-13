# SafeOps

SafeOps is a Windows utility for exact, previewable, reversible file operations.

SafeOps owns the undo stack for operations run through SafeOps. When File Explorer is focused and SafeOps has an owned undo available, Ctrl+Z surfaces that SafeOps undo with exact transaction details before it runs. SafeOps does not inspect Explorer's private native undo stack.

Current release status: blocked. The existing Ctrl+Z bridge only covers transactions already created by SafeOps. It does not yet own ordinary File Explorer copy, move, rename, delete, or replace operations started by keyboard, mouse, drag/drop, context menu, ribbon/menu, or inline rename. A build is not ready for user audit until those normal Explorer operations create exact SafeOps transactions and the live ownership gate passes.

## Contract

SafeOps must show the exact undo state before and after each operation.

Every SafeOps operation must be one of:

- Exact undo available.
- Exact undo unavailable, with an exact reason.
- Deliberately run without exact undo.

## Current Developer Status

This repository currently contains the SafeOps developer build:

- Core transaction and undo state contracts.
- SQLite schema, migration bootstrap, transaction storage, and transaction step storage.
- Real filesystem implementations for safe delete, move, rename, copy, replace, and folder merge.
- Developer CLI commands for SafeOps-owned delete, move, copy, replace, rename, and folder-merge operations.
- Native Explorer command handler, sparse package manifest generation, and developer shell registration tooling.
- Shell copy-hook handoff for directory operations with a SafeOps-owned folder operation smoke. File-level normal Explorer ownership is still blocked.
- Release-named per-user installer fallback plus developer install/uninstall scripts with Explorer, protocol, startup, and shortcut registration.
- Per-user broker mutex and named-pipe forwarding for coordinated `SafeOps.exe --ui` activations.
- Notification request contracts, Windows toast delivery, and Undo/View activation routing.
- WPF desktop UI fallback with status, operation chooser/preview, history, transaction detail, settings, storage, repair, and tray/status surfaces.
- Explorer-focused Ctrl+Z bridge for the SafeOps-owned undo stack, with native Ctrl+Z pass-through when SafeOps has no owned undo to show or File Explorer is not the focused filesystem context.
- A failing native Explorer operation ownership gate that blocks release validation until ordinary Explorer copy, move, rename, delete, and replace operations are owned by SafeOps.
- Windows application restart/recovery registration and operation recovery handling for interrupted journaled work.
- Release installer upgrade/uninstall validation for preserving transaction data by default and removing it only when explicitly requested.
- Documented Windows 11 x64, .NET, SQLite, C++20, and UI platform constraints.
- Tests covering core state, storage, notifications, recovery, UI smoke and layout paths, package install/uninstall, and real temp-directory filesystem operations.
- Full verification gate at `safeops/tools/build/verify.ps1`.
- Local release validation gate at `safeops/tools/build/validate-local-release.ps1` for the no-paid-signing distribution path.

The trusted-signing release gate is optional unless a certificate is supplied. The no-paid-signing release path uses the packaged per-user installer with `-AllowUnsigned`, SHA256 checksum validation, local self-signed signing proof, live classic Shell verb validation, and Windows Sandbox install/run/uninstall validation. Release validation currently fails by design until the native Explorer operation ownership gate is implemented.

## Build and Test

Requires .NET SDK `10.0.301` or a compatible .NET 10 feature-band SDK. The build scripts also check `%LOCALAPPDATA%\Microsoft\dotnet10\dotnet.exe` and `SAFEOPS_DOTNET_EXE` when the SDK is not on `PATH`.

```powershell
powershell -ExecutionPolicy Bypass -File safeops/tools/build/dotnet.ps1 build safeops/SafeOps.sln
powershell -ExecutionPolicy Bypass -File safeops/tools/build/dotnet.ps1 test safeops/SafeOps.sln --no-build
powershell -ExecutionPolicy Bypass -File safeops/tools/build/dotnet.ps1 run --project safeops/src/SafeOps.App/SafeOps.App.csproj --no-build
powershell -ExecutionPolicy Bypass -File safeops/tools/build/dotnet.ps1 run --project safeops/src/SafeOps.App/SafeOps.App.csproj --no-build -- --self-test-cli-operations
powershell -ExecutionPolicy Bypass -File safeops/tools/build/dotnet.ps1 run --project safeops/src/SafeOps.App/SafeOps.App.csproj --no-build -- --self-test-tray-background
powershell -ExecutionPolicy Bypass -File safeops/tools/build/dotnet.ps1 run --project safeops/src/SafeOps.App/SafeOps.App.csproj --no-build -- --self-test-explorer-chooser
powershell -ExecutionPolicy Bypass -File safeops/tools/build/dotnet.ps1 run --project safeops/src/SafeOps.App/SafeOps.App.csproj --no-build -- --self-test-notification-actions
powershell -ExecutionPolicy Bypass -File safeops/tools/build/dotnet.ps1 run --project safeops/src/SafeOps.App/SafeOps.App.csproj --no-build -- --self-test-toast
powershell -ExecutionPolicy Bypass -File safeops/tools/build/dotnet.ps1 run --project safeops/src/SafeOps.App/SafeOps.App.csproj --no-build -- --self-test-application-recovery
powershell -ExecutionPolicy Bypass -File safeops/tools/build/dotnet.ps1 run --project safeops/src/SafeOps.App/SafeOps.App.csproj --no-build -- --self-test-integration-repair
powershell -ExecutionPolicy Bypass -File safeops/tools/build/dotnet.ps1 run --project safeops/src/SafeOps.App/SafeOps.App.csproj --no-build -- --self-test-operation-recovery
powershell -ExecutionPolicy Bypass -File safeops/tools/build/dotnet.ps1 run --project safeops/src/SafeOps.App/SafeOps.App.csproj --no-build -- --self-test-preview
powershell -ExecutionPolicy Bypass -File safeops/tools/build/dotnet.ps1 run --project safeops/src/SafeOps.App/SafeOps.App.csproj --no-build -- --self-test-file-ops
powershell -ExecutionPolicy Bypass -File safeops/tools/build/dotnet.ps1 run --project safeops/src/SafeOps.Desktop/SafeOps.Desktop.csproj --no-build -- --self-test-desktop
powershell -ExecutionPolicy Bypass -File safeops/tools/build/dotnet.ps1 run --project safeops/src/SafeOps.Desktop/SafeOps.Desktop.csproj --no-build -- --self-test-desktop-layout
powershell -ExecutionPolicy Bypass -File safeops/tools/build/dotnet.ps1 run --project safeops/src/SafeOps.Desktop/SafeOps.Desktop.csproj --no-build -- --self-test-explorer-ctrl-z-ui
powershell -ExecutionPolicy Bypass -File safeops/tools/build/dotnet.ps1 run --project safeops/src/SafeOps.App/SafeOps.App.csproj --no-build -- --ui --self-test-notification-undo-ui
```

Developer operation commands:

```powershell
powershell -ExecutionPolicy Bypass -File safeops/tools/build/dotnet.ps1 run --project safeops/src/SafeOps.App/SafeOps.App.csproj -- --preview-delete <path>
powershell -ExecutionPolicy Bypass -File safeops/tools/build/dotnet.ps1 run --project safeops/src/SafeOps.App/SafeOps.App.csproj -- --preview-move <source> <destination>
powershell -ExecutionPolicy Bypass -File safeops/tools/build/dotnet.ps1 run --project safeops/src/SafeOps.App/SafeOps.App.csproj -- --preview-copy <source> <destination>
powershell -ExecutionPolicy Bypass -File safeops/tools/build/dotnet.ps1 run --project safeops/src/SafeOps.App/SafeOps.App.csproj -- --preview-replace <replacement> <destination>
powershell -ExecutionPolicy Bypass -File safeops/tools/build/dotnet.ps1 run --project safeops/src/SafeOps.App/SafeOps.App.csproj -- --preview-rename <path> <new-name>
powershell -ExecutionPolicy Bypass -File safeops/tools/build/dotnet.ps1 run --project safeops/src/SafeOps.App/SafeOps.App.csproj -- --preview-folder-merge <source-directory> <destination-directory>
powershell -ExecutionPolicy Bypass -File safeops/tools/build/dotnet.ps1 run --project safeops/src/SafeOps.App/SafeOps.App.csproj -- --safe-delete <path>
powershell -ExecutionPolicy Bypass -File safeops/tools/build/dotnet.ps1 run --project safeops/src/SafeOps.App/SafeOps.App.csproj -- --safe-move <source> <destination>
powershell -ExecutionPolicy Bypass -File safeops/tools/build/dotnet.ps1 run --project safeops/src/SafeOps.App/SafeOps.App.csproj -- --safe-copy <source> <destination>
powershell -ExecutionPolicy Bypass -File safeops/tools/build/dotnet.ps1 run --project safeops/src/SafeOps.App/SafeOps.App.csproj -- --safe-replace <replacement> <destination>
powershell -ExecutionPolicy Bypass -File safeops/tools/build/dotnet.ps1 run --project safeops/src/SafeOps.App/SafeOps.App.csproj -- --safe-rename <path> <new-name>
powershell -ExecutionPolicy Bypass -File safeops/tools/build/dotnet.ps1 run --project safeops/src/SafeOps.App/SafeOps.App.csproj -- --safe-folder-merge <source-directory> <destination-directory>
powershell -ExecutionPolicy Bypass -File safeops/tools/build/dotnet.ps1 run --project safeops/src/SafeOps.App/SafeOps.App.csproj -- --undo <transaction-id>
powershell -ExecutionPolicy Bypass -File safeops/tools/build/dotnet.ps1 run --project safeops/src/SafeOps.App/SafeOps.App.csproj -- --retention-sweep
```

Preview commands print the exact source, destination, payload path, undo state, and unsupported reason before any operation is executed.
Append `--export <path>` to any preview command to write the same preview text to a file.

`--undo` supports persisted Safe Delete, Safe Move, Safe Copy, Safe Replace, Safe Rename, and Folder Merge transactions.

## Privacy

SafeOps is designed for local operation by default: no telemetry, no account, no cloud uploads of file paths, filenames, logs, or file contents.
