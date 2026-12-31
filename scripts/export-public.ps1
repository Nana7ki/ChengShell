param([Parameter(Mandatory)][string]$OutDir)
$ErrorActionPreference='Stop'
. "$PSScriptRoot\public-files.ps1"
$root=Split-Path -Parent $PSScriptRoot
$dest=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutDir)
$files=Get-PublicSnapshot $root -ProjectLocal
foreach ($required in 'LICENSE','README.md','README.en.md','docs/assets/light.png','docs/assets/dark.png','scripts/audit-public.ps1','ChengShell.sln') {
    if (!$files.Contains($required)) { throw "Missing public asset: $required" }
}
Write-PublicSnapshot $files $dest
Write-Host "Clean snapshot: $dest (no Git metadata)"
