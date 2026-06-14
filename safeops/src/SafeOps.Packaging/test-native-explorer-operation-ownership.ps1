[CmdletBinding()]
param(
    [string]$PackageRoot = "artifacts\Safe File Undo-win-x64"
)

$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..\..")
$resolvedPackageRoot = if ([System.IO.Path]::IsPathRooted($PackageRoot)) {
    Resolve-Path $PackageRoot
}
else {
    Resolve-Path (Join-Path $repoRoot $PackageRoot)
}

$safeOpsExe = Join-Path $resolvedPackageRoot "Safe File Undo.exe"
if (-not (Test-Path -LiteralPath $safeOpsExe)) {
    throw "Safe File Undo.exe was not found: $safeOpsExe"
}

& $safeOpsExe --self-test-owned-explorer-operation
if ($LASTEXITCODE -ne 0) {
    throw "Safe File Undo owned Explorer folder-operation smoke failed with exit code $LASTEXITCODE."
}

$liveHarness = Join-Path $PSScriptRoot "test-live-explorer-owned-input.ps1"
if (-not (Test-Path -LiteralPath $liveHarness)) {
    throw "Live Explorer owned-input harness was not found: $liveHarness"
}

$content = Get-Content -Raw -LiteralPath $liveHarness
$requiredProofs = [ordered]@{
    "keyboard copy paste" = "Proving Explorer Ctrl+C then Ctrl+V copy ownership."
    "keyboard overwrite paste" = "Proving Explorer Ctrl+C then Ctrl+V overwrite ownership."
    "context menu copy paste" = "Proving Explorer context-menu Copy then Paste ownership."
    "context menu cut paste" = "Proving Explorer context-menu Cut then Paste ownership."
    "context menu delete" = "Proving Explorer context-menu Delete ownership."
    "context menu rename" = "Proving Explorer context-menu Rename ownership."
    "command bar copy paste" = "Proving Explorer command-bar Copy then Paste ownership."
    "command bar cut paste" = "Proving Explorer command-bar Cut then Paste ownership."
    "command bar delete" = "Proving Explorer command-bar Delete ownership."
    "command bar rename" = "Proving Explorer command-bar Rename ownership."
    "drag drop" = "Proving Explorer drag/drop ownership."
    "keyboard cut paste" = "Proving Explorer Ctrl+X then Ctrl+V move ownership."
    "keyboard delete" = "Proving Explorer Delete ownership."
    "keyboard rename" = "Proving Explorer F2 rename ownership."
    "slow click rename" = "Proving Explorer slow-click inline rename ownership."
    "folder copy" = "Proving Explorer folder Copy ownership."
    "folder move" = "Proving Explorer folder Move ownership."
    "folder delete" = "Proving Explorer folder Delete ownership."
    "folder rename" = "Proving Explorer folder F2 rename ownership."
    "early ctrl z copy prompt" = "real Explorer Ctrl+C/Ctrl+V copy"
    "early ctrl z approve" = "Proving Explorer Ctrl+Z Approve after"
    "final ctrl z prompt" = "normal owned Explorer operations"
}

foreach ($proof in $requiredProofs.GetEnumerator()) {
    if ($content.IndexOf($proof.Value, [StringComparison]::Ordinal) -lt 0) {
        throw "Live Explorer owned-input harness is missing proof step '$($proof.Key)': $($proof.Value)"
    }
}

if ($content.IndexOf("-AllowForegroundAutomation", [StringComparison]::Ordinal) -lt 0) {
    throw "Live Explorer owned-input harness must require -AllowForegroundAutomation."
}

if ($content.IndexOf('$start.Arguments = "--tray-ui"', [StringComparison]::Ordinal) -lt 0) {
    throw "Live Explorer proof must start the installed Safe File Undo tray path with --tray-ui."
}

if ($content.IndexOf("--owned-input-tray-ui", [StringComparison]::Ordinal) -ge 0) {
    throw "Live Explorer proof must not use the removed owned-input tray mode."
}

$sandboxContent = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot "test-windows-sandbox.ps1")
if ($content.IndexOf("OwnedInputLivePASS", [StringComparison]::Ordinal) -lt 0 -and
    $sandboxContent.IndexOf("OwnedInputLivePASS", [StringComparison]::Ordinal) -lt 0) {
    throw "Windows Sandbox harness must report OwnedInputLivePASS for live Explorer owned-input validation."
}

Write-Host "Safe File Undo native Explorer ownership gate passed."
Write-Host "Live foreground proof is covered by test-live-explorer-owned-input.ps1 and must run via Windows Sandbox with -RunOwnedInputLive."
