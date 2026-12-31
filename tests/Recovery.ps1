param(
    [ValidateSet('Script','Crash','Hotkey','Hang','Guardian','Silent','GuardianHang','Standalone','GuardianFreeze')]
    [string]$Mode='Script',
    [ValidateSet('FullScreen','Stage')]
    [string]$Layout='FullScreen'
)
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
 // Test driver only. Send one complete chord and distinguish blocked test
 // input from a delivered request whose recovery missed the deadline.
 [StructLayout(LayoutKind.Sequential)] struct Keyboard {
  public ushort Key,Scan;
  public uint Flags,Time;
  public UIntPtr Extra;
 }
 [StructLayout(LayoutKind.Sequential)] struct Mouse {
  public int X,Y;
  public uint Data,Flags,Time;
  public UIntPtr Extra;
 }
 [StructLayout(LayoutKind.Explicit)] struct Payload {
  [FieldOffset(0)] public Keyboard Keyboard;
  [FieldOffset(0)] public Mouse Mouse;
 }
 [StructLayout(LayoutKind.Sequential)] struct Input {
  public uint Type;
  public Payload Value;
 }
 [DllImport("user32",SetLastError=true)] static extern uint SendInput(uint count, [In] Input[] data,int size);
 static Input Key(ushort code,bool up){
  Input input=new Input();
  input.Type=1;
  input.Value.Keyboard.Key=code;
  input.Value.Keyboard.Flags=up?2u:0u;
  return input;
 }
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
 [DllImport("user32")] static extern uint GetDpiForSystem();
 public static string Stage(){
  // Independent physical oracle for the unconfigured layout: 252 DIP rail,
  // 8 DIP outer margin, 10 DIP padding and gap, 42 DIP island reserve.
  return Physical(()=>{
    double s=GetDpiForSystem()/96d;
    return string.Join(",",(int)Math.Ceiling(280*s),(int)Math.Ceiling(52*s),
        GetSystemMetrics(0)-(int)Math.Ceiling(18*s),GetSystemMetrics(1)-(int)Math.Ceiling(18*s));
  });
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
  var chord=new[]{Key(17,false),Key(18,false),Key(82,false),Key(82,true),Key(18,true),Key(17,true)};
  int size=Marshal.SizeOf(typeof(Input));
  uint sent=SendInput((uint)chord.Length,chord,size);
  Console.WriteLine("hotkeyInput="+sent+"/"+chord.Length);
  if(sent==chord.Length)return;
  if(sent>0){
   // Release only the keys depressed by the accepted prefix of this test.
   int held=(int)Math.Min(sent,(uint)chord.Length-sent);
   var release=new Input[held];
   Array.Copy(chord,chord.Length-held,release,0,held);
   SendInput((uint)held,release,size);
  }
  throw new Exception("Hotkey input incomplete. Retry with a standard, non-elevated app in front.");
 }
}
'@
$tray=[Probe]::FindWindow('Shell_TrayWnd',$null)
if(!$tray -or ![Probe]::IsWindowVisible($tray)){throw 'Expected a visible Explorer tray'}
$before=[Probe]::Work()
$iconsBefore=[Probe]::IconsVisible()
$expected=if($Layout -eq 'Stage'){[Probe]::Stage()}else{[Probe]::FullScreen()}
$env:DOTNET_BUNDLE_EXTRACT_BASE_DIR="$PWD\data\dotnet"
$start=Get-ChildItem -Filter '*.cmd' | Where-Object { (Get-Content $_.FullName -Raw) -match 'Host.exe' }
$restore=Get-ChildItem -Filter '*.cmd' | Where-Object { (Get-Content $_.FullName -Raw) -match '--restore' }
if(!$start -or !$restore){throw 'Missing entry point'}
if($Mode -eq 'Standalone'){
    $folder=Join-Path "$PWD\.local" ("rescue-"+[guid]::NewGuid().ToString('N'))
    [void][IO.Directory]::CreateDirectory($folder)
    Copy-Item -LiteralPath $restore.FullName -Destination $folder
    $standalone=Join-Path $folder $restore.Name
}
$timer=[Diagnostics.Stopwatch]::StartNew()
$owned=$null
$witness=$null
function Read-ChengWitness([string]$Step,[int]$Limit){
    $line=$witness.StandardOutput.ReadLineAsync()
    if(!$line.Wait($Limit) -or $line.Result -notmatch ('^'+$Step+'=(-?\d+,-?\d+,-?\d+,-?\d+)$')){
        throw "Missing $Step rectangle from placement witness"
    }
    return $Matches[1]
}
try {
    if($Layout -eq 'Stage'){
        . "$PSScriptRoot\..\scripts\sdk.ps1"
        $exe=Join-Path $PSScriptRoot 'StageWitness\bin\Release\net8.0-windows10.0.22621.0\StageWitness.exe'
        if(!(Test-Path -LiteralPath $exe)){throw 'Build ChengShell.sln in Release before running the stage recovery test.'}
        $info=[Diagnostics.ProcessStartInfo]::new($exe,$expected)
        $info.UseShellExecute=$false
        $info.CreateNoWindow=$true
        $info.WindowStyle='Hidden'
        $info.RedirectStandardOutput=$true
        $witness=[Diagnostics.Process]::Start($info)
        $originalRect=Read-ChengWitness 'ready' 4500
        "placementBefore=$originalRect"
    }
    $timer.Restart()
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
    $firstArea=[Probe]::Work()
    "firstHidden=$($timer.ElapsedMilliseconds)ms work=$firstArea expected=$expected"
    if($firstArea -ne $expected){throw "Tray hidden before reservation: $firstArea"}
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
    if($witness){
        $placedRect=Read-ChengWitness 'stage' 700
        if($placedRect -ne $expected){throw "Incorrect witness stage position $placedRect"}
        "placementDuring=$placedRect"
    }
    $guardian=Get-Process -Name ChengShell.Watchdog
    if($guardian.Path -ne "$PWD\dist\ChengShell.Watchdog.exe"){throw 'Wrong guardian'}
    # Retain the actual process objects and handles through exit.
    [void]$guardian.Handle
    [void]$owned.Handle
    "mode=$Mode startup=$($timer.ElapsedMilliseconds)ms before=$before during=$during"
    if([Probe]::IsWindowVisible($tray) -or $before -eq $during){throw 'Tray or AppBar not held'}
    $timer.Restart()
    switch($Mode){
        Script { & $restore.FullName; if($LASTEXITCODE){throw 'Restore command failed'} }
        Silent { & $restore.FullName; if($LASTEXITCODE){throw 'Restore command failed'} }
        Standalone { & $standalone; if($LASTEXITCODE){throw 'Standalone rescue failed'} }
        GuardianFreeze {
            if([Probe]::NtSuspendProcess($guardian.Handle) -ne 0){throw 'Watcher suspension failed'}
            [Probe]::Emergency()
        }
        GuardianHang {
            if([Probe]::NtSuspendProcess($guardian.Handle) -ne 0){throw 'Watcher suspension failed'}
            & $restore.FullName
            if($LASTEXITCODE){throw 'Watcher rescue failed'}
        }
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
    "hostExit=$($owned.ExitCode) watcherExit=$($guardian.ExitCode)"
    if($Mode -notin @('Guardian','GuardianHang','GuardianFreeze') -and $guardian.ExitCode -ne 0){
        throw 'Watcher did not finish its recovery path'
    }
    if($witness){
        $restoredRect=Read-ChengWitness 'restored' 1600
        if($restoredRect -ne $originalRect -or !$witness.WaitForExit(1200) -or $witness.ExitCode -ne 0){
            throw "Witness did not recover original placement $originalRect"
        }
        "placementAfter=$restoredRect"
    }
    if([Probe]::Work() -ne $before -or ![Probe]::IsWindowVisible($tray) -or [Probe]::IconsVisible() -ne $iconsBefore){throw 'Recovery regressed after exit'}
} finally {
    if($Mode -in @('GuardianHang','GuardianFreeze') -and $guardian -and !$guardian.HasExited){
        [void][Probe]::NtResumeProcess($guardian.Handle)
    }
    if($owned -and !$owned.HasExited){
        if($Mode -eq 'Hang'){[void][Probe]::NtResumeProcess($owned.Handle)}
        & $restore.FullName
        if(!$owned.WaitForExit(2000)){$owned.Kill()}
    }
    if(![Probe]::IsWindowVisible($tray) -or [Probe]::Work() -ne $before -or ![Probe]::IconsVisible()){ & $restore.FullName }
    if($witness){
        if(!$witness.HasExited){[void]$witness.CloseMainWindow();if(!$witness.WaitForExit(600)){$witness.Kill()}}
        $witness.Dispose()
    }
}
