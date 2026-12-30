using System.Collections.Concurrent;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace ChengShell.Native;

internal static class ShellIcons
{
    [ComImport,Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(Size size,uint flags,out nint bitmap);
    }
    [DllImport("shell32",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int SHCreateItemFromParsingName(string name,nint context,in Guid iid,out IShellItemImageFactory factory);
    [DllImport("gdi32")] static extern bool DeleteObject(nint obj);
    [DllImport("user32",EntryPoint="GetClassLongPtrW")] static extern nint GetClassLongPtr(nint hwnd,int index);
    [DllImport("shell32",CharSet=CharSet.Unicode)]
    static extern uint ExtractIconEx(string path,int index,out nint large,out nint small,uint count);
    [DllImport("user32",CharSet=CharSet.Unicode,EntryPoint="PrivateExtractIconsW")]
    static extern uint PrivateExtractIcons(string path,int index,int width,int height,nint[] icons,uint[] ids,uint count,uint flags);
    [DllImport("user32")] static extern bool DestroyIcon(nint icon);

    [ComImport,Guid("000214F9-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLinkW
    {
        void GetPath([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder path,int length,nint findData,int flags);
        void GetIDList();
        void SetIDList();
        void GetDescription();
        void SetDescription();
        void GetWorkingDirectory();
        void SetWorkingDirectory();
        void GetArguments();
        void SetArguments();
        void GetHotkey();
        void SetHotkey();
        void GetShowCmd();
        void SetShowCmd();
        void GetIconLocation([Out,MarshalAs(UnmanagedType.LPWStr)] StringBuilder path,int length,out int index);
    }

    internal record struct Link(string Target,string Icon,int Index);
    internal static Link Shortcut(string path)
    {
        // Load only: never Resolve (which can prompt, search or update the link).
        object? obj=null;
        try
        {
            var cls=Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"),true)!;
            obj=Activator.CreateInstance(cls)!;
            ((IPersistFile)obj).Load(path,0);
            var link=(IShellLinkW)obj;
            var target=new StringBuilder(32768);
            var icon=new StringBuilder(1024);
            link.GetPath(target,target.Capacity,0,4);
            link.GetIconLocation(icon,icon.Capacity,out int index);
            return new(Expand(target),Expand(icon),index);
        }
        catch(Exception e) when(e is COMException or IOException or UnauthorizedAccessException or ArgumentException)
        { return new("","",0); }
        finally { if(obj!=null) Marshal.ReleaseComObject(obj); }

        static string Expand(StringBuilder value)
        {
            string full=Environment.ExpandEnvironmentVariables(value.ToString().Trim('"'));
            return Path.IsPathFullyQualified(full) && !full.StartsWith(@"\\") ? full : "";
        }
    }

    static readonly ConcurrentDictionary<string,string> cache=new(StringComparer.OrdinalIgnoreCase);
    internal static readonly Lazy<string> Default=new(()=>Encode(SystemIcons.Application.Handle)!);
    internal static string For(string path,nint hwnd=0,string? appId=null,string? root=null,Link? shortcut=null)
    {
        if(string.Equals(path,"explorer.exe",StringComparison.OrdinalIgnoreCase))
            path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),path);
        Link link=shortcut??(path.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase) ? Shortcut(path) : new(path,"",0));
        string target=link.Target;
        if(target.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase)) target="";
        string? item=string.IsNullOrEmpty(appId) ? null : @"shell:AppsFolder\"+appId;
        bool customLinkIcon=link.Icon.Length>0 && !link.Icon.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase) &&
            !link.Icon.StartsWith(@"\\") && !string.Equals(link.Icon,target,StringComparison.OrdinalIgnoreCase);
        string key=item??(customLinkIcon ? $"{target}|{link.Icon}#{link.Index}" : target);
        if(key.Length!=0 && cache.TryGetValue(key,out var cached)) return cached;
        // Never ask Shell for an image of the shortcut itself: it can include
        // the shortcut arrow even with SIIGBF_ICONONLY.
        string? image=customLinkIcon ? Try(()=>Extract(link.Icon,link.Index)) : null;
        if(image==null) image=Try(()=>Factory(item??target));
        if(image==null) image=Try(()=>(root??PackageRoot(target)) is {} folder ? ManifestLogo(folder,appId) : null);
        if(image==null && hwnd!=0) image=Try(()=>WindowIcon(hwnd));
        if(image==null && link.Icon.Length>0 && !link.Icon.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase))
            image=Try(()=>Extract(link.Icon,link.Index));
        if(image==null && target.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))
            image=Try(()=>Extract(target,0));
        if(image==null) return Default.Value;
        if(key.Length!=0 && cache.Count<512) cache.TryAdd(key,image);
        return image;
    }

    static string? Try(Func<string?> read)
    {
        try { return read(); }
        catch(Exception e) when(e is ExternalException or ArgumentException or InvalidOperationException
            or IOException or UnauthorizedAccessException or XmlException or NotSupportedException or OutOfMemoryException)
        { return null; }
    }

    internal static string? Factory(string path)
    {
        if(path.Length==0 || path.StartsWith(@"\\") || path.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase)) return null;
        if(SHCreateItemFromParsingName(path,0,typeof(IShellItemImageFactory).GUID,out var factory)<0) return null;
        nint raw=0;
        try
        {
            const uint biggerSizeOk=1,iconOnly=4;
            if(factory.GetImage(new Size(256,256),biggerSizeOk|iconOnly,out raw)<0 || raw==0) return null;
            var source=System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(raw,0,System.Windows.Int32Rect.Empty,
                System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            var png=new System.Windows.Media.Imaging.PngBitmapEncoder();
            png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(source));
            using var data=new MemoryStream();
            png.Save(data);
            return Url(data);
        }
        finally
        {
            if(raw!=0) DeleteObject(raw);
            Marshal.ReleaseComObject(factory);
        }
    }

    static string? PackageRoot(string path)
    {
        if(!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\")) return null;
        var dir=Path.GetDirectoryName(path);
        for(int i=0;i<6 && !string.IsNullOrEmpty(dir);i++,dir=Path.GetDirectoryName(dir))
            if(File.Exists(Path.Combine(dir,"AppxManifest.xml"))) return dir;
        return null;
    }

    internal static string? ManifestLogo(string root,string? appId)
    {
        string manifest=Path.Combine(root,"AppxManifest.xml");
        if(!File.Exists(manifest)) return null;
        using var xml=XmlReader.Create(manifest,new XmlReaderSettings {DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null});
        var apps=XDocument.Load(xml).Descendants().Where(n=>n.Name.LocalName=="Application");
        string? id=appId?.Split('!').Last();
        var app=id==null ? apps.FirstOrDefault() :
            apps.FirstOrDefault(a=>string.Equals((string?)a.Attribute("Id"),id,StringComparison.OrdinalIgnoreCase));
        var visual=app?.Elements().FirstOrDefault(e=>e.Name.LocalName=="VisualElements");
        if(visual==null) return null;
        List<(string Path,int Rank)> candidates=[];
        foreach(string attr in new[]{"Square44x44Logo","Square150x150Logo","Logo"})
        {
            if((string?)visual.Attribute(attr) is not {Length:>0} relative || Path.IsPathRooted(relative)) continue;
            string file=Path.GetFullPath(relative,root);
            if(!file.StartsWith(Path.TrimEndingDirectorySeparator(root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)) continue;
            string folder=Path.GetDirectoryName(file)!;
            if(!Directory.Exists(folder)) continue;
            string stem=Path.GetFileNameWithoutExtension(file);
            foreach(var png in Directory.EnumerateFiles(folder,stem+"*.png"))
            {
                string name=Path.GetFileNameWithoutExtension(png);
                if(name.Length>stem.Length && name[stem.Length]!='.') continue;
                if(name.Contains("contrast-",StringComparison.OrdinalIgnoreCase)) continue;
                var match=Regex.Match(name,@"(?:targetsize|scale)-(\d+)",RegexOptions.IgnoreCase);
                int units=int.TryParse(match.Groups[1].Value,out var value) ? value : 100;
                int pixels=name.Contains("targetsize-",StringComparison.OrdinalIgnoreCase) ? units :
                    units*(attr=="Square150x150Logo" ? 150 : 44)/100;
                int rank=Math.Min(pixels,256)+(pixels>=96 && name.Contains("altform-unplated") ? 300 : 0);
                candidates.Add((png,rank));
            }
        }
        foreach(var candidate in candidates.OrderByDescending(x=>x.Rank))
        {
            var icon=Try(()=>{
                using var bitmap=new Bitmap(candidate.Path);
                return Encode(bitmap);
            });
            if(icon!=null) return icon;
        }
        return null;
    }

    internal static string? WindowIcon(nint hwnd)
    {
        // WM_GETICON and class icons are borrowed. Bound the wait for hung windows.
        foreach(int kind in new[]{1,2,0})
            if(Desktop.SendMessageTimeout(hwnd,0x7F,kind,0,2,12,out var icon)!=0 &&
                Try(()=>Encode(icon)) is {} png) return png;
        return Try(()=>Encode(GetClassLongPtr(hwnd,-14)))??Try(()=>Encode(GetClassLongPtr(hwnd,-34)));
    }
    internal static string? Extract(string file,int index)
    {
        if(file.Length==0 || file.StartsWith(@"\\")) return null;
        foreach(int size in new[]{256,128,64})
        {
            var icons=new nint[1];
            var ids=new uint[1];
            if(PrivateExtractIcons(file,index,size,size,icons,ids,1,0)>0 && icons[0]!=0)
            {
                try
                {
                    if(Try(()=>Encode(icons[0])) is {} png) return png;
                }
                finally { DestroyIcon(icons[0]); }
            }
        }
        ExtractIconEx(file,index,out var large,out var small,1);
        try { return Try(()=>Encode(large))??Try(()=>Encode(small)); }
        finally
        {
            if(large!=0) DestroyIcon(large);
            if(small!=0 && small!=large) DestroyIcon(small);
        }
    }
    static string? Encode(nint raw)
    {
        if(raw==0) return null;
        using var icon=Icon.FromHandle(raw);
        using var bitmap=icon.ToBitmap();
        return Encode(bitmap);
    }
    static string Encode(Bitmap bitmap)
    {
        using var data=new MemoryStream();
        bitmap.Save(data,ImageFormat.Png);
        return Url(data);
    }
    static string Url(MemoryStream data)=>"data:image/png;base64,"+Convert.ToBase64String(data.GetBuffer(),0,(int)data.Length);
}
