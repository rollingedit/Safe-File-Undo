# Safe File Undo Architecture

Safe File Undo is a native Windows utility with a minimal Explorer command bridge and a managed transaction engine. The shell extension must only collect Explorer selections, write a manifest, signal or launch Safe File Undo, and return quickly.

The transaction engine is the source of truth for exact undo. Native Explorer undo is not inspected, modeled, or predicted.

## Current Managed Components

- `Safe File Undo.Core`: operation types, transaction statuses, undo statuses, exactness state, transaction records, and transition validation.
- `Safe File Undo.Storage`: SQLite bootstrap, schema migration, transaction repository, and transaction step repository.
- `Safe File Undo.FileSystem`: path classification plus safe delete, move, rename, copy, and replace services.
- `Safe File Undo.Notifications`: notification request and action contracts for operation completion, undo, and transaction detail navigation.
- `Safe File Undo.App`: broker, CLI/status entrypoint, Explorer activation handler, notification route handler, desktop UI launcher, and per-user single-instance mutex/named-pipe forwarding for coordinated `--ui` activations.
- `Safe File Undo.Desktop`: WPF desktop UI fallback for status, operation chooser/preview, history, transaction detail, settings, storage, repair, and tray/status UI.
- `Safe File Undo.ShellExt`: native C++ `IExplorerCommand` bridge that writes selected filesystem paths to a manifest and launches Safe File Undo with `--from-explorer --manifest`.

## Pending Native Components

- Production signing with a trusted certificate or PFX.
- Signed sparse package Explorer validation.
- Trusted-signed Windows Sandbox release validation, only if a certificate is supplied.

The native shell extension builds as a DLL and exports COM entry points. Developer registration scripts, packaged installer fallback scripts, sparse package generation, and release validation scripts are present. The classic registered Shell verb path is covered by live validation. The current ownership layer combines shell-extension folder handoff with the tray owned-input bridge for Explorer keyboard, context-menu, command-bar, drag/drop, inline rename, replace/overwrite, and Ctrl+Z activation paths. Trusted sparse package Explorer validation is optional unless a certificate is supplied.

Desktop notification View and Undo routes are covered through the broker/UI path. The Undo route smoke creates a real transaction, launches the desktop with `safefileundo://undo/<transaction-id>`, runs undo through the desktop broker path, and verifies the transaction reaches `Undo: Undone`.

See `platform.md` for target Windows, .NET, SQLite, C++20, and UI stack constraints.
