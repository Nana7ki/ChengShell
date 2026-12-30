using System.Globalization;
using System.Text.Json.Nodes;
using System.Windows.Media;
using Microsoft.Win32;

namespace ChengShell.Host;

static class Program
{
    public static readonly string Root=FindRoot();
    public static readonly string Data=Path.Combine(Root,"data");
    static string FindRoot()
    {
        for(DirectoryInfo? d=new(AppContext.BaseDirectory);d!=null;d=d.Parent)
            if(Directory.Exists(Path.Combine(d.FullName,"web"))) return d.FullName;
        throw new DirectoryNotFoundException("ChengShell/web");
    }
    public static void Log(object info)
    {
        string line=info is Exception e ? $"{e.GetType().Name} 0x{e.HResult:X} {e.TargetSite?.Name}" : info.ToString()??"";
        try { File.AppendAllText(Path.Combine(Data,"diagnostics.log"),$"{DateTime.Now:O} {line}\n"); }
        catch(IOException) { }
    }
    [STAThread]
    public static int Main(string[] args)
    {
        using var unique=new Mutex(true,@"Local\ChengShell.Host.v1",out bool first);
        if(!first) return 2;
        Directory.CreateDirectory(Data);
        var app=new Application {ShutdownMode=ShutdownMode.OnExplicitShutdown};
        Shell? shell=null;
        app.DispatcherUnhandledException+=(_,e)=>{
            Log(e.Exception);
            e.Handled=true;
            app.Shutdown(1);
        };
        app.Startup+=async (_,_)=>{
            try
            {
                shell=new(args.Contains("--check"),args.Contains("--capture-live-desktop"));
                await shell.Start();
            }
            catch(Exception e) { Log(e); app.Shutdown(1); }
        };
        app.Exit+=(_,_)=>shell?.Dispose();
        return app.Run();
    }
}

sealed partial class Shell : IDisposable
{
    readonly TopBarIslandWindow top=new();
    readonly DockWindow dock=new();
    readonly DesktopWidgetsWindow canvas=new();
    readonly ControlCenterWindow control=new();
    readonly LauncherWindow launcher=new();
    readonly Surface[] views;
    readonly Store store=new(Path.Combine(Program.Data,"settings.json"));
    readonly Guardian guard=new();
    readonly SystemStats stats=new();
    readonly Vitals vitals=new();
    readonly QuotaBridge quota=new(Path.Combine(Program.Data,"quota-cache.json"),log:Program.Log);
    readonly QuotaSubscription quotaSession=new();
    bool quotaReady;
    readonly DispatcherTimer quotaTimer=new(){Interval=TimeSpan.FromMinutes(3)};
    readonly Tray tray=new();
    readonly Inbox inbox=new();
    readonly FocusSession focusSession=new();
    readonly DispatcherTimer focusTimer=new(){Interval=TimeSpan.FromSeconds(1)};
    readonly DispatcherTimer save=new(){Interval=TimeSpan.FromMilliseconds(350)};
    readonly DispatcherTimer refresh=new(){Interval=TimeSpan.FromMilliseconds(65)};
    readonly DispatcherTimer edges=new(){Interval=TimeSpan.FromMilliseconds(65)};
    readonly DispatcherTimer pointer=new(){Interval=TimeSpan.FromMilliseconds(24)};
    readonly EdgeReveal topReveal=new(),dockReveal=new();
    double shelfWidth;
    bool dodgeTop,dodgeBottom,probing;
    (bool Top,bool Bottom) coverage;
    readonly DispatcherTimer meter=new(){Interval=TimeSpan.FromMilliseconds(1000)};
    readonly DispatcherTimer wave=new(){Interval=TimeSpan.FromMilliseconds(90)};
    readonly ToastFeed toasts;
    readonly Media media;
    readonly bool check,live;
    readonly int explorerMessage=Tracker.RegisterWindowMessage("TaskbarCreated");
    readonly string folder=Path.Combine(Program.Root,"plugins");
    Tracker? windows;
    SessionFeed? sessions;
    Settings config;
    Rgb seed=new(82,161,243);
    AppWindow[] running=[];
    long instance;
    readonly HashSet<long> destroyed=[];
    AppEntry[] apps=[];
    Plugin[] plugins=[];
    Picture? currentWall;
    string? current;
    bool full,disposed,dirty,scanning,meterBusy,waveBusy,playing,dialog;
    int sequence;
    public Shell(bool verify,bool capture)
    {
        views=[top,dock,control,launcher,canvas];
        radioSwitch=new(wireless);
        live=capture;
        check=verify || live;
        config=check?new():store.Load();
        toasts=new(NoticeReceived);
        media=new(t=>Post(()=>{playing=t.Playing; canvas.Send("track",t);}));
    }
    void Post(Action callback)=>top.Dispatcher.InvokeAsync(()=>{if(!disposed) callback();});
    void Broadcast(string type,object? data) {foreach(var v in views) v.Send(type,data);}
    void Hint(string message)=>Broadcast("hint",message);
    async Task ImportQuiet()
    {
        if(check || config.QuietImported) return;
        var json=await top.Inspect("""
            ['all','Weixin','QQ','Antigravity','Codex'].filter(k=>localStorage.getItem('chengshell.quiet.'+k)==='1')
            """);
        if(JsonSerializer.Deserialize<string[]>(json) is not {} quiet) return;
        config=config with {QuietImported=true,DoNotDisturb=config.DoNotDisturb || quiet.Contains("all"),
            Silent=config.Silent.Union(Enum.GetValues<Source>().Where(s=>quiet.Contains(s.ToString()))).ToArray()};
        if(quiet.Length>0) dirty=true;
    }
    void PublishFocus()
    {
        var state=focusSession.Read(Environment.TickCount64);
        if(state.Phase==FocusPhase.Running) focusTimer.Start();
        else focusTimer.Stop();
        // Only transitions cross the bridge. Counting down needs no per-second IPC.
        canvas.Send("focusState",state);
        control.Send("focusState",state);
        top.Send("focusState",state);
        PublishPolicy();
    }
    public async Task Start()
    {
        var env=await CoreWebView2Environment.CreateAsync(null,Path.Combine(Program.Data,"webview2"),
            new CoreWebView2EnvironmentOptions("--disable-features=msEdgeSidebarV2 --isolate-origins=https://plugins.chengshell.local"));
        if(check && !live)
        {
            // Same scene, controller and HWND before/after loading the other four views.
            dock.Received+=Receive;
            await dock.LoadAsync(env,Program.Root,config.Dark,true);
            dock.Position(true);
            dock.Present();
            await ProbeCadence("oneView",true);
        }
        await Task.WhenAll(views.Where(v=>!check || live || v!=dock).Select(async v=>{
            v.Received+=Receive;
            await v.LoadAsync(env,Program.Root,config.Dark,check);
        }));
        if(check && !live)
        {
            try
            {
                await ProbeCadence("fiveViews",true);
                await ProbeCadence("fiveViews",false);
                await ProbeCadence("fiveViews",false);
                await ProbeCadence("fiveViews",true);
            }
            finally { dock.ProbeGlass(true); }
        }
        dock.Dropped+=async files=>{
            try {foreach(var file in files) await AddPin(file);}
            catch(Exception e) {Program.Log(e);Hint("固定应用失败");}
        };
        canvas.Dropped+=files=>{
            try {AddWorkspace(files);}
            catch(Exception e) {Program.Log(e);Hint("无法添加到快捷启动");}
        };
        var source=HwndSource.FromHwnd(top.Handle)!;
        source.AddHook(Hook);
        save.Tick+=(_,_)=>Persist();
        focusTimer.Tick+=(_,_)=>{if(focusSession.Expire(Environment.TickCount64)) PublishFocus();};
        refresh.Tick+=async (_,_)=>{refresh.Stop(); await Refresh();};
        meter.Tick+=async (_,_)=>await Sample();
        quotaTimer.Tick+=async (_,_)=>await RefreshQuota();
        wave.Tick+=async (_,_)=>{
            if(waveBusy || full || !playing || !config.Plugins || config.Disabled.Contains("media-vinyl")) return;
            waveBusy=true;
            try {canvas.Send("peak",await Task.Run(Audio.Peak));}
            catch(Exception) { playing=false; }
            finally { waveBusy=false; }
        };
        foreach(var popup in new Surface[]{control,launcher})
        {
            popup.Deactivated+=(_,_)=>{if(!dialog && !live) popup.Conceal();};
            popup.Escape+=()=>{if(!dialog && !live) Dismiss(popup);};
        }
        await ImportQuiet();
        WatchPlugins();
        await Reload();
        await Wallpaper();
        PublishFocus();
        Publish();
        await Pins();
        dock.Send("launcherItems",config.LauncherItems);
        await Refresh();
        if(live) meter.Interval=TimeSpan.FromMilliseconds(250);
        if(check) meter.Start();
        if(live) { await CaptureDesktop(); return; }
        foreach(var v in new Surface[]{top,dock,canvas}) v.Present();
        if(!canvas.Attached) { canvas.Conceal(); Hint("桌面层不可用，组件已暂停"); }
        if(check) { await SelfCheck(); return; }
        windows=new(top.Handle);
        windows.Notify+=NoticeReceived;
        windows.Destroyed+=id=>{
            if(running.Any(w=>w.Id==id)) destroyed.Add(id);
        };
        windows.Changed+=()=>{if(!refresh.IsEnabled) refresh.Start();};
        windows.Fullscreen+=Fullscreen;
        // Tracker consumes location changes for fullscreen detection without raising Changed.
        edges.Tick+=async (_,_)=>await ProbeEdges();
        pointer.Tick+=(_,_)=>SampleEdges();
        edges.Start();
        Shortcuts();
        try
        {
            await guard.Arm(WatchdogPath(),()=>Application.Current.Shutdown());
        }
        catch(Exception e)
        {
            guard.Dispose();
            Program.Log(e);
            config=config with { Replace=false };
            Hint("守护未就绪，已保留原任务栏，请检查 Ctrl+Alt+R");
        }
        Publish();
        Fullscreen(FullscreenGuard.Active(Desktop.GetForegroundWindow()));
        meter.Start();
        wave.Start();
        quotaReady=true;
        SyncQuota();
        _=Sample();
        _=Extras();
    }
    string Shortcuts()
    {
        string panel=Desktop.RegisterHotKey(top.Handle,1,0x4001,0x43) ? "Alt + C" :
            Desktop.RegisterHotKey(top.Handle,1,0x4005,0x43) ? "Alt + Shift + C" :
            Desktop.RegisterHotKey(top.Handle,1,0x4003,0x43) ? "Ctrl + Alt + C" : "点击顶栏";
        string search=Desktop.RegisterHotKey(top.Handle,2,0x4001,0x20) ? "Alt + Space" :
            Desktop.RegisterHotKey(top.Handle,2,0x4005,0x20) ? "Alt + Shift + Space" :
            Desktop.RegisterHotKey(top.Handle,2,0x4003,0x20) ? "Ctrl + Alt + Space" : "点击 Dock";
        Broadcast("shortcuts",new{panel,search});
        if(!check && panel!="Alt + C") Hint("Alt + C 不可用，控制中心请用 "+panel);
        if(!check && search!="Alt + Space") Hint("Alt + Space 已被占用，启动台请用 "+search);
        return $"panel={panel} search={search}";
    }
    async Task Extras()
    {
        try
        {
            if(!check)
            {
                var feed=await Task.Run(()=>new SessionFeed(NoticeReceived));
                if(disposed) { feed.Dispose(); return; }
                sessions=feed;
                await toasts.Check(false);
                if(disposed) return;
                UpdateGuard();
                await media.Connect();
            }
        }
        catch(Exception e) { Program.Log(e); }
        if(disposed) return;
        try
        {
            apps=await Task.Run(Applications.Scan);
            if(disposed) return;
            launcher.Send("indexed",apps.Length);
            PublishApps();
            await Pins();
            await Refresh();
        }
        catch(Exception e) { Program.Log(e); Hint("应用扫描未完成"); }
    }
    async Task SelfCheck()
    {
        var started=DateTimeOffset.UtcNow;
        var path=Path.Combine(Program.Data,"check");
        Directory.CreateDirectory(path);
        var registered=Shortcuts();
        displayRegistration=RegisterPowerSettingNotification(top.Handle,SessionDisplay,0);
        await Sample();
        apps=await Task.Run(Applications.Scan);
        launcher.Send("indexed",apps.Length);
        await Panel();
        var permission=await toasts.Check(false);
        if(!check && quota.Cached() is {} cachedQuota) canvas.Send("quota",cachedQuota);
        previous=Desktop.GetForegroundWindow();
        control.Present();
        await dock.Inspect(SampleFrames);
        await Task.Delay(450);
        var report=new List<string>(cadence);
        bool layout=await CheckLayout(report);
        foreach(var v in views)
        {
            if(v==launcher)
            {
                // Mask live titles before the first compositor frame used for a saved capture.
                await launcher.Inspect("document.body.classList.add('private-capture')");
                v.Present();
                await Task.Delay(350);
            }
            report.Add($"{v.View} browser={v.BrowserId} DWM={v.BackdropResult} desktop={v.Attached} {await v.Capture(path)}");
            if(v==launcher) await launcher.Inspect("document.body.classList.remove('private-capture')");
        }
        report.Add($"apps={apps.Length} plugins={plugins.Length} windows={running.Length} trays={Taskbar.Trays().Count}");
        bool blurred=!control.IsVisible;
        bool widgets=await CheckWidgets(report);
        report.Add($"idleDockFps={await dock.Inspect(ReadRate)}");
        report.Add($"dwmFlushHz={await Task.Run(MeasureFlushRate):F2}");
        report.Add(await DisplayProbe.Read(dock.Handle));
        bool routes=await CheckLauncher(report);
        await launcher.Inspect("document.querySelector('input').value='(12+8)*3';document.querySelector('input').dispatchEvent(new Event('input'))");
        await Task.Delay(180);
        var result=await launcher.Inspect("document.querySelector('#results .flex')?.textContent");
        report.Add("calculator="+result);
        await launcher.Capture(path,"calculator");
        escapeRequest="noDispatch";
        await launcher.Inspect("window.dispatchEvent(new KeyboardEvent('keydown',{key:'Escape'}))");
        await Task.Delay(160);
        bool escaped=!launcher.IsVisible;
        bool focus=previous==0 || Desktop.GetForegroundWindow()==previous;
        report.Add($"controlBlur={blurred} launcherEscape={escaped} focusRestored={focus} handoff={escapeRequest}");
        launcher.Present();
        await Task.Delay(150);
        control.Present();
        await Task.Delay(160);
        blurred&=!launcher.IsVisible;
        await control.Inspect("document.querySelectorAll('nav button')[2].click()");
        bool timer=await CheckFocus(path,report);
        int prior=generation;
        await control.Inspect("document.querySelector('[data-command=reload]').click()");
        for(int i=0;i<40 && generation==prior;i++) await Task.Delay(50);
        bool reloaded=generation>prior;
        NotificationProbe.Inject(check,live,NoticeReceived);
        bool injected=await WaitForView(top,"document.querySelector('#island').classList.contains('live') && document.querySelector('#count').textContent.endsWith('/ 4')") &&
            inbox.Items.Select(i=>i.Source).Distinct().Count()==4;
        report.Add($"selfCheckSources={injected}");
        await Task.Delay(520);
        await top.Capture(path,"toast");
        bool hintFits=await top.Inspect("""
            (() => {
              const hint=document.querySelector('output').getBoundingClientRect()
              const island=document.querySelector('#island').getBoundingClientRect()
              const bar=document.querySelector('header').getBoundingClientRect()
              return hint.width>0 && hint.left>=0 && hint.right<=innerWidth && hint.top>bar.bottom &&
                hint.bottom<=innerHeight && (hint.left>island.right || hint.right<island.left)
            })()
            """)=="true";
        await top.Inspect("document.querySelector('#island').dispatchEvent(new MouseEvent('mouseenter'))");
        await Task.Delay(520);
        await top.Capture(path,"detail");
        bool expanded=Hits(top,top.Width/2,140) && !Hits(top,16,128);
        await top.Inspect("document.querySelector('#island').dispatchEvent(new MouseEvent('contextmenu'))");
        await Task.Delay(650);
        bool collapsed=!Hits(top,top.Width/2,80) && Hits(top,top.Width/2,18);
        bool floating=await FloatingHeader();
        report.Add($"islandExpanded={expanded} islandCollapsed={collapsed} floating={floating}");
        await control.Inspect("document.querySelectorAll('nav button')[0].click()");
        await Task.Delay(300);
        // The transient reload hint owns a hit region. Let its own close
        // finish before measuring whether a material update changes any clips.
        layout&=await WaitForView(top,"document.querySelector('output').hidden");
        var styleClips=views.Select(v=>v.HitClipCalls).ToArray();
        int initialBlur=config.Blur;
        await control.Inspect("(()=>{const s=document.querySelector('#blur');s.valueAsNumber++;s.dispatchEvent(new Event('input'))})()");
        await Task.Delay(180);
        int outwardBlur=config.Blur;
        bool changed=outwardBlur==initialBlur+1;
        await control.Inspect("(()=>{const s=document.querySelector('#blur');s.valueAsNumber--;s.dispatchEvent(new Event('input'))})()");
        await Task.Delay(180);
        var deltas=views.Select((v,i)=>v.HitClipCalls-styleClips[i]).ToArray();
        int clipDelta=deltas.Sum();
        bool material=changed && config.Blur==initialBlur && clipDelta==0;
        report.Add($"hintFits={hintFits} materialRoundTrip={material} materialHitClips={clipDelta} blurPath={initialBlur},{outwardBlur},{config.Blur} perView={string.Join(",",deltas)}");
        await control.Inspect("document.querySelectorAll('nav button')[0].click();document.querySelector('#mode').click()");
        await Task.Delay(600);
        await control.Capture(path,"inverted");
        layout&=await CheckLayout(report);
        await control.Inspect("document.querySelectorAll('nav button')[3].click()");
        await Task.Delay(320);
        await control.Capture(path,"plugins");
        layout&=await PageFits("plugins",report);
        await control.Inspect("document.querySelectorAll('nav button')[2].click()");
        await Task.Delay(320);
        await control.Capture(path,"notices-light");
        layout&=await PageFits("notices",report);
        await control.Inspect("document.querySelectorAll('nav button')[1].click()");
        await Task.Delay(320);
        await control.Capture(path,"system");
        const string restoreInView="""
            (() => {
              const box=document.querySelector('.scroll').getBoundingClientRect()
              const button=document.querySelector('[data-command=restore]').getBoundingClientRect()
              return button.height>0 && button.top>=box.top && button.bottom<=box.bottom
            })()
            """;
        bool restoreVisible=await control.Inspect(restoreInView)=="true";
        await control.Inspect("document.querySelector('[data-command=restore]').scrollIntoView({block:'nearest'})");
        bool restoreReachable=await control.Inspect(restoreInView)=="true";
        report.Add($"restoreVisible={restoreVisible} restoreReachable={restoreReachable}");
        layout&=restoreVisible && restoreReachable;
        escapeRequest="noDispatch";
        await control.Inspect("window.dispatchEvent(new KeyboardEvent('keydown',{key:'Escape'}))");
        await Task.Delay(160);
        escaped&=!control.IsVisible;
        bool controlRestored=previous==0 || Desktop.GetForegroundWindow()==previous;
        focus&=controlRestored;
        report.Add($"launcherBlur={!launcher.IsVisible} controlEscape={!control.IsVisible} focusRestored={controlRestored} handoff={escapeRequest} bothRestored={focus} controlReload={reloaded}");
        bool perimeter=await CheckDockPerimeter(report);
        int restClips=dock.HitClipCalls;
        await dock.Inspect("document.querySelector('#shelf').dispatchEvent(new MouseEvent('mouseenter'))");
        await Task.Delay(120);
        int entryClips=dock.HitClipCalls-restClips;
        report.Add($"dockEntryClips={entryClips}");
        perimeter&=entryClips==1;
        int beforeHitClips=dock.HitClipCalls;
        // Compare with a second, stationary WebView on the same compositor.
        await top.Inspect(SampleFrames);
        // Drive the shelf's real spring without arming the delayed tile preview.
        await dock.Inspect("""
            (() => {
              const shelf=document.querySelector('#shelf')
              const r=shelf.getBoundingClientRect()
              let step=0
              window.__sweepDone=false
              function move(){
                shelf.dispatchEvent(new MouseEvent('mousemove',{
                  clientX:r.left+32+(r.width-64)*step/19,clientY:r.top+r.height/2
                }))
                if(++step<20)setTimeout(move,35)
                else window.__sweepDone=true
              }
              move()
            })()
            """);
        await Task.Delay(700);
        for(int i=0;i<40 && await dock.Inspect("window.__sweepDone")!="true";i++) await Task.Delay(35);
        await Task.Delay(70);
        int animHitClips=dock.HitClipCalls-beforeHitClips,dockGlassCount=dock.GlassCount;
        string zoom=await dock.Inspect("Math.max(...[...document.querySelectorAll('.tile')].map(n=>n.getBoundingClientRect().width))");
        var perf=JsonNode.Parse(await dock.Inspect("window.__dockPerf"))!;
        double fps=perf["fps"]!.GetValue<double>(),p95FrameMs=perf["p95Ms"]!.GetValue<double>(),
            p95WorkMs=perf["paintP95Ms"]!.GetValue<double>();
        int frames=perf["frames"]!.GetValue<int>();
        double longest=perf["samples"]!.AsArray().Max(n=>n!.GetValue<double>());
        report.Add($"animHitClips={animHitClips} dockGlassCount={dockGlassCount} frames={frames} fps={fps:F2} p95FrameMs={p95FrameMs:F2} p95WorkMs={p95WorkMs:F2} maxFrameMs={longest:F2}");
        report.Add($"topbarFps={await top.Inspect(ReadRate)} topbarP95={await top.Inspect(ReferenceP95)}");
        report.Add($"dockIntervalsOver17={perf["samples"]!.AsArray().Count(n=>n!.GetValue<double>()>17)}/{frames-1}");
        // 60 Hz timestamps are quantized to 16.6/16.7 ms.
        bool smooth=await dock.Inspect("window.__sweepDone")== "true" && frames>=35 &&
            fps>=59.5 && p95FrameMs<=17 && p95WorkMs<8 && longest<25;
        report.Add($"displayHz={DisplayHz()} sessionDisplay={displayState} webview={CoreWebView2Environment.GetAvailableBrowserVersionString()} smooth={smooth}");
        await dock.Inspect("""
            (() => {
              const shelf=document.querySelector('#shelf')
              const tiles=[...shelf.querySelectorAll('.tile')]
              const tile=tiles[Math.floor(tiles.length/2)]
              const rect=tile.getBoundingClientRect()
              const at={clientX:rect.x+rect.width/2,clientY:rect.y+rect.height/2}
              tile.dispatchEvent(new MouseEvent('mouseenter',at))
              shelf.dispatchEvent(new MouseEvent('mousemove',at))
            })()
            """);
        for(int i=0;i<40;i++)
        {
            await Task.Delay(50);
            if(await dock.Inspect("document.querySelector('#preview').offsetHeight>0")=="true") break;
        }
        await Task.Delay(120);
        // A live window title can contain a private document path. Preserve the
        // layout and hit boxes while suppressing private text in the saved PNG.
        bool masked=await dock.Inspect("""
            (()=>{
              const title=document.querySelector('#preview h3')?.textContent
              const privateRows=[...document.querySelectorAll('#preview .row .ell')].filter(n=>n.textContent!==title)
              for(const row of privateRows)row.classList.add('redacted')
              return privateRows.length>0
            })()
            """)=="true";
        if(masked) await Task.Delay(100);
        try { await dock.Capture(path,"fisheye"); }
        finally { if(masked) await dock.Inspect("document.querySelectorAll('#preview .row .ell').forEach(n=>n.classList.remove('redacted'))"); }
        report.Add($"previewTitleMasked={masked}");
        bool clearance=await dock.Inspect("""
            (() => {
              const preview=document.querySelector('#preview').getBoundingClientRect()
              const tiles=[...document.querySelectorAll('.tile')].map(t=>t.getBoundingClientRect())
              return preview.height>0 && tiles.every(t=>t.top-preview.bottom>=5 && t.left>=0 && t.right<=innerWidth)
            })()
            """)=="true";
        report.Add($"previewClearance={clearance}");
        int previewGlass=dock.GlassCount;
        var preview=JsonSerializer.Deserialize<double[]>(await dock.Inspect("(()=>{const r=document.querySelector('#preview').getBoundingClientRect();return [r.x+r.width/2,r.y+r.height/2,r.y]})()"));
        bool previewHit=preview is [var x,var y,>0] && Hits(dock,x,y);
        bool shelfHit=Hits(dock,dock.Width/2,dock.Height-30);
        bool clear=!Hits(dock,20,16) && !Hits(dock,20,dock.Height-32);
        report.Add($"dockPreview={previewHit} dockShelf={shelfHit} dockClear={clear} previewTop={preview?[2]} previewGlass={previewGlass}");
        await dock.Inspect("""
            (()=>{const shelf=document.querySelector('#shelf'),p=document.querySelector('#preview')
              shelf.dispatchEvent(new MouseEvent('mouseleave'))
              setTimeout(()=>p.dispatchEvent(new MouseEvent('mouseenter')),120)})()
            """);
        await Task.Delay(350);
        bool crossed=await dock.Inspect("!document.querySelector('#preview').hidden")=="true";
        await dock.Inspect("document.querySelector('#preview').dispatchEvent(new MouseEvent('mouseleave'))");
        await Task.Delay(900);
        report.Add($"dockCrossed={crossed}");
        perimeter&=crossed && await CheckDockPerimeter(report);
        await canvas.Capture(path,"widgets-light");
        try
        {
            foreach(var (width,height) in new[]{(1280,720),(1366,768),(1024,600)})
            {
                canvas.ProbeViewport(width,height);
                var sized=await WaitForView(canvas,$"Math.abs(innerWidth-{width})<=1 && Math.abs(innerHeight-{height})<=1");
                await Task.Delay(250);
                bool fit=sized && await CheckCardBounds();
                report.Add($"viewport={width}x{height} fits={fit}");
                layout&=fit;
                if(width==1280) await canvas.Capture(path,"widgets-compact");
            }
        }
        finally { canvas.ProbeViewport(canvas.Width,canvas.Height); }
        await Task.Delay(450);
        layout&=await CheckCardBounds();
        widgets&=await CheckClock(report);
        widgets&=!config.WidgetsLocked && await canvas.Inspect("!document.body.classList.contains('locked')")== "true";
        foreach(var id in canvas.Site.Enabled.Keys.ToArray())
            widgets&=await canvas.Site.Inspect(id,"document.documentElement.dataset.mode==='light'")=="true";
        report.Add($"widgetsAndTheme={widgets} reloadGeneration={generation} rejected={faults.Count}");
        report.Add($"zoom={zoom} notices={inbox.Items.Select(i=>i.Source).Distinct().Count()}");
        report.Add("notification="+permission);
        report.Add(registered);
        try { await media.Connect();report.Add("SMTC=connected"); } catch(Exception e) { report.Add($"SMTC=0x{e.HResult:X}"); }
        try { report.Add("UIA="+(await Task.Run(tray.Scan)).Items.Length); } catch(Exception e) {report.Add($"UIA=0x{e.HResult:X}");}
        try { report.Add($"outputs={Audio.Read().Devices.Length} brightness={SystemStats.Brightness()}"); } catch(Exception e) {Program.Log(e);}
        bool attached=Desktop.IsDesktopChild(canvas.Handle);
        report.Add(string.Join(" ",views.Select(v=>$"{v.View}:0x{v.BackdropResult:X}/{v.BrowserId}"))+$" count={inbox.Items.Length} size={config.Size} attached={attached}");
        bool behavior=injected && perimeter && layout && routes && timer && hintFits && material && clearance && faults.Count==0 &&
            reloaded && blurred && escaped && focus && expanded && collapsed && previewHit && shelfHit && clear && widgets &&
            views.Select(v=>v.BrowserId).Distinct().Count()==1 && canvas.Attached && attached &&
            views.All(v=>v.BackdropResult==0) && result=="\"60\"" && inbox.Items.Length==4 &&
            floating && animHitClips==0 && dockGlassCount==1 && previewGlass==2 &&
            double.TryParse(zoom,NumberStyles.Float,CultureInfo.InvariantCulture,out double pixels) && pixels>config.Size+8;
        bool pass=behavior && smooth;
        report.Add($"runUtc={started:O} hostBuild={typeof(Shell).Module.ModuleVersionId}");
        report.Add("captures="+string.Join(",",views.SelectMany(v=>v.Captured).Order()));
        report.Add($"behavior={behavior} smooth={smooth} pass={pass}");
        await File.WriteAllLinesAsync(Path.Combine(path,"report.txt"),report);
        Application.Current.Shutdown(pass ? 0 : 4);
    }
    nint Hook(nint h,int msg,nint w,nint l,ref bool handled)
    {
        if(check && msg==0x218 && w==0x8013) ReadDisplayState(l); // PBT_POWERSETTINGCHANGE
        if(msg==windows?.ShellMessage) windows.Shell((int)w,l);
        if(msg==0x312 && !check) Post(()=>Toggle(w==1?control:launcher));
        if(msg==0x001a && w==20) Post(()=>_=Wallpaper());
        if(msg==0x7e || msg==explorerMessage) Post(()=>{
            if(msg==explorerMessage) canvas.EnsureDesktop(true);
            Publish(reposition:true);
        });
        return 0;
    }
    void Fullscreen(bool state)
    {
        if(state==full) return;
        full=state;
        Broadcast("sleep",state);
        if(full) { top.Conceal(); dock.Conceal(); control.Conceal(); launcher.Conceal(); }
        else { top.Present(); dock.Present(); }
        UpdateDodge();
    }
    async Task ProbeEdges()
    {
        if(check || full || probing || disposed) return;
        probing=true;
        try
        {
            coverage=await Task.Run(()=>Desktop.DetectEdgeCoverage());
            if(!disposed) UpdateDodge();
        }
        finally { probing=false; }
    }
    void UpdateDodge(bool force=false)
    {
        bool nextTop=!check && !full && !config.ReserveTopBar && coverage.Top;
        bool nextBottom=!check && !full && config.AutoHide && coverage.Bottom;
        if(!force && nextTop==dodgeTop && nextBottom==dodgeBottom) return;
        (dodgeTop,dodgeBottom)=(nextTop,nextBottom);
        if(!nextTop) topReveal.Reset();
        if(!nextBottom) dockReveal.Reset();
        if(nextTop || nextBottom) pointer.Start(); else pointer.Stop();
        PublishDodge();
    }
    void PublishDodge()
    {
        top.Send("dodge",new {top=dodgeTop && !topReveal.Visible});
        dock.Send("dodge",new {bottom=dodgeBottom && !dockReveal.Visible});
    }
    void SampleEdges()
    {
        if(full || disposed || !Desktop.GetCursorPos(out var pt)) return;
        var now=Environment.TickCount64;
        bool pressed=Desktop.GetAsyncKeyState(1)<0 || Desktop.GetAsyncKeyState(2)<0;
        bool changed=false;
        void Sample(Surface view,EdgeReveal latch,bool upper)
        {
            if(!Desktop.GetWindowRect(view.Handle,out var r)) return;
            bool prior=latch.Visible;
            changed|=prior!=latch.SampleSurface(now,upper,pt.X-r.Left,pt.Y-r.Top,r.Right-r.Left,r.Bottom-r.Top,
                view.Scale,shelfWidth,config.Size,pressed);
        }
        if(dodgeTop) Sample(top,topReveal,true);
        if(dodgeBottom) Sample(dock,dockReveal,false);
        if(changed) PublishDodge();
    }
    async Task Refresh()
    {
        if(scanning) {refresh.Start(); return;}
        scanning=true;
        try
        {
            var probe=ProbeEdges();
            var snapshot=await Task.Run(Tracker.Snapshot);
            await probe;
            if(disposed) return;
            if(!check && !snapshot.Any(w=>w.Active)) canvas.EnsureDesktop(true);
            for(int i=0;i<snapshot.Length;i++)
            {
                var w=snapshot[i];
                var prior=running.FirstOrDefault(x=>x.Id==w.Id && x.ProcessId==w.ProcessId && x.Started==w.Started);
                snapshot[i]=w with
                {
                    Instance=prior!=null && !destroyed.Contains(w.Id)?prior.Instance:++instance,
                    Target=Applications.ResolveWindowTarget(w,apps)
                };
            }
            destroyed.Clear();
            if(snapshot.SequenceEqual(running)) return;
            running=snapshot;
            dock.Send("windows",running);
            if(launcher.IsVisible) launcher.Send("windowsChanged",true);
            top.Send("focus",running.FirstOrDefault(x=>x.Active)?.Name??"桌面");
        }
        finally {scanning=false;}
    }
    AppEntry[]? publishedApps;
    void PublishApps()
    {
        if(ReferenceEquals(publishedApps,apps)) return;
        var list=apps.OrderBy(a=>a.Label,StringComparer.CurrentCultureIgnoreCase)
            .Select(a=>new {
                target=a.Target,
                name=a.Label,
                icon=a.Icon,
                search=(a.Label+" "+Path.GetFileNameWithoutExtension(a.Target)).ToLowerInvariant()
            }).ToArray();
        control.Send("apps",list);
        publishedApps=apps;
        PublishLauncherCatalog();
    }
    AppEntry[] pinnedApps=[];
    Dictionary<string,Source?> pinSources=new(StringComparer.OrdinalIgnoreCase);
    async Task Pins()
    {
        var snapshot=apps;
        var targets=config.Pins;
        var pins=await Task.Run(()=>targets.Select(target=>{
            var matched=snapshot.FirstOrDefault(a=>a.Target.Equals(target,StringComparison.OrdinalIgnoreCase));
            if(matched!=null)
            {
                var appId=target.StartsWith(@"shell:AppsFolder\",StringComparison.OrdinalIgnoreCase) ? target[17..] : null;
                return new {target,name=matched.Label,icon=matched.Icon.Length>0?matched.Icon:Tracker.IconFor(target,appId),source=SourceRouting.PinSource(target,matched.Label)};
            }
            if(target.StartsWith(@"shell:AppsFolder\",StringComparison.OrdinalIgnoreCase))
            {
                var appId=target[17..];
                return new {target,name=appId.Split('!')[0],icon=Tracker.IconFor(target,appId),source=Notice.Identify(appId)};
            }
            var path=target=="explorer.exe" ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),target) : target;
            var name=Applications.FriendlyName(path);
            return new {target,name,icon=Tracker.IconFor(path),source=SourceRouting.PinSource(path,name)};
        }).ToArray());
        if(disposed || snapshot!=apps || !targets.SequenceEqual(config.Pins)) return;
        pinSources=pins.ToDictionary(x=>x.target,x=>x.source,StringComparer.OrdinalIgnoreCase);
        pinnedApps=pins.Select(pin=>new AppEntry(pin.name,pin.target,pin.icon)).ToArray();
        dock.Send("pins",pins);
        launcher.Send("pins",pins);
        control.Send("pins",pins);
    }
    nint previous;
    string escapeRequest="noDispatch";
    void Dismiss(Surface popup)
    {
        if(!popup.IsVisible)
        {
            if(check) escapeRequest="alreadyHidden";
            return;
        }
        bool ownsForeground=Desktop.GetForegroundWindow()==popup.Handle;
        bool restore=ownsForeground && previous!=0 && Taskbar.IsWindowVisible(previous) && !Desktop.IsIconic(previous);
        // Hand off while the popup still owns foreground activation rights.
        // Deactivated may conceal the popup synchronously.
        bool accepted=restore && Desktop.SetForegroundWindow(previous);
        if(check) escapeRequest=!ownsForeground?"lostForeground":!restore?"unavailable":accepted?"accepted":"denied";
        popup.Conceal();
    }
    void Toggle(Surface target)
    {
        if(target.IsVisible) {Dismiss(target);return;}
        if(full) return;
        var currentWindow=Desktop.GetForegroundWindow();
        if(!views.Any(v=>v.Handle==currentWindow)) previous=currentWindow;
        if(target==launcher) { noticeChoice=null; PublishLauncherCatalog(); }
        target.Present();
        if(target==control) _=Panel();
    }
    async Task Panel()
    {
        try
        {
            control.Send("focusState",focusSession.Read(Environment.TickCount64));
            control.Send("wallpaper",new{thumb=currentWall?.Thumb??"",path=current??""});
            PublishApps();
            control.Send("brightness",await Task.Run(()=>SystemStats.Brightness()));
            MixerUpdate(await Task.Run(Audio.Read));
        }
        catch(Exception e) { Program.Log(e); Hint("部分系统设备不可用"); }
    }
    void MixerUpdate(Mixer m)
    {
        top.Send("sound",new{m.Volume,m.Muted});
        control.Send("mixer",m);
    }
    void SyncQuota()
    {
        if(!quotaSession.Update(quotaReady && !disposed && !check,canvas.Site.Enabled.Values)) return;
        if(quotaSession.Token.HasValue)
        {
            quotaTimer.Start();
            _=RefreshQuota(true);
        }
        else quotaTimer.Stop();
    }
    async Task RefreshQuota(bool sendCacheFirst=false)
    {
        if(quotaSession.Token is not {} token || disposed || check) return;
        if(sendCacheFirst && quota.Cached() is {} cached) canvas.Send("quota",cached);
        try
        {
            var fresh=await Task.Run(()=>quota.RefreshAsync(token),token);
            if(!disposed && quotaSession.Token==token && fresh!=null) canvas.Send("quota",fresh);
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested) { }
        catch(Exception e) { Program.Log(e); }
    }
    DateTime publishedDay;
    async Task Sample()
    {
        if(!live) canvas.EnsureDesktop();
        if(!check && toasts.Status!=lastToastStatus)
        {
            lastToastStatus=toasts.Status;
            UpdateGuard();
        }
        if(meterBusy || full) return;
        meterBusy=true;
        try
        {
            var network=await Task.Run(stats.Sample);
            top.Send("stats",network);
            canvas.Send("metrics",vitals.Read(network));
            var today=DateTime.Today;
            if(today!=publishedDay)
            {
                canvas.Send("date",CalendarInfo.Read(today));
                publishedDay=today;
            }
            MixerUpdate(await Task.Run(Audio.Read));
        }
        catch(Exception) {top.Send("sound",null);}
        finally {meterBusy=false;}
    }
    async Task Wallpaper()
    {
        var path=Pictures.Wallpaper();
        current=path;
        var pic=await Task.Run(()=>Pictures.Load(path));
        if(disposed || current!=path) return;
        currentWall=pic;
        if(pic!=null && pic.Path==current)
        {
            var c=System.Drawing.ColorTranslator.FromHtml(pic.Color);
            seed=new(c.R,c.G,c.B);
        }
        Publish();
        control.Send("wallpaper",new{thumb=currentWall?.Thumb??"",path=current??""});
    }
    string? lastToastStatus;
    void UpdateGuard()
    {
        bool armed=guard.Running,active=config.Replace && armed;
        byte dockDip=(byte)(active && !config.AutoHide ? Math.Clamp(config.Size+35,0,200) : 0);
        byte topDip=(byte)(active && config.ReserveTopBar ? 36 : 0);
        guard.Command=new WatchdogCommand(active,active && config.ReserveTopBar,
            armed && config.HideDesktopIcons,armed && config.SuppressNativeToasts && toasts.Receiving,dockDip,topDip);
    }
    void Publish(bool reposition=false)
    {
        UpdateGuard();
        bool armed=guard.Running,active=config.Replace && armed;
        foreach(var v in views)
        {
            v.Theme(config.Dark);
            v.Position(!active,reposition);
        }
        Broadcast("style",new{config,palette=Palette.Create(seed,config),armed});
        UpdateDodge(true);
    }
    void Change(Settings next)
    {
        var old=config;
        if(next==old) return;
        bool paths=next.Pins!=old.Pins || next.Folders!=old.Folders || next.Workspace!=old.Workspace || next.LauncherItems!=old.LauncherItems;
        config=paths?next.Normalize():next.ClampValues();
        var c=config;
        if(c==old) return;
        if(c.Silent!=old.Silent || c.Blocked!=old.Blocked || c.DoNotDisturb!=old.DoNotDisturb || c.BlockAll!=old.BlockAll)
            PublishPolicy();
        if(c.Plugins!=old.Plugins || c.Disabled!=old.Disabled) UpdateGrants();
        if(!c.LauncherItems.SequenceEqual(old.LauncherItems)) dock.Send("launcherItems",c.LauncherItems);
        if((old with {Dark=c.Dark,Blur=c.Blur,Opacity=c.Opacity,Warmth=c.Warmth,Radius=c.Radius,
            Size=c.Size,Zoom=c.Zoom})==c)
        {
            if(old.Dark!=c.Dark) foreach(var v in views) v.Theme(c.Dark);
            if(old.Size!=c.Size && !c.AutoHide) UpdateGuard();
            var values=new {c.Dark,c.Blur,c.Opacity,c.Warmth,c.Radius,c.Size,c.Zoom};
            var message=new {config=values,palette=Palette.Create(seed,c)};
            if((old with {Size=c.Size,Zoom=c.Zoom})==c)
            {
                dock.Send("material",message);
                control.Send("material",message);
            }
            else Broadcast("material",message);
        }
        else if((old with {Silent=c.Silent,Blocked=c.Blocked,DoNotDisturb=c.DoNotDisturb,BlockAll=c.BlockAll})!=c)
            Publish();
        ScheduleSave();
    }
    void ScheduleSave()
    {
        dirty=true;
        save.Stop(); save.Start();
    }
    Task saved=Task.CompletedTask;
    void Persist()
    {
        save.Stop();
        if(!dirty || check) return;
        dirty=false;
        var snapshot=config;
        // Preserve write order without file probing or Flush(true) on the dispatcher.
        saved=saved.ContinueWith(_=>{
            try { store.Save(snapshot); }
            catch(Exception e) { Program.Log(e); Post(()=>{dirty=true; Hint("无法保存设置");}); }
        },TaskScheduler.Default);
    }
    public void Dispose()
    {
        disposed=true;
        if(displayRegistration!=0) UnregisterPowerSettingNotification(displayRegistration);
        guard.Dispose();
        quotaSession.Dispose();
        watcher?.Dispose();
        debounce.Stop();
        foreach(var t in new[]{meter,wave,refresh,edges,pointer,save,quotaTimer,focusTimer}) t.Stop();
        Persist();
        sessions?.Dispose();
        toasts.Dispose();
        media.Dispose();
        windows?.Dispose();
        saved.GetAwaiter().GetResult();
        Desktop.UnregisterHotKey(top.Handle,1);
        Desktop.UnregisterHotKey(top.Handle,2);
    }
}
