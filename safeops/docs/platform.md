# Platform and Stack

Safe File Undo targets Windows 11 x64 first.

Windows 10 22H2 is supported as a compatibility target only when the required Explorer command, .NET, and per-user registry behavior are available. Windows 11 validation remains the release gate.

Managed projects use .NET 10 LTS in this repository. Windows app, desktop, and notification surfaces target `net10.0-windows10.0.19041.0` for Windows UI and local toast APIs; platform-neutral libraries target `net10.0`. The release track is .NET 10 LTS.

The repository pins SDK `10.0.301` in `global.json`. Build scripts resolve that SDK from `PATH`, `%LOCALAPPDATA%\Microsoft\dotnet10\dotnet.exe`, `%LOCALAPPDATA%\Microsoft\dotnet\dotnet.exe`, or `SAFEOPS_DOTNET_EXE`.

The preferred app UI stack is WinUI 3 with the Windows App SDK stable channel when that toolchain is available. This repository currently includes `Safe File Undo.Desktop`, a WPF desktop fallback that builds with the installed Windows desktop SDK, and `Safe File Undo.App`, the broker/CLI entrypoint that can launch it with `--ui`.

Persistent state uses SQLite with explicit schema migrations in `Safe File Undo.Storage`.

The Explorer command bridge is native C++20 and x64.

AutoHotkey is not part of the shipping product.
