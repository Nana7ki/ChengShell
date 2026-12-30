$ErrorActionPreference='Stop'
. "$PSScriptRoot\..\scripts\public-files.ps1"
$root=Join-Path "$PSScriptRoot\..\.local\audit-tests" ([guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($root)
& {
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
}
