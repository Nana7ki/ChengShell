#requires -Version 7.3
# No shell takeover, live restore event, process suspension or desktop changes.
# Exercise the real CMD subroutine against an isolated in-memory pipe server.
$ErrorActionPreference='Stop'
$root=Split-Path -Parent $PSScriptRoot
$source=Get-Content -LiteralPath "$root\src\ChengShell.Watchdog\StandaloneRestore.cs" -Raw -Encoding UTF8
Add-Type -TypeDefinition ($source+@'

public static class IsolatedRestoreProbe
{
    static StandaloneRestore? server;
    public static bool Listen(string name)
    {
        if(server!=null || !name.StartsWith("ChengShell.RescueTest.",StringComparison.Ordinal))
            throw new InvalidOperationException();
        server=StandaloneRestore.TryListen(name);
        return server!=null;
    }
    public static bool Requested()=>server?.Requested()==true;
    public static void Confirm()=>server?.Confirm();
    public static bool Allows(uint owner,uint client)=>StandaloneRestore.SameSession(owner,client);
    public static void Close(){server?.Dispose();server=null;}
}
'@)

if([IsolatedRestoreProbe]::Allows(0,0) -or [IsolatedRestoreProbe]::Allows(1,2) -or
    ![IsolatedRestoreProbe]::Allows(2,2)){throw 'Incorrect session isolation'}

$cmd=Get-Content -LiteralPath "$root\一键还原原生桌面.cmd" -Raw -Encoding UTF8
if($cmd -notmatch '(?ms)^:requestVisibleDesktop\r?\n(.*?)^:fallback'){throw 'Missing standalone procedure'}
$prefix='ChengShell.RescueTest.'+[guid]::NewGuid().ToString('N')
$body=$Matches[1].Replace('ChengShell.Restore.v2',$prefix)
if($body -match '(?i)(ChengShell\.Restore\.|powershell|--restore|wscript|cscript)' -or
    !$body.Contains($prefix+'.request') -or !$body.Contains($prefix+'.ack')){throw 'Unisolated CMD probe'}
$program=@('@echo off','setlocal EnableExtensions DisableDelayedExpansion','set "ERRORLEVEL="',
    'call :requestVisibleDesktop','exit /b %errorlevel%',':requestVisibleDesktop',$body) -join [Environment]::NewLine
$folder=[IO.Directory]::CreateDirectory("$root\.local")
$probePath=Join-Path $folder.FullName ($prefix+'.cmd')

function Test-StandaloneRecoveryCase([string]$Case,[int]$DelayMs=0)
{
    $child=$null
    $conflict=$null
    try {
        if($Case -in 'AckBusy','RequestBusy'){
            $name=if($Case -eq 'AckBusy'){$prefix+'.ack'}else{$prefix+'.request'}
            $opts=[IO.Pipes.PipeOptions]::Asynchronous -bor [IO.Pipes.PipeOptions]::CurrentUserOnly
            # Default buffer, no WaitForConnection and no Read. A nonempty write could block here.
            $conflict=[IO.Pipes.NamedPipeServerStream]::new($name,[IO.Pipes.PipeDirection]::InOut,
                1,[IO.Pipes.PipeTransmissionMode]::Byte,$opts,0,0)
            if([IsolatedRestoreProbe]::Listen($prefix)){throw 'Conflicting endpoint accepted'}
        } elseif($Case -ne 'Absent') {
            if(![IsolatedRestoreProbe]::Listen($prefix)){throw 'Could not reserve endpoints'}
            [IsolatedRestoreProbe]::Confirm() # must be ignored before an accepted request
        }

        $info=[Diagnostics.ProcessStartInfo]::new("$env:SystemRoot\System32\cmd.exe",'/d /q /c "'+$probePath+'"')
        $info.UseShellExecute=$false
        $info.CreateNoWindow=$true
        $info.RedirectStandardOutput=$true
        $info.RedirectStandardError=$true
        $timer=[Diagnostics.Stopwatch]::StartNew()
        $child=[Diagnostics.Process]::Start($info)
        if($Case -in 'Valid','Unverified'){
            while(!$child.HasExited -and $timer.ElapsedMilliseconds -lt 950 -and ![IsolatedRestoreProbe]::Requested()){
                [Threading.Thread]::Sleep(1)
            }
            if(![IsolatedRestoreProbe]::Requested()){throw "No accepted request for $Case"}
            if($Case -eq 'Valid'){
                [Threading.Thread]::Sleep($DelayMs)
                if($child.HasExited){throw 'Returned before confirmation'}
                [IsolatedRestoreProbe]::Confirm()
            }
        }
        if(!$child.WaitForExit(1200)){throw "Blocked CMD in $Case"}
        $ms=$timer.ElapsedMilliseconds
        "$Case delay=$DelayMs exit=$($child.ExitCode) elapsed=$($ms)ms"
        if($ms -gt 1000 -or $child.ExitCode -ne [int]($Case -ne 'Valid')){throw "Wrong recovery result in $Case"}
    } finally {
        if($child){
            if(!$child.HasExited){$child.Kill();[void]$child.WaitForExit(500)}
            $child.Dispose()
        }
        if($conflict){$conflict.Dispose()}
        [IsolatedRestoreProbe]::Close()
    }
}

if(Test-Path -LiteralPath $probePath){throw 'Probe destination must be new'}
try {
    [IO.File]::WriteAllText($probePath,$program,[Text.Encoding]::ASCII)
    foreach($name in 'Absent','AckBusy','RequestBusy','NotDispatching','Unverified'){
        Test-StandaloneRecoveryCase $name
    }
    foreach($delay in 0,120,320){Test-StandaloneRecoveryCase Valid $delay}
} finally {
    if(Test-Path -LiteralPath $probePath){Remove-Item -LiteralPath $probePath}
}
