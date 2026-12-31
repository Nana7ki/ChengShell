$ErrorActionPreference='Stop'
. "$PSScriptRoot\..\scripts\public-files.ps1"
$root=Join-Path "$PSScriptRoot\..\.local\audit-tests" ([guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($root)
try {
    $rules=Get-PublicRules $root
    $samples=@(('Z'+':\project'),('demo'+'@'+'example.invalid'),('QQ '+('1'*8)),('gh'+'p_'+('a'*30)),('ssid'+':"private"'))
    $samples+=@(('\\?\'+'X'+':\project'),('sample'+'工作区'),('user'+[char]64+'example.org'))
    foreach ($sample in $samples) {
        [IO.File]::WriteAllText("$root\demo.md",$sample)
        if (!(Test-PublicFile $root 'demo.md' $rules)) { throw 'Missed sensitive sample' }
    }
    foreach ($path in 'data/cache.json','src/.local/a','demo.local.js','output.log','release/a') {
        if (!(Test-PublicFile $root $path $rules)) { throw 'Missed private path' }
    }
    [IO.File]::WriteAllText("$root\demo.md",'ChengShell 8.0 https://example.invalid')
    if (Test-PublicFile $root 'demo.md' $rules) { throw 'False positive on public text' }
    Write-Host 'Public audit tests passed (13 rejection cases + clean control)'

    # Keep the fixture itself distributable and scan it with the same rules.
    $family='Pe'+'t'
    $field=$family+'Enabled'
    $domain=$family.ToLowerInvariant()+'s.chengshell.local'
    $source='class '+$family+'Catalog {}'
    $samples=@(("Cross"+$family),('const '+$field+' = true'),('https://'+$domain),$source,
        ('桌'+'宠'),('gemini-'+'antigravity'),('{"skin'+'Name":"unsafe"}'),('{"po'+'ses":["idle"]}'),
        ('p'+[char]0x200b+'etWindow'),('data:image/png;base64,'+('a'*80)))
    foreach ($sample in $samples) {
        [IO.File]::WriteAllText("$root\demo.md",$sample)
        if (!(Test-PublicFile $root 'demo.md' $rules)) { throw 'Missed renamed private content' }
    }
    foreach ($path in @("web/$family/view.js", "src/$($family)Catalog.cs", 'web/new/index.html',
        'plugins/other/manifest.json', 'plugins/system-vitals/extra.js', 'web/stage/new.js')) {
        if (!(Test-PublicFile $root $path $rules)) { throw 'Missed unapproved path' }
    }
    $png=[IO.File]::ReadAllBytes("$PSScriptRoot\..\docs\assets\dark.png")
    if (!(Test-SourceBytes 'docs/assets/new.png' $png $rules)) { throw 'Missed unreviewed PNG name' }
    if (!(Test-SourceBytes 'docs/assets/light.png' $png $rules)) { throw 'Missed changed PNG content' }
    if (Test-SourceBytes 'docs/assets/dark.png' $png $rules) { throw 'Rejected approved PNG' }

    $svg=[IO.File]::ReadAllBytes("$PSScriptRoot\..\web\shared\noise.svg")
    if (Test-SourceBytes 'web/shared/noise.svg' $svg $rules) { throw 'Rejected approved vector' }
    if (!(Test-SourceBytes 'docs/assets/badges.svg' $svg $rules)) { throw 'Missed substituted vector' }

    function Assert-Rejection([scriptblock]$Action) {
        try { $null=& $Action }
        catch { return }
        throw 'Expected rejection'
    }
    $start='/*<'+'local>*/'
    $end='/*</'+'local>*/'
    $local=$start+$source+$end
    $candidate='class Public {}'
    $mixed=$candidate+$local
    $name='src/Demo.cs'
    $plain=ConvertTo-PublicSource $name $mixed 1
    if ($plain -cne $candidate) { throw 'Incorrect public projection' }
    if (Test-SourceBytes $name ([Text.Encoding]::UTF8.GetBytes($plain)) $rules) { throw 'Rejected public source' }
    foreach ($invalid in @(($start+$source),($source+$end),($end+$source+$start),($start+$local+$end),
        ($start+$end),($start+$candidate+$end),($local+$local))) {
        Assert-Rejection { ConvertTo-PublicSource $name $invalid 1 }
    }
    Assert-Rejection { ConvertTo-PublicSource $name $mixed 2 }
    $leak=ConvertTo-PublicSource $name ($mixed+$field) 1
    if (!(Test-SourceBytes $name ([Text.Encoding]::UTF8.GetBytes($leak)) $rules)) { throw 'Missed unmarked residue' }
    $rule='/'+$name+' export-ignore '+'cs-local'
    $index=@{}
    $kept=Read-LocalIndex ('* text=auto'+[char]10+$rule+'=1') $index
    if ($index[$name] -ne 1 -or $kept -cne ('* text=auto'+[char]10)) { throw 'Boundary index projection differs' }
    Assert-Rejection { Read-LocalIndex $rule @{} }
    Assert-Rejection { Read-LocalIndex ($rule+'=0') @{} }
    Assert-Rejection { Read-LocalIndex ($rule+'=1'+[char]10+$rule+'=1') @{} }
    Assert-Rejection { Read-LocalIndex ('/../'+$name+' export-ignore '+'cs-local=1') @{} }

    $binary="$root\fixture.dll"
    $entry='dist/Host/Renamed.dll'
    [IO.File]::WriteAllText($binary,'System.IO.Pipes.PipeTransmissionMode')
    Assert-ReleaseFile $entry $binary @{}
    [IO.File]::WriteAllBytes($binary,[Text.Encoding]::ASCII.GetBytes($source))
    Assert-Rejection { Assert-ReleaseFile $entry $binary @{} }
    foreach ($binaryEntry in 'dist/Host/ChengShell.Host.exe','dist/Host/createdump.exe','dist/ChengShell.Watchdog.exe') {
        Assert-Rejection { Assert-ReleaseFile $binaryEntry $binary @{} }
    }
    foreach ($offset in 0,1) {
        $bytes=[byte[]]::new($offset)+[Text.Encoding]::Unicode.GetBytes($domain)
        [IO.File]::WriteAllBytes($binary,$bytes)
        Assert-Rejection { Assert-ReleaseFile $entry $binary @{} }
    }
    Assert-Rejection { Assert-ReleaseFile 'dist/ChengShell.Watchdog.exe' $binary @{} }
    Assert-Rejection { Assert-ReleaseFile 'dist/Host/hidden.js' $binary @{} }
    Assert-Rejection { Assert-ReleaseFile 'dist/Host/hidden.WEBP' $binary @{} }
    Assert-Rejection { Assert-ReleaseFile 'notices/hidden.png' $binary @{} }
    Assert-Rejection { Assert-ReleaseFile 'web/stage/view.js' $binary @{'web/stage/view.js'=$png} }
    Write-Host 'Public boundary tests passed (mixed source, metadata, paths, images, assembly and asset checks)'
} finally {
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue }
}
