# Troubleshooting

This document will cover missing Explorer integration, startup disabled by Windows, storage quota pressure, expired undo data, and Safe File Undo repair behavior.

## Developer Checks

The repository requires .NET SDK `10.0.301` or a compatible .NET 10 feature-band SDK. If `dotnet` cannot resolve the SDK from `global.json`, install .NET 10, add it to `PATH`, or set `SAFEOPS_DOTNET_EXE` to the full path of `dotnet.exe`. The build scripts also check `%LOCALAPPDATA%\Microsoft\dotnet10\dotnet.exe`.

Run:

```powershell
powershell -ExecutionPolicy Bypass -File safe-file-undo/tools/build/dotnet.ps1 build safe-file-undo/Safe File Undo.sln
powershell -ExecutionPolicy Bypass -File safe-file-undo/tools/build/dotnet.ps1 test safe-file-undo/Safe File Undo.sln --no-build
powershell -ExecutionPolicy Bypass -File safe-file-undo/tools/build/dotnet.ps1 run --project safe-file-undo/src/Safe File Undo.App/Safe File Undo.App.csproj --no-build -- --self-test-cli-operations
powershell -ExecutionPolicy Bypass -File safe-file-undo/tools/build/dotnet.ps1 run --project safe-file-undo/src/Safe File Undo.App/Safe File Undo.App.csproj --no-build -- --self-test-cli-undo-delete
powershell -ExecutionPolicy Bypass -File safe-file-undo/tools/build/dotnet.ps1 run --project safe-file-undo/src/Safe File Undo.App/Safe File Undo.App.csproj --no-build -- --self-test-cli-undo-move-rename
powershell -ExecutionPolicy Bypass -File safe-file-undo/tools/build/dotnet.ps1 run --project safe-file-undo/src/Safe File Undo.App/Safe File Undo.App.csproj --no-build -- --self-test-cli-undo-copy-replace
powershell -ExecutionPolicy Bypass -File safe-file-undo/tools/build/dotnet.ps1 run --project safe-file-undo/src/Safe File Undo.App/Safe File Undo.App.csproj --no-build -- --self-test-cli-undo-folder-merge
powershell -ExecutionPolicy Bypass -File safe-file-undo/tools/build/dotnet.ps1 run --project safe-file-undo/src/Safe File Undo.App/Safe File Undo.App.csproj --no-build -- --self-test-retention-sweep
powershell -ExecutionPolicy Bypass -File safe-file-undo/tools/build/dotnet.ps1 run --project safe-file-undo/src/Safe File Undo.App/Safe File Undo.App.csproj --no-build -- --self-test-launch
powershell -ExecutionPolicy Bypass -File safe-file-undo/tools/build/dotnet.ps1 run --project safe-file-undo/src/Safe File Undo.App/Safe File Undo.App.csproj --no-build -- --self-test-tray
powershell -ExecutionPolicy Bypass -File safe-file-undo/tools/build/dotnet.ps1 run --project safe-file-undo/src/Safe File Undo.App/Safe File Undo.App.csproj --no-build -- --self-test-tray-background
powershell -ExecutionPolicy Bypass -File safe-file-undo/tools/build/dotnet.ps1 run --project safe-file-undo/src/Safe File Undo.App/Safe File Undo.App.csproj --no-build -- --self-test-explorer-chooser
powershell -ExecutionPolicy Bypass -File safe-file-undo/tools/build/dotnet.ps1 run --project safe-file-undo/src/Safe File Undo.App/Safe File Undo.App.csproj --no-build -- --self-test-notification-actions
powershell -ExecutionPolicy Bypass -File safe-file-undo/tools/build/dotnet.ps1 run --project safe-file-undo/src/Safe File Undo.App/Safe File Undo.App.csproj --no-build -- --self-test-toast
powershell -ExecutionPolicy Bypass -File safe-file-undo/tools/build/dotnet.ps1 run --project safe-file-undo/src/Safe File Undo.App/Safe File Undo.App.csproj --no-build -- --self-test-application-restart
powershell -ExecutionPolicy Bypass -File safe-file-undo/tools/build/dotnet.ps1 run --project safe-file-undo/src/Safe File Undo.App/Safe File Undo.App.csproj --no-build -- --self-test-application-recovery
powershell -ExecutionPolicy Bypass -File safe-file-undo/tools/build/dotnet.ps1 run --project safe-file-undo/src/Safe File Undo.App/Safe File Undo.App.csproj --no-build -- --self-test-integration-repair
powershell -ExecutionPolicy Bypass -File safe-file-undo/tools/build/dotnet.ps1 run --project safe-file-undo/src/Safe File Undo.App/Safe File Undo.App.csproj --no-build -- --self-test-operation-recovery
powershell -ExecutionPolicy Bypass -File safe-file-undo/tools/build/dotnet.ps1 run --project safe-file-undo/src/Safe File Undo.App/Safe File Undo.App.csproj --no-build -- --self-test-preview
powershell -ExecutionPolicy Bypass -File safe-file-undo/tools/build/dotnet.ps1 run --project safe-file-undo/src/Safe File Undo.App/Safe File Undo.App.csproj --no-build -- --self-test-file-ops
powershell -ExecutionPolicy Bypass -File safe-file-undo/tools/build/dotnet.ps1 run --project safe-file-undo/src/Safe File Undo.Desktop/Safe File Undo.Desktop.csproj --no-build -- --self-test-desktop-layout
powershell -ExecutionPolicy Bypass -File safe-file-undo/tools/build/dotnet.ps1 run --project safe-file-undo/src/Safe File Undo.App/Safe File Undo.App.csproj --no-build -- --ui --self-test-notification-undo-ui
powershell -ExecutionPolicy Bypass -File safe-file-undo/tools/build/dotnet.ps1 run --project safe-file-undo/src/Safe File Undo.App/Safe File Undo.App.csproj --no-build -- --health
```

The smoke command creates a temporary directory and performs safe delete, move, rename, copy, and replace, then undoes each operation.

The retention sweep smoke command verifies due payloads are expired, physical payload files are purged, and transaction history remains queryable.

The Explorer chooser smoke command verifies selected paths are classified, supported actions are listed, unsupported selections include a reason, and no action is selected by default.

The toast smoke command creates or updates the Safe File Undo Start Menu shortcut with its AppUserModelID and submits a Windows local toast with protocol actions.

The preview smoke command checks exact source, destination, payload, undo-state, and unsupported-reason output for developer preview commands.
Preview commands also accept `--export <path>` to write the displayed preview text to a file.

The application recovery smoke command verifies Windows recovery callback registration and cleanup for the current process.

The integration repair smoke command verifies shell, protocol, and startup registration repair against isolated current-user registry keys.

The operation recovery smoke command simulates interrupted Safe File Undo operation execution and undo states, then verifies status mode recovers them.

The desktop layout smoke command opens the real WPF window off-screen, forces layout, verifies every expected tab, checks core status/storage content, and requires automation names on the primary controls.

The notification Undo UI smoke creates a real Safe File Undo transaction, opens the desktop through the broker with a `safefileundo://undo/<transaction-id>` route, verifies undo removes the copied destination, and verifies transaction detail reports `Undo: Undone`.

The native shell extension can be built with Visual Studio Build Tools:

```powershell
& 'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\amd64\MSBuild.exe' safe-file-undo/src/Safe File Undo.ShellExt/Safe File Undo.ShellExt.vcxproj /p:Configuration=Debug /p:Platform=x64 /m
```

For development registration, use the scripts under `safe-file-undo/src/Safe File Undo.Packaging`. If the context menu is missing after a development build, run:

```powershell
powershell -ExecutionPolicy Bypass -File safe-file-undo/src/Safe File Undo.Packaging/repair-shell-registration.ps1
```

The repair script validates the expected HKCU development registration values and rewrites them when they are missing or mismatched.

The developer package also includes `tools/install-dev.ps1`, `tools/uninstall-dev.ps1`, `tools/register-protocol.ps1`, `tools/unregister-protocol.ps1`, `tools/register-startup.ps1`, and `tools/unregister-startup.ps1`. The full verification gate tests these scripts in a temporary install root and isolated HKCU registry sandbox.

Check the one-shot developer status mode:

```powershell
artifacts/Safe File Undo-win-x64/Safe File Undo.exe --tray
```

Startup registration runs the desktop tray/status UI:

```powershell
artifacts/Safe File Undo-win-x64/Safe File Undo.exe --ui --tray-ui
```
