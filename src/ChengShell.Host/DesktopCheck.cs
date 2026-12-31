using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace ChengShell.Host;

sealed partial class Shell
{
    [DllImport("user32")] static extern nint WindowFromPoint(System.Drawing.Point point);
    [DllImport("user32")] static extern bool IsChild(nint parent,nint child);
    [DllImport("user32")] static extern nint GetAncestor(nint hwnd,uint flags);
    [DllImport("user32")] static extern nint GetDC(nint hwnd);
    [DllImport("user32")] static extern int ReleaseDC(nint hwnd,nint dc);
    [DllImport("gdi32",SetLastError=true)] static extern bool BitBlt(nint target,int x,int y,int w,int h,nint source,int left,int top,uint op);
    [DllImport("dwmapi")] static extern int DwmFlush();
    [DllImport("user32")] static extern nint RegisterPowerSettingNotification(nint hwnd,in Guid setting,uint flags);
    [DllImport("user32")] static extern bool UnregisterPowerSettingNotification(nint registration);
    static readonly Guid SessionDisplay=new("2B84C20E-AD23-4DDF-93DB-05FFBD7EFCA5");
    string displayState="Unknown";
    nint displayRegistration;
    void ReadDisplayState(nint payload)
    {
        if(payload==0 || Marshal.PtrToStructure<Guid>(payload)!=SessionDisplay || Marshal.ReadInt32(payload,16)!=4) return;
        displayState=Marshal.ReadInt32(payload,20) switch {0=>"Off",1=>"On",2=>"Dim",_=>"Unknown"};
    }
    [DllImport("gdi32")] static extern int GetDeviceCaps(nint dc,int index);
    static int DisplayHz()
    {
        var dc=GetDC(0);
        if(dc==0) return 0;
        try { return GetDeviceCaps(dc,116); } // VREFRESH, nominal, independent of browser rAF
        finally { ReleaseDC(0,dc); }
    }
    static double MeasureFlushRate()
    {
        // Separate native reference, outside the timed JS sweep.
        if(DwmFlush()!=0) return 0;
        var elapsed=Stopwatch.StartNew();
        for(int i=0;i<30;i++) if(DwmFlush()!=0) return 0;
        return 30/elapsed.Elapsed.TotalSeconds;
    }

    const string SampleFrames="""
        (() => {
          const times=window.__referenceFrames=[]
          function sample(t){
            times.push(t)
            if(t-times[0]<900)requestAnimationFrame(sample)
          }
          requestAnimationFrame(sample)
        })()
        """;
    const string ReadRate="""
        (() => {
          const t=window.__referenceFrames
          return t.length<2?null:Math.round(100000*(t.length-1)/(t.at(-1)-t[0]))/100
        })()
        """;

    const string ReferenceP95="""
        (()=>{const t=window.__referenceFrames
          const gaps=t.slice(1).map((v,i)=>v-t[i]).sort((a,b)=>a-b)
          return Math.round(100*gaps[Math.ceil(gaps.length*.95)-1])/100})()
        """;
    readonly List<string> cadence=[];
    async Task ProbeCadence(string label,bool glass)
    {
        dock.ProbeGlass(glass);
        await Task.Delay(220);
        await dock.Inspect(SampleFrames);
        bool complete=await WaitForView(dock,"window.__referenceFrames.at(-1)-window.__referenceFrames[0]>=900");
        string rate=await dock.Inspect(ReadRate);
        string count=await dock.Inspect("window.__referenceFrames.length");
        string p95=await dock.Inspect(ReferenceP95);
        cadence.Add($"reference={label} glass={glass} complete={complete} frames={count} fps={rate} p95={p95}");
    }

    static string WatchdogPath()
    {
        // Match the host's configuration when launched directly from dotnet build.
        var output=new DirectoryInfo(AppContext.BaseDirectory);
        if(output.Parent?.Parent?.Parent is {Name:"bin",Parent.Name:"ChengShell.Host"} bin)
            return Path.Combine(Program.Root,"src","ChengShell.Watchdog","bin",
                Path.GetRelativePath(bin.FullName,output.FullName),"ChengShell.Watchdog.exe");
        return Path.Combine(Program.Root,"dist","ChengShell.Watchdog.exe");
    }

    [DllImport("user32")] static extern nint SendMessage(nint hwnd,int msg,nint w,nint l);
    static bool Hits(Surface view,double x,double y)
    {
        if(!Desktop.GetWindowRect(view.Handle,out var bounds)) return false;
        var target=WindowFromPoint(new(bounds.Left+(int)(x*view.Scale),bounds.Top+(int)(y*view.Scale)));
        return target==view.Handle || IsChild(view.Handle,target);
    }
    static async Task<bool> WaitForView(Surface view,string condition)
    {
        var elapsed=Stopwatch.StartNew();
        while(elapsed.ElapsedMilliseconds<2000)
        {
            if(await view.Inspect(condition)=="true") return true;
            await Task.Delay(25);
        }
        return false;
    }
    async Task<bool> CheckLauncher(List<string> report)
    {
        // The default profile has one pin. Validate a real, unpinned tile up
        // to the process-launch boundary without allowing any external action.
        var key=JsonSerializer.Deserialize<string>(await launcher.Inspect("""
            (() => {
              const tile=document.querySelector('#shortcuts [data-result]')
              if(!tile) return null
              tile.click()
              return tile.dataset.result
            })()
            """));
        for(int i=0;i<20 && checkedResult==null && key!=null;i++) await Task.Delay(20);
        string? checkedLaunch=checkedResult?.Target;
        bool current=key!=null && results.TryGetValue(key,out var item) && checkedLaunch!=null &&
            item.Target==checkedLaunch && !config.Pins.Contains(checkedLaunch,StringComparer.OrdinalIgnoreCase);
        report.Add($"unpinnedLaunchRoute={current}");
        bool scopes=await launcher.Inspect("""
            ['windows','folders'].every(s=>document.querySelector('[data-scope='+s+']')?.offsetWidth>0)
            """)=="true";
        report.Add($"launcherScopes={scopes}");
        if(!scopes) return false;
        const string tab="document.querySelector('input').dispatchEvent(new KeyboardEvent('keydown',{key:'Tab'}))";
        const string enter="document.querySelector('input').dispatchEvent(new KeyboardEvent('keydown',{key:'Enter'}))";
        checkedResult=null;
        // Same event loop turn: a fast Tab + Enter must not be dropped while
        // the host is still resolving the new scope.
        await launcher.Inspect(tab+";"+enter);
        bool visible=await WaitForView(launcher,"!!document.querySelector('[data-kind=window].sel') && document.querySelector('#shortcuts').hidden");
        for(int i=0;i<20 && checkedResult==null;i++) await Task.Delay(20);
        var expected=running.FirstOrDefault(w=>w.Id!=previous)??running.FirstOrDefault();
        bool window=visible && checkedResult?.Window is {} w && w==expected && WindowSearch.IsCurrent(w,running);
        bool queued=false;
        if(running.Length>=2)
        {
            checkedResult=null;
            await launcher.Inspect("document.querySelector('[data-scope=all]').click();"+tab+
                ";document.querySelector('input').dispatchEvent(new KeyboardEvent('keydown',{key:'ArrowDown'}));"+enter);
            for(int i=0;i<50 && checkedResult==null;i++) await Task.Delay(20);
            var second=running.OrderBy(w=>w.Id==previous).ElementAt(1);
            queued=checkedResult?.Window==second;
            var staleRequest=searchRequest-1;
            checkedResult=null;
            var validKey=results.FirstOrDefault(x=>x.Value.Window==second).Key;
            if(validKey!=null) await RunResult(validKey,staleRequest);
            queued&=validKey!=null && checkedResult==null;
        }
        report.Add($"queuedDownEnterAndStaleId={queued} windows={running.Length}");
        // Only capture rows whose titles consist solely of the application
        // name. Document titles/paths stay in memory, even on a shared PC.
        var safe=running.FirstOrDefault(candidate=>candidate.Title==candidate.Name &&
            candidate.Name.Length<=64 && windowSearch.Match(running,candidate.Name).All(m=>m.Window.Title==m.Window.Name));
        if(safe!=null)
        {
            var name=JsonSerializer.Serialize(safe.Name);
            await launcher.Inspect($"document.querySelector('input').value={name};document.querySelector('input').dispatchEvent(new Event('input'))");
            if(await WaitForView(launcher,$"document.querySelector('.sel strong')?.textContent==={name} && [...document.querySelectorAll('.destination .small')].every(b=>['已打开','已最小化'].includes(b.textContent))"))
            {
                await Task.Delay(250);
                await launcher.Capture(Path.Combine(Program.Data,"check"),"window-search");
            }
        }
        checkedResult=null;
        await launcher.Inspect("document.querySelector('input').value=''");
        await launcher.Inspect(tab);
        bool folders=await WaitForView(launcher,"document.querySelectorAll('[data-kind=folder]').length>=2 && !document.querySelector('[data-kind=window]')");
        await Task.Delay(210);
        await launcher.Capture(Path.Combine(Program.Data,"check"),"folders");
        await launcher.Inspect("""
            (()=>{const q=document.querySelector('input');q.value='xiazai';q.dispatchEvent(new Event('input'))})()
            """);
        bool filtered=await WaitForView(launcher,"document.querySelectorAll('[data-kind=folder]').length===1 && document.querySelector('.sel strong')?.textContent==='下载'");
        await launcher.Inspect(enter);
        for(int i=0;i<20 && checkedResult==null;i++) await Task.Delay(20);
        bool folder=folders && filtered && checkedResult?.Folder=="downloads";
        checkedResult=null;
        if(key!=null) await RunResult(key,searchRequest);
        bool staleRejected=key!=null && !results.ContainsKey(key) && checkedResult==null;
        await launcher.Inspect("document.querySelector('[data-scope=all]').click()");
        report.Add($"windowEnter={window} folderPinyinEnter={folder} staleResultRejected={staleRejected}");
        const string typed="document.querySelector('input').value=";
        const string submit=";document.querySelector('input').dispatchEvent(new Event('input'))";
        await launcher.Inspect(typed+"'restore'"+submit);
        bool exact=await WaitForView(launcher,"document.querySelector('#results .sel .flex')?.textContent==='还原原生桌面'");
        await launcher.Inspect(typed+"'res'"+submit);
        bool protectedCommand=exact && await WaitForView(launcher,"document.querySelector('#results').ariaBusy==='false' && !document.querySelector('#results').textContent.includes('还原原生桌面')");
        report.Add($"restoreExactOnly={protectedCommand}");
        return current && window && folder && staleRejected && (running.Length<2 || queued) && protectedCommand;
    }
    async Task<bool> CheckFocus(string path,List<string> report)
    {
        const string showTimer="document.querySelectorAll('.calendar .pageBar button')[3].click()";
        const string showClock="document.querySelectorAll('.calendar .pageBar button')[1].click()";
        const string toggle="document.querySelector('.timerActions .primary').click()";
        const string runningView="!!document.querySelector('.focusTimer[data-phase=Running][data-minutes=\"15\"]')";
        await canvas.Inspect(showTimer);
        await canvas.Inspect("document.querySelector('.timerActions [data-minutes=\"15\"]').click()");
        await canvas.Inspect(toggle);
        bool started=await WaitForView(control,runningView) && await WaitForView(top,
            "!document.querySelector('#focusRemaining').hidden && document.querySelector('#focusRemaining').textContent.startsWith('专注 14:')");
        await control.Inspect("document.querySelector('nav button').click()");
        await top.Inspect("document.querySelector('#focusRemaining').click()");
        bool returnToTimer=await WaitForView(control,"document.querySelector('#session').offsetWidth>0");
        NotificationProbe.Inject(check,live,NoticeReceived,focusOnly:true);
        bool quiet=await WaitForView(top,"document.querySelector('#quiet b').textContent==='1' && document.querySelector('#detail').hidden")
            && await WaitForView(control,"document.querySelector('#queued').textContent==='1 条未读'")
            && inbox.Items.Length==1;
        bool fits=await control.Inspect("""
            (()=>{const s=document.querySelector('.scroll'),panel=document.querySelector('#session')
              return s.scrollWidth<=s.clientWidth && [...panel.querySelectorAll('button')].every(b=>b.offsetWidth>0 &&
                b.scrollWidth<=b.clientWidth && b.getBoundingClientRect().right<=panel.getBoundingClientRect().right)})()
            """)=="true";
        await Task.Delay(300);
        await control.Capture(path,"focus");
        await top.Capture(path,"focus-island");
        await canvas.Capture(path,"focus-clock");
        await control.Inspect("document.querySelector('nav button').click()");
        var separated=await top.Inspect("""
            (()=>{
              const island=document.querySelector('#island'),timer=document.querySelector('#focusRemaining'),badge=document.querySelector('#unread')
              island.dispatchEvent(new MouseEvent('mouseenter'))
              const t=timer.getBoundingClientRect(),b=badge.getBoundingClientRect()
              const hit=(r,el)=>el.contains(document.elementFromPoint(r.x+r.width/2,r.y+r.height/2))
              const ok=document.querySelector('#detail').hidden && t.right<=b.left && hit(t,timer) && hit(b,badge)
              timer.click()
              return ok && document.querySelector('#detail').hidden
            })()
            """)=="true" && await WaitForView(control,"document.querySelector('#session').offsetWidth>0");
        await top.Inspect("document.querySelector('#unread').click()");
        bool manual=await WaitForView(top,"!document.querySelector('#detail').hidden");
        await top.Inspect("""
            (()=>{const el=document.querySelector('#island')
              el.dispatchEvent(new MouseEvent('contextmenu'))
              el.dispatchEvent(new MouseEvent('mouseleave'))})()
            """);
        const string silentButton="document.querySelector('[data-source=Weixin] [data-mode=Silent]')";
        const string allowButton="document.querySelector('[data-source=Weixin] [data-mode=Allow]')";
        await control.Inspect(silentButton+".click()");
        bool silent=await WaitForView(control,silentButton+".getAttribute('aria-pressed')==='true' && "+
            allowButton+".getAttribute('aria-pressed')==='false'") &&
            config.Silent.Contains(Source.Weixin) && inbox.Items.Length==1;
        await Task.Delay(350);
        await control.Capture(path,"source-muted");
        await control.Inspect(allowButton+".click()");
        bool enabled=await WaitForView(control,allowButton+".getAttribute('aria-pressed')==='true'") &&
            !config.Silent.Contains(Source.Weixin) && !config.Blocked.Contains(Source.Weixin);
        await canvas.Inspect(showClock);
        await control.Inspect(toggle);
        await canvas.Inspect(showTimer);
        bool paused=await WaitForView(canvas,"document.querySelector('.focusTimer')?.dataset.phase==='Paused'")
            && await WaitForView(top,"document.querySelector('#focusRemaining').hidden");
        var before=focusSession.Read(Environment.TickCount64);
        await canvas.Inspect(toggle);
        bool resumed=await WaitForView(control,runningView) && before.Phase==FocusPhase.Paused &&
            focusSession.Read(Environment.TickCount64).RemainingMs<=before.RemainingMs;
        // Advance only the domain clock, never the system clock. Exercise the same
        // expiry transition, then leave the completion badge visible past hint expiry.
        bool expired=focusSession.Expire(Environment.TickCount64+15*60000);
        PublishFocus();
        bool finished=await WaitForView(top,"document.querySelector('#focusRemaining').textContent==='专注完成'") &&
            await WaitForView(control,"document.querySelector('#session').dataset.phase==='Finished'");
        await Task.Delay(3350);
        finished&=await top.Inspect("document.querySelector('output').hidden && !document.querySelector('#focusRemaining').hidden")=="true";
        await top.Capture(path,"focus-finished");
        report.Add($"focusZones={separated} manualUnread={manual} silentRetained={silent} reenabled={enabled} advancedExpiry={expired} finishedRetained={finished}");
        await control.Inspect("document.querySelector('#session [data-action=reset]').click()");
        await control.Inspect("document.querySelector('#session button[data-minutes=\"25\"]').click()");
        bool reset=await WaitForView(canvas,"document.querySelector('.focusTimer output')?.textContent==='25:00'") &&
            focusSession.Read(Environment.TickCount64)==new FocusState(FocusPhase.Ready,25,1500000);
        await canvas.Inspect(showClock);
        await top.Inspect("""
            (()=>{const island=document.querySelector('#island')
              island.dispatchEvent(new MouseEvent('mouseenter'))
              document.querySelector('#read').click()
              island.dispatchEvent(new MouseEvent('mouseleave'))})()
            """);
        bool read=await WaitForView(top,"!document.querySelector('#quiet b').textContent && document.querySelector('#detail').hidden") && inbox.Items.Length==0;
        report.Add($"focusStarted={started} islandToTimer={returnToTimer} focusQuietUnread={quiet} focusFits={fits} paused={paused} resumed={resumed} reset={reset} read={read}");
        return started && returnToTimer && quiet && fits && paused && resumed && reset && read &&
            separated && manual && silent && enabled && expired && finished;
    }

    async Task<bool> PageFits(string name,List<string> report)
    {
        bool fits=await control.Inspect("""
            (()=>{const s=document.querySelector('.scroll')
              return s.scrollWidth<=s.clientWidth && s.scrollHeight<=s.clientHeight &&
                [...s.querySelectorAll('section:not([hidden]) button')].every(b=>
                  b.offsetWidth>0 && b.scrollWidth<=b.clientWidth)})()
            """)=="true";
        report.Add($"{name}Fits={fits}");
        return fits;
    }
    async Task<bool> CheckCardBounds()
    {
        const string fits="""
            (() => {
              const cards=[...document.querySelectorAll('article')].map(el=>el.getBoundingClientRect())
              return cards.length>0 && cards.every((a,i)=>a.width>0 && a.height>0 && a.left>=0 &&
                a.top>=0 && a.right<=innerWidth && a.bottom<=innerHeight && cards.slice(i+1).every(b=>
                  a.right<=b.left || b.right<=a.left || a.bottom<=b.top || b.bottom<=a.top))
            })()
            """;
        return await canvas.Inspect(fits)=="true" && await canvas.Inspect("document.querySelectorAll('article').length")==
            plugins.Count(p=>p.Widget!=null && Enabled(p)).ToString();
    }
    async Task<bool> CheckLayout(List<string> report)
    {
        bool separated=await CheckCardBounds();
        bool panel=await control.Inspect("""
            (() => {
              const scroller=document.querySelector('.scroll')
              const controls=[...document.querySelectorAll('section:not([hidden]) input[type=range]')]
              return scroller.scrollWidth<=scroller.clientWidth && controls.length>0 &&
                controls.every(c=>c.clientWidth>0 && c.nextElementSibling.scrollWidth<=c.nextElementSibling.clientWidth)
            })()
            """)=="true";
        report.Add($"widgetBounds={separated} materialLabels={panel} dark={config.Dark}");
        return separated && panel;
    }
    async Task<bool> CheckWidgets(List<string> report)
    {
        var active=canvas.Site.Enabled.Values.ToArray();
        bool pass=true;
        foreach(var p in active)
        {
            var isolated=await canvas.Site.Inspect(p.Id,"""
                (() => {
                  window.__metricProbe = false
                  addEventListener('cs-metrics', ({detail: s}) => {
                    window.__metricProbe = Object.keys(s).sort().join(',') === 'cpu,down,memory,up'
                      && [s.cpu,s.memory].every(n => Number.isFinite(n) && n>=0 && n<=100)
                      && [s.up,s.down].every(n => Number.isFinite(n) && n>=0)
                  })
                  try { void parent.document; return false } catch {}
                  return window.origin==='null' && document.documentElement.dataset.mode==='dark'
                    && !!getComputedStyle(document.documentElement).getPropertyValue('--cs-accent')
                })()
                """);
            report.Add($"widget={p.Id} isolatedAndThemed={isolated}");
            pass&=isolated=="true";
        }
        for(int i=0;meterBusy && i<100;i++) await Task.Delay(20);
        await Sample();
        await Task.Delay(200);
        foreach(var p in active)
        {
            var delivered=await canvas.Site.Inspect(p.Id,"window.__metricProbe");
            report.Add($"widget={p.Id} metrics={delivered} granted={p.Permissions.Contains("metrics")}");
            pass&=delivered==(p.Permissions.Contains("metrics")?"true":"false");
        }
        return pass && active.Length==plugins.Count(p=>p.Custom);
    }
    async Task<bool> FloatingHeader()=>config.Floating &&
        await top.Inspect("document.querySelector('header.floating')?.children.length===2 && !!document.querySelector('#island')")=="true";

    [DllImport("gdi32")] static extern nint CreateRectRgn(int left,int top,int right,int bottom);
    [DllImport("gdi32")] static extern bool DeleteObject(nint obj);
    [DllImport("user32")] static extern int GetWindowRgn(nint window,nint region);
    [DllImport("gdi32")] static extern bool PtInRegion(nint region,int x,int y);
    async Task<bool> CheckDockPerimeter(List<string> report)
    {
        var r=JsonSerializer.Deserialize<double[]>(await dock.Inspect(
            "(()=>{const r=document.querySelector('#shelf').getBoundingClientRect();return [r.left,r.top,r.right,r.bottom]})()"));
        if(r is not [var left,var topEdge,var right,var bottom]) return false;
        int tested=0,blocked=0;
        void Probe(double x,double y)
        {
            tested++;
            if(Hits(dock,x,y)) blocked++;
        }
        // WindowFromPoint can synchronously enter other processes. Bound that work.
        foreach(double u in new[]{.1,.5,.9})
        {
            double x=left+(right-left)*u,y=topEdge+(bottom-topEdge)*u;
            Probe(x,topEdge-4); Probe(x,bottom+4);
            Probe(left-4,y); Probe(right+4,y);
        }
        double cx=(left+right)/2,cy=(topEdge+bottom)/2;
        bool center=Hits(dock,cx,cy);
        report.Add($"dockPerimeterBlocked={blocked}/{tested} centerHit={center}");
        bool regionCenter=false;
        int regionBlocked=0,samples=0;
        var scale=dock.Scale;
        var region=CreateRectRgn(0,0,0,0);
        if(region==0) return false;
        try
        {
            if(GetWindowRgn(dock.Handle,region)==0) return false;
            regionCenter=PtInRegion(region,(int)(cx*scale),(int)(cy*scale));
            void Sample(double x,double y)
            {
                samples++;
                if(PtInRegion(region,(int)(x*scale),(int)(y*scale))) regionBlocked++;
            }
            for(double x=left;x<=right;x+=4) { Sample(x,topEdge-3); Sample(x,bottom+3); }
            for(double y=topEdge;y<=bottom;y+=4) { Sample(left-3,y); Sample(right+3,y); }
        }
        finally { DeleteObject(region); }
        // Report occlusion separately from an empty or misplaced native region.
        // Retain the physical hit requirement even if another program is on top.
        if(!Desktop.GetWindowRect(dock.Handle,out var rect)) return false;
        var at=WindowFromPoint(new(rect.Left+(int)(cx*scale),rect.Top+(int)(cy*scale)));
        var root=GetAncestor(at,2);
        Desktop.GetWindowThreadProcessId(root,out int owner);
        var layer=root==dock.Handle?"dock":root==0?"none":owner==Environment.ProcessId?"shell":
            Taskbar.Trays().Contains(root)?"taskbar":"external";
        report.Add($"dockRegionBlocked={regionBlocked}/{samples} regionCenter={regionCenter} centerLayer={layer} dockBottom={rect.Bottom} workBottom={Desktop.WorkArea.Bottom}");
        return center && regionCenter && tested==12 && blocked==0 && samples>0 && regionBlocked==0;
    }

    async Task<bool> CheckClock(List<string> report)
    {
        bool pages=await canvas.Inspect("""
            (() => {
              const card=document.querySelector('.calendar')
              if(!card || card.querySelector('.week'))return false
              const tabs=card.querySelectorAll('.pageBar button')
              tabs[2].click()
              const days=card.querySelector('.days')
              const count=days?.querySelectorAll('span').length
              const month=days?.offsetHeight>0 && count>=28 && count<=31
              tabs[3].click()
              const timer=card.querySelector('output')
              const focus=timer?.offsetHeight>0 && /^\d\d:\d\d$/.test(timer.textContent)
              tabs[1].click()
              return month && focus && card.querySelector('time')?.offsetHeight>0
            })()
            """)=="true";
        const string toggle="document.querySelector('[data-toggle=widgetsLocked] button').click()";
        bool lifted=false;
        meter.Stop();
        try
        {
            var points=JsonSerializer.Deserialize<double[]>(await canvas.Inspect("""
                ['time','.pageBar button:nth-of-type(3)'].flatMap(q=>{
                  const r=document.querySelector('.calendar '+q).getBoundingClientRect()
                  return [r.x+r.width/2,r.y+r.height/2]
                })
                """));
            if(points is not [var x,var y,var bx,var by]) return false;
            if(!Hits(canvas,x,y) || !Hits(canvas,bx,by))
            {
                // Never minimize other applications. Only lift our own HWND for the
                // physical pixel and locked-input probe while Explorer is covered.
                canvas.LiftForCheck();
                lifted=true;
                await Task.Delay(420);
            }
            bool unlocked=Hits(canvas,x,y) && Hits(canvas,bx,by);
            bool clearBefore=!stage.IsVisible;
            using var before=ScreenPixels();
            await control.Inspect(toggle);
            await Task.Delay(350);
            DwmFlush();
            using var after=ScreenPixels();
            bool clearAfter=!stage.IsVisible;
            report.Add($"clockUnobstructed={clearBefore && clearAfter}");
            int same=0,total=0;
            int lowBefore=255,highBefore=0,lowAfter=255,highAfter=0;
            for(int dy=-20;dy<=20;dy+=2)
                for(int dx=-60;dx<=60;dx+=2)
                {
                    int px=(int)(x*canvas.Scale)+dx,py=(int)(y*canvas.Scale)+dy;
                    var a=before.GetPixel(px,py);
                    var b=after.GetPixel(px,py);
                    lowBefore=Math.Min(lowBefore,a.G); highBefore=Math.Max(highBefore,a.G);
                    lowAfter=Math.Min(lowAfter,b.G); highAfter=Math.Max(highAfter,b.G);
                    if(Math.Abs(a.R-b.R)+Math.Abs(a.G-b.G)+Math.Abs(a.B-b.B)<=30) same++;
                    total++;
                }
            report.Add($"lockedClockPixels={same}/{total} range={lowBefore}-{highBefore}/{lowAfter}-{highAfter}");
            bool locked=config.WidgetsLocked && await canvas.Inspect(
                "document.body.classList.contains('locked') && [...document.querySelectorAll('.grip')].every(g=>g.hidden)")=="true";
            var target=WindowFromPoint(new((int)(x*canvas.Scale),(int)(y*canvas.Scale)));
            Desktop.GetWindowThreadProcessId(target,out var pid);
            bool blank=!Hits(canvas,x,y) && pid!=Environment.ProcessId,button=Hits(canvas,bx,by);
            report.Add($"clockPages={pages} unlockedHit={unlocked} locked={locked} blankClear={blank} buttonHit={button} widgetGlass={canvas.GlassCount}");
            int point=((int)(by*canvas.Scale)<<16)|(int)(bx*canvas.Scale);
            SendMessage(canvas.Handle,0x200,0,point);
            SendMessage(canvas.Handle,0x201,1,point);
            SendMessage(canvas.Handle,0x202,0,point);
            await Task.Delay(220);
            bool clicked=await canvas.Inspect("document.querySelector('.calendar .days')?.offsetHeight>0")=="true";
            report.Add($"lockedMonthClick={clicked}");
            await canvas.Inspect("document.querySelectorAll('.calendar .pageBar button')[1].click()");
            return clearBefore && clearAfter && clicked && pages && unlocked && locked && blank && button && canvas.GlassCount>=3 && same>=total*.9;
        }
        finally
        {
            try
            {
                if(config.WidgetsLocked) await control.Inspect(toggle);
                await Task.Delay(300);
            }
            finally
            {
                if(lifted) canvas.ReturnToDesktop();
                report.Add($"clockProbeLifted={lifted} reattached={Desktop.IsDesktopChild(canvas.Handle)}");
                meter.Start();
            }
        }
    }
    bool DesktopExposed()
    {
        // MinimizeAll may leave non-interactive utility windows visible. Check
        // actual foreground surfaces, including those not on the taskbar.
        var allowed=views.Select(v=>GetAncestor(v.Handle,2)).Append(Desktop.FindWindow("Progman")).ToHashSet();
        int width=Desktop.GetSystemMetrics(0),height=Desktop.GetSystemMetrics(1);
        for(int y=20;y<height;y+=60)
            for(int x=20;x<width;x+=60)
                if(!allowed.Contains(GetAncestor(WindowFromPoint(new(x,y)),2))) return false;
        return true;
    }
    static Bitmap ScreenPixels()
    {
        var image=new Bitmap(Desktop.GetSystemMetrics(0),Desktop.GetSystemMetrics(1),PixelFormat.Format24bppRgb);
        using var graphics=Graphics.FromImage(image);
        var target=graphics.GetHdc();
        var screen=GetDC(0);
        try
        {
            // SRCCOPY | CAPTUREBLT reads the actual, already-composited desktop.
            if(screen==0 || !BitBlt(target,0,0,image.Width,image.Height,screen,0,0,0x40CC0020))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
        finally { ReleaseDC(0,screen); graphics.ReleaseHdc(target); }
        return image;
    }

    static void SaveDesktop(Bitmap physical,string path,int width,int height)
    {
        using var original=(Bitmap)physical.Clone();
        Parallel.Invoke(
            ()=>original.Save(Path.Combine(path,"live-desktop-physical.png"),ImageFormat.Png),
            ()=>SaveLogical(physical,Path.Combine(path,"live-desktop.png"),width,height));
    }
    static void SaveLogical(Bitmap physical,string path,int width,int height)
    {
        using var logical=new Bitmap(width,height,PixelFormat.Format24bppRgb);
        using(var g=Graphics.FromImage(logical))
        {
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode=PixelOffsetMode.HighQuality;
            g.DrawImage(physical,0,0,width,height);
        }
        logical.Save(path,ImageFormat.Png);
    }

    async Task CaptureDesktop()
    {
        var path=Directory.CreateDirectory(Path.Combine(Program.Data,"check")).FullName;
        var report=new List<string>();
        await Sample();
        apps=await Task.Run(Applications.Scan);
        launcher.Send("indexed",apps.Length);
        await Panel();
        var before=Desktop.WorkArea;
        var trays=Taskbar.Trays().ToDictionary(h=>h,Taskbar.IsWindowVisible);
        var listView=Desktop.FindDesktopListView();
        bool iconsBefore=Taskbar.IsWindowVisible(listView);
        bool Restored()=>before.Equals(Desktop.WorkArea) && trays.All(pair=>Taskbar.IsWindowVisible(pair.Key)==pair.Value)
            && listView!=0 && iconsBefore==Taskbar.IsWindowVisible(listView);
        var foreground=Desktop.GetForegroundWindow();
        var visible=Tracker.Snapshot().Where(w=>!w.Minimized).Select(w=>(nint)w.Id).ToArray();
        dynamic desktop=Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application",true)!)!;
        bool toggled=false;
        int width=(int)Math.Round(canvas.Width),height=(int)Math.Round(canvas.Height);
        Bitmap? image=null;
        var restore=new Stopwatch();
        Task? saveImage=null;
        using var cancel=new CancellationTokenSource();
        bool pass=false;
        try
        {
            await guard.Arm(WatchdogPath(),cancel.Cancel,stageSavedPlacements);
            if(!canvas.Attached || trays.Count==0) throw new InvalidOperationException("Explorer desktop unavailable");
            canvas.Present();
            canvas.EnsureDesktop(true);
            if(visible.Length>0)
            {
                desktop.MinimizeAll();
                toggled=true;
                await Task.Delay(350,cancel.Token);
            }
            canvas.EnsureDesktop(true);
            Publish();
            await Task.Delay(180,cancel.Token);
            using var baseline=ScreenPixels();
            top.Send("focus","桌面");
            top.Present();
            dock.Present();
            control.Present(false);
            if(width>=1340) launcher.Width=Math.Min(launcher.Width,width-2*(width-control.Left+14));
            launcher.Left=(width-launcher.Width)/2;
            launcher.Present(false);
            await launcher.Inspect("document.querySelector('input').value='控制';document.querySelector('input').dispatchEvent(new Event('input'))");
            await Task.Delay(780,cancel.Token);
            DwmFlush();
            bool attached=Desktop.IsDesktopChild(canvas.Handle);
            bool trayHidden=trays.Keys.All(h=>!Taskbar.IsWindowVisible(h));
            bool iconsHidden=listView!=0 && !Taskbar.IsWindowVisible(listView);
            bool floating=await FloatingHeader();
            report.Add($"floating={floating} autoHide={config.AutoHide} iconsBefore={iconsBefore} iconsHidden={iconsHidden}");
            bool hit=Hits(top,32,18) && Hits(dock,dock.Width/2,dock.Height-32) &&
                Hits(launcher,50,42) && Hits(control,32,32);
            bool clear=!Hits(top,top.Width/2,105) && !Hits(dock,16,22);
            var card=await canvas.Inspect("(()=>{const r=(document.querySelector('article.calendar')||document.querySelector('article'))?.getBoundingClientRect();return r?[r.x+32,r.y+32]:[]})()");
            var point=JsonSerializer.Deserialize<double[]>(card);
            bool widget=point is [var cx,var cy] && Hits(canvas,cx,cy);
            bool ready=await canvas.Inspect("[...document.querySelectorAll('iframe')].every(f=>f.dataset.ready==='1')")=="true";
            report.Add($"desktop={attached} widgetHit={widget} controlsHit={hit} clear={clear} framesReady={ready} faults={faults.Count} trayHidden={trayHidden} showDesktop={toggled}");
            pass=attached && widget && hit && clear && ready && trayHidden && faults.Count==0 && views.All(v=>v.BackdropResult==0);
            pass&=iconsHidden && floating && config.AutoHide;
            bool covered=!DesktopExposed();
            report.Add($"covered={covered}");
            cancel.Token.ThrowIfCancellationRequested();
            if(!covered && widget) image=ScreenPixels();
            else pass=false;
            if(image!=null)
            {
                restore.Start();
                report.Add($"capturedUtc={DateTime.UtcNow:O} physical={image.Width}x{image.Height} logical={width}x{height} scale={canvas.Scale}");
                int matches=0,total=0;
                foreach(var y in new[]{80,124,179,height-174,height-137,height-96})
                for(int x=60;x<width-60;x+=120)
                {
                    if(x>=launcher.Left-8 && x<launcher.Left+launcher.Width+8 && y>=launcher.Top-8 && y<launcher.Top+launcher.Height+8 ||
                       x>=control.Left-8 && y>=control.Top-8 && y<control.Top+control.Height+8) continue;
                    int sx=(int)(x*canvas.Scale),sy=(int)(y*canvas.Scale);
                    var a=baseline.GetPixel(sx,sy);
                    var b=image.GetPixel(sx,sy);
                    total++;
                    if(Math.Abs(a.R-b.R)+Math.Abs(a.G-b.G)+Math.Abs(a.B-b.B)<=6) matches++;
                }
                report.Add($"transparentPixels={matches}/{total}");
                pass&=total>0 && matches>=total*.9;
                saveImage=Task.Run(()=>SaveDesktop(image,path,width,height));
            }
        }
        finally
        {
            restore.Start();
            meter.Stop();
            guard.Dispose();
            foreach(var v in views) { v.Conceal(); v.ReleaseBrowser(); }
            if(toggled)
            {
                if(visible.Any(Desktop.IsIconic)) desktop.UndoMinimizeAll();
                await Task.Delay(100);
                foreach(var h in visible.Where(Desktop.IsIconic)) Desktop.ShowWindowAsync(h,9);
                if(Taskbar.IsWindowVisible(foreground)) Desktop.SetForegroundWindow(foreground);
            }
            Marshal.FinalReleaseComObject(desktop);
            while(!Restored() && restore.ElapsedMilliseconds<1000) await Task.Delay(10);
            report.Add($"restored={Restored()} restoreMs={restore.ElapsedMilliseconds} workArea={before.Left},{before.Top},{before.Right},{before.Bottom}");
            pass&=Restored();
            using(image) if(saveImage!=null) await saveImage;
        }
        report.Add($"readyToExitMs={restore.ElapsedMilliseconds}");
        pass&=restore.ElapsedMilliseconds<=1000;
        await File.WriteAllLinesAsync(Path.Combine(path,"live-desktop.txt"),report);
        Application.Current.Shutdown(pass?0:5);
    }
}
