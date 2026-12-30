@echo off
setlocal
cd /d "%~dp0" || exit /b 1
set "DOTNET_BUNDLE_EXTRACT_BASE_DIR=%~dp0data\dotnet"
if /i "%~1"=="--validate" (
    if not exist "dist\ChengShell.Watchdog.exe" exit /b 3
    for %%F in ("dist\ChengShell.Watchdog.exe") do if %%~zF LEQ 0 exit /b 4
    if not exist "%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" exit /b 5
    exit /b 0
)
if not exist "dist\ChengShell.Watchdog.exe" goto fallback
start "" /wait /b "%~dp0dist\ChengShell.Watchdog.exe" --restore
if not errorlevel 1 exit /b 0
:fallback
powershell.exe -NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -Command "try { $e=[Threading.EventWaitHandle]::OpenExisting('Local\ChengShell.Restore.v1'); [void]$e.Set(); exit 0 } catch {};$q=[char]34; $m='[DllImport(@user32.dll@)] public static extern IntPtr FindWindowEx(IntPtr p,IntPtr a,string c,string n); [DllImport(@user32.dll@)] public static extern bool ShowWindowAsync(IntPtr h,int s);'; Add-Type -Name Trays -Namespace CS -MemberDefinition ($m.Replace([char]64,$q)); foreach($cls in 'Shell_TrayWnd','Shell_SecondaryTrayWnd'){$h=[IntPtr]::Zero;while(($h=[CS.Trays]::FindWindowEx([IntPtr]::Zero,$h,$cls,[NullString]::Value)) -ne [IntPtr]::Zero){[void][CS.Trays]::ShowWindowAsync($h,8)}};foreach($cls in 'Progman','WorkerW'){$h=[IntPtr]::Zero;while(($h=[CS.Trays]::FindWindowEx([IntPtr]::Zero,$h,$cls,[NullString]::Value)) -ne [IntPtr]::Zero){$v=[CS.Trays]::FindWindowEx($h,[IntPtr]::Zero,'SHELLDLL_DefView',[NullString]::Value);if($v -eq [IntPtr]::Zero){continue};$lv=[CS.Trays]::FindWindowEx($v,[IntPtr]::Zero,'SysListView32',[NullString]::Value);if($lv -ne [IntPtr]::Zero){[void][CS.Trays]::ShowWindowAsync($lv,8);exit 0}}}"
exit /b %errorlevel%
