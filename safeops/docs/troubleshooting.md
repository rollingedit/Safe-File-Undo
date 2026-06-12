# Troubleshooting

This document will cover missing Explorer integration, startup disabled by Windows, storage quota pressure, expired undo data, and SafeOps repair behavior.

## Developer Checks

Run:

```powershell
dotnet build safeops/SafeOps.sln
dotnet test safeops/SafeOps.sln --no-build
dotnet run --project safeops/src/SafeOps.App/SafeOps.App.csproj --no-build -- --self-test-file-ops
dotnet run --project safeops/src/SafeOps.App/SafeOps.App.csproj --no-build -- --health
```

The smoke command creates a temporary directory and performs safe delete, move, rename, copy, and replace, then undoes each operation.

The native shell extension can be built with Visual Studio Build Tools:

```powershell
& 'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\amd64\MSBuild.exe' safeops/src/SafeOps.ShellExt/SafeOps.ShellExt.vcxproj /p:Configuration=Debug /p:Platform=x64 /m
```

For development registration, use the scripts under `safeops/src/SafeOps.Packaging`.
