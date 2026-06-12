# SafeOps Architecture

SafeOps is planned as a native Windows utility with a minimal Explorer command bridge and a managed transaction engine. The shell extension must only collect Explorer selections, write a manifest, signal or launch SafeOps, and return quickly.

The transaction engine is the source of truth for exact undo. Native Explorer undo is not inspected, modeled, or predicted.

## Current Managed Components

- `SafeOps.Core`: operation types, transaction statuses, undo statuses, exactness state, transaction records, and transition validation.
- `SafeOps.Storage`: SQLite bootstrap, schema migration, transaction repository, and transaction step repository.
- `SafeOps.FileSystem`: path classification plus safe delete, move, rename, copy, and replace services.
- `SafeOps.Notifications`: notification request and action contracts for operation completion, undo, and transaction detail navigation.
- `SafeOps.App`: developer console entrypoint and smoke command.
- `SafeOps.ShellExt`: native C++ `IExplorerCommand` bridge that writes selected filesystem paths to a manifest and launches SafeOps with `--from-explorer --manifest`.

## Pending Native Components

- WinUI 3 app shell.
- Windows toast delivery.
- Startup/status process.
- Installer/package/signing.
- Repair and uninstall flows.

The native shell extension currently builds as a DLL and exports COM entry points, but final Explorer registration and packaged installer integration are not complete.

See `platform.md` for target Windows, .NET, SQLite, C++20, and planned WinUI constraints.
