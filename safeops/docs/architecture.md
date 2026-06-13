# SafeOps Architecture

SafeOps is planned as a native Windows utility with a minimal Explorer command bridge and a managed transaction engine. The shell extension must only collect Explorer selections, write a manifest, signal or launch SafeOps, and return quickly.

The transaction engine is the source of truth for exact undo. Native Explorer undo is not inspected, modeled, or predicted.

## Current Managed Components

- `SafeOps.Core`: operation types, transaction statuses, undo statuses, exactness state, transaction records, and transition validation.
- `SafeOps.Storage`: SQLite bootstrap, schema migration, transaction repository, and transaction step repository.
- `SafeOps.FileSystem`: path classification plus safe delete, move, rename, copy, and replace services.
- `SafeOps.Notifications`: notification request and action contracts for operation completion, undo, and transaction detail navigation.
- `SafeOps.App`: broker, CLI/status entrypoint, Explorer activation handler, notification route handler, and desktop UI launcher.
- `SafeOps.Desktop`: WPF desktop UI fallback for status, operation chooser/preview, history, transaction detail, settings, storage, and repair.
- `SafeOps.ShellExt`: native C++ `IExplorerCommand` bridge that writes selected filesystem paths to a manifest and launches SafeOps with `--from-explorer --manifest`.

## Pending Native Components

- Asynchronous progress UI.
- Rich tray/status process.
- Final installer/signing.
- Live Explorer validation.
- Windows Sandbox release validation.

The native shell extension currently builds as a DLL and exports COM entry points. Developer registration and package scripts are present; final signed installer registration and live Explorer validation remain open.

See `platform.md` for target Windows, .NET, SQLite, C++20, and UI stack constraints.
