$ErrorActionPreference='Stop'
. "$PSScriptRoot\public-files.ps1"
$root=Split-Path -Parent $PSScriptRoot
$null=Get-PublicSnapshot $root -ProjectLocal
