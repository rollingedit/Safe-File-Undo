# Platform and Stack

SafeOps targets Windows 11 x64 first.

Windows 10 22H2 is supported as a compatibility target only when the required Explorer command, .NET, and per-user registry behavior are available. Windows 11 validation remains the release gate.

Managed projects use .NET 10 LTS in this repository. Windows app, desktop, and notification surfaces target `net10.0-windows10.0.19041.0` for Windows UI and local toast APIs; platform-neutral libraries target `net10.0`. The release track is .NET 10 LTS.

The preferred app UI stack is WinUI 3 with the Windows App SDK stable channel when that toolchain is available. This repository currently includes `SafeOps.Desktop`, a WPF desktop fallback that builds with the installed Windows desktop SDK, and `SafeOps.App`, the broker/CLI entrypoint that can launch it with `--ui`.

Persistent state uses SQLite with explicit schema migrations in `SafeOps.Storage`.

The Explorer command bridge is native C++20 and x64.

AutoHotkey is not part of the shipping product.
