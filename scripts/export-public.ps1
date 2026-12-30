param([Parameter(Mandatory)][string]$OutDir)
$ErrorActionPreference='Stop'
. "$PSScriptRoot\public-files.ps1"
$root=Split-Path -Parent $PSScriptRoot
$dest=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutDir)
$files=@(Get-CheckedFiles $root)
foreach ($required in 'LICENSE','README.md','README.en.md','docs/assets/light.png','docs/assets/dark.png','scripts/audit-public.ps1','ChengShell.sln') {
    if ($required -notin $files) { throw "Missing public asset: $required" }
}
Copy-PublicFiles $root $dest $files
$copy=@(Get-CheckedFiles $dest)
if ((Compare-Object $files $copy) -or (Test-Path -LiteralPath "$dest\.git")) { throw 'Snapshot mismatch' }
foreach ($f in $files) {
    if ((Get-FileHash -LiteralPath "$root\$f").Hash -ne (Get-FileHash -LiteralPath "$dest\$f").Hash) { throw 'Copy mismatch' }
}
Write-Host "Clean snapshot: $dest (no Git metadata)"
