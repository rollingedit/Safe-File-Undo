[CmdletBinding()]
param(
    [string]$PackageRoot = "artifacts\SafeOps-win-x64"
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..\..")
$resolvedPackageRoot = if ([System.IO.Path]::IsPathRooted($PackageRoot)) {
    Resolve-Path $PackageRoot
}
else {
    Resolve-Path (Join-Path $repoRoot $PackageRoot)
}

$safeOpsExe = Join-Path $resolvedPackageRoot "SafeOps.exe"
if (-not (Test-Path -LiteralPath $safeOpsExe)) {
    throw "SafeOps.exe was not found: $safeOpsExe"
}

& $safeOpsExe --self-test-owned-explorer-operation
if ($LASTEXITCODE -ne 0) {
    throw "SafeOps owned Explorer folder-operation smoke failed with exit code $LASTEXITCODE."
}

throw @"
Native Explorer operation ownership is not implemented.

Implemented subpath:
- Shell copy-hook handoff can run SafeOps-owned folder copy/move/rename/delete from an operation manifest.
- Tray/status keyboard bridge owns-or-blocks Explorer-focused Ctrl+C copy, Ctrl+X cut, Ctrl+V paste, Delete, and F2 rename before native Explorer execution when it can resolve exact context.
- Tray/status mouse bridge owns-or-blocks recognized Explorer context-menu/command-button Copy, Cut, Paste, Delete, and Rename commands.
- Tray/status mouse bridge owns-or-blocks Explorer drag/drop from an exact selected source set.
- Tray/status inline rename guard owns-or-blocks Explorer inline rename commit when the original path and edited name can be resolved.

This gate still must pass before SafeOps is release-ready:
- ordinary Explorer file copy creates an exact SafeOps transaction
- ordinary Explorer file move creates an exact SafeOps transaction
- ordinary Explorer file rename creates an exact SafeOps transaction
- ordinary Explorer file delete creates an exact SafeOps transaction
- ordinary Explorer replace or overwrite creates an exact SafeOps transaction
- live ordinary Explorer mouse drag/drop, context-menu, ribbon/menu, and inline rename paths prove they are owned or blocked before Explorer mutates files
- live Explorer folder operations prove the copy-hook cancel-and-handoff path
- Explorer-focused Ctrl+Z then shows the exact SafeOps action and affected file/folder names

Seeded SafeOps transactions and self-test Ctrl+Z prompts do not satisfy this gate.
"@
