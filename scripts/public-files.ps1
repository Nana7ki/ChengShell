# Paths and contents are checked before copying. Never echo matched secrets.
function Get-PublicFiles([string]$Root) {
    if (Test-Path -LiteralPath "$Root\.git") {
        $start = New-Object System.Diagnostics.ProcessStartInfo
        $start.FileName = 'git.exe'
        $start.Arguments = 'ls-files -z --cached --others --exclude-standard'
        $start.WorkingDirectory = $Root
        $start.UseShellExecute = $false
        $start.RedirectStandardOutput = $true
        $start.StandardOutputEncoding = [Text.UTF8Encoding]::new($false,$true)
        $p = [Diagnostics.Process]::Start($start)
        $names = $p.StandardOutput.ReadToEnd().Split([char]0)
        $p.WaitForExit()
        if ($p.ExitCode) { throw 'Cannot enumerate Git files' }
        $names | Where-Object { $_ } | Sort-Object -Unique
    } else {
        # A fresh source export may not have a Git repository yet.
        Get-ChildItem -LiteralPath $Root -Force -File -Recurse | ForEach-Object {
            $_.FullName.Substring($Root.Length+1).Replace('\','/')
        }
    }
}

function Get-PublicRules([string]$Root) {
    $rules = [ordered]@{
        drive = '(?<![a-zA-Z0-9_\\])[a-z]:[\\/]|(?<=\\\\\?\\)[a-z]:[\\/]'
        profile = '(?:^|[/\\])(?:Users|home)[/\\][^/\\\s]+[/\\]'
        workspace = '(?:[a-z]{2,}工作区|[a-z]+工作空间)'
        email = '[\w.+-]+@[\w.-]+\.[a-z]{2,}'
        contact = '(?<![\w.])1[3-9]\d{9}(?!\d)|(?:QQ|企鹅|微信号|uid|账号)[\s号:=#"'']{0,8}\d{5,12}\b|(?<![\w.#])\d{5,11}(?=["''`])|^\s*\d{5,11}\s*$'
        credential = '-----BEGIN (?:[A-Z ]+ )?PRIVATE KEY-----|(?:gh[pousr]_|github_pat_|sk-)[\w-]{16,}|(?:password|api[_-]?key|token|secret)["'']?\s*[:=]\s*["''][^"'']{8,}'
        network = '(?:\b(?:cl[a]sh|v2[r]ay|mi[h]omo|sing[-]box)\w*\b|(?:\b192\.168|\b10\.\d{1,3})\.\d{1,3}\.\d{1,3}|\b(?:[0-9a-f]{2}:){5}[0-9a-f]{2}\b)'
        device = '(?:\b(?-i:DESKTOP|LAPTOP)-[a-z0-9]{7,}\b|(?:[rg]tx)\s?\d{4}|air[p]ods|(?<![\w.])(?:ssid|bluetoothName)["'']?\s*[:=]\s*["''](?!(?:demo|示例))[^"'']+)'
    }
    $terms = @($env:USERNAME,$env:COMPUTERNAME)
    if (Test-Path -LiteralPath "$Root\.local\private-terms.txt") {
        $terms += Get-Content -LiteralPath "$Root\.local\private-terms.txt" -Encoding UTF8
    }
    $reject = @($terms | Where-Object { $_ -and $_.Length -ge 4 } | ForEach-Object { [regex]::Escape($_) })
    if ($reject.Count) { $rules['local'] = '(?<![a-z0-9])(' + ($reject -join '|') + ')(?![a-z0-9])' }
    return $rules
}

function Test-PreviewPng([byte[]]$bytes) {
    if ($bytes.Length -lt 45 -or [BitConverter]::ToString($bytes,0,8) -ne '89-50-4E-47-0D-0A-1A-0A') { return $false }
    $i=8
    while ($i+12 -le $bytes.Length) {
        $n=[Net.IPAddress]::NetworkToHostOrder([BitConverter]::ToInt32($bytes,$i))
        $kind=[Text.Encoding]::ASCII.GetString($bytes,$i+4,4)
        if ($n -lt 0 -or $kind -cnotin 'IHDR','IDAT','IEND','sRGB','gAMA','cHRM') { return $false }
        $i+=12+$n
        if ($kind -ceq 'IEND') { return ($n -eq 0 -and $i -eq $bytes.Length) }
    }
    return $false
}

function Test-PublicFile($Root,$Name,$Rules) {
    if ($Name -match '(^|/)(data|dist|release|\.local|\.git|bin|obj|node_modules|\.env[^/]*)(/|$)|\.local\.|(^|/)(quota-source|settings|quota-cache)\.json$|\.(log|bak|pdb|binlog|key|pem|zip|pfx|user)$') { return 'private file' }
    $file = Join-Path $Root $Name
    if (!(Test-Path -LiteralPath $file)) { return } # deleted from the working tree
    $cursor = $file
    while ($cursor -ne $Root) {
        if ([IO.File]::GetAttributes($cursor) -band [IO.FileAttributes]::ReparsePoint) { return 'linked file' }
        $cursor = Split-Path -Parent $cursor
        if (!$cursor) { throw 'Invalid path' }
    }
    $bytes = [IO.File]::ReadAllBytes($file)
    $body = ''
    if ($Name -match '^docs/assets/[\w.-]+\.png$') {
        if (!(Test-PreviewPng $bytes)) { return 'unapproved image or metadata' }
    } else {
        try { $body = [Text.UTF8Encoding]::new($false,$true).GetString($bytes) }
        catch { return 'not UTF-8' }
        if ($body.Contains([char]0)) { return 'binary' }
    }
    foreach ($key in $Rules.Keys) {
        $rx = [regex]::new($Rules[$key],'IgnoreCase,Multiline')
        if ($rx.IsMatch($Name)) { return "filename ($key)" }
        $hit = $rx.Match($body)
        if ($hit.Success) {
            $line = $body.Substring(0,$hit.Index).Split([char]10).Count
            return "line $line ($key)"
        }
    }
}

function Get-CheckedFiles([string]$Root) {
    $rules = Get-PublicRules $Root
    $bad = 0
    $files = @(foreach ($name in (Get-PublicFiles $Root)) {
        $problem = Test-PublicFile $Root $name $rules
        if ($problem) {
            $bad++
            if ($problem -like 'filename*') { Write-Warning $problem }
            else { Write-Warning "$name - $problem" }
        } elseif (Test-Path -LiteralPath "$Root\$name" -PathType Leaf) { $name }
    })
    if ($bad -or !$files.Count) { throw "Public audit failed ($bad violations)" }
    Write-Host "Public audit: $($files.Count) files, 0 violations"
    return $files
}

function Copy-PublicFiles($Root,$Destination,$Files) {
    if (Test-Path -LiteralPath $Destination) { throw 'Destination must be new' }
    [void][IO.Directory]::CreateDirectory($Destination)
    foreach ($f in $Files) {
        $target = Join-Path $Destination $f
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $target))
        [IO.File]::Copy((Join-Path $Root $f),$target)
    }
}
