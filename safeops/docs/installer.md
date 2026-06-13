# Installer

SafeOps ships from this repository as `SafeOpsSetup.exe` for a one-file local install. The setup executable embeds the self-contained Windows package and runs the per-user installer fallback under `tools/install.ps1`. The installer enforces Authenticode signatures by default for the script path and accepts `-AllowUnsigned` for the no-paid-signing distribution path.

Required installer behavior:

- Register Explorer integration.
- Register startup/status behavior.
- Support clean uninstall.
- Preserve the transaction database during upgrade.
- Avoid replacing binaries during active transactions.

The installer fallback checks package contents against `SHA256SUMS.txt`, enforces valid Authenticode signatures by default, blocks upgrades while SafeOps has active transactions, registers Explorer/protocol/startup integration, can register the sparse package identity for Windows 11 File Explorer context menus, creates the Start Menu shortcut, and preserves transaction data and payload data during upgrade and default uninstall. Data removal requires the explicit `-RemoveData` uninstall option.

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

The package is written under `artifacts/`, which is ignored by Git. It includes the .NET runtime for clean Windows installs.

Create a local release ZIP for the no-paid-signing path:

```powershell
powershell -ExecutionPolicy Bypass -File safeops/src/SafeOps.Packaging/package-release.ps1
```

The release script also writes `artifacts/SafeOpsSetup.exe`. That is the one-file installer users should run for the local no-paid-signing path.

Validate the local release ZIP contents and checksum:

```powershell
powershell -ExecutionPolicy Bypass -File safeops/src/SafeOps.Packaging/test-release-bundle.ps1
```

The release bundle validator extracts the ZIP, installs from the extracted package into temporary roots, runs the installed launch, single-instance, desktop layout, notification Undo UI, and Explorer Ctrl+Z owned-stack smokes, uninstalls, and verifies cleanup. Those smokes do not prove ownership of ordinary Explorer operations.

The developer package includes shell, protocol, and startup registration scripts under `tools/` for local validation and repair of per-user development registration.

Run the optional live Explorer click validation on an interactive desktop:

```powershell
powershell -ExecutionPolicy Bypass -File artifacts/SafeOps-win-x64/tools/test-live-explorer-click.ps1 -PackageRoot artifacts/SafeOps-win-x64
```

Run local release validation for the no-paid-signing distribution path:

```powershell
powershell -ExecutionPolicy Bypass -File safeops/tools/build/validate-local-release.ps1
```

The local release validator rebuilds the package, validates the release ZIP including installed desktop layout and notification Undo UI smokes, validates checksums, checks signing readiness, runs the local self-signed signing proof, validates live classic Shell verb activation, runs the native Explorer operation ownership gate, and launches Windows Sandbox install/run/uninstall validation with `-AllowUnsigned`. The ownership gate currently fails until ordinary Explorer copy, move, rename, delete, and replace operations create exact SafeOps transactions.

Run trusted-signing release validation only when a certificate is supplied:

```powershell
powershell -ExecutionPolicy Bypass -File safeops/tools/build/validate-release.ps1 -CertificateThumbprint <thumbprint>
```

The trusted-signing release validator rebuilds the package, signs binaries and the sparse package, validates signatures, installs with sparse package registration, runs live Explorer click validation, runs the native Explorer operation ownership gate, launches Windows Sandbox validation, and fails if any release proof is missing.

When overriding `-PackageRoot`, use a folder named `SafeOps-<runtime>` so the validator can rebuild the requested runtime package, for example `artifacts/Release/SafeOps-win-x64`.

Install the packaged per-user fallback after signing binaries:

```powershell
powershell -ExecutionPolicy Bypass -File artifacts/SafeOps-win-x64/tools/install.ps1 -PackageRoot artifacts/SafeOps-win-x64
```

Install from the one-file setup executable for local unsigned distribution:

```powershell
artifacts\SafeOpsSetup.exe
```

Local unsigned validation must pass `-AllowUnsigned`. Sparse package registration requires a signed `SafeOps.Sparse.msix` trusted by Windows and is enabled with `-RegisterSparsePackage`:

```powershell
powershell -ExecutionPolicy Bypass -File artifacts/SafeOps-win-x64/tools/install.ps1 -PackageRoot artifacts/SafeOps-win-x64 -AllowUnsigned
```

Uninstall the packaged per-user fallback:

```powershell
powershell -ExecutionPolicy Bypass -File artifacts/SafeOps-win-x64/tools/uninstall.ps1
```

Default uninstall removes app binaries and integration but leaves transaction data and payload data under the data root. Remove data only when explicitly intended:

```powershell
powershell -ExecutionPolicy Bypass -File artifacts/SafeOps-win-x64/tools/uninstall.ps1 -RemoveData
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

This creates ignored scratch artifacts under `artifacts/LocalSignedProbe`, signs them without timestamping, validates signatures against the expected temporary signer, validates checksums, and removes the temporary certificate from the current user personal store. It does not import the temporary certificate into Trusted Root.

Sign with a certificate thumbprint:

```powershell
powershell -ExecutionPolicy Bypass -File safeops/tools/signing/sign-artifacts.ps1 -CertificateThumbprint <thumbprint>
```

Sign with a PFX file:

```powershell
$env:SAFEOPS_SIGNING_CERT_PASSWORD = "<password>"
powershell -ExecutionPolicy Bypass -File safeops/tools/signing/sign-artifacts.ps1 -CertificatePath <path-to-pfx>
```

After signing, the script marks `PACKAGE_MANIFEST.json` as signed and regenerates `artifacts/SHA256SUMS.txt` against the signed files. The check-only mode only verifies that package files are present for signing. Trusted-signing release validation runs checksum validation after signing.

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

Trusted-signing release validation runs the Sandbox harness without `-AllowUnsigned` and with `-RegisterSparsePackage`, so the clean-machine run exercises the signed installer path and the Windows 11 sparse package registration path.

## VirtualBox Windows 11 Preflight

Check the isolated VirtualBox validation VM without starting or modifying it:

```powershell
powershell -ExecutionPolicy Bypass -File safeops/src/SafeOps.Packaging/test-virtualbox-vm-readiness.ps1
```

The preflight verifies the `Safe File Undo` VM exists, is powered off, is configured as Windows 11, has EFI firmware, at least 4096 MB memory, at least 2 CPUs, DVD-first boot order, TPM 2.0, does not conflict with other running VMs, and that the local release ZIP plus checksum exist. Pass `-IsoPath <path-to-windows-iso>` when Windows install media is available.

If the VM needs to be corrected before installing Windows 11, run the guarded readiness setup:

```powershell
powershell -ExecutionPolicy Bypass -File safeops/src/SafeOps.Packaging/set-virtualbox-vm-windows11-readiness.ps1
```

The readiness setup requires `Safe File Undo` to be powered off, verifies it is the Windows 11 target VM, sets EFI, memory, CPU count, DVD-first boot order, and TPM 2.0, and reports other running VMs without modifying them.

Download Windows 11 x64 ISO install media from Microsoft's official Windows 11 download page:

```text
https://www.microsoft.com/en-us/software-download/windows11
```

Attach a downloaded ISO to the isolated validation VM without touching other VMs:

```powershell
powershell -ExecutionPolicy Bypass -File safeops/src/SafeOps.Packaging/set-virtualbox-vm-install-media.ps1 -IsoPath <path-to-windows-iso>
```

The install-media script requires `Safe File Undo` to be powered off, verifies it is configured as Windows 11, attaches only the supplied ISO to the target VM's DVD drive, and reports any other running VMs without modifying them.

To let VirtualBox prepare an unattended Windows 11 install and install Guest Additions, create a local password file outside the repository and run:

```powershell
powershell -ExecutionPolicy Bypass -File safeops/src/SafeOps.Packaging/start-virtualbox-vm-windows11-install.ps1 -IsoPath <path-to-windows-iso> -GuestUser safeops -GuestPasswordFile <path-to-password-file> -Start
```

The unattended install script requires `Safe File Undo` to be powered off, verifies it is the Windows 11 target VM, reapplies the guarded Windows 11 readiness settings, uses VirtualBox `unattended install` with Guest Additions enabled, starts only `Safe File Undo` when `-Start` is passed, and reports other running VMs without modifying them. Omit `-Start` or pass `-DryRun` to inspect the generated VirtualBox install plan without starting the VM.

After Windows 11 and VirtualBox Guest Additions are installed in the isolated `Safe File Undo` VM, run the guarded guest release validation with the same password file:

```powershell
powershell -ExecutionPolicy Bypass -File safeops/src/SafeOps.Packaging/test-virtualbox-vm-release.ps1 -GuestUser <windows-user> -GuestPasswordFile <path-to-password-file> -Start -ShutdownAfter
```

The guest release validator starts only the named target VM when `-Start` is passed, copies the local release ZIP and checksum into the guest, installs from the extracted package with `-AllowUnsigned`, runs the installed launch and desktop layout smokes, uninstalls, copies back `artifacts/VirtualBox/safeops-vbox-result.txt`, and leaves other running VMs untouched.
