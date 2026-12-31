using Microsoft.Win32;

namespace ChengShell.Host;

sealed partial class Shell
{
    sealed record LaunchChoice(Action? Execute=null,string? Target=null,AppWindow? Window=null,
        string? Folder=null,Func<bool>? Available=null);
    readonly Dictionary<string,LaunchChoice> results=[];
    readonly WindowSearch windowSearch=new();
    LaunchChoice? checkedResult;
    static readonly (string Command,SearchKey Label)[] commands=[
        ("dark",new("切换深色","dark")),("light",new("切换浅色","light")),
        ("restore",new("还原原生桌面","restore")),("reload",new("重载插件","reload")),("control",new("控制中心","control"))
    ];

    void RememberApp(string target)
    {
        config=config with {RecentApps=LauncherHome.Record(config.RecentApps,target,DateTimeOffset.UtcNow.ToUnixTimeSeconds())};
        ScheduleSave();
    }

    bool IsLauncherItem(string? target)
    {
        if(string.IsNullOrWhiteSpace(target)) return false;
        var key=LauncherHome.CanonicalKey(target);
        return config.LauncherItems.Any(x=>StringComparer.OrdinalIgnoreCase.Equals(LauncherHome.CanonicalKey(x),key));
    }

    (string Name,string Kind,string Icon,string Detail,LaunchChoice Choice) DescribeLauncherItem(string target)
    {
        var matched=pinnedApps.Concat(apps).FirstOrDefault(a=>a.Target.Equals(target,StringComparison.OrdinalIgnoreCase));
        if(matched!=null)
        {
            var icon=matched.Icon.Length>0?matched.Icon:Tracker.IconFor(matched.Target);
            return (matched.Label,"应用",icon,"",
                new(matched.Open,matched.Target,Available:()=>Settings.AllowedPin(matched.Target)));
        }
        if(Settings.AllowedPin(target))
        {
            string appId=target.StartsWith(@"shell:AppsFolder\",StringComparison.OrdinalIgnoreCase)?target[17..]:"";
            string path=target=="explorer.exe"?Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),target):target;
            string name=appId.Length>0?appId.Split('!')[0]:Applications.FriendlyName(path);
            string icon=appId.Length>0?Tracker.IconFor(target,appId):Tracker.IconFor(path);
            var entry=new AppEntry(name,target,icon);
            return (name,"应用",icon,"",new(entry.Open,target,Available:()=>Settings.AllowedPin(target)));
        }
        if(Workspace.Resolve(target) is {} link)
        {
            var name=Path.GetFileName(Path.TrimEndingDirectorySeparator(link.Path));
            if(name.Length==0) name=link.Path;
            if(link.Folder)
                return (name,"目录","","文件夹",new(()=>OpenFolder(link.Path),Target:link.Path,Folder:link.Path,Available:()=>Directory.Exists(link.Path)));
            var icon=Tracker.IconFor(link.Path);
            return (name,"文件",icon,"常用文件",new(()=>OpenFolder(link.Path),Target:link.Path,Available:()=>File.Exists(link.Path)));
        }
        return (target,"应用","","",new(Available:()=>false));
    }

    void PublishLauncherCatalog()
    {
        var customItems=config.LauncherItems.Select(target=>{
            var d=DescribeLauncherItem(target);
            return new {target,name=d.Name,kind=d.Kind,icon=launcher.IconRef(d.Icon),detail=d.Detail};
        }).ToArray();
        var pinSet=config.Pins.ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Stable ordering preserves the alphabetic tie-break prepared during the scan.
        var appList=alphabeticalApps
            .OrderByDescending(a=>IsLauncherItem(a.Target))
            .ThenByDescending(a=>pinSet.Contains(a.Target))
            .ThenByDescending(a=>a.Home.Utility)
            .Select(a=>new {
                target=a.Target,
                name=a.Label,
                icon=launcher.IconRef(a.Icon),
                search=(a.Label+" "+Path.GetFileNameWithoutExtension(a.Target)).ToLowerInvariant(),
                pinned=pinSet.Contains(a.Target),
                inLauncher=IsLauncherItem(a.Target)
            }).ToArray();
        var workspaceList=config.Workspace.Select(w=>{
            var name=Path.GetFileName(Path.TrimEndingDirectorySeparator(w.Path));
            if(name.Length==0) name=w.Path;
            return new {
                target=w.Path,
                name,
                detail=w.Path,
                kind=w.Folder?"目录":"文件",
                inLauncher=IsLauncherItem(w.Path)
            };
        }).ToArray();
        launcher.Send("launcherCatalog",new {limit=LauncherHome.CustomLimit,items=customItems,apps=appList,workspace=workspaceList});
    }

    void ToggleLauncherItem(string? target,bool fromDock=false)
    {
        if(string.IsNullOrWhiteSpace(target))
        {
            if(fromDock) Hint("暂不支持将该项目置顶到启动台");
            return;
        }
        bool existed=IsLauncherItem(target);
        if(!existed && !LauncherHome.AllowedItem(target))
        {
            if(fromDock) Hint("暂不支持将该项目置顶到启动台");
            return;
        }
        if(!existed && config.LauncherItems.Length>=LauncherHome.CustomLimit)
        {
            string note=$"启动台首页最多放 {LauncherHome.CustomLimit} 项，请先移出不需要的条目";
            launcher.Send("catalogNote",note);
            if(fromDock) Hint(note);
            return;
        }
        var next=LauncherHome.ToggleItem(config.LauncherItems,target);
        if(next.SequenceEqual(config.LauncherItems)) return;
        Change(config with {LauncherItems=next});
        PublishLauncherCatalog();
        if(fromDock) Hint(existed?"已从启动台首页移出":"已置顶到启动台首页");
    }

    void MoveLauncherItem(string? target,int delta)
    {
        var next=LauncherHome.ReorderItem(config.LauncherItems,target,delta);
        if(next.SequenceEqual(config.LauncherItems)) return;
        Change(config with {LauncherItems=next});
        PublishLauncherCatalog();
    }

    void PickLauncherItem(bool folder)
    {
        if(check || dialog) return;
        if(config.LauncherItems.Length>=LauncherHome.CustomLimit)
        {
            launcher.Send("catalogNote",$"最多放 {LauncherHome.CustomLimit} 项，请先移出不需要的条目");
            return;
        }
        dialog=true;
        string? picked=null;
        try
        {
            if(folder)
            {
                var dlg=new OpenFolderDialog{Title="选择要放到启动台首页的文件夹"};
                if(dlg.ShowDialog()==true) picked=dlg.FolderName;
            }
            else
            {
                var dlg=new OpenFileDialog
                {
                    Title="选择要放到启动台首页的应用或文件",
                    Filter="应用、快捷方式与常用文件|*.exe;*.lnk;*.pdf;*.doc;*.docx;*.xlsx;*.xls;*.ppt;*.pptx;*.txt;*.md;*.sln;*.code-workspace|所有支持项|"+Workspace.Files,
                    DereferenceLinks=false
                };
                if(dlg.ShowDialog()==true) picked=dlg.FileName;
            }
        }
        finally { dialog=false; }
        if(!string.IsNullOrWhiteSpace(picked))
        {
            if(!LauncherHome.AllowedItem(picked)) launcher.Send("catalogNote","暂不支持添加该类型文件");
            else if(!IsLauncherItem(picked)) ToggleLauncherItem(picked);
            else launcher.Send("catalogNote","该项已经在启动台首页中");
        }
        if(!disposed) launcher.Present();
    }

    long searchRequest;
    (Source Source,long? Key)? noticeChoice;
    long? selectedNotice;
    void Search(string raw,string? scope=null,long requestId=0,Source? source=null)
    {
        if(requestId!=0 && requestId<=searchRequest) return;
        searchRequest=requestId;
        selectedNotice=noticeChoice is {} pending && source==pending.Source?pending.Key:null;
        string q=raw.Trim();
        bool all=scope is not ("windows" or "folders");
        bool home=all && q.Length==0;
        var list=new List<(int Score,object Row)>();
        results.Clear();
        void Add(int score,string name,string kind,LaunchChoice choice,string icon="",string detail="",bool minimized=false,string? group=null,bool custom=false)
        {
            if(score<=0) return;
            var key=(++sequence).ToString();
            results[key]=choice;
            string? target=choice.Target;
            string? homeTarget=target??(choice.Folder is {} f && Path.IsPathFullyQualified(f)?f:null);
            bool pinned=target!=null && config.Pins.Contains(target,StringComparer.OrdinalIgnoreCase);
            bool inLauncher=homeTarget!=null && IsLauncherItem(homeTarget);
            string? destination=choice.Window!=null?"window":choice.Folder!=null?"folder":null;
            list.Add((score,new {key,name,kind,icon=launcher.IconRef(icon),target,homeTarget,pinned,inLauncher,custom,detail,minimized,destination,group,instance=choice.Window?.Instance}));
        }
        if(scope!="folders")
        {
            var matches=windowSearch.Match(source is {} requested?Visible(requested):CurrentWindows(),q);
            if(home) matches=matches.OrderBy(x=>x.Window.Id==previous).Take(3);
            foreach(var (w,score) in matches)
                Add(q.Length==0 && w.Id!=previous?2:score,w.Title,"窗口",new(Window:w),w.Icon,w.Name,w.Minimized,home?"切换窗口":null);
        }
        if(scope!="windows")
        {
            int limit=home?4:int.MaxValue;
            foreach(var path in config.Folders.Take(limit))
            {
                var label=Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
                if(label.Length==0) label=path;
                Add(home?1:new SearchKey(label).Score(q),label,"目录",
                    new(()=>OpenFolder(path),Folder:path,Available:()=>CanOpenFolder(path)),detail:path,group:home?"工作目录":null);
                limit--;
            }
            var seen=new HashSet<string>();
            foreach(var p in plugins.Where(Enabled))
            foreach(var place in p.Shortcuts??[])
            {
                string id=place.Target;
                if(id=="explorer" || limit==0 || !seen.Add(id)) continue;
                Add(home?1:new SearchKey(place.Label,id).Score(q),place.Label,"目录",
                    new(()=>OpenPlace(id),Folder:id,Available:()=>plugins.Contains(p) && Enabled(p)),detail:"快捷启动",group:home?"工作目录":null);
                limit--;
            }
        }
        if(home)
        {
            if(config.LauncherItems.Length>0)
            {
                foreach(var target in config.LauncherItems)
                {
                    var d=DescribeLauncherItem(target);
                    Add(3,d.Name,d.Kind,d.Choice,d.Icon,d.Detail,group:"我的常用",custom:true);
                }
            }
            else
            {
                var choices=LauncherHome.Select(pinnedApps.Select(x=>x.Home),apps.Select(x=>x.Home),
                    config.RecentApps,DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                foreach(var item in choices)
                {
                    var app=pinnedApps.Concat(apps).First(a=>a.Target==item.App.Target);
                    Add(3,app.Label,"应用",new(app.Open,app.Target,Available:()=>Settings.AllowedPin(app.Target)),
                        app.Icon,item.Reason,group:"常用应用");
                }
            }
        }
        else if(all)
        {
            if(Arithmetic.Try(q) is {} answer) Add(2000,answer,"复制计算结果",new(()=>Clipboard.SetText(answer)));
            foreach(var (action,label) in commands)
            {
                int score=label.CommandScore(action,q);
                if(score>0) Add(score>=950?1200:score,label.Label,action,new(()=>Execute(action)));
            }
            foreach(var p in plugins.Where(Enabled))
            foreach(var c in p.Commands??[])
                Add(new SearchKey(c.Label).CommandScore(c.Action,q),c.Label,p.Name,
                    new(()=>Execute(c.Action),Available:()=>plugins.Contains(p) && Enabled(p)));

            // Keep the launch action available even when the app also has open windows.
            foreach(var (app,score) in apps.Select(a=>(a,score:a.Key.Score(q))).Where(x=>x.score>0)
                .OrderByDescending(x=>x.score).ThenBy(x=>x.a.Label.Length).Take(14))
                Add(score,app.Label,"应用",new(app.Open,app.Target),app.Icon.Length>0?app.Icon:Tracker.IconFor(app.Target));
        }
        var rows=list.OrderByDescending(x=>x.Score).Select(x=>x.Row).ToArray();
        if(requestId==0) launcher.Send("results",rows);
        else launcher.Send("results",new {requestId,rows,customized=config.LauncherItems.Length>0});
    }

    bool CanOpenFolder(string path)=>config.Folders.Contains(path) && Settings.AllowedFolder(path);
    static void OpenFolder(string path)=>Process.Start(new ProcessStartInfo(path){UseShellExecute=true})?.Dispose();

    Task RunMessage(JsonElement v)=>v.ValueKind==JsonValueKind.Object
        ? RunResult(v.GetProperty("key").GetString()??"",v.GetProperty("requestId").GetInt64())
        : RunResult(v.GetString()??"",0);

    async Task RunResult(string key,long requestId)
    {
        if(requestId!=searchRequest || !launcher.IsVisible || !results.TryGetValue(key,out var choice)) return;
        if(choice.Available?.Invoke()==false || choice.Window is {} selected && !WindowSearch.IsCurrent(selected,CurrentWindows()))
        {
            launcher.Send("unavailable",true);
            return;
        }
        // Verification stops at exactly the same resolution boundary as a real click.
        if(check) { checkedResult=choice; return; }
        if(choice.Window is {} w && !await Activate(w,selectedNotice))
        {
            launcher.Send("unavailable",true);
            return;
        }
        if(disposed || requestId!=searchRequest) return;
        launcher.Conceal();
        choice.Execute?.Invoke();
        if(choice.Target is {} target && Settings.AllowedPin(target)) RememberApp(target);
    }
}
