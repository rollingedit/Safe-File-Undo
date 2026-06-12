# Installer

The final product must ship as a signed Windows installer or MSIX bundle.

Required installer behavior:

- Register Explorer integration.
- Register startup/status behavior.
- Support clean uninstall.
- Preserve the transaction database during upgrade.
- Avoid replacing binaries during active transactions.

The current repository does not yet include the final installer or signing pipeline.

## Developer Registration

For local development only, after building the shell extension, register the classic per-user Explorer command:

```powershell
powershell -ExecutionPolicy Bypass -File safeops/src/SafeOps.Packaging/dev-register-shell.ps1
```

Unregister it with:

```powershell
powershell -ExecutionPolicy Bypass -File safeops/src/SafeOps.Packaging/dev-unregister-shell.ps1
```

These scripts are not the final shipping installer. They write per-user HKCU registry keys for development.
