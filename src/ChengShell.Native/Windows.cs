using System.Text;
using System.Text.RegularExpressions;

namespace ChengShell.Native;

public record AppWindow(long Id,string Name,string Title,string Path,string Icon,Source? Source,bool Active,bool Minimized)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public int ProcessId {get;init;}
    [System.Text.Json.Serialization.JsonIgnore] public long Started {get;init;}
    [System.Text.Json.Serialization.JsonIgnore] public string? AppId {get;init;}
    public string Target {get;init;} = "";
    public long Instance {get;init;}
}

public sealed class Windows : IDisposable
{
    delegate void Hook(nint hook,uint kind,nint h,int obj,int child,uint thread,uint time);
    delegate bool Visitor(nint h,nint data);
    [DllImport("user32")] static extern bool EnumWindows(Visitor callback,nint data);
    [DllImport("user32",CharSet=CharSet.Unicode)] static extern int GetWindowText(nint h,StringBuilder title,int length);
    [DllImport("user32")] static extern nint GetWindow(nint h,int relation);
    [DllImport("user32")] static extern nint SetWinEventHook(uint first,uint last,nint module,Hook callback,uint pid,uint tid,uint flags);
    [DllImport("user32")] static extern bool UnhookWinEvent(nint hook);
    [DllImport("user32")] static extern bool RegisterShellHookWindow(nint h);
    [DllImport("user32")] static extern bool DeregisterShellHookWindow(nint h);
    [DllImport("kernel32")] static extern nint OpenProcess(uint access,bool inherit,int pid);
    [DllImport("kernel32",CharSet=CharSet.Unicode)] static extern bool QueryFullProcessImageName(nint process,uint flags,StringBuilder path,ref int count);
    [DllImport("kernel32")] static extern bool CloseHandle(nint handle);
    [DllImport("kernel32")] static extern bool GetProcessTimes(nint process,out long created,out long exit,out long kernel,out long user);
    internal static long Started(int pid)
    {
        var handle=OpenProcess(0x1000,false,pid);
        if(handle==0) return 0;
        try { return GetProcessTimes(handle,out var time,out _,out _,out _)?time:0; }
        finally { CloseHandle(handle); }
    }
    static int registered;
    bool disposed;
    internal static bool FlashActive=>Volatile.Read(ref registered)>0;
    [DllImport("user32",CharSet=CharSet.Unicode)] public static extern int RegisterWindowMessage(string text);
    [DllImport("kernel32",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int GetApplicationUserModelId(nint process,ref int count,StringBuilder id);
    readonly Hook callback;
    readonly List<nint> hooks=[];
    readonly nint owner;
    public readonly int ShellMessage=RegisterWindowMessage("SHELLHOOK");
    public event Action? Changed;
    public event Action<nint>? ForegroundMoved;
    public event Action<long>? Destroyed;
    public event Action<Notice>? Notify;
    public event Action<bool>? Fullscreen;
    public Windows(nint h)
    {
        owner=h;
        callback=OnEvent;
        if(!RegisterShellHookWindow(owner)) throw new InvalidOperationException("RegisterShellHookWindow");
        try
        {
            foreach(uint kind in new uint[]{3,0x8000,0x8001,0x8002,0x8003,0x800B,0x800C,0x16,0x17})
            {
                var hook=SetWinEventHook(kind,kind,0,callback,0,0,2);
                if(hook==0) throw new InvalidOperationException("SetWinEventHook");
                hooks.Add(hook);
            }
            Interlocked.Increment(ref registered);
        }
        catch
        {
            ReleaseHooks();
            throw;
        }
    }
    void OnEvent(nint _,uint kind,nint h,int obj,int child,uint thread,uint time)
    {
        if(obj!=0 || child!=0 || h==0 || (Desktop.GetWindowLongW(h,-16)&0x40000000)!=0) return;
        if(kind==0x8001) Destroyed?.Invoke(h);
        if(kind is 3 or 0x800B)
        {
            if(h==Desktop.GetForegroundWindow())
            {
                Fullscreen?.Invoke(FullscreenGuard.Active(h));
                ForegroundMoved?.Invoke(h);
            }
            if(kind==0x800B) return;
        }
        if(kind==0x800C && Regex.IsMatch(Title(h),@"^(?:[\[(（【]\d+\+?[\])）】]|.*条新消息)")) Flash(h,Channel.Title);
        Changed?.Invoke();
    }
    public void Shell(int code,nint window)
    {
        if(code==0x8006) Flash(window,Channel.Flash);
        if(code is 1 or 2 or 4 or 6 or 0x8004) Changed?.Invoke();
    }
    static string Title(nint h)
    {
        var b=new StringBuilder(512);
        GetWindowText(h,b,b.Capacity);
        return b.ToString();
    }
    static string ImagePath(int pid,out string? appId)
    {
        appId=null;
        nint process=OpenProcess(0x1000,false,pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if(process==0) return "";
        try
        {
            var path=new StringBuilder(1024);
            int count=path.Capacity;
            if(GetApplicationUserModelId(process,ref count,path)==0 && path.Length>0) appId=path.ToString();
            path.Clear();
            count=path.Capacity;
            return QueryFullProcessImageName(process,0,path,ref count) ? path.ToString() : "";
        }
        finally { CloseHandle(process); }
    }
    void Flash(nint h,Channel channel)
    {
        try
        {
            Desktop.GetWindowThreadProcessId(h,out int pid);
            if(pid==0) return;
            // Deliver on the shell hook immediately, independent of icon lookup,
            // the 65 ms window refresh debounce, and database availability.
            var name=ImagePath(pid,out var appId);
            if(name.Length==0)
            {
                using var p=Process.GetProcessById(pid);
                name=p.ProcessName;
            }
            if(Notice.IsAuxiliaryId(appId)) return;
            if((Notice.Identify(appId)??Notice.Identify(name)) is {} source && source is Source.Weixin or Source.QQ)
                Notify?.Invoke(new(source,channel,"有新消息","点击前往查看",h));
        }
        catch(Exception e) when (e is InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception) { }
    }
    public static string IconFor(string path,string? appId=null)=>ShellIcons.For(path,appId:appId);
    public static string? RunningExeFor(Source source)
    {
        var processes=Process.GetProcesses();
        try
        {
            foreach(var p in processes)
            {
                try
                {
                    var path=ImagePath(p.Id,out var appId);
                    var raw=path.Length>0 ? Path.GetFileNameWithoutExtension(path) : p.ProcessName;
                    if((Notice.Identify(appId)??Notice.Identify(raw))==source && path.Length>0 && File.Exists(path))
                        return path;
                }
                catch(Exception e) when(e is InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception) { }
            }
        }
        finally { foreach(var p in processes) p.Dispose(); }
        return null;
    }

    public static AppWindow[] Snapshot()
    {
        List<AppWindow> result=[];
        nint active=Desktop.GetForegroundWindow();
        EnumWindows((h,_)=>{
            int ex=Desktop.GetWindowLongW(h,-20);
            if(!Taskbar.IsWindowVisible(h) || (ex&0x80)!=0 ||
                (((ex&0x08000000)!=0 || GetWindow(h,4)!=0) && (ex&0x40000)==0)) return true;
            Desktop.DwmGetWindowAttribute(h,14,out int cloaked,4);
            Desktop.GetWindowThreadProcessId(h,out int pid);
            if(cloaked!=0 || pid==Environment.ProcessId || h==Desktop.FindWindow("Progman")) return true;
            var title=Title(h);
            if(string.IsNullOrWhiteSpace(title)) return true;
            try
            {
                string path=ImagePath(pid,out var appId);
                if(path.EndsWith(@"\ApplicationFrameHost.exe",StringComparison.OrdinalIgnoreCase))
                {
                    nint child=Desktop.FindWindowEx(h,0,"Windows.UI.Core.CoreWindow");
                    if(child!=0 && Desktop.GetWindowThreadProcessId(child,out int childPid)!=0)
                    {
                        var childPath=ImagePath(childPid,out var childId);
                        if(childPath.Length>0) { path=childPath; appId=childId; }
                    }
                }
                string raw=Path.GetFileNameWithoutExtension(path);
                if(raw.Length==0)
                {
                    using var p=Process.GetProcessById(pid);
                    raw=p.ProcessName;
                }
                var source=Notice.Identify(appId)??Notice.Identify(raw);
                string name=Applications.DisplayName(path,raw,appId);
                string icon=ShellIcons.For(path,h,appId);
                result.Add(new AppWindow(h,name,title,path,icon,source,h==active,Desktop.IsIconic(h)){ProcessId=pid,Started=Started(pid),AppId=appId});
            }
            catch(Exception e) when (e is InvalidOperationException or ArgumentException or System.ComponentModel.Win32Exception) { }
            return true;
        },0);
        return result.ToArray();
    }
    public void Dispose()
    {
        if(disposed) return;
        disposed=true;
        Interlocked.Decrement(ref registered);
        ReleaseHooks();
    }
    void ReleaseHooks()
    {
        DeregisterShellHookWindow(owner);
        foreach(var h in hooks) UnhookWinEvent(h);
        GC.KeepAlive(callback);
    }
}
