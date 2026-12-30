$repo = Split-Path -Parent $PSScriptRoot
$override = Join-Path $repo '.local\env.ps1'
if (Test-Path -LiteralPath $override) { . $override }
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$dotnet = $null
foreach ($dir in @($env:DOTNET_ROOT_X64,$env:DOTNET_ROOT)) {
    if ($dir -and (Test-Path -LiteralPath "$dir\dotnet.exe" -PathType Leaf)) {
        $dotnet = "$dir\dotnet.exe"
        break
    }
}
if (!$dotnet) { $dotnet = (Get-Command dotnet.exe -CommandType Application -ErrorAction Stop).Source }
$env:DOTNET_ROOT_X64 = Split-Path -Parent $dotnet
$env:DOTNET_ROOT = $env:DOTNET_ROOT_X64
function Invoke-ChengBuild {
    & $dotnet @args
    if ($LASTEXITCODE) { throw "dotnet failed ($LASTEXITCODE)" }
}
