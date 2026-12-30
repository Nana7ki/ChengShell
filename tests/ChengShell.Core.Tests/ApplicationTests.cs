using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using ChengShell.Native;
using Windows.Management.Deployment;
using Xunit;
using Xunit.Abstractions;
using Tracker=ChengShell.Native.Windows;

namespace ChengShell.Core.Tests;

public class ApplicationTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("explorer.exe","文件资源管理器","wenjianziyuanguanliqi")]
    [InlineData("wt.exe","Windows 终端","zhongduan")]
    [InlineData("WindowsTerminal.exe","Windows 终端","windowszhongduan")]
    [InlineData("et.exe","WPS 表格","biaoge")]
    [InlineData("wps.exe","WPS 文字","wenzi")]
    [InlineData("wpp.exe","WPS 演示","yanshi")]
    [InlineData("Weixin.exe","微信","weixin")]
    [InlineData("WeChat.exe","微信","weixin")]
    [InlineData("SystemSettings.exe","设置","shezhi")]
    [InlineData("notepad.exe","记事本","jishiben")]
    [InlineData("calc.exe","计算器","jisuanqi")]
    public void NativeLabelEnglishAndFullPinyin(string file,string expected,string pinyin)
    {
        string label=Applications.FriendlyName(Path.Combine(Path.GetFullPath("Apps"),file));
        Assert.Equal(expected,label);
        var key=new SearchKey(label);
        Assert.InRange(key.Score(Path.GetFileNameWithoutExtension(file).ToUpperInvariant()),650,1000);
        Assert.InRange(key.Score(pinyin),550,1000);
        Assert.Equal(0,key.Score("zzzzzzzz"));
    }

    [Theory]
    [InlineData("银行","yinhang")]
    [InlineData("行走","xingzou")]
    [InlineData("重庆","chongqing")]
    [InlineData("文件资源管理器","ziyuanguanli")]
    [InlineData("Windows 终端","zhongdu")]
    public void PolyphonicAndSubstring(string label,string query)=>Assert.Equal(550,new SearchKey(label).Score(query));

    [Fact]
    public void ShortcutAliasDoesNotReplaceLabel()
    {
        AppEntry entry=new("小工具","app.lnk","","util32");
        Assert.Equal("小工具",entry.Label);
        Assert.Equal(950,entry.Key.Score("Util32"));
        Assert.Equal(700,entry.Key.Score("xgj"));
    }

    [Fact]
    public void PackageIdentityOverridesExecutableName()
    {
        Assert.Equal("Codex",Applications.DisplayName("ChatGPT.exe","ChatGPT","OpenAI.Codex_abc!App"));
    }

    [Fact]
    public void ResolveWindowTargetPrefersExplorerShellAppAndExecutable()
    {
        string explorerExe=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe");
        string notepadExe=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"notepad.exe");
        var explorerWin=new AppWindow(1,"文件资源管理器","文档",explorerExe,"",null,true,false);
        Assert.Equal("explorer.exe",Applications.ResolveWindowTarget(explorerWin,[]));

        var uwpApp=new AppEntry("Windows 终端",@"shell:AppsFolder\Microsoft.WindowsTerminal_8wekyb3d8bbwe!App");
        string packagedExe=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"WindowsApps","Microsoft.WindowsTerminal","WindowsTerminal.exe");
        var uwpWin=new AppWindow(2,"Windows 终端","PowerShell",packagedExe,"",null,false,false)
        {
            AppId="Microsoft.WindowsTerminal_8wekyb3d8bbwe!App"
        };
        Assert.Equal(uwpApp.Target,Applications.ResolveWindowTarget(uwpWin,[uwpApp]));

        var win32Win=new AppWindow(3,"记事本","无标题",notepadExe,"",null,false,false);
        Assert.Equal(notepadExe,Applications.ResolveWindowTarget(win32Win,[]));
    }

    static (int Size,bool Alpha) Inspect(string url)
    {
        const string prefix="data:image/png;base64,";
        Assert.StartsWith(prefix,url,StringComparison.Ordinal);
        using var stream=new MemoryStream(Convert.FromBase64String(url[prefix.Length..]));
        using var bitmap=new Bitmap(stream);
        Assert.Equal(System.Drawing.Imaging.ImageFormat.Png.Guid,bitmap.RawFormat.Guid);
        Assert.Equal(bitmap.Width,bitmap.Height);
        bool transparent=false,visible=false;
        for(int x=0;x<bitmap.Width && !(visible && transparent);x++)
        for(int y=0;y<bitmap.Height;y++)
        {
            byte a=bitmap.GetPixel(x,y).A;
            visible|=a>100;
            transparent|=a==0;
        }
        Assert.True(visible);
        return (bitmap.Width,transparent);
    }

    [Fact]
    public void ShellFactoryAndExtractIconBothReadExplorer()
    {
        string exe=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe");
        var factory=ShellIcons.Factory(exe);
        Assert.NotNull(factory);
        var icon=Inspect(factory);
        output.WriteLine($"Explorer factory={icon.Size} alpha={icon.Alpha}");
        Assert.True(icon.Size>=256);
        Assert.True(icon.Alpha);
        Assert.True(Inspect(ShellIcons.Extract(exe,0)!).Size>=128);
        Assert.True(Tracker.IconFor(exe)!=ShellIcons.Default.Value);
    }

    [Fact]
    public void ManifestChoosesCorrectApplicationAndUnplatedLogo()
    {
        var root=Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory,Guid.NewGuid().ToString("N")));
        try
        {
            File.WriteAllText(Path.Combine(root.FullName,"AppxManifest.xml"),"""
              <Package xmlns="urn:base" xmlns:uap="urn:visual"><Applications>
              <Application Id="Other"><uap:VisualElements Square44x44Logo="Other.png"/></Application>
              <Application Id="Test"><uap:VisualElements Square44x44Logo="Icon.png"/></Application>
              </Applications></Package>
              """);
            foreach(var (name,size) in new[]{("Icon",44),("Icon.targetsize-128_altform-unplated",128),("Icon.scale-400_contrast-white",176)})
            {
                using var bitmap=new Bitmap(size,size);
                bitmap.SetPixel(1,1,Color.Green);
                bitmap.Save(Path.Combine(root.FullName,name+".png"),System.Drawing.Imaging.ImageFormat.Png);
            }
            string? logo=ShellIcons.ManifestLogo(root.FullName,"Pkg!Test");
            Assert.NotNull(logo);
            Assert.Equal((128,true),Inspect(logo));
            Assert.Null(ShellIcons.ManifestLogo(root.FullName,"Pkg!Other"));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void InstalledPackageLogos()
    {
        var packages=new PackageManager().FindPackagesForUser("");
        foreach(var p in packages.Where(p=>p.Id.Name is "Microsoft.WindowsTerminal" or "OpenAI.Codex" or "windows.immersivecontrolpanel"))
        {
            if(p.IsFramework || p.IsResourcePackage) continue;
            var logo=ShellIcons.ManifestLogo(p.InstalledLocation.Path,null);
            Assert.NotNull(logo);
            var (size,alpha)=Inspect(logo);
            output.WriteLine($"{p.Id.Name} manifest={size} alpha={alpha}");
            Assert.True(size>=96);
            Assert.True(alpha);
        }
    }

    [Fact]
    public void RealLauncherAndDock()
    {
        var apps=Applications.Scan();
        var home=LauncherHome.Select([new("文件资源管理器","explorer.exe",1)],apps.Select(a=>a.Home),[],1);
        Assert.InRange(home.Length,2,6);
        Assert.Contains(home,item=>item.Reason!="已固定" && Settings.AllowedPin(item.App.Target));
        Assert.All(home,item=>Assert.True(item.App.Utility>=0));
        Assert.Equal(home.Length,home.Select(x=>x.App.Label).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Contains(apps,x=>x.Label=="文件资源管理器");
        var codex=apps.FirstOrDefault(a=>a.Target.Contains(@"\OpenAI.Codex_",StringComparison.OrdinalIgnoreCase) &&
            a.Target.EndsWith("!App",StringComparison.OrdinalIgnoreCase));
        if(codex!=null)
        {
            Assert.InRange(codex.Key.Score("codex"),950,1000);
            Assert.True(Inspect(codex.Icon).Size>=96);
            output.WriteLine("Codex package launcher alias matched");
        }
        Assert.All(apps,a=>Assert.True(a.Icon.Length>0));
        Assert.DoesNotContain(apps,a=>a.Label.ToLowerInvariant() is "explorer" or "wt" or "et" or "wps" or "wpp" or "weixin");
        foreach(var app in apps.Where(a=>a.Label is "微信" or "QQ" or "Windows 终端" or "Codex" or "WPS 表格" or "设置"))
        {
            var (size,alpha)=Inspect(app.Icon);
            output.WriteLine($"{app.Label} pixels={size} alpha={alpha} default={app.Icon==ShellIcons.Default.Value}");
            Assert.True(app.Icon!=ShellIcons.Default.Value);
            Assert.True(size>=96);
            if(app.Label=="Windows 终端") Assert.True(app.Key.Score("wt")>=650 && app.Key.Score("zhongduan")>0);
            if(app.Label is "微信" or "QQ" && app.Target.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase))
            {
                string target=ShellIcons.Shortcut(app.Target).Target;
                Assert.EndsWith(".exe",target,StringComparison.OrdinalIgnoreCase);
                Assert.True(app.Icon==ShellIcons.Factory(target));
                Assert.True(Tracker.IconFor(app.Target)==Tracker.IconFor(target));
                Assert.True(alpha);
                output.WriteLine($"{app.Label} link matches exe");
            }
        }
        var windows=Tracker.Snapshot();
        int defaults=windows.Count(w=>w.Icon==ShellIcons.Default.Value);
        output.WriteLine($"apps={apps.Length} windows={windows.Length} defaultIcons={defaults}");
        var packaged=windows.Where(w=>w.Path.Contains(@"\OpenAI.Codex_",StringComparison.OrdinalIgnoreCase)).ToArray();
        output.WriteLine($"Codex package windows={packaged.Length} identified={packaged.Count(w=>w.Source==Source.Codex)}");
        Assert.True(packaged.All(w=>w.Source==Source.Codex));
        Assert.True(windows.Length>0);
        foreach(var w in windows)
        {
            Assert.True(w.Name.Length>0);
            Assert.True(Inspect(w.Icon).Size>=16);
            if(File.Exists(w.Path)) Assert.True(w.Icon!=ShellIcons.Default.Value);
        }
    }

    [DllImport("user32",CharSet=CharSet.Unicode)]
    static extern nint CreateWindowEx(int ex,string cls,string title,int style,int x,int y,int width,int height,
        nint parent,nint menu,nint instance,nint param);
    [DllImport("user32")] static extern bool DestroyWindow(nint hwnd);

    [Fact]
    public void ShellFlashToCallbackOnRunningMessengers()
    {
        nint owner=CreateWindowEx(0,"STATIC","",0,0,0,0,0,0,0,0,0);
        Assert.NotEqual(0,owner);
        try
        {
            using var windows=new Tracker(owner);
            using var sessions=new SessionFeed(_=>{});
            output.WriteLine(sessions.Status);
            Assert.Contains("HSHELL_FLASH 监听中",sessions.Status);
            Notice? received=null;
            windows.Notify+=n=>received=n;
            windows.Shell(0x8006,owner);
            Assert.Null(received);
            foreach(string name in new[]{"Weixin","WeChat","QQ"})
            foreach(var process in Process.GetProcessesByName(name))
            using(process)
            {
                nint hwnd=process.MainWindowHandle;
                if(hwnd==0) continue;
                received=null;
                long start=Stopwatch.GetTimestamp();
                windows.Shell(0x8006,hwnd);
                double ms=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                Assert.NotNull(received);
                Assert.Equal(Notice.Identify(name),received.Source);
                Assert.Equal(Channel.Flash,received.Channel);
                Assert.Equal((long)hwnd,received.Window);
                output.WriteLine($"{name} hook-to-callback={ms:F3} ms");
                Assert.True(ms<50);
            }
        }
        finally { DestroyWindow(owner); }
    }
}
