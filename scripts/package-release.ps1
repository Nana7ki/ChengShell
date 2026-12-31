param([string]$OutDir='release')
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$dest=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutDir)
. "$PSScriptRoot\sdk.ps1"
. "$PSScriptRoot\public-files.ps1"
Add-Type -AssemblyName System.IO.Compression.FileSystem
$files=Get-PublicSnapshot $root -ProjectLocal
$work=Join-Path $root ('.local\pack-'+[guid]::NewGuid().ToString('N').Substring(0,8))
$source="$work\source"
$stage="$work\stage"
$check="$work\extracted"
$zipName='ChengShell-v0.2.0-win-x64.zip'
$sum='SHA256SUMS.txt'
if ((Test-Path -LiteralPath "$dest\$sum") -and
    ((Get-Content -LiteralPath "$dest\$sum" -Raw).Trim() -notmatch ('^[A-Fa-f0-9]{64}  '+[regex]::Escape($zipName)+'$'))) {
    throw 'Refusing to overwrite an unrelated checksum manifest'
}
# Publish only from a fresh, audited snapshot. Ignore stale bin/obj, dist and local overrides.
Write-PublicSnapshot $files $source
$assets=[ordered]@{}
$files.Keys | Where-Object {
    $_ -match '^(web/.+\.(js|html|css|svg)|plugins/(ai-quota|clock-calendar|media-vinyl|quick-launch|system-vitals)/[^/]+\.(js|css|html|json)|plugins/README\.md|docs/(ARCHITECTURE\.md|PUBLISHING\.md|TROUBLESHOOTING\.md|quota-source\.example\.json|assets/[^/]+\.(svg|png))|README(\.en)?\.md|LICENSE|启动清澄桌面\.cmd|一键还原原生桌面\.cmd|无黑框启动\.vbs)$'
} | ForEach-Object { $assets.Add($_,$files[$_]) }
Write-PublicSnapshot $assets $stage
Push-Location -LiteralPath $source
try {
    foreach ($project in 'Watchdog','Host') {
        $target=if ($project -eq 'Host') { "$stage\dist\Host" } else { "$stage\dist" }
        Invoke-ChengBuild publish "src\ChengShell.$project" -c Release -r win-x64 --self-contained true -p:DebugType=None -p:DebugSymbols=false -p:Version=0.2.0 -o $target
    }
} finally { Pop-Location }

# Include vendor notices from the exact restored packages.
$assetsJson=Get-Content -Raw -Encoding UTF8 -LiteralPath "$source\src\ChengShell.Host\obj\project.assets.json" | ConvertFrom-Json
$packages=@($assetsJson.packageFolders.PSObject.Properties.Name)
$deps=Get-Content -Raw -Encoding UTF8 -LiteralPath "$stage\dist\Host\ChengShell.Host.deps.json" | ConvertFrom-Json
$runtimeHashes=@{}
foreach ($key in $deps.libraries.PSObject.Properties.Name) {
    $id=($key -replace '^runtimepack\.','').ToLowerInvariant()
    foreach ($folder in $packages) {
        $dir=Join-Path $folder $id
        if (!(Test-Path -LiteralPath $dir -PathType Container)) { continue }
        if ($key -like 'runtimepack.*') {
            foreach ($library in (Get-ChildItem -LiteralPath $dir -Filter '*.local.*' -File -Recurse)) {
                $runtimeHashes[$library.Name]=(Get-FileHash -LiteralPath $library.FullName).Hash
            }
        }
        foreach ($doc in (Get-ChildItem -LiteralPath $dir -File | Where-Object Name -match '^(license|notice|third-party-notices)(\.txt|\.md)?$')) {
            $name=$id.Replace('/','-')+'-'+$doc.Name
            [void][IO.Directory]::CreateDirectory("$stage\notices")
            [IO.File]::Copy($doc.FullName,"$stage\notices\$name")
        }
        break
    }
}
$archive=[IO.Compression.ZipFile]::Open("$work\$zipName",'Create')
try {
    $list=@(Get-ChildItem -LiteralPath $stage -File -Recurse -Force)
    foreach ($item in $list) {
        $entry=$item.FullName.Substring($stage.Length+1).Replace('\','/')
        if ($entry -match '(^|/)(data|\.git|\.local|bin|obj|tests|src|scripts)/|\.(pdb|log|bak|user|key|pem|pfx|binlog)$|(^|/)(quota-cache|settings|quota-source)\.json$') {
            throw "Private package entry: $entry"
        }
        if ($entry -match '\.local\.' -and
            ($entry -notlike 'dist/Host/*' -or $runtimeHashes[$item.Name] -ne (Get-FileHash -LiteralPath $item.FullName).Hash)) {
            throw 'Local override outside verified runtime'
        }
        Assert-ReleaseFile $entry $item.FullName $assets
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,$item.FullName,$entry,'Optimal')
    }
} finally { $archive.Dispose() }
[IO.Compression.ZipFile]::ExtractToDirectory("$work\$zipName",$check)
$extracted=@(Get-ChildItem -LiteralPath $check -File -Force -Recurse)
if ($list.Count -ne $extracted.Count) { throw 'Missing ZIP contents' }
foreach ($file in $extracted) {
    $entry=$file.FullName.Substring($check.Length+1).Replace('\','/')
    Assert-ReleaseFile $entry $file.FullName $assets
    $original=Join-Path $stage $entry
    if ((Get-FileHash -LiteralPath $original).Hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash) { throw 'ZIP content mismatch' }
}
if (!(Get-ChildItem -LiteralPath "$check\notices" -Filter 'toolgood.words.pinyin-*-LICENSE')) { throw 'Missing dictionary license' }
foreach ($required in 'dist\ChengShell.Watchdog.exe','web\dock\index.html','LICENSE','无黑框启动.vbs','docs\quota-source.example.json',
    'dist\Host\ChengShell.Host.exe','dist\Host\ChengShell.Host.dll','dist\Host\coreclr.dll','dist\Host\hostfxr.dll',
    'dist\Host\hostpolicy.dll','dist\Host\PresentationFramework.dll','dist\Host\System.Private.CoreLib.dll','dist\Host\WebView2Loader.dll') {
    if ((Get-Item -LiteralPath "$check\$required").Length -le 0) { throw "Empty: $required" }
}
$runtime=(Get-Content -LiteralPath "$check\dist\Host\ChengShell.Host.runtimeconfig.json" -Raw | ConvertFrom-Json).runtimeOptions.includedFrameworks
foreach ($framework in 'Microsoft.NETCore.App','Microsoft.WindowsDesktop.App') {
    if (!($runtime | Where-Object { $_.name -eq $framework -and $_.version -like '8.*' })) { throw "Missing runtime: $framework" }
}
if (@(Get-ChildItem -LiteralPath "$check\plugins" -Filter manifest.json -Recurse).Count -ne 5) { throw 'Plugin count' }
foreach ($cmd in '启动清澄桌面.cmd','一键还原原生桌面.cmd') {
    & "$check\$cmd" --validate
    if ($LASTEXITCODE) { throw "Invalid $cmd" }
}
& cscript.exe //NoLogo "$check\无黑框启动.vbs" --validate
if ($LASTEXITCODE) { throw 'VBScript validation failed' }
$hash=(Get-FileHash -LiteralPath "$work\$zipName" -Algorithm SHA256).Hash.ToLowerInvariant()
[void][IO.Directory]::CreateDirectory($dest)
[IO.File]::Copy("$work\$zipName","$dest\$zipName",$true)
[IO.File]::WriteAllText("$dest\$sum","$hash  $zipName`n",[Text.Encoding]::ASCII)
if ((Get-FileHash -LiteralPath "$dest\$zipName").Hash -ne (Get-Content -LiteralPath "$dest\$sum").Split(' ')[0]) { throw 'SHA256 mismatch' }
Write-Host "Verified $($list.Count) files, 5 plugins, 3 entry points, self-contained .NET $($runtime[0].version), SHA256 $hash"
Write-Host "Archive: $dest\$zipName"
Write-Host "Extracted: $check"
