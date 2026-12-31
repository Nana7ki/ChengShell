using System.Text.Json;
using System.Text.Json.Serialization;

namespace ChengShell.Core;

public record Position(int X,int Y);
public sealed record Settings
{
    public int SchemaVersion {get;init;} = 3;
    public bool Dark {get;init;} = true;
    public bool Replace {get;init;} = true;
    public bool AutoHide {get;init;} = true;
    public bool Floating {get;init;} = true;
    public bool ReserveTopBar {get;init;}
    public bool HideDesktopIcons {get;init;} = true;
    public bool SuppressNativeToasts {get;init;} = true;
    public bool WidgetsLocked {get;init;}
    public bool Plugins {get;init;} = true;
    public int Blur {get;init;} = 24;
    public int Opacity {get;init;} = 84;
    public int Radius {get;init;} = 24;
    public int Size {get;init;} = 48;
    public double Zoom {get;init;} = 1.55;
    public int Warmth {get;init;}
    public string? Gallery {get;init;}
    public string[] Pins {get;init;} = ["explorer.exe"];
    public string[] LauncherItems {get;init;} = [];
    public AppUse[] RecentApps {get;init;} = [];
    public WorkLink[] Workspace {get;init;} = [];
    public string[] Folders {get;init;} = [];
    public string[] Disabled {get;init;} = [];
    // v3 Muted meant "discard", unlike the former WebView quiet flags.
    public Source[] Muted {get;init;} = [];
    public Source[] Blocked {get;init;} = [];
    public Source[] Silent {get;init;} = [];
    public bool BlockAll {get;init;}
    public bool DoNotDisturb {get;init;}
    public bool QuietImported {get;init;}

    public bool StageEnabled {get;init;} = true;
    public bool StagePinned {get;init;} = true;
    public string StageSide {get;init;} = "left";
    public int StageWidth {get;init;} = 252;
    public Dictionary<string,Position> Positions {get;init;} = [];

    public Settings ClampValues() => this with
    {
        Blur=Math.Clamp(Blur,0,56), Radius=Math.Clamp(Radius,8,36),
        Size=Math.Clamp(Size,32,64), Zoom=double.IsFinite(Zoom) ? Math.Clamp(Zoom,1,2) : 1.55,
        Warmth=Math.Clamp(Warmth,0,100), Opacity=Math.Clamp(Opacity,40,100),

        StageSide=StageSide=="right" ? "right" : "left",
        StageWidth=Math.Clamp(StageWidth,176,272),
    };

    public Settings Normalize() => Core.Workspace.Replace(ClampValues() with
    {
        Blocked=(Blocked??[]).Concat(Muted??[]).Distinct().ToArray(), Muted=[],
        Silent=(Silent??[]).Except(Blocked??[]).Except(Muted??[]).ToArray(),
        Pins=(Pins??[]).Where(AllowedPin).Distinct(StringComparer.OrdinalIgnoreCase).Take(30).ToArray(),
        LauncherItems=LauncherHome.NormalizeItems(LauncherItems),
        RecentApps=(RecentApps??[]).Where(x=>x!=null && !string.IsNullOrWhiteSpace(x.Target) && x.Count>0 && x.Last>0)
            .DistinctBy(x=>x.Target,StringComparer.OrdinalIgnoreCase).Take(40).ToArray(),
        Disabled=Disabled??[], Positions=Positions??[]
    },Core.Workspace.Normalize(Workspace??[],Folders??[]));

    public static bool AllowedFolder(string path) => !string.IsNullOrWhiteSpace(path) &&
        Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\") && Directory.Exists(path);
    public static bool AllowedPin(string path)
    {
        if (path == "explorer.exe") return true;
        if (string.IsNullOrWhiteSpace(path)) return false;
        const string appsPrefix = @"shell:AppsFolder\";
        if (path.StartsWith(appsPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var id = path[appsPrefix.Length..];
            return id.Length is > 0 and <= 200 && !id.Contains("..", StringComparison.Ordinal) &&
                id.All(c => char.IsLetterOrDigit(c) || c is '.' or '_' or '-' or '!' or '+');
        }
        return Path.IsPathFullyQualified(path) && !path.StartsWith(@"\\") &&
            Path.GetExtension(path).ToLowerInvariant() is ".exe" or ".lnk" && File.Exists(path);
    }
}

public sealed class Store(string path)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
        { Converters={new JsonStringEnumConverter()}, MaxDepth=32 };
    readonly object gate=new();
    public Settings Load()
    {
        lock(gate)
        {
            foreach (var name in new[]{path,path+".bak"})
            {
                try
                {
                    if(!File.Exists(name)) continue;
                    using var doc=JsonDocument.Parse(File.ReadAllBytes(name));
                    var root=doc.RootElement;
                    if(root.ValueKind!=JsonValueKind.Object) continue;
                    bool legacy=!root.TryGetProperty("schemaVersion",out var version) ||
                        version.ValueKind!=JsonValueKind.Number || !version.TryGetInt32(out var schema) || schema<3;
                    var value=root.Deserialize<Settings>(Json)!;
                    if(legacy) value=value with
                    {
                        SchemaVersion=3,Floating=true,AutoHide=true,ReserveTopBar=false,
                        HideDesktopIcons=true,SuppressNativeToasts=true,WidgetsLocked=false
                    };
                    return value.Normalize();
                }
                catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
            }
            return new();
        }
    }
    public void Save(Settings config)
    {
        lock(gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            string tmp=path+"."+Guid.NewGuid().ToString("N");
            try
            {
                using (var stream=File.Create(tmp))
                {
                    JsonSerializer.Serialize(stream,config.Normalize(),Json);
                    stream.Flush(true);
                }
                if (File.Exists(path)) File.Replace(tmp,path,path+".bak");
                else File.Move(tmp,path);
            }
            finally { File.Delete(tmp); }
        }
    }
}
