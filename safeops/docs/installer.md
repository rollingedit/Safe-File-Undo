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

Repair missing or mismatched development registration values with:

```powershell
powershell -ExecutionPolicy Bypass -File safeops/src/SafeOps.Packaging/repair-shell-registration.ps1
```

These scripts are not the final shipping installer. They write per-user HKCU registry keys for development.

## Developer Package

Create a local development package and SHA256 checksums:

```powershell
powershell -ExecutionPolicy Bypass -File safeops/src/SafeOps.Packaging/package-dev.ps1
```

The package is written under `artifacts/`, which is ignored by Git. This is not signed and is not the final production installer.

The developer package includes the shell registration scripts under `tools/` for local validation and repair of per-user development registration.

Install the developer package locally:

```powershell
powershell -ExecutionPolicy Bypass -File artifacts/SafeOps-win-x64/tools/install-dev.ps1 -PackageRoot artifacts/SafeOps-win-x64
```

Uninstall the developer package:

```powershell
powershell -ExecutionPolicy Bypass -File artifacts/SafeOps-win-x64/tools/uninstall-dev.ps1
```

The developer install flow copies the package to `%LocalAppData%\SafeOps\App` and registers the per-user Explorer command. It is still not a signed production installer.

## Signing Readiness

Check that package artifacts are present and signable:

```powershell
powershell -ExecutionPolicy Bypass -File safeops/tools/signing/sign-artifacts.ps1 -CheckOnly
```

Sign with a certificate thumbprint:

```powershell
powershell -ExecutionPolicy Bypass -File safeops/tools/signing/sign-artifacts.ps1 -CertificateThumbprint <thumbprint>
```

Production release must use real code signing. The check-only mode does not make artifacts shippable.
