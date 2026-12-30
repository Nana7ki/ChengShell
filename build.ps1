$ErrorActionPreference='Stop'
Set-Location -LiteralPath $PSScriptRoot
. "$PSScriptRoot\scripts\sdk.ps1"
Invoke-ChengBuild build ChengShell.sln -c Release
Invoke-ChengBuild test ChengShell.sln -c Release --no-build
& "$PSScriptRoot\tests\PublicAudit.ps1"
Invoke-ChengBuild publish src\ChengShell.Watchdog -c Release --no-restore -o dist
Invoke-ChengBuild publish src\ChengShell.Host -c Release --no-restore -o dist\Host
