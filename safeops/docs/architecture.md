# SafeOps Architecture

SafeOps is planned as a native Windows utility with a minimal Explorer command bridge and a managed transaction engine. The shell extension must only collect Explorer selections, write a manifest, signal or launch SafeOps, and return quickly.

The transaction engine is the source of truth for exact undo. Native Explorer undo is not inspected or inferred.

## Current Managed Components

- `SafeOps.Core`: operation types, transaction statuses, undo statuses, exactness state, transaction records, and transition validation.
- `SafeOps.Storage`: SQLite bootstrap, schema migration, transaction repository, and transaction step repository.
- `SafeOps.FileSystem`: path classification plus safe delete, move, rename, copy, and replace services.
- `SafeOps.App`: developer console entrypoint and smoke command.

## Pending Native Components

- WinUI 3 app shell.
- C++ `IExplorerCommand` shell extension.
- Notifications.
- Startup/status process.
- Installer/package/signing.
- Repair and uninstall flows.
