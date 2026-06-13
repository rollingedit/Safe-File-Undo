# Installer

The final product must ship as a signed Windows installer or MSIX bundle. Until the MSI/MSIX path is added, the package includes a signed-binary-enforcing per-user installer fallback under `tools/install.ps1`.

Required installer behavior:

- Register Explorer integration.
- Register startup/status behavior.
- Support clean uninstall.
- Preserve the transaction database during upgrade.
- Avoid replacing binaries during active transactions.

The installer fallback checks package contents against `SHA256SUMS.txt`, enforces valid Authenticode signatures by default, blocks upgrades while SafeOps has active transactions, registers Explorer/protocol/startup integration, can register the sparse package identity for Windows 11 File Explorer context menus, creates the Start Menu shortcut, and preserves the transaction database during upgrade and uninstall.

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

Create a local self-contained package and SHA256 checksums:

```powershell
powershell -ExecutionPolicy Bypass -File safeops/src/SafeOps.Packaging/package-dev.ps1
```

The package is written under `artifacts/`, which is ignored by Git. It includes the .NET runtime for clean Windows installs. This is not signed and is not the final production installer.

The developer package includes shell, protocol, and startup registration scripts under `tools/` for local validation and repair of per-user development registration.

Run the optional live Explorer click validation on an interactive desktop:

```powershell
powershell -ExecutionPolicy Bypass -File artifacts/SafeOps-win-x64/tools/test-live-explorer-click.ps1 -PackageRoot artifacts/SafeOps-win-x64
```

Run final release validation after providing a trusted production signing certificate:

```powershell
powershell -ExecutionPolicy Bypass -File safeops/tools/build/validate-release.ps1 -CertificateThumbprint <thumbprint>
```

The release validator rebuilds the package, signs binaries and the sparse package, validates signatures, installs with sparse package registration, runs live Explorer click validation, launches Windows Sandbox validation, and fails if any release proof is missing.

When overriding `-PackageRoot`, use a folder named `SafeOps-<runtime>` so the validator can rebuild the requested runtime package, for example `artifacts/Release/SafeOps-win-x64`.

Install the packaged per-user fallback after signing binaries:

```powershell
powershell -ExecutionPolicy Bypass -File artifacts/SafeOps-win-x64/tools/install.ps1 -PackageRoot artifacts/SafeOps-win-x64
```

Local unsigned validation must pass `-AllowUnsigned`. Sparse package registration requires a signed `SafeOps.Sparse.msix` trusted by Windows and is enabled with `-RegisterSparsePackage`:

```powershell
powershell -ExecutionPolicy Bypass -File artifacts/SafeOps-win-x64/tools/install.ps1 -PackageRoot artifacts/SafeOps-win-x64 -AllowUnsigned
```

Uninstall the packaged per-user fallback:

```powershell
powershell -ExecutionPolicy Bypass -File artifacts/SafeOps-win-x64/tools/uninstall.ps1
```

Install the developer package locally:

```powershell
powershell -ExecutionPolicy Bypass -File artifacts/SafeOps-win-x64/tools/install-dev.ps1 -PackageRoot artifacts/SafeOps-win-x64
```

Uninstall the developer package:

```powershell
powershell -ExecutionPolicy Bypass -File artifacts/SafeOps-win-x64/tools/uninstall-dev.ps1
```

The developer install flow copies the package to `%LocalAppData%\SafeOps\App`, registers the per-user Explorer command, registers the `safeops://` protocol for notification actions, and writes a per-user startup entry that runs `SafeOps.exe --ui --tray-ui`. It is still not a signed production installer.

Skip developer startup registration during local install:

```powershell
powershell -ExecutionPolicy Bypass -File artifacts/SafeOps-win-x64/tools/install-dev.ps1 -PackageRoot artifacts/SafeOps-win-x64 -NoStartup
```

Register or remove the developer startup entry directly:

```powershell
powershell -ExecutionPolicy Bypass -File artifacts/SafeOps-win-x64/tools/register-startup.ps1 -SafeOpsExe artifacts/SafeOps-win-x64/SafeOps.exe
powershell -ExecutionPolicy Bypass -File artifacts/SafeOps-win-x64/tools/unregister-startup.ps1
```

## Signing Readiness

Check that package artifacts are present and signable:

```powershell
powershell -ExecutionPolicy Bypass -File safeops/tools/signing/sign-artifacts.ps1 -CheckOnly
```

Validate package and symbols checksums:

```powershell
powershell -ExecutionPolicy Bypass -File safeops/tools/signing/test-package-checksums.ps1 -PackageRoot artifacts/SafeOps-win-x64
```

Run a local-only signing proof with a temporary self-signed certificate:

```powershell
powershell -ExecutionPolicy Bypass -File safeops/tools/signing/test-local-signing.ps1
```

This creates ignored scratch artifacts under `artifacts/LocalSignedProbe`, signs them without timestamping, validates signatures and checksums, and removes the temporary certificate from the current user stores. It proves the signing mechanics only; production release still requires a trusted code-signing certificate.

Sign with a certificate thumbprint:

```powershell
powershell -ExecutionPolicy Bypass -File safeops/tools/signing/sign-artifacts.ps1 -CertificateThumbprint <thumbprint>
```

Sign with a PFX file:

```powershell
$env:SAFEOPS_SIGNING_CERT_PASSWORD = "<password>"
powershell -ExecutionPolicy Bypass -File safeops/tools/signing/sign-artifacts.ps1 -CertificatePath <path-to-pfx>
```

After signing, the script marks `PACKAGE_MANIFEST.json` as signed and regenerates `artifacts/SHA256SUMS.txt` against the signed files. Production release must use real code signing. The check-only mode does not make artifacts shippable. Final release validation runs checksum validation after signing.

## Windows Sandbox Verification

Generate a Windows Sandbox harness for a clean install/run/uninstall pass:

```powershell
powershell -ExecutionPolicy Bypass -File safeops/src/SafeOps.Packaging/test-windows-sandbox.ps1 -PackageRoot artifacts/SafeOps-win-x64 -AllowUnsigned
```

Launch the generated Sandbox run when release validation is ready:

```powershell
powershell -ExecutionPolicy Bypass -File safeops/src/SafeOps.Packaging/test-windows-sandbox.ps1 -PackageRoot artifacts/SafeOps-win-x64 -AllowUnsigned -Launch
```

The Sandbox run uses the packaged installer fallback with `-AllowUnsigned` for local validation and writes its result to `artifacts/Sandbox/sandbox-result.txt`.

Close any existing Windows Sandbox session before launching the harness. The script refuses to launch into an already-running Sandbox by default so the result log cannot be confused with another run.

Final release validation runs the Sandbox harness without `-AllowUnsigned` and with `-RegisterSparsePackage`, so the clean-machine run exercises the signed installer path and the Windows 11 sparse package registration path.
