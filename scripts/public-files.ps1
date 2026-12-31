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

# A local checkout is never a release. A second pass over a copied snapshot
# accepts no local declarations, implementation markers or companion material.
function Test-LocalContent([string]$Text) {
    # Match the same identifiers in paths, config, markup and code, even after a rename.
    # Keep case-sensitive suffix checks distinct from words such as PipeTransmissionMode.
    $plain = $Text.Normalize([Text.NormalizationForm]::FormKC) -replace '\p{Cf}',''
    return $plain -match '桌(?:面)?宠|(?:cross|desktop)[ _.-]?[Pp]et|(?<![a-z0-9])[Pp]et|(?-i:[P]ets?(?:[A-Z]|\b))|[Pp]et(?:catalog|window|character|enabled|config)|gemini[-_]antigravity|character[.]json|"(?:poses|skinName)"\s*:|[;]base64,[A-Za-z0-9+/]{64}|</?(?:local|public)>|(?m)^/[\w./-]+\s+export-ignore\s+cs-local'
}

function Test-PrivatePath([string]$Name) {
    return $Name -match '(^|/)(data|dist|release|\.local|\.git|bin|obj|node_modules|\.env[^/]*)(/|$)|\.local\.|(^|/)(quota-source|settings|quota-cache)\.json$|\.(log|bak|pdb|binlog|key|pem|zip|pfx|user)$|(^|/)\.{1,2}(/|$)|[:\\]|^/'
}

function Test-PublicAsset([string]$Name) {
    # Reviewed browser surfaces. An extra plugin or a new asset type requires review.
    if ($Name -match '^web/') {
        return $Name -cmatch '^web/(?:(?:control-center|desktop-widgets|dock|launcher|stage|topbar-island)/(?:index\.html|view\.(?:css|js))|control-center/wireless\.js|desktop-widgets/(?:sandbox|workspace)\.js|dock/badge\.js|shared/(?:(?:bridge|channels|focus|retreat|spring|theme-engine)\.js|glass\.css|noise\.svg))$'
    }
    if ($Name -match '^plugins/') {
        return $Name -cmatch '^plugins/(?:README\.md|(?:ai-quota|clock-calendar|media-vinyl|quick-launch|system-vitals)/manifest\.json|ai-quota/(?:index\.html|quota\.(?:css|js))|system-vitals/(?:index\.html|vitals\.(?:css|js)))$'
    }
    return $true
}

function Get-SourceBytes($Root,$Name) {
    if (Test-PrivatePath $Name) { throw 'Private or unsafe source path' }
    $file = Join-Path $Root $Name
    if (!(Test-Path -LiteralPath $file)) { return } # deleted from the working tree
    $cursor = $file
    while ($cursor -ne $Root) {
        if ([IO.File]::GetAttributes($cursor) -band [IO.FileAttributes]::ReparsePoint) { throw 'Linked source file' }
        $cursor = Split-Path -Parent $cursor
        if (!$cursor) { throw 'Invalid path' }
    }
    return ,([IO.File]::ReadAllBytes($file))
}

function Get-SnapshotHash([byte[]]$Bytes) {
    $hasher = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($hasher.ComputeHash($Bytes)).Replace('-','') }
    finally { $hasher.Dispose() }
}

function Test-SourceBytes($Name,[byte[]]$Bytes,$Rules,[switch]$LocalSource) {
    $body = ''
    $raster=$Name -match '\.png$'
    if (!$raster) {
        try { $body = [Text.UTF8Encoding]::new($false,$true).GetString($Bytes) }
        catch { return 'not UTF-8' }
        if ($body.Contains([char]0)) { return 'binary' }
    }
    if ($Name -match '\.(?:png|svg|webp|gif|bmp|avif|ico|jpe?g)$') {
        # Chunk checks cannot tell a reviewed preview from a renamed personal image.
        $reviewed = @{
            'docs/assets/dark.png'   = '5B904BC11D3D6DE6F8090034808D51FD6BD92EE1B9DADDDDD617F137B3DEA302'
            'docs/assets/light.png'  = 'CA155E452E51CA7B5EFEB2A815297ECA0D17967BC7771D812AA9E10EDDA160E9'
            'docs/assets/badges.svg' = '0E5CCEED0C6B808010E3DF5CD303FF59693A728DCF6A5627A1D4DD8C5250B4FB'
            'web/shared/noise.svg'   = '3B44BBC389D7110D4BADC9835A6AFBD60EB42026135A462BB138267AB7465AF2'
        }
        if ($raster -and !(Test-PreviewPng $Bytes)) { return 'unapproved image or metadata' }
        if (!$raster) { $Bytes=[Text.Encoding]::UTF8.GetBytes(($body -replace '\r\n',[string][char]10)) }
        if ((Get-SnapshotHash $Bytes) -ne $reviewed[$Name]) { return 'unreviewed image' }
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
    if (!$LocalSource) {
        if ((Test-LocalContent $Name) -or !(Test-PublicAsset $Name)) { return 'filename (local or unapproved)' }
        if (Test-LocalContent $body) { return 'local implementation or unreviewed embedded image' }
    }
}

function Test-PublicFile($Root,$Name,$Rules) {
    if ((Test-PrivatePath $Name) -or (Test-LocalContent $Name) -or !(Test-PublicAsset $Name)) { return 'private file' }
    $bytes=Get-SourceBytes $Root $Name
    if ($null -ne $bytes) { Test-SourceBytes $Name $bytes $Rules }
}

# The same explicit declarations remove the entire mixed file from "git archive".
# A count on an export-ignore entry permits exactly that many source spans.
function Read-LocalIndex([string]$Body,$Plan) {
    $public = [Text.StringBuilder]::new()
    foreach ($line in [regex]::Split($Body,'(?<=\n)')) {
        if ($line -notmatch 'cs-local') { [void]$public.Append($line); continue }
        if ($line -cnotmatch '^/([\w./-]+) export-ignore cs-local(?:=([1-9]\d?))?\r?\n?$') { throw 'Invalid local boundary declaration' }
        $name=$Matches[1]
        $count=if ($Matches.ContainsKey(2)) { [int]$Matches[2] } else { 0 }
        if ($Plan.ContainsKey($name) -or (Test-PrivatePath $name) -or $name -cnotmatch '^(?:src|tests|web)/.+\.(?:cs|js|html|css)$') { throw 'Unexpected local file declaration' }
        if (($count -eq 0) -ne (Test-LocalContent $name)) { throw 'Whole-file and mixed-file declarations differ' }
        $Plan[$name]=$count
    }
    return $public.ToString()
}

function ConvertTo-PublicSource([string]$Name,[string]$Body,[int]$Expected) {
    $html=$Name.EndsWith('.html')
    $startTag=if ($html) { '<!--<'+'local>-->' } else { '/*<'+'local>*/' }
    $endTag=if ($html) { '<!--</'+'local>-->' } else { '/*</'+'local>*/' }
    $publicTag='<!--<'+'public>'
    $publicEnd='</'+'public>-->'
    $syntax=($startTag,$endTag,$publicTag,$publicEnd | ForEach-Object { [regex]::Escape($_) }) -join '|'
    $tokens=[regex]::Matches($Body,$syntax,'IgnoreCase')
    if ($tokens.Count % 2) { throw 'Unpaired implementation marker' }
    $public=[Text.StringBuilder]::new()
    $cursor=0
    $removed=0
    $alternatives=0
    $policy=''
    for ($i=0; $i -lt $tokens.Count; $i+=2) {
        $open=$tokens[$i]
        $close=$tokens[$i+1]
        $start=$open.Index+$open.Length
        $content=$Body.Substring($start,$close.Index-$start)
        [void]$public.Append($Body,$cursor,$open.Index-$cursor)
        $cursor=$close.Index+$close.Length
        if ([string]::IsNullOrWhiteSpace($content) -or $content -match '</?(?:local|public)>') { throw 'Invalid implementation span' }
        if ($html -and $open.Value -ceq $publicTag -and $close.Value -ceq $publicEnd) {
            # Only an inert, stricter replacement CSP is permitted on the public page.
            if (!$policy -or $content -cne $policy -or $content -match '://') { throw 'Invalid public policy' }
            $alternatives++
            [void]$public.Append($content)
        } else {
            $valid=$open.Value -ceq $startTag -and $close.Value -ceq $endTag
            if (!$valid -or !(Test-LocalContent $content)) { throw 'Invalid or unrelated local section' }
            if ($html -and $content.Trim() -cmatch '^<meta http-equiv="Content-Security-Policy" content="[^"<>]+">$') {
                $policy=$content.Trim() -creplace ' https://[a-z0-9-]+\.chengshell\.local(?= )',''
            }
            $removed++
        }
    }
    if ($Expected -lt 1 -or $removed -ne $Expected -or $alternatives -ne [int]$html) { throw 'Local boundary count mismatch' }
    [void]$public.Append($Body,$cursor,$Body.Length-$cursor)
    return ($public.ToString() -replace '(?m)^[ \t]+(?=\r?$)','')
}

# Keep checked bytes in memory. No private staging copy or later re-read of a
# changed worktree can become the source for an export or a release build.
function Get-PublicSnapshot([string]$Root,[switch]$ProjectLocal) {
    $rules=Get-PublicRules $Root
    $utf8=[Text.UTF8Encoding]::new($false,$true)
    $plan=[hashtable]::new([StringComparer]::Ordinal)
    $files=[ordered]@{}
    $names=@(Get-PublicFiles $Root)
    $bad=0
    $hidden=0
    $sections=0
    foreach ($name in (@($names -ceq '.gitattributes') + @($names -cne '.gitattributes'))) {
        $bytes=Get-SourceBytes $Root $name
        if ($null -eq $bytes) { continue }
        $declared=$plan.ContainsKey($name)
        $index=$ProjectLocal -and $name -ceq '.gitattributes'
        if ($index -or $declared) {
            $rawProblem=Test-SourceBytes $name $bytes $rules -LocalSource
            if ($rawProblem) { throw "Blocked source file ($rawProblem)" }
            $body=$utf8.GetString($bytes)
            if ($index) {
                $bytes=$utf8.GetBytes((Read-LocalIndex $body $plan))
            } else {
                $count=$plan[$name]
                $plan.Remove($name)
                if (!$count) {
                    if (!(Test-LocalContent $body)) { throw 'Unexpected whole-file exclusion' }
                    $hidden++
                    continue
                }
                $bytes=$utf8.GetBytes((ConvertTo-PublicSource $name $body $count))
                $sections+=$count
            }
        }
        $problem=Test-SourceBytes $name $bytes $rules
        if ($problem) {
            $bad++
            if ($problem -like 'filename*') { Write-Warning $problem }
            else { Write-Warning "$name - $problem" }
        } else { $files.Add($name,$bytes) }
    }
    if ($plan.Count) { throw 'Declared local file missing from reviewed sources' }
    if ($bad -or !$files.Count) { throw "Public audit failed ($bad violations)" }
    if ($hidden -or $sections) { Write-Host "Local-only content excluded: $hidden files, $sections sections. Never distribute the original checkout or its history." }
    Write-Host "Public audit: $($files.Count) files, 0 violations"
    return $files
}

function Write-PublicSnapshot($Files,[string]$Destination) {
    if (Test-Path -LiteralPath $Destination) { throw 'Destination must be new' }
    [void][IO.Directory]::CreateDirectory($Destination)
    foreach ($f in $Files.Keys) {
        $target = Join-Path $Destination $f
        [void][IO.Directory]::CreateDirectory((Split-Path -Parent $target))
        $stream=[IO.File]::Open($target,'CreateNew','Write','None')
        try { $stream.Write($Files[$f],0,$Files[$f].Length) }
        finally { $stream.Dispose() }
    }
    if (Test-Path -LiteralPath "$Destination\.git") { throw 'Unexpected Git metadata' }
    $copy=Get-PublicSnapshot $Destination
    if (Compare-Object @($Files.Keys) @($copy.Keys) -CaseSensitive) { throw 'Snapshot mismatch' }
    foreach ($f in $Files.Keys) {
        if ((Get-SnapshotHash $Files[$f]) -ne (Get-SnapshotHash $copy[$f])) { throw 'Copy mismatch' }
    }
}


# Extra defense on the actual managed output. Identifiers are UTF-8 in the
# metadata heap, literals are UTF-16 and may start at either byte parity.
function Assert-ReleaseFile([string]$Entry,[string]$Path,$Assets) {
    if (Test-LocalContent $Entry) { throw 'Local-only release path' }
    if ($Assets.Contains($Entry)) {
        if ((Get-FileHash -LiteralPath $Path).Hash -ne (Get-SnapshotHash $Assets[$Entry])) { throw 'Published asset differs from approved snapshot' }
        return
    }
    if ($Entry -match '^notices/[\w.-]+-(?:license|notice|third-party-notices)(?:\.(?:txt|md))?$') { return }
    if ($Entry -cnotmatch '^dist/(?:ChengShell\.Watchdog\.exe|Host/(?:(?:createdump|ChengShell\.Host)\.exe|(?:ChengShell\.Host|Microsoft\.[\w.]+)\.(?:deps|runtimeconfig)\.json|[\w./-]+\.(?:dll|xml)))$') {
        throw 'Unexpected runtime asset'
    }
    if ($Entry -match '\.(?:json|xml)$' -and (Test-LocalContent ([IO.File]::ReadAllText($Path)))) { throw 'Local runtime configuration' }
    if ($Entry -notmatch '\.(?:dll|exe)$') { return }
    $bytes=[IO.File]::ReadAllBytes($Path)
    $signature='[Pp]et(?:Catalog|Window|Enabled|Character|Notice|Position|Surface|Config|Pack|Activity|Scale|AutoSwitch|Edge|Action|StageBox)|[Pp]ets\.chengshell\.local|gemini[-_]antigravity|[Cc]ross[Pp]et'
    if ($bytes.Length -lt 2 -or [Text.Encoding]::ASCII.GetString($bytes) -match $signature -or
        [Text.Encoding]::Unicode.GetString($bytes) -match $signature -or
        [Text.Encoding]::Unicode.GetString($bytes,1,$bytes.Length-1) -match $signature) {
        throw 'Unapproved assembly in release'
    }
}
