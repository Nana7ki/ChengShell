using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace ChengShell.Core;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record Plugin(string Id,string Name,int Version,string[] Permissions,Card? Widget=null,Command[]? Commands=null)
{
    public static readonly string[] Actions=["dark","light","launcher","control","reload"];
    public string Mode {get;init;}="declarative";
    public string? Entry {get;init;}
    public Shortcut[]? Shortcuts {get;init;}
    [JsonIgnore] public bool Custom=>Mode=="custom_html";

    public static bool KnownPlace(string? key)=>key is "explorer" or "desktop" or "downloads" or "documents";
    static bool Grant(string? key)=>key is "metrics" or "quota" or "quota:refresh" or "switch:Weixin" or "switch:QQ" or
        "switch:Antigravity" or "switch:Codex" || key?.StartsWith("open:",StringComparison.Ordinal)==true && KnownPlace(key[5..]);

    public static Plugin Parse(string json,string folder)
    {
        if (json.Length>65536) throw new InvalidDataException("manifest 太大");
        var p=JsonSerializer.Deserialize<Plugin>(json,Store.Json) ?? throw new InvalidDataException();
        if(p.Custom)
        {
            if(!SafePath(p.Entry) || !p.Entry!.EndsWith(".html",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("非法入口");
            p=p with { Widget=p.Widget??new("custom_html",464,96,320,180) };
        }
        else if(p.Mode!="declarative" || p.Entry!=null) throw new InvalidDataException("非法模式");
        if (p.Id!=folder || !ValidId(folder) ||
            p.Version!=1 || string.IsNullOrWhiteSpace(p.Name) || p.Name.Length>32 ||
            p.Permissions is null || p.Permissions.Any(x=>x!="commands" &&
                (p.Custom ? !Grant(x) : x is not ("calendar" or "media" or "pins"))) ||
            (p.Widget==null && (p.Commands?.Length??0)==0)) throw new InvalidDataException("非法插件或权限");
        if (p.Widget is {} w && ((p.Custom ? w.Kind!="custom_html" :
            w.Kind is not ("calendar" or "media" or "pins" or "text") ||
            w.Kind!="text" && !p.Permissions.Contains(w.Kind)) || w.Width is <200 or >550 ||
            w.Height is <100 or >420 || w.X<0 || w.Y<0 || (w.Kind=="text" && string.IsNullOrWhiteSpace(w.Text))))
            throw new InvalidDataException("非法组件");
        if(p.Shortcuts is {} items && (p.Widget?.Kind!="pins" || items.Length>8 ||
            items.Any(i=>i==null || !KnownPlace(i.Target) || string.IsNullOrWhiteSpace(i.Label) || i.Label.Length>16)))
            throw new InvalidDataException("非法快捷项");
        if (p.Commands is {} commands && (!p.Permissions.Contains("commands") || commands.Length>32 ||
            commands.Any(c=>c is null || string.IsNullOrWhiteSpace(c.Label) || !Actions.Contains(c.Action))))
            throw new InvalidDataException("非法命令");
        return p;
    }
    public static IEnumerable<Plugin> Discover(string root,Action<string> rejected)
    {
        if(!Directory.Exists(root) || IsLink(root)) yield break;
        foreach (var dir in Directory.EnumerateDirectories(root).Order())
        {
            var id=Path.GetFileName(dir);
            Plugin plugin;
            try
            {
                var bytes=ReadResource(root,id,"manifest.json",65536);
                using var reader=new StreamReader(new MemoryStream(bytes),new UTF8Encoding(false,true));
                plugin=Parse(reader.ReadToEnd(),id);
                if(plugin.Custom) _=ReadResource(root,id,plugin.Entry!,1024*1024);
            }
            catch (Exception ex) when (ex is JsonException or IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
            { rejected(id); continue; }
            yield return plugin;
        }
    }

    static bool ValidId(string id)=>Regex.IsMatch(id,@"\A[a-z][a-z0-9-]{1,47}\z");
    static bool SafePath(string? path)=>path is {Length:>0 and <=512} && path.Split('/').All(s=>
        Regex.IsMatch(s,@"\A[a-zA-Z0-9_-][a-zA-Z0-9._-]{0,127}\z") && !s.EndsWith('.') &&
        !Regex.IsMatch(s,@"\A(?:CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9])(?:\.|\z)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant));
    static bool IsLink(string path)=>(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0;

    // Validate both the path components and the opened handle. Do not follow a
    // junction swapped in between the checks and the open, or read hard links.
    public static byte[] ReadResource(string root,string id,string relative,int limit)
    {
        if(!ValidId(id) || !SafePath(relative) || IsLink(root)) throw new InvalidDataException();
        var path=Path.Combine(Path.GetFullPath(root),id);
        if(IsLink(path)) throw new InvalidDataException();
        foreach(var segment in relative.Split('/'))
        {
            path=Path.Combine(path,segment);
            if(IsLink(path)) throw new InvalidDataException();
        }
        using var file=File.OpenRead(path);
        if(OperatingSystem.IsWindows())
        {
            var actual=new StringBuilder(32768);
            var n=GetFinalPathNameByHandleW(file.SafeFileHandle,actual,actual.Capacity,0);
            if(n==0 || n>=actual.Capacity || !string.Equals(actual.ToString(),@"\\?\"+path,StringComparison.OrdinalIgnoreCase) ||
                !GetFileInformationByHandle(file.SafeFileHandle,out var info) || info.Links!=1)
                throw new InvalidDataException();
        }
        if(file.Length>limit) throw new InvalidDataException();
        var result=new byte[file.Length];
        file.ReadExactly(result);
        return result;
    }
    [StructLayout(LayoutKind.Explicit,Size=52)]
    struct FileInfoByHandle { [FieldOffset(40)] public uint Links; }
    [DllImport("kernel32",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle,StringBuilder path,int capacity,uint flags);
    [DllImport("kernel32")]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle,out FileInfoByHandle info);
}
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record Shortcut(string Label,string Target);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record Card(string Kind,int X,int Y,int Width,int Height,string? Text=null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public record Command(string Label,string Action);

// Owned by the dispatcher. One cancellation lifetime per uninterrupted grant.
public sealed class QuotaSubscription : IDisposable
{
    CancellationTokenSource? active;
    public CancellationToken? Token=>active?.Token;
    public bool Update(bool online,IEnumerable<Plugin> granted)
    {
        bool needed=online && granted.Any(p=>p.Custom && p.Permissions.Contains("quota"));
        if(needed==(active!=null)) return false;
        if(needed) active=new();
        else Dispose();
        return true;
    }
    public void Dispose()
    {
        using var current=active;
        active=null;
        current?.Cancel();
    }
}
