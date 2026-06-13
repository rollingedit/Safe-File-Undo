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

throw @"
Native Explorer operation ownership is not implemented.

This gate must pass before SafeOps is release-ready:
- ordinary Explorer copy creates an exact SafeOps transaction
- ordinary Explorer move creates an exact SafeOps transaction
- ordinary Explorer rename creates an exact SafeOps transaction
- ordinary Explorer delete creates an exact SafeOps transaction
- ordinary Explorer replace or overwrite creates an exact SafeOps transaction
- Explorer-focused Ctrl+Z then shows the exact SafeOps action and affected file/folder names

Seeded SafeOps transactions and self-test Ctrl+Z prompts do not satisfy this gate.
The current directory copy-hook scaffold also does not satisfy this gate while it returns pass-through.
"@
