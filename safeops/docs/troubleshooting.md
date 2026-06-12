# Troubleshooting

This document will cover missing Explorer integration, startup disabled by Windows, storage quota pressure, expired undo data, and SafeOps repair behavior.

## Developer Checks

Run:

```powershell
dotnet build safeops/SafeOps.sln
dotnet test safeops/SafeOps.sln --no-build
dotnet run --project safeops/src/SafeOps.App/SafeOps.App.csproj --no-build -- --self-test-file-ops
```

The smoke command creates a temporary directory and performs safe delete, move, rename, copy, and replace, then undoes each operation.
