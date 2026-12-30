namespace ChengShell.Host;

sealed partial class Shell
{
    FileSystemWatcher? watcher;
    readonly DispatcherTimer debounce=new(){Interval=TimeSpan.FromMilliseconds(300)};
    readonly HashSet<string> faults=[];
    int generation,requested;
    long lastAction;

    void WatchPlugins()
    {
        debounce.Tick+=async (_,_)=>{debounce.Stop(); await Reload();};
        void Schedule()=>Post(()=>{debounce.Stop(); debounce.Start();});
        try
        {
            Directory.CreateDirectory(folder);
            if(File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint)) throw new InvalidDataException();
            watcher=new(folder) { IncludeSubdirectories=true, NotifyFilter=NotifyFilters.FileName |
                NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size };
            watcher.Created+=(_,_)=>Schedule();
            watcher.Deleted+=(_,_)=>Schedule();
            watcher.Changed+=(_,_)=>Schedule();
            watcher.Renamed+=(_,_)=>Schedule();
            watcher.Error+=(_,_)=>Schedule();
            watcher.EnableRaisingEvents=true;
        }
        catch(Exception e) { Program.Log(e); Hint("无法监控插件目录，请手动重载"); }
    }

    async Task Reload(bool notify=false)
    {
        var ticket=++requested;
        var rejected=new List<string>();
        Plugin[] next;
        try { next=await Task.Run(()=>Plugin.Discover(folder,rejected.Add).ToArray()); }
        catch(Exception e) { Program.Log(e); Hint("暂时无法读取插件目录"); return; }
        if(disposed || ticket!=requested) return;
        plugins=next;
        generation=ticket;
        faults.Clear();
        faults.UnionWith(rejected);
        foreach(var id in rejected) Program.Log("Rejected plugin "+id);
        UpdateGrants();
        var items=plugins.Select(p=>new {
            p.Id,p.Name,p.Widget,p.Commands,p.Permissions,p.Version,p.Mode,p.Shortcuts,generation,
            customHtmlUrl=p.Custom?PluginSite.Entry(p):null
        }).ToArray();
        Broadcast("plugins",items);
        ReportFaults();
        if(notify) Hint($"已重载 {plugins.Length} 个插件，{faults.Count} 个异常");
    }
    bool Enabled(Plugin p)=>config.Plugins && !config.Disabled.Contains(p.Id) && !faults.Contains(p.Id);
    void UpdateGrants()
    {
        canvas.Site.Enabled=plugins.Where(p=>p.Custom && Enabled(p)).ToDictionary(p=>p.Id);
        SyncQuota();
    }
    void ReportFaults()=>control.Send("pluginErrors",faults);
    void WidgetMessage(string type,JsonElement value)
    {
        if(value.GetProperty("generation").GetInt32()!=generation) return;
        string? id=value.GetProperty("id").GetString();
        var p=plugins.FirstOrDefault(p=>p.Id==id && Enabled(p));
        if(p==null) return;
        if(type=="widgetFault" && p.Custom)
        {
            faults.Add(p.Id);
            UpdateGrants();
            ReportFaults();
            Program.Log("Widget failed "+p.Id);
            return;
        }
        var now=Environment.TickCount64;
        if(type=="place" && !p.Custom)
        {
            string? key=value.GetProperty("target").GetString();
            if(p.Shortcuts?.Any(s=>s.Target==key)!=true) return;
            OpenPlace(key!);
            return;
        }
        if(now-lastAction<650 || type!="widgetAction" || !p.Custom) return;
        var action=value.GetProperty("action").GetString();
        if(action==null || !p.Permissions.Contains(action)) return;
        lastAction=now;
        if(action=="quota:refresh") _=RefreshQuota();
        if(action.StartsWith("open:",StringComparison.Ordinal)) OpenPlace(action[5..]);
        if(action.StartsWith("switch:",StringComparison.Ordinal) && Enum.TryParse<Source>(action[7..],out var source))
            Focus(source);
    }
    static void OpenPlace(string key)
    {
        // Only shell known folders. No user-supplied file names or arguments.
        string args=key switch
        {
            "explorer"=>"shell:MyComputerFolder",
            "desktop"=>"shell:Desktop",
            "downloads"=>"shell:Downloads",
            "documents"=>"shell:Personal",
            _=>throw new InvalidDataException()
        };
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            "explorer.exe"),args){UseShellExecute=false});
    }
}
