# Troubleshooting

This document will cover missing Explorer integration, startup disabled by Windows, storage quota pressure, expired undo data, and Safe File Undo repair behavior.

## Developer Checks

The repository requires .NET SDK `10.0.301` or a compatible .NET 10 feature-band SDK. If `dotnet` cannot resolve the SDK from `global.json`, install .NET 10, add it to `PATH`, or set `SAFEOPS_DOTNET_EXE` to the full path of `dotnet.exe`. The build scripts also check `%LOCALAPPDATA%\Microsoft\dotnet10\dotnet.exe`.

Run the full local gate:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File safeops/tools/build/verify.ps1
```

The full gate builds the managed projects, runs managed tests, builds and checks the native shell extension, packages the self-contained app, validates packaged install/uninstall behavior, checks the native Explorer ownership gate, generates the Windows Sandbox harness, validates checksums, and runs signing-readiness checks.

The native shell extension can be built with Visual Studio Build Tools:

```powershell
& 'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\amd64\MSBuild.exe' safeops/src/SafeOps.ShellExt/SafeOps.ShellExt.vcxproj /p:Configuration=Debug /p:Platform=x64 /m
```

For development registration, use the scripts under `safeops/src/SafeOps.Packaging`. If the context menu is missing after a development build, run:

```powershell
powershell -ExecutionPolicy Bypass -File safeops/src/SafeOps.Packaging/repair-shell-registration.ps1
```

The repair script validates the expected HKCU development registration values and rewrites them when they are missing or mismatched.

The developer package also includes `tools/install-dev.ps1`, `tools/uninstall-dev.ps1`, `tools/register-protocol.ps1`, `tools/unregister-protocol.ps1`, `tools/register-startup.ps1`, and `tools/unregister-startup.ps1`. The full verification gate tests these scripts in a temporary install root and isolated HKCU registry sandbox.

Check the one-shot developer status mode:

```powershell
artifacts/Safe File Undo-win-x64/Safe File Undo.exe --tray
```

Startup registration runs the desktop tray/status UI:

```powershell
artifacts/Safe File Undo-win-x64/Safe File Undo.Desktop.exe --tray-ui
```
