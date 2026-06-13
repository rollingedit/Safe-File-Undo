# Platform and Stack

SafeOps targets Windows 11 x64 first.

Windows 10 22H2 is supported as a compatibility target only when the required Explorer command, .NET, and per-user registry behavior are available. Windows 11 validation remains the release gate.

Managed projects use .NET 9 in this repository. Windows app and notification surfaces target `net9.0-windows10.0.19041.0` for local toast APIs; platform-neutral libraries target `net9.0`. The final release track should stay on the current .NET LTS available to the project when production packaging is finalized.

The planned app UI stack is WinUI 3 with the Windows App SDK stable channel. The current `SafeOps.App` project is a developer console entrypoint until that UI is implemented.

Persistent state uses SQLite with explicit schema migrations in `SafeOps.Storage`.

The Explorer command bridge is native C++20 and x64.

AutoHotkey is not part of the shipping product.
