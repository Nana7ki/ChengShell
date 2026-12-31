using Microsoft.Win32;

namespace ChengShell.Host;

sealed partial class Shell
{
    readonly Dictionary<long,AppWindow> noticeTargets=[];
    readonly Dictionary<Source,uint> foregroundNoticeInput=[];
    long pendingReadHwnd;
    static bool IsUserRecentlyActive(uint maxIdleMs=15_000)
    {
        if(WindowArranger.InputTick() is not {} tick) return false;
        return unchecked((uint)Environment.TickCount-tick)<=maxIdleMs;
    }
    AppWindow? ForegroundManagedWindow()
    {
        var fg=Desktop.GetForegroundWindow();
        if(fg==0 || Desktop.IsIconic(fg)) return null;
        return CurrentWindows().FirstOrDefault(w=>(nint)w.Id==fg && !w.Minimized);
    }
    void ClearForegroundUnread(AppWindow? active)
    {
        if(check || live || active==null || active.Minimized || active.Source is not {} src) return;
        if(inbox.UnreadFor(src).Length==0) return;
        var confirmed=SourceRouting.ConfirmForeground(inbox,active,Visible(src),noticeTargets);
        if(confirmed.Length==0) return;
        inbox.ReadActivated(confirmed);
        foregroundNoticeInput.Remove(src);
        UpdateInbox();
    }
    void ScheduleForegroundReadCheck(AppWindow? active)
    {
        if(check || live || disposed) return;
        if(active==null || active.Minimized || active.Source is not {} src || inbox.UnreadFor(src).Length==0)
        {
            pendingReadHwnd=0;
            readConfirmTimer.Stop();
            return;
        }
        // If this notice arrived while the user was away from keyboard on an already-focused
        // window, wait until fresh keyboard/mouse input arrives before clearing the badge.
        if(foregroundNoticeInput.TryGetValue(src,out uint atInput) && WindowArranger.InputTick() is {} nowInput && nowInput==atInput)
        {
            pendingReadHwnd=0;
            readConfirmTimer.Stop();
            return;
        }
        if(pendingReadHwnd==active.Id && readConfirmTimer.IsEnabled) return;
        pendingReadHwnd=active.Id;
        readConfirmTimer.Stop();
        readConfirmTimer.Start();
    }
    void ConfirmPendingForegroundRead()
    {
        readConfirmTimer.Stop();
        long hwnd=pendingReadHwnd;
        pendingReadHwnd=0;
        if(check || live || disposed || hwnd==0) return;
        if(Desktop.GetForegroundWindow()!=(nint)hwnd || Desktop.IsIconic((nint)hwnd)) return;
        var active=CurrentWindows().FirstOrDefault(w=>w.Id==hwnd && !w.Minimized);
        ClearForegroundUnread(active);
    }
    void NoticeReceived(Notice item)=>Post(()=>{
        if(check!=(item.Channel==Channel.Test)) return;
        // When the target app is already focused and the user is actively at the keyboard,
        // suppress routine new-message unread residue (e.g. reading live QQ chat in foreground).
        if(!check && item.Channel!=Channel.Test && item.Priority<=0 && ForegroundManagedWindow() is {} fgWin &&
            fgWin.Source==item.Source && (item.Window==0 || item.Window==fgWin.Id))
        {
            if(IsUserRecentlyActive(15_000)) return;
            if(WindowArranger.InputTick() is {} idleTick) foregroundNoticeInput[item.Source]=idleTick;
        }
        var now=Environment.TickCount64;
        var policy=NotificationPolicy.For(config,item.Source,focusSession.IsRunning(now));
        bool changed=inbox.Receive(item,now,policy,out bool reveal);
        if(policy==AlertPolicy.Blocked) return;
        if(item.Window!=0 && CurrentWindows().FirstOrDefault(w=>w.Id==item.Window && w.Source==item.Source) is {} target)
        {
            var keys=inbox.Keys;
            for(int i=0;i<keys.Length;i++)
                if(inbox.TargetAt(i)==item.Window) noticeTargets.TryAdd(keys[i],target);
        }
        if(changed)
        {
            UpdateInbox(reveal);

        }
    });
    void PublishPolicy()
    {
        var active=focusSession.IsRunning(Environment.TickCount64);
        var sources=Enum.GetValues<Source>().ToDictionary(x=>x.ToString(),x=>NotificationPolicy.For(config,x,active));
        var preferences=Enum.GetValues<Source>().ToDictionary(x=>x.ToString(),x=>NotificationPolicy.Preference(config,x));
        var policy=new {dnd=config.DoNotDisturb || config.BlockAll,global=NotificationPolicy.Preference(config),preferences,sources};
        control.Send("policy",policy);
        top.Send("policy",policy);
    }
    void AllowAlerts(Source source,bool allow)
    {
        Change(NotificationPolicy.Set(config,source,allow?Delivery.Allow:Delivery.Silent));
    }
    void UpdateInbox(bool reveal=false)
    {
        foreach(long key in noticeTargets.Keys.Where(k=>inbox.IndexOf(k)<0).ToArray()) noticeTargets.Remove(key);
        var items=inbox.Items;
        top.Send("inbox",new{items,reveal,keys=inbox.Keys,updated=inbox.UpdatedKey});
        dock.Send("unread",items.Select(x=>x.Source).Distinct().ToArray());
        PublishStage(false);
    }
    AppWindow[] CurrentWindows()=>destroyed.Count==0?running:running.Where(w=>!destroyed.Contains(w.Id)).ToArray();

    AppWindow[] Visible(Source source)
    {
        var snapshot=CurrentWindows();
        return snapshot.Where(w=>w.Source==source && WindowSearch.IsCurrent(w,snapshot)).ToArray();
    }
    void CompleteActivation(AppWindow window,long[] captured,bool explicitChoice)
    {
        if(window.Source is not {} src || captured.Length==0) return;
        var confirmed=SourceRouting.Confirm(inbox,window,captured,explicitChoice,Visible(src),noticeTargets);
        if(confirmed.Length==0) return;
        inbox.ReadActivated(confirmed);
        UpdateInbox();
    }
    async Task<bool> Activate(AppWindow window,long? key=null)
    {
        long[] read=key is {} single?[single]:window.Source is {} src?inbox.UnreadFor(src):[];
        var result=await WindowActivation.Activate(window,CurrentWindows);
        if(disposed || result!=ActivationResult.Activated) return false;
        CompleteActivation(window,read,key.HasValue);
        return true;
    }
    readonly HashSet<Source> waking=[];
    async void Focus(Source source,long id=0,long? key=null,string? pin=null)
    {
        if(check || !waking.Add(source)) return;
        try
        {
            var read=key is {} single?new[]{single}:inbox.UnreadFor(source);
            var original=key.HasValue?noticeTargets.GetValueOrDefault(key.Value):null;
            // Revalidate the live HWND before trusting the debounced window list.
            // Retry once if it disappears between choosing and setting foreground.
            var result=ActivationResult.Missing;
            for(int i=0;i<2;i++)
            {
                var (target,failure)=SourceRouting.Choose(Visible(source),source,id,original);
                if(failure==ActivationResult.Ambiguous) {result=ActivationResult.Ambiguous;break;}
                if(target==null)
                {
                    if(i==0){await Refresh();if(disposed)return;continue;}
                    result=await WakeApp(source,read,key.HasValue,pin);
                    break;
                }
                result=await WindowActivation.Activate(target,CurrentWindows);
                if(disposed) return;
                if(result==ActivationResult.Activated) CompleteActivation(target,read,key.HasValue);
                if(result!=ActivationResult.Replaced) break;
                await Refresh();
                if(disposed)return;
            }
            if(disposed)return;
            if(result==ActivationResult.Replaced && Visible(source).Length==0)
                result=await WakeApp(source,read,key.HasValue,pin);
            if(disposed)return;
            if(result==ActivationResult.Ambiguous)
            {
                if(!launcher.IsVisible) Toggle(launcher);
                noticeChoice=(source,key);
                launcher.Send("chooseWindow",source);
            }
            else if(result==ActivationResult.Missing) Hint("未找到可打开的应用，请检查是否已安装");
            else if(result!=ActivationResult.Activated) Hint("未能切换到应用，未读已保留");
            else if(pin!=null) RememberApp(pin);
        }
        catch(Exception e) { Program.Log(e); if(!disposed) Hint("未能切换窗口，未读已保留"); }
        finally {waking.Remove(source);}
    }

    Task<ActivationResult> WakeApp(Source source,long[] read,bool explicitChoice,string? pin)
    {
        async Task<bool> TryTray()
        {
            try { return await Task.Run(()=>tray.Wake(source)); }
            catch(Exception e) {Program.Log(e);return false;}
        }
        async Task<string?> Running()
        {
            try {return disposed?null:await Task.Run(()=>Tracker.RunningExeFor(source));}
            catch(Exception e) {Program.Log(e);return null;}
        }
        IEnumerable<string> Installed()
        {
            if(pin!=null && config.Pins.Contains(pin,StringComparer.OrdinalIgnoreCase)) yield return pin;
            var app=apps.FirstOrDefault(a=>SourceRouting.IdentifyPin(a.Target,a.Label)==source);
            if(app!=null) yield return app.Target;
        }
        bool Launch(string path)
        {
            if(disposed || !Settings.AllowedPin(path)) return false;
            try {Process.Start(new ProcessStartInfo(path){UseShellExecute=true})?.Dispose();return true;}
            catch(Exception e) {Program.Log(e);return false;}
        }
        async Task<ActivationResult> Confirm()
        {
            for(int i=0;i<24;i++)
            {
                await Task.Delay(80);
                if(disposed) return ActivationResult.ForegroundDenied;
                if(i is 2 or 10 or 21) await Refresh();
                if(disposed)return ActivationResult.ForegroundDenied;
                var candidates=Visible(source);
                if(candidates.Length>1)return ActivationResult.Ambiguous;
                var foreground=Desktop.GetForegroundWindow();
                var active=candidates.FirstOrDefault(w=>w.Id==foreground && !Desktop.IsIconic((nint)w.Id));
                if(active!=null)
                {
                    CompleteActivation(active,read,explicitChoice);
                    return ActivationResult.Activated;
                }
                if(i<5 || candidates.Length==0) continue;
                var result=await WindowActivation.Activate(candidates[0],CurrentWindows);
                if(result==ActivationResult.Replaced)continue;
                if(!disposed && result==ActivationResult.Activated) CompleteActivation(candidates[0],read,explicitChoice);
                return result;
            }
            return ActivationResult.Missing;
        }
        return SourceRouting.Wake(TryTray,Running,Installed,Launch,Confirm);
    }

    Task<TraySnapshot>? scanningTray;
    async Task ReadTray()
    {
        if(scanningTray!=null)return;
        scanningTray=Task.Run(tray.Scan);
        try
        {
            var result=await scanningTray;
            if(!disposed)top.Send("tray",result);
        }
        catch(Exception e)
        {
            Program.Log(e);
            if(!disposed)top.Send("tray",new TraySnapshot([],false));
        }
        finally {scanningTray=null;}
    }
    bool FocusMessengerPin(string? target)
    {
        if(target==null || !config.Pins.Contains(target,StringComparer.OrdinalIgnoreCase) ||
            pinSources.GetValueOrDefault(target) is not {} src || src is not (Source.QQ or Source.Weixin)) return false;
        Focus(src,pin:target);
        return true;
    }
    void Execute(string action)
    {
        switch(action)
        {
            case "control": Toggle(control);break;
            case "launcher": Toggle(launcher);break;
            case "toggleStage": ToggleStageHotkey();break;
            case "wideStage": ToggleWideStage();break;
            case "restore": Application.Current.Shutdown();break;
            case "reload": _=Reload(true); break;
            case "dark" or "light": Change(config with {Dark=action=="dark"});break;
        }
    }
    void Setting(JsonElement value)
    {
        var key=value.GetProperty("key").GetString();
        var data=value.GetProperty("data");
        var next=key switch
        {
            "dark"=>config with {Dark=data.GetBoolean()},
            "blur"=>config with {Blur=data.GetInt32()},
            "opacity"=>config with {Opacity=data.GetInt32()},
            "warmth"=>config with {Warmth=data.GetInt32()},
            "size"=>config with {Size=data.GetInt32()},
            "zoom"=>config with {Zoom=data.GetDouble()},
            "radius"=>config with {Radius=data.GetInt32()},
            "replace"=>config with {Replace=data.GetBoolean()},
            "plugins"=>config with {Plugins=data.GetBoolean()},
            "autoHide"=>config with {AutoHide=data.GetBoolean()},
            "floating"=>config with {Floating=data.GetBoolean()},
            "reserveTopBar"=>config with {ReserveTopBar=data.GetBoolean()},
            "hideDesktopIcons"=>config with {HideDesktopIcons=data.GetBoolean()},
            "suppressNativeToasts"=>config with {SuppressNativeToasts=data.GetBoolean()},
            "widgetsLocked"=>config with {WidgetsLocked=data.GetBoolean()},

            "stageEnabled"=>config with {StageEnabled=data.GetBoolean()},
            "stagePinned"=>config with {StagePinned=data.GetBoolean()},
            "stageSide"=>config with {StageSide=data.GetString()=="right"?"right":"left"},
            "stageWidth"=>config with {StageWidth=data.GetInt32()},
            _=>config
        };
        if(key is "stageEnabled" or "stagePinned") stageFolded=false;
        if(key=="replace" && next.Replace && !guard.Running && !check) { Hint("守护未就绪"); Publish(); return; }
        Change(next);
    }
    async void Receive(Surface sender,JsonElement msg)
    {
        try
        {
            string? type=msg.GetProperty("type").GetString();
            msg.TryGetProperty("value",out var v);
            if(live && type is not ("widgetFault" or "search")) return;
            string s=v.ValueKind==JsonValueKind.String?v.GetString()??"":"";
            if(check && !live)
            {
                // Exercise the real button and look up its current result key, but
                // never start a process, write the clipboard or change a device.
                if(type=="run" && sender==launcher) await RunMessage(v);
                bool readOnlyNotice=type=="notice" && sender==top && v.GetProperty("action").GetString() is "read" or "clearAll";
                if(type is not ("widgetFault" or "search" or "hide" or "settings" or "focusTimer" or "showFocus" or "alerts" or "delivery" or "readWireless" or "stageAction" or "stageHover") &&
                    !readOnlyNotice && !(type=="command" && s=="reload")) return;
            }
            switch(type)
            {
                case "delivery" when sender==control:
                    var name=v.GetProperty("source").GetString();
                    if(!Enum.TryParse<Delivery>(v.GetProperty("mode").GetString(),out var mode) || !Enum.IsDefined(mode)) break;
                    if(name=="all") Change(NotificationPolicy.Set(config,null,mode));
                    else if(Enum.TryParse<Source>(name,out var origin) && Enum.IsDefined(origin))
                        Change(NotificationPolicy.Set(config,origin,mode));
                    break;
                case "alerts" when sender==control || sender==top:
                    if(Enum.TryParse<Source>(v.GetProperty("source").GetString(),out var source) && Enum.IsDefined(source))
                        AllowAlerts(source,v.GetProperty("allow").GetBoolean());
                    break;
                case "focusTimer" when sender==canvas || sender==control:
                    var action=v.GetProperty("action").GetString();
                    int minutes=v.TryGetProperty("minutes",out var duration)?duration.GetInt32():0;
                    if(action!=null && focusSession.Change(action,minutes,Environment.TickCount64)) PublishFocus();
                    break;
                case "showConnections" when sender==top && !check:
                    if(!control.IsVisible)Toggle(control);
                    control.Send("showConnections",true);
                    break;
                case "readWireless" when sender==control:
                    await RefreshWireless();break;
                case "changeRadio" when sender==control && !check:
                    await ChangeRadio(v);break;
                case "connectionSettings" when sender==control && !check && s is "WiFi" or "Bluetooth":
                    Process.Start(new ProcessStartInfo(s=="WiFi"?"ms-settings:network-wifi":"ms-settings:bluetooth")
                        {UseShellExecute=true})?.Dispose();
                    break;
                case "showFocus" when sender==top:
                    if(!control.IsVisible) Toggle(control);
                    control.Send("showFocus",true);
                    break;
                case "widgetAction" or "widgetFault" or "place" when sender==canvas:
                    WidgetMessage(type,v);break;
                case "hide": if(sender==launcher || sender==control) Dismiss(sender);break;
                case "command": Execute(s);break;
                case "settings": Setting(v);break;
                case "notifications" when sender==control:
                    Process.Start(new ProcessStartInfo("ms-settings:notifications"){UseShellExecute=true});break;
                case "notice":
                    string? noticeAction=v.GetProperty("action").GetString();
                    if(noticeAction=="clearAll")
                    {
                        if(inbox.ClearAll())
                        {
                            noticeTargets.Clear();
                            foregroundNoticeInput.Clear();
                        }
                        UpdateInbox();
                        break;
                    }
                    int index=v.TryGetProperty("key",out var token)?inbox.IndexOf(token.GetInt64()):v.GetProperty("index").GetInt32();
                    var item=inbox.Items.ElementAtOrDefault(index);
                    if(item==null) break;
                    switch(noticeAction)
                    {
                        case "open": Focus(item.Source,inbox.TargetAt(index),inbox.Keys[index]);break;
                        case "mute":
                            AllowAlerts(item.Source,false);break;
                        case "read": inbox.Dismiss(index);break;
                    }
                    UpdateInbox();break;
                case "unmute":
                    AllowAlerts(Enum.Parse<Source>(s),true);break;
                case "shelfWidth" when sender==dock:
                    shelfWidth=Math.Clamp(v.GetDouble(),0,dock.Width);break;
                case "stagePorts" when sender==stage:
                    BindStagePreviews(v);break;
                case "topGroup" when sender==top:
                    await TopGroupAction(v);break;
                case "stageAction" when sender==stage:
                    await HandleStageAction(v);break;
                case "stageHover" when sender==stage:
                    HandleStageHover(v.ValueKind==JsonValueKind.True);break;
                case "window" when sender==dock:
                    var snapshot=CurrentWindows();
                    var win=snapshot.FirstOrDefault(x=>x.Id==v.GetProperty("id").GetInt64() &&
                        x.Instance==v.GetProperty("instance").GetInt64());
                    if(win==null || !WindowSearch.IsCurrent(win,snapshot))
                    {
                        if(v.TryGetProperty("pin",out var pin) && v.GetProperty("action").GetString() is "focus" or "min"
                            && FocusMessengerPin(pin.GetString()))break;
                        Hint("目标窗口已变化");break;
                    }
                    nint h=(nint)win.Id;
                    switch(v.GetProperty("action").GetString())
                    {
                        case "close": Desktop.PostMessage(h,0x10,0,0);break;
                        case "min": Desktop.ShowWindowAsync(h,6);break;
                        case "pin": await AddPin(Applications.ResolveWindowTarget(win,apps),true);break;
                        case "launcher": ToggleLauncherItem(Applications.ResolveWindowTarget(win,apps),true);break;
                        default:
                            if(!await Activate(win)) Hint("窗口未能激活，未读已保留");
                            break;
                    }
                    break;
                case "openPin" when sender==dock || sender==launcher:
                    if(config.Pins.Any(p=>p.Equals(s,StringComparison.OrdinalIgnoreCase)))
                    {
                        if(FocusMessengerPin(s))break;
                        new AppEntry("",s).Open();
                        RememberApp(s);
                    }
                    break;
                case "togglePin":
                    await TogglePin(s);break;
                case "managePins":
                    if(!control.IsVisible) Toggle(control);
                    else _=Panel();
                    control.Send("openPinManager",true);break;
                case "refreshWallpaper":
                    await Wallpaper();
                    Hint("已跟随当前壁纸刷新取色");break;
                case "workspaceBounds" when sender==canvas:
                    canvas.WorkspaceBounds=v.Deserialize<double[]>() is [var x,var y,var width,var height]
                        ?new(x,y,width,height):System.Windows.Rect.Empty;
                    break;
                case "workspace" when sender==canvas && WorkspaceEnabled():
                    WorkspaceAction(v);
                    break;
                case "pin":
                    var pins=config.Pins.ToList();
                    int i=v.GetProperty("index").GetInt32(),to=v.GetProperty("to").GetInt32();
                    if(i<0 || i>=pins.Count) break;
                    var moving=pins[i];
                    pins.RemoveAt(i);
                    if(to>=0) pins.Insert(Math.Min(to,pins.Count),moving);
                    Change(config with {Pins=pins.ToArray()}); await Pins();
                    if(to<0) Hint("已取消固定任务栏");
                    break;
                case "choosePin":
                    dialog=true;
                    var picker=new OpenFileDialog{Filter="应用与快捷方式|*.exe;*.lnk",DereferenceLinks=false};
                    if(picker.ShowDialog()==true) await AddPin(picker.FileName);
                    dialog=false; break;
                case "tray" when sender==top:
                    await ReadTray();break;
                case "expandTray" when sender==top:
                    if(!await Task.Run(tray.Expand)) Hint("暂时无法展开，可在任务栏设置中管理图标");
                    await Task.Delay(380);
                    await ReadTray();break;
                case "traySettings" when sender==top:
                    Process.Start(new ProcessStartInfo("ms-settings:taskbar"){UseShellExecute=true});break;
                case "trayItem" when sender==top:
                    var trayKey=v.GetProperty("key").GetInt64();
                    var menu=v.GetProperty("menu").GetBoolean();
                    if(!await Task.Run(()=>tray.Invoke(trayKey,menu)))
                        Hint(menu?"这个图标不支持菜单，可左键打开应用":"无法打开这个图标，请刷新托盘后重试");
                    break;
                case "media": if(!await media.Control(s)) Hint("当前播放器不支持此操作");break;
                case "brightness": if(await Task.Run(()=>SystemStats.Brightness(v.GetInt32()))==null) Hint("屏幕不支持 WMI 亮度");break;
                case "output": await Task.Run(()=>Audio.Select(s)); MixerUpdate(await Task.Run(Audio.Read)); break;
                case "volume":
                {
                    var (vol,muted)=Audio.Volume(v.GetInt32());
                    top.Send("sound",new{Volume=vol,Muted=muted});
                    if(control.IsVisible) MixerUpdate(await Task.Run(Audio.Read));
                    break;
                }
                case "mute": Audio.Volume(null); MixerUpdate(Audio.Read()); break;
                case "search" when sender==launcher:
                    // Keep the original string-valued request for older views.
                    if(v.ValueKind==JsonValueKind.Object)
                        Search(v.GetProperty("query").GetString()??"",v.GetProperty("scope").GetString(),
                            v.TryGetProperty("requestId",out var request)?request.GetInt64():0,
                            v.TryGetProperty("source",out var filter) && Enum.TryParse<Source>(filter.GetString(),out var srcFilter)?srcFilter:null);
                    else Search(s);
                    break;
                case "run" when sender==launcher: await RunMessage(v);break;
                case "launcherCatalog" when sender==launcher: PublishLauncherCatalog();break;
                case "launcherToggle" when sender==launcher || sender==dock: ToggleLauncherItem(s,sender==dock);break;
                case "launcherMove" when sender==launcher:
                    MoveLauncherItem(v.GetProperty("target").GetString(),v.GetProperty("delta").GetInt32());break;
                case "launcherPick" when sender==launcher: PickLauncherItem(s=="folder");break;
                case "folder":
                case "wall":
                    await Wallpaper();break;
                case "toggle":
                    if(!plugins.Any(x=>x.Id==s)) break;
                    Change(config with { Disabled=config.Disabled.Contains(s)?config.Disabled.Except([s]).ToArray():[..config.Disabled,s] });break;
                case "reset": Change(config with { Positions=[] });break;
                case "move":
                    string? id=v.GetProperty("id").GetString();
                    if(id!=null && plugins.Any(p=>p.Id==id))
                        Change(config with { Positions=new(config.Positions){[id]=v.Deserialize<Position>(Store.Json)!} });
                    break;

            }
        }
        catch(Exception e) {dialog=false; Program.Log(e); Hint("操作未完成，请检查目标是否可用");}
    }
    async Task TogglePin(string target)
    {
        var existing=config.Pins.FirstOrDefault(p=>p.Equals(target,StringComparison.OrdinalIgnoreCase));
        if(existing!=null)
        {
            Change(config with {Pins=config.Pins.Where(p=>!p.Equals(existing,StringComparison.OrdinalIgnoreCase)).ToArray()});
            await Pins();
            Hint("已取消固定任务栏");
            return;
        }
        await AddPin(target,true);
    }
    async Task AddPin(string file,bool notify=false)
    {
        if(!Settings.AllowedPin(file)) {Hint("不支持固定该项目，请选择已装应用或本地 exe/lnk"); return;}
        if(config.Pins.Any(p=>p.Equals(file,StringComparison.OrdinalIgnoreCase)))
        {
            if(notify) Hint("该项目已固定在任务栏");
            return;
        }
        Change(config with {Pins=[..config.Pins,file]});
        await Pins();
        if(notify) Hint("已固定到任务栏");
    }
}
