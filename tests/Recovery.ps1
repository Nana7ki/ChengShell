param([ValidateSet('Script','Crash','Hotkey','Hang','Guardian','Silent')] [string]$Mode='Script')
$ErrorActionPreference='Stop'
Set-Location -LiteralPath (Split-Path $PSScriptRoot)
if(Get-Process ChengShell* -ErrorAction SilentlyContinue){throw 'Close ChengShell before testing.'}
if(Test-Path 'data\settings.json'){throw 'Requires an unconfigured test instance.'}
Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class Probe {
 [DllImport("user32")] public static extern IntPtr FindWindow(string name,string title);
 [DllImport("user32")] public static extern bool IsWindowVisible(IntPtr h);
 [DllImport("user32")] static extern bool SystemParametersInfo(int a, int b, [Out] int[] r,int f);
 [DllImport("user32")] static extern void keybd_event(byte key,byte scan,int flags,IntPtr extra);
 [DllImport("user32")] static extern short GetAsyncKeyState(int key);
 [DllImport("ntdll")] public static extern int NtSuspendProcess(IntPtr h);
 [DllImport("ntdll")] public static extern int NtResumeProcess(IntPtr h);
 [DllImport("user32")] static extern IntPtr FindWindowEx(IntPtr parent,IntPtr after,string name,string title);
 [DllImport("user32")] static extern int GetSystemMetrics(int index);
 [DllImport("user32")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
 static string Physical(Func<string> read){
  IntPtr old=SetThreadDpiAwarenessContext(new IntPtr(-4));
  if(old==IntPtr.Zero)throw new Exception("Cannot select physical coordinates");
  try{return read();}
  finally{SetThreadDpiAwarenessContext(old);}
 }
 public static bool IconsVisible(){
  foreach(string cls in new[]{"Progman","WorkerW"}){
   IntPtr parent=IntPtr.Zero;
   while((parent=FindWindowEx(IntPtr.Zero,parent,cls,null))!=IntPtr.Zero){
    IntPtr view=FindWindowEx(parent,IntPtr.Zero,"SHELLDLL_DefView",null);
    if(view==IntPtr.Zero)continue;
    IntPtr list=FindWindowEx(view,IntPtr.Zero,"SysListView32",null);
    if(list!=IntPtr.Zero)return IsWindowVisible(list);
   }
  }
  throw new Exception("Desktop SysListView32 missing");
 }
 public static string FullScreen(){
  return Physical(()=>"0,0,"+GetSystemMetrics(0)+","+GetSystemMetrics(1));
 }
 public static string Work(){
  return Physical(ReadArea);
 }
 static string ReadArea(){
  int[] r=new int[4];
  if(!SystemParametersInfo(48,0,r,0))throw new Exception();
  return string.Join(",",r);
 }
 public static void Emergency(){
  foreach(byte key in new byte[]{17,18,82,91,92,16})if(GetAsyncKeyState(key)<0)throw new Exception("Key already pressed");
  foreach(byte key in new byte[]{17,18,82})keybd_event(key,0,0,IntPtr.Zero);
  foreach(byte key in new byte[]{82,18,17})keybd_event(key,0,2,IntPtr.Zero);
 }
}
'@
$tray=[Probe]::FindWindow('Shell_TrayWnd',$null)
if(!$tray -or ![Probe]::IsWindowVisible($tray)){throw 'Expected a visible Explorer tray'}
$before=[Probe]::Work()
$iconsBefore=[Probe]::IconsVisible()
$expected=[Probe]::FullScreen()
$env:DOTNET_BUNDLE_EXTRACT_BASE_DIR="$PWD\data\dotnet"
$start=Get-ChildItem -Filter '*.cmd' | Where-Object { (Get-Content $_.FullName -Raw) -match 'Host.exe' }
$restore=Get-ChildItem -Filter '*.cmd' | Where-Object { (Get-Content $_.FullName -Raw) -match '--restore' }
if(!$start -or !$restore){throw 'Missing entry point'}
$timer=[Diagnostics.Stopwatch]::StartNew()
$owned=$null
try {
    if($Mode -eq 'Silent'){
        $vbs=Get-ChildItem -Filter '*.vbs'
        & wscript.exe //B //Nologo $vbs.FullName
    } else {
        & $start.FullName
        if($LASTEXITCODE){throw 'Launch failed'}
    }
    while([Probe]::IsWindowVisible($tray) -and $timer.ElapsedMilliseconds -lt 13000){
        Start-Sleep -Milliseconds 40
        $process=Get-Process -Name ChengShell.Host -ErrorAction SilentlyContinue
        if($process -and $process.Path -eq "$PWD\dist\Host\ChengShell.Host.exe"){$owned=$process}
    }
    if(!$owned -or [Probe]::IsWindowVisible($tray)){throw 'No takeover'}
    $hold=[Diagnostics.Stopwatch]::StartNew()
    for($sample=1; $sample -le 16; $sample++){
        Start-Sleep -Milliseconds 200
        $during=[Probe]::Work()
        $icons=[Probe]::IconsVisible()
        if($during -ne $expected -or $icons -or [Probe]::IsWindowVisible($tray)){
            throw "Takeover lost at $($hold.ElapsedMilliseconds)ms work=$during expected=$expected icons=$icons"
        }
    }
    "held=$($hold.ElapsedMilliseconds)ms samples=16 work=$expected icons=$icons"
    $guardian=Get-Process -Name ChengShell.Watchdog
    if($guardian.Path -ne "$PWD\dist\ChengShell.Watchdog.exe"){throw 'Wrong guardian'}
    "mode=$Mode startup=$($timer.ElapsedMilliseconds)ms before=$before during=$during"
    if([Probe]::IsWindowVisible($tray) -or $before -eq $during){throw 'Tray or AppBar not held'}
    $timer.Restart()
    switch($Mode){
        Script { & $restore.FullName }
        Silent { & $restore.FullName }
        Guardian { $guardian.Kill() }
        Crash { $owned.Kill() }
        Hotkey { [Probe]::Emergency() }
        Hang { if([Probe]::NtSuspendProcess($owned.Handle) -ne 0){throw 'Suspension failed'} }
    }
    while((![Probe]::IsWindowVisible($tray) -or [Probe]::Work() -ne $before -or [Probe]::IconsVisible() -ne $iconsBefore) -and $timer.ElapsedMilliseconds -lt 1000){
        Start-Sleep -Milliseconds 5
    }
    $ms=$timer.ElapsedMilliseconds
    "restore=$($ms)ms after=$([Probe]::Work()) visible=$([Probe]::IsWindowVisible($tray)) icons=$([Probe]::IconsVisible()) expectedIcons=$iconsBefore"
    if($ms -gt 1000 -or [Probe]::Work() -ne $before -or ![Probe]::IsWindowVisible($tray) -or [Probe]::IconsVisible() -ne $iconsBefore){throw 'Recovery failed'}
    if(!$owned.WaitForExit(3500) -or !$guardian.WaitForExit(2000)){throw 'Process remained alive'}
    if([Probe]::Work() -ne $before -or ![Probe]::IsWindowVisible($tray) -or [Probe]::IconsVisible() -ne $iconsBefore){throw 'Recovery regressed after exit'}
} finally {
    if($owned -and !$owned.HasExited){
        if($Mode -eq 'Hang'){[void][Probe]::NtResumeProcess($owned.Handle)}
        & $restore.FullName
        if(!$owned.WaitForExit(2000)){$owned.Kill()}
    }
    if(![Probe]::IsWindowVisible($tray)){& $restore.FullName}
}
