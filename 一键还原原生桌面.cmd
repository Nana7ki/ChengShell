@echo off
setlocal EnableExtensions DisableDelayedExpansion
set "ERRORLEVEL="
cd /d "%~dp0" || exit /b 1
set "DOTNET_BUNDLE_EXTRACT_BASE_DIR=%~dp0data\dotnet"
set "CS_RESTORE_SOURCE=%~f0"
set "CS_RESTORE_VALIDATE="
if /i "%~1"=="--validate" (
    if not exist "dist\ChengShell.Watchdog.exe" exit /b 3
    for %%F in ("dist\ChengShell.Watchdog.exe") do if %%~zF LEQ 0 exit /b 4
    if not exist "%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" exit /b 5
    set "CS_RESTORE_VALIDATE=1"
    goto fallback
)
if not exist "dist\ChengShell.Watchdog.exe" goto standalone
start "" /wait /b "%~dp0dist\ChengShell.Watchdog.exe" --restore
if "%errorlevel%"=="0" exit /b 0
goto fallback
:standalone
call :requestVisibleDesktop
if "%errorlevel%"=="0" exit /b 0
goto fallback

:requestVisibleDesktop
setlocal EnableExtensions EnableDelayedExpansion
rem An already-open ACK cannot belong to this request. Never block on a
rem read or a buffered write, even if the watcher is suspended.
2>nul (type nul >"\\.\pipe\ChengShell.Restore.v2.ack") && exit /b 1
2>nul (type nul >"\\.\pipe\ChengShell.Restore.v2.request") || exit /b 1
set "TIME="
set "tick=!TIME!"
set /a "before=1!tick:~6,2!*100+1!tick:~9,2!" >nul 2>&1 || exit /b 1
rem Centiseconds modulo one minute, plus a finite cap if the clock stalls.
for /l %%i in (1,1,8192) do (
    2>nul (type nul >"\\.\pipe\ChengShell.Restore.v2.ack") && exit /b 0
    set "tick=!TIME!"
    set /a "elapsed=(1!tick:~6,2!*100+1!tick:~9,2!-before+6000)%%6000" >nul 2>&1 || exit /b 1
    if !elapsed! geq 50 exit /b 1
)
exit /b 1

:fallback
rem The rescue code stays inside this file even if dist or .NET 8 is missing.
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -Command "$ErrorActionPreference='Stop'; $s=[IO.File]::ReadAllText($env:CS_RESTORE_SOURCE); Add-Type -TypeDefinition $s.Substring($s.IndexOf('using '+'System;',[StringComparison]::Ordinal)); if($env:CS_RESTORE_VALIDATE){exit 0}; exit [ChengRescue]::Run()"
exit /b %errorlevel%

using System;
using System.Diagnostics;
using System.Threading;
using System.Runtime.InteropServices;

public static class ChengRescue
{
    const string Signal = @"Local\ChengShell.Restore.v1";
    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int L,T,R,B; }
    [StructLayout(LayoutKind.Sequential)]
    struct Bar { public uint Size; public IntPtr Window; public uint Callback,Edge; public Rect Bounds; public IntPtr Param; }
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent,IntPtr after,string name,string title);
    [DllImport("user32")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    [DllImport("user32")] static extern int GetSystemMetrics(int id);
    [DllImport("user32")] static extern int GetDpiForSystem();
    [DllImport("user32")] static extern bool GetWindowRect(IntPtr h,out Rect rect);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32")] static extern bool ShowWindowAsync(IntPtr h,int mode);
    [DllImport("user32")] static extern bool InvalidateRect(IntPtr h,IntPtr rect,bool erase);
    [DllImport("user32")] static extern bool SystemParametersInfoW(int action,int param,ref Rect rect,int flags);
    [DllImport("user32")] static extern IntPtr SendMessageTimeoutW(IntPtr h,uint msg,UIntPtr w,IntPtr l,uint flags,uint timeout,out UIntPtr result);
    [DllImport("shell32")] static extern UIntPtr SHAppBarMessage(uint message,ref Bar bar);
    static readonly IntPtr Zero=IntPtr.Zero;

    static IntPtr Icons()
    {
        foreach(string cls in new[]{"Progman","WorkerW"})
        {
            IntPtr parent=Zero;
            while((parent=FindWindowEx(Zero,parent,cls,null))!=Zero)
            {
                IntPtr view=FindWindowEx(parent,Zero,"SHELLDLL_DefView",null);
                if(view==Zero) continue;
                IntPtr list=FindWindowEx(view,Zero,"SysListView32",null);
                if(list!=Zero) return list;
            }
        }
        return Zero;
    }

    static Rect Target(Rect current,Rect tray,int width,int height,bool visible)
    {
        Rect limits=new Rect { R=width,B=height };
        Bar bar=new Bar { Size=(uint)Marshal.SizeOf(typeof(Bar)) };
        if((SHAppBarMessage(4,ref bar).ToUInt64()&1)==0)
        {
            if(tray.R-tray.L>=tray.B-tray.T)
            {
                if(tray.T>height/2 && tray.T<height) limits.B=tray.T;
                else if(tray.B>0 && tray.B<height/2 && tray.T<=0) limits.T=tray.B;
            }
            else if(tray.L>width/2 && tray.L<width) limits.R=tray.L;
            else if(tray.R>0 && tray.R<width/2 && tray.L<=0) limits.L=tray.R;
        }
        // Match the legacy four-sided slot even when Explorer has already
        // brought the tray back. Preserve unrelated native AppBar reservations.
        double scale=GetDpiForSystem()/96d;
        int narrow=Math.Min(current.L,width-current.R),wide=Math.Max(current.L,width-current.R);
        bool stage=narrow==Math.Ceiling(18*scale) && current.T==Math.Ceiling(52*scale) &&
            (wide==narrow || (wide>=Math.Ceiling(204*scale) && wide<=Math.Ceiling(300*scale))) && height-current.B>=narrow;
        return visible && !stage && current.L>=limits.L && current.T>=limits.T && current.R<=limits.R &&
            current.B<=limits.B && current.R>current.L && current.B>current.T ? current : limits;
    }

    static bool Reapply()
    {
        var watch=Stopwatch.StartNew();
        bool first=true,confirmed=false,fromVisible=false;
        int width=0,height=0;
        Rect target=new Rect();
        do
        {
            IntPtr primary=FindWindowEx(Zero,Zero,"Shell_TrayWnd",null);
            int w=GetSystemMetrics(0),h=GetSystemMetrics(1);
            Rect tray,current=new Rect();
            bool measured=SystemParametersInfoW(48,0,ref current,0);
            bool visible=primary!=Zero && IsWindowVisible(primary);
            if((width!=w || height!=h || (!fromVisible && visible)) && measured && w>0 && h>0 && primary!=Zero &&
               GetWindowRect(primary,out tray) && tray.R>tray.L && tray.B>tray.T)
            {
                target=Target(current,tray,w,h,visible);
                fromVisible=visible;
                width=w;
                height=h;
            }
            bool ready=visible;
            foreach(string cls in new[]{"Shell_TrayWnd","Shell_SecondaryTrayWnd"})
            {
                IntPtr t=Zero;
                while((t=FindWindowEx(Zero,t,cls,null))!=Zero)
                {
                    if(first || !IsWindowVisible(t)) ShowWindowAsync(t,8);
                    ready &= IsWindowVisible(t);
                }
            }
            IntPtr list=Icons();
            if(list!=Zero && (first || !IsWindowVisible(list)))
            {
                ShowWindowAsync(list,8);
                InvalidateRect(list,Zero,true);
            }
            ready &= list!=Zero && IsWindowVisible(list) && measured && width==w && height==h && w>0 && h>0;
            if(measured && width==w && height==h && w>0 && h>0 && !target.Equals(current))
            {
                if(SystemParametersInfoW(47,0,ref target,0))
                    ThreadPool.QueueUserWorkItem(delegate {
                        UIntPtr unused;
                        SendMessageTimeoutW((IntPtr)0xFFFF,0x001A,(UIntPtr)47,Zero,2,20,out unused);
                    });
                ready=false;
            }
            if(ready && confirmed) return true;
            confirmed=ready;
            first=false;
            Thread.Sleep(20);
        } while(watch.ElapsedMilliseconds<1500);
        return false;
    }

    public static int Run()
    {
        IntPtr old=SetThreadDpiAwarenessContext(new IntPtr(-4));
        if(old==Zero) return 5;
        try
        {
            EventWaitHandle request;
            if(EventWaitHandle.TryOpenExisting(Signal,out request))
            {
                using(request)
                {
                    request.Set();
                    var watch=Stopwatch.StartNew();
                    while(request.WaitOne(0) && watch.ElapsedMilliseconds<700) Thread.Sleep(20);
                }
            }
            if(!Reapply()) return 6;
            if(EventWaitHandle.TryOpenExisting(Signal,out request))
                using(request) if(request.WaitOne(0)) return 7;
            return 0;
        }
        finally { SetThreadDpiAwarenessContext(old); }
    }
}
