$ErrorActionPreference = "Stop"

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..\..\..")
$dotNetSdkResolver = Join-Path $repoRoot "safeops\tools\build\resolve-dotnet-sdk.ps1"
. $dotNetSdkResolver
$dotnet = Initialize-SafeOpsDotNetSdk -RepoRoot $repoRoot

& $dotnet @args
exit $LASTEXITCODE
