using System.Management;
using System.Collections.Concurrent;
using EnumerationOptions=System.IO.EnumerationOptions;
using System.Net.NetworkInformation;
using System.Text;
using System.Drawing;
using System.Drawing.Imaging;
using Microsoft.Win32;
using Windows.Management.Deployment;

namespace ChengShell.Native;

public record Picture(string Path,string Thumb,string Color);
public static class Pictures
{
    [DllImport("user32",EntryPoint="SystemParametersInfoW",CharSet=CharSet.Unicode)]
    static extern bool Read(int action,int size,StringBuilder value,int flags);
    [DllImport("user32",EntryPoint="SystemParametersInfoW",CharSet=CharSet.Unicode)]
    static extern bool Write(int action,int size,string value,int flags);
    public static string Wallpaper()
    {
        var s=new StringBuilder(32768);
        Read(115,s.Capacity,s,0);
        return s.ToString();
    }
    public static bool Set(string file) => Write(20,0,file,3);
    public static (string Url,string Color) Thumbnail(Stream stream,int size)
    {
        using var img=Image.FromStream(stream);
        using var scaled=new Bitmap(img,size,Math.Clamp((int)((double)img.Height*size/img.Width),1,size*2));
        using var sample=new Bitmap(scaled,32,24);
        var seed=Palette.Extract(from y in Enumerable.Range(0,24)
                                 from x in Enumerable.Range(0,32)
                                 let c=sample.GetPixel(x,y) select new Rgb(c.R,c.G,c.B));
        using var data=new MemoryStream();
        scaled.Save(data,ImageFormat.Jpeg);
        return ("data:image/jpeg;base64,"+Convert.ToBase64String(data.ToArray()),seed.Hex);
    }
    public static Picture? Load(string file)
    {
        try
        {
            using var stream=File.OpenRead(file);
            var (url,color)=Thumbnail(stream,208);
            return new(file,url,color);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or OutOfMemoryException) {return null;}
    }
    public static Picture[] Gallery(string? folder)
    {
        var path=folder??Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"Web","Wallpaper");
        var opts=new EnumerationOptions { RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint };
        return Directory.Exists(path) ? Directory.EnumerateFiles(path,"*",opts)
            .Where(p=>Path.GetExtension(p).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp")
            .Take(32).Select(Load).OfType<Picture>().ToArray() : [];
    }
}

public sealed class SystemStats
{
    [StructLayout(LayoutKind.Sequential)]
    struct Power { public byte Line,Flags,Percent,Saver; public int Life,Full; }
    [DllImport("kernel32")] static extern bool GetSystemPowerStatus(out Power status);
    long previous,down,up;
    public object Sample()
    {
        long received=0,sent=0,now=Environment.TickCount64;
        bool wifi=false,online=false;
        foreach(var n in NetworkInterface.GetAllNetworkInterfaces())
        {
            if(n.OperationalStatus!=OperationalStatus.Up || n.NetworkInterfaceType is not
                (NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet)) continue;
            try
            {
                var stats=n.GetIPStatistics();
                received+=stats.BytesReceived;
                sent+=stats.BytesSent;
                wifi|=n.NetworkInterfaceType==NetworkInterfaceType.Wireless80211;
                online=true;
            }
            catch(NetworkInformationException) { }
        }
        GetSystemPowerStatus(out var power);
        long Speed(long value)=>previous==0 ? 0 : Math.Max(0,value*1000/Math.Max(1,now-previous));
        var sample=new {down=Speed(received-down),up=Speed(sent-up),wifi,online,
            input=Desktop.Input,battery=power.Percent<=100?(int?)power.Percent:null,charging=(power.Flags&8)!=0,ac=power.Line==1};
        previous=now;
        down=received;
        up=sent;
        return sample;
    }
    public static int? Brightness(int? set=null)
    {
        try
        {
            using var query=new ManagementObjectSearcher(@"root\WMI","SELECT * FROM WmiMonitorBrightness"+(set!=null?"Methods":""));
            using var results=query.Get();
            foreach(ManagementObject monitor in results)
            {
                using(monitor)
                {
                    if(set==null) return Convert.ToInt32(monitor["CurrentBrightness"]);
                    monitor.InvokeMethod("WmiSetBrightness",[0u,(byte)Math.Clamp(set.Value,0,100)]);
                }
            }
            return set;
        }
        catch(Exception) { return null; }
    }
}

public record AppEntry(string Label,string Target,string Icon="")
{
    public SearchKey Key {get;}=new(Label);
    public HomeApp Home {get;}=new(Label,Target,LauncherHome.Utility(Label,Target));
    internal AppEntry(string label,string target,string icon,string alias) : this(label,target,icon)
    {
        Key=new(label,alias);
        Home=new(label,target,LauncherHome.Utility(label,target,alias));
    }
    public void Open()=>Process.Start(new ProcessStartInfo(Target){UseShellExecute=true});
}
public static class Applications
{
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct ShellFileInfo
    {
        public nint Icon;
        public int Index;
        public uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=260)] public string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=80)] public string TypeName;
    }
    [DllImport("shell32",CharSet=CharSet.Unicode)]
    static extern nint SHGetFileInfo(string file,uint attributes,out ShellFileInfo info,uint size,uint flags);
    static readonly ConcurrentDictionary<string,string> shortcuts=new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<string,string> descriptions=new(StringComparer.OrdinalIgnoreCase);
    static readonly ConcurrentDictionary<string,string> packages=new(StringComparer.OrdinalIgnoreCase);

    static string LinkName(string file)
    {
        const uint displayName=0x200;
        if(SHGetFileInfo(file,0,out var info,(uint)Marshal.SizeOf<ShellFileInfo>(),displayName)!=0 &&
            !string.IsNullOrWhiteSpace(info.DisplayName))
            return info.DisplayName.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase) ? info.DisplayName[..^4] : info.DisplayName;
        return Path.GetFileNameWithoutExtension(file);
    }

    // Shared with callers that need the same label for a pin and a running app.
    public static string FriendlyName(string path)
    {
        if(path.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase))
            return ShortcutName(LinkName(path),ShellIcons.Shortcut(path).Target);
        return DisplayName(path,Path.GetFileNameWithoutExtension(path),null);
    }
    static string ShortcutName(string display,string target)
    {
        string raw=Path.GetFileNameWithoutExtension(target);
        if(display.Equals(raw,StringComparison.OrdinalIgnoreCase) || AppNames.Known(display)!=null)
            return AppNames.Known(display)??DisplayName(target,raw,null);
        return display;
    }
    internal static string DisplayName(string path,string raw,string? appId)
    {
        if(Notice.Identify(appId)==Source.Codex) return "Codex";
        if(AppNames.Known(raw) is {} known) return known;
        if(appId!=null && packages.TryGetValue(appId,out var app)) return app;
        if(path.Length==0) return raw;
        if(shortcuts.TryGetValue(path,out var shortcut)) return shortcut;
        return descriptions.GetOrAdd(path,file=>{
            try
            {
                var info=FileVersionInfo.GetVersionInfo(file);
                foreach(string? label in new[]{info.FileDescription,info.ProductName})
                    if(!string.IsNullOrWhiteSpace(label) && !label.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))
                        return label.Trim();
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
            return raw;
        });
    }
    static string PackageLabel(string appId,string name)
    {
        if(appId.StartsWith("Microsoft.WindowsTerminal_",StringComparison.OrdinalIgnoreCase) &&
            appId.EndsWith("!App",StringComparison.OrdinalIgnoreCase)) return "Windows 终端";
        if(Notice.Identify(appId)==Source.Weixin) return "微信";
        return AppNames.Known(name)??name;
    }

    static bool IsBrowserExe(string path)
    {
        if(string.IsNullOrWhiteSpace(path)) return false;
        string name=Path.GetFileName(path);
        return name.Equals("msedge.exe",StringComparison.OrdinalIgnoreCase) ||
            name.Equals("msedge_proxy.exe",StringComparison.OrdinalIgnoreCase) ||
            name.Equals("chrome.exe",StringComparison.OrdinalIgnoreCase) ||
            name.Equals("chrome_proxy.exe",StringComparison.OrdinalIgnoreCase);
    }

    static bool IsBrowserProxy(string linkTarget,string windowPath)
    {
        if(string.IsNullOrWhiteSpace(linkTarget) || string.IsNullOrWhiteSpace(windowPath)) return false;
        if(linkTarget.Equals(windowPath,StringComparison.OrdinalIgnoreCase)) return true;
        string a=Path.GetFileName(linkTarget),b=Path.GetFileName(windowPath);
        bool aEdge=a.Equals("msedge.exe",StringComparison.OrdinalIgnoreCase) || a.Equals("msedge_proxy.exe",StringComparison.OrdinalIgnoreCase);
        bool bEdge=b.Equals("msedge.exe",StringComparison.OrdinalIgnoreCase) || b.Equals("msedge_proxy.exe",StringComparison.OrdinalIgnoreCase);
        if(aEdge && bEdge) return true;
        bool aChrome=a.Equals("chrome.exe",StringComparison.OrdinalIgnoreCase) || a.Equals("chrome_proxy.exe",StringComparison.OrdinalIgnoreCase);
        bool bChrome=b.Equals("chrome.exe",StringComparison.OrdinalIgnoreCase) || b.Equals("chrome_proxy.exe",StringComparison.OrdinalIgnoreCase);
        return aChrome && bChrome;
    }

    public static string ResolveWindowTarget(AppWindow win,IEnumerable<AppEntry> installed)
    {
        var list=installed as AppEntry[] ?? installed.ToArray();
        if(win.Path.EndsWith(@"\explorer.exe",StringComparison.OrdinalIgnoreCase) ||
            win.Path.Equals("explorer.exe",StringComparison.OrdinalIgnoreCase))
            return "explorer.exe";

        if(!string.IsNullOrWhiteSpace(win.AppId))
        {
            string shellTarget=@"shell:AppsFolder\"+win.AppId;
            var byAppId=list.FirstOrDefault(a=>a.Target.Equals(shellTarget,StringComparison.OrdinalIgnoreCase));
            if(byAppId!=null) return byAppId.Target;
            if(Settings.AllowedPin(shellTarget) &&
                (win.Path.Contains(@"\WindowsApps\",StringComparison.OrdinalIgnoreCase) || !Settings.AllowedPin(win.Path)))
                return shellTarget;
        }

        var byName=list.FirstOrDefault(a=>a.Label.Equals(win.Name,StringComparison.OrdinalIgnoreCase) && Settings.AllowedPin(a.Target));
        if(byName!=null)
        {
            if(byName.Target.Equals(win.Path,StringComparison.OrdinalIgnoreCase) ||
                byName.Target.StartsWith(@"shell:AppsFolder\",StringComparison.OrdinalIgnoreCase))
                return byName.Target;
            if(byName.Target.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase))
            {
                string linkTarget=ShellIcons.Shortcut(byName.Target).Target;
                if(linkTarget.Equals(win.Path,StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrEmpty(linkTarget) || IsBrowserProxy(linkTarget,win.Path))
                    return byName.Target;
            }
        }

        if(IsBrowserExe(win.Path) && !string.IsNullOrWhiteSpace(win.Title))
        {
            var pwa=list.FirstOrDefault(a=>
                a.Target.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase) &&
                (a.Label.Equals(win.Title,StringComparison.OrdinalIgnoreCase) ||
                 win.Title.StartsWith(a.Label+" - ",StringComparison.OrdinalIgnoreCase)) &&
                IsBrowserProxy(ShellIcons.Shortcut(a.Target).Target,win.Path) &&
                Settings.AllowedPin(a.Target));
            if(pwa!=null) return pwa.Target;
        }

        return Settings.AllowedPin(win.Path) ? win.Path : "";
    }

    public static AppEntry[] Scan()
    {
        Dictionary<string,AppEntry> items=new(StringComparer.OrdinalIgnoreCase);
        foreach(var dir in new[]{Environment.SpecialFolder.Programs,Environment.SpecialFolder.CommonPrograms})
        {
            var root=Environment.GetFolderPath(dir);
            if(!Directory.Exists(root)) continue;
            var opts=new EnumerationOptions { RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint };
            foreach(var file in Directory.EnumerateFiles(root,"*.lnk",opts))
            {
                var link=ShellIcons.Shortcut(file);
                string label=ShortcutName(LinkName(file),link.Target);
                if(items.ContainsKey(label)) continue;
                var alias=Path.GetFileNameWithoutExtension(link.Target);
                if(link.Target.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) &&
                    !label.StartsWith("卸载") && !label.StartsWith("Uninstall",StringComparison.OrdinalIgnoreCase))
                    shortcuts.TryAdd(link.Target,label);
                items.Add(label,new(label,file,ShellIcons.For(file,shortcut:link),alias));
            }
        }
        foreach(var hive in new[]{Registry.CurrentUser,Registry.LocalMachine})
        {
            using var key=hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths");
            if(key==null) continue;
            foreach(string id in key.GetSubKeyNames())
            {
                try
                {
                    using var entry=key.OpenSubKey(id);
                    if(entry?.GetValue(null) is not string raw) continue;
                    string file=Environment.ExpandEnvironmentVariables(raw.Trim('"'));
                    if(!File.Exists(file) || !id.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)) continue;
                    string alias=Path.GetFileNameWithoutExtension(id);
                    string label=DisplayName(file,alias,null);
                    if(!items.ContainsKey(label)) items.Add(label,new(label,file,Windows.IconFor(file),alias));
                }
                catch(UnauthorizedAccessException) { }
            }
        }
        try
        {
            var manager=new PackageManager();
            foreach(var pack in manager.FindPackagesForUser(""))
            {
                if(pack.IsFramework || pack.IsResourcePackage) continue;
                try
                {
                    foreach(var app in pack.GetAppListEntries())
                    {
                        string id=app.AppUserModelId;
                        string name=PackageLabel(id,app.DisplayInfo.DisplayName);
                        if(string.IsNullOrWhiteSpace(name) || items.ContainsKey(name)) continue;
                        packages[id]=name;
                        string target=@"shell:AppsFolder\"+id;
                        string icon=ShellIcons.For(target,appId:id,root:pack.InstalledLocation.Path);
                        var alias=Notice.Identify(id)==Source.Codex && id.EndsWith("!App",StringComparison.OrdinalIgnoreCase)
                            ? "Codex" : "";
                        items.Add(name,new(name,target,icon,alias));
                    }
                }
                catch(Exception) { /* optional packages can disappear during discovery */ }
            }
        }
        catch(Exception e) when(e is UnauthorizedAccessException or COMException) { }
        var explorer=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe");
        if(File.Exists(explorer)) items.TryAdd(FriendlyName(explorer),new(FriendlyName(explorer),explorer,Windows.IconFor(explorer)));
        return items.Values.ToArray();
    }
}
