using System.Runtime.InteropServices;

namespace ChengShell.Host;

sealed partial class Shell
{
    [DllImport("user32")] static extern bool SetWindowPos(nint hwnd,nint after,int x,int y,int cx,int cy,uint flags);

    readonly StageWindow stage=new();
    StageBackdropWindow? stageBackdrop;
    StageFrameOverlayWindow? stageFrame;
    StageTransitionOverlayWindow? stageTransition;
    readonly StageOrder stageOrder=new();
    readonly SideReveal stageReveal=new();
    WindowSnapshots stageSnapshots=new();
    readonly Dictionary<StageKey,bool> groupPreviewAccess=[];
    bool railExpanded;
    readonly StagePreviews stagePreviews=new();
    readonly DispatcherTimer stageThumbTimer=new(){Interval=TimeSpan.FromMilliseconds(950)};
    readonly DispatcherTimer stageAlignTimer=new(){Interval=TimeSpan.FromMilliseconds(95)};
    readonly DispatcherTimer stageSettleTimer=new(){Interval=TimeSpan.FromMilliseconds(260)};
    readonly DispatcherTimer desktopReturnTimer=new(){Interval=TimeSpan.FromMilliseconds(85)};
    readonly DesktopReturn desktopReturn=new();
    nint behindDesktop;
    bool foregroundPending;
    long nextPreviewCheck;
    readonly Dictionary<StageKey,WindowPlacementSnapshot> stageSavedPlacements=[];
    readonly List<StageKey> stageDesktopMinimized=[];
    StageKey? stageDesktopMain, lastStageMain;
    StageState stageState=new(null,[],0,0,1);
    int stagePage;
    bool stageFolded,stageDesktopSuspended,stageHovering,stageThumbBusy;
    long stageFoldGraceUntil;
    StageKey? pendingAlign, lastAligned;
    bool pendingAlignForce;
    long stageRevision;
    StageGroup? stageGroup;
    bool stageGroupActive, stageArranging, stageYield, stageWide, keepDesktopOrigin;
    (long Since, bool Returning, uint? Input)? stageGroupCheck;
    bool minimizedTogether, offerGroupReturn;
    StageKey? lastGroupFocus;
    StageRect? groupArea;
    readonly SemaphoreSlim stagePlacementLane=new(1,1);

    void InitStage()
    {
        stageBackdrop=new StageBackdropWindow();
        stageFrame=new StageFrameOverlayWindow();
        stageTransition=new StageTransitionOverlayWindow();
        SyncStageTheme();
        stageThumbTimer.Tick+=async (_,_)=>await RefreshStageThumbs();
        desktopReturnTimer.Tick+=(_,_)=>{
            if(behindDesktop!=0 && Desktop.GetForegroundWindow()==behindDesktop &&
                !StageAccess.PressedInside(behindDesktop)) return;
            desktopReturnTimer.Stop();
            EvaluateStageDesktopState(CurrentWindows());
        };
        stageAlignTimer.Tick+=(_,_)=>{
            stageAlignTimer.Stop();
            var key=pendingAlign;
            bool force=pendingAlignForce;
            pendingAlign=null;
            pendingAlignForce=false;
            if(key is {} k) _=AlignForegroundToSlot(k,force);
        };
        stageSettleTimer.Tick+=(_,_)=>{
            stageSettleTimer.Stop();
            if(StageBoxLocked() && !disposed && !check)
            {
                // The dispatcher can deliver this timer before the queued
                // foreground event. Observe Show Desktop before interpreting
                // a minimized group as a deliberate exit from the layout.
                if(stageGroupCheck!=null)
                {
                    EvaluateStageDesktopState(CurrentWindows());
                    if(!StageBoxLocked()) return;
                    SettleStageGroup();
                }
                ScheduleForegroundSlotAlign(Desktop.GetForegroundWindow());
                SyncStageBackdropAndFrame();
            }
        };
    }

    void DisposeStageOverlays()
    {
        stageAlignTimer.Stop();
        stageThumbTimer.Stop();
        desktopReturnTimer.Stop();
        stageSettleTimer.Stop();
        CancelStageWork();
        if(!check && !live) RestoreStageSavedPlacements();
        guard.ClosePositions();
        stagePreviews.Dispose();
        stageBackdrop?.Dispose();
        stageBackdrop=null;
        stageFrame?.Dispose();
        stageFrame=null;
        stageTransition?.Dispose();
        stageTransition=null;
    }

    void SyncStageTheme()
    {
        stageBackdrop?.ApplyTheme(config.Dark,seed,config.Opacity);
        stageFrame?.ApplyTheme(config.Dark,seed);
        stageTransition?.ApplyTheme(config.Dark,seed);
        if(!check && (StageExpanded() || StageBoxLocked()) && stageBackdrop!=null)
        {
            SyncStageBackdropAndFrame();
            stagePreviews.Style(stage,stageBackdrop,config.Dark);
        }
    }

    bool StagePinned()=>config.StagePinned && (check || (config.Replace && guard.Running));
    // During self-check the dedicated stage probe owns visibility. A settings
    // refresh must not resurrect it on top of the widget interaction probe.
    bool WideStage()=>stageWide && StageBoxLocked();
    bool StageShouldShowWindow()=>!full && !live && !check && config.StageEnabled && !stageDesktopSuspended && !stageYield && !WideStage();
    bool StageExpanded()=>StageShouldShowWindow() && (StagePinned() ? !stageFolded : stageReveal.Visible);
    bool ReserveStageArea()=>!check && !live && !full && config.StageEnabled && StagePinned() &&
        !stageFolded && (!stageDesktopSuspended || keepDesktopOrigin);
    bool StageBoxLocked()=>ReserveStageArea() && !stageDesktopSuspended;
    bool StageAutoRevealActive()=>StageShouldShowWindow() && !StagePinned() && !stageFolded;

    static StageKey Key(AppWindow w)=>new(w.Id,w.Instance);
    static StageKey Key(StageCard w)=>new(w.Id,w.Instance);
    static nint Handle(AppWindow w)=>(nint)w.Id;

    AppWindow? StageWindowFor(StageKey key,bool move=false)
    {
        var snapshot=CurrentWindows();
        var w=snapshot.FirstOrDefault(x=>Key(x)==key);
        return w!=null && WindowSearch.IsCurrent(w,snapshot) &&
            (move ? StageAccess.CanMove(Handle(w)) : StageAccess.CanJoin(Handle(w))) ? w : null;
    }

    static AppWindow[] StageWindows(AppWindow[] snapshot)=>snapshot
        .Where(w=>StageAccess.CanJoin(Handle(w)))
        .Select(w=>w with { Minimized=Desktop.IsIconic(Handle(w)), Active=Desktop.GetForegroundWindow()==Handle(w) })
        .ToArray();

    // Location events can arrive in bursts while Explorer restores the desktop.
    // Only the latest foreground needs a placement and a hit-region check.
    void QueueForegroundCheck(nint _)
    {
        if(foregroundPending || disposed) return;
        foregroundPending=true;
        top.Dispatcher.InvokeAsync(()=>{
            foregroundPending=false;
            if(!disposed)
            {
                var fg=Desktop.GetForegroundWindow();
                ScheduleForegroundSlotAlign(fg);
                if(!check)
                {
                    SyncInputIndicator();
                    ScheduleForegroundReadCheck(ForegroundManagedWindow());
                }
            }
        },DispatcherPriority.Background);
    }

    void EvaluateStageDesktopState(AppWindow[] snapshot)
    {
        if(check || live || disposed || full) return;
        uint? input=stageDesktopSuspended && stageGroupActive ? WindowArranger.InputTick() : null;
        var visible=snapshot.Where(w=>StageAccess.CanJoin(Handle(w),false)).ToArray();
        bool raised=visible.Length==0 || WindowArranger.IsDesktopRaisedAboveApps(visible.Select(Handle));
        bool explicitReveal=stageFolded && stageDesktopMinimized.Count>0;
        var fg=Desktop.GetForegroundWindow();
        StageKey? focus=visible.FirstOrDefault(w=>Handle(w)==fg) is {} app ? Key(app) : null;
        var state=DesktopState.Active;
        if(!config.StageEnabled || explicitReveal) desktopReturn.Reset();
        else state=desktopReturn.Observe(Environment.TickCount64,raised,visible.Select(Key).ToArray(),focus,
            stageDesktopSuspended && StageAccess.PressedInside(fg),input);
        var returnInput=desktopReturn.ReconcileInput;

        behindDesktop=state==DesktopState.BehindDesktop?fg:0;
        if(state is DesktopState.Restoring or DesktopState.BehindDesktop)
        {
            desktopReturnTimer.Interval=TimeSpan.FromMilliseconds(behindDesktop!=0 ? 35 : 85);
            if(!desktopReturnTimer.IsEnabled) desktopReturnTimer.Start();
        }
        else desktopReturnTimer.Stop();
        bool suspend=state!=DesktopState.Active;
        // Win+D restores normal placements relative to the work area used at
        // minimize time. Hiding the overlay must not shift that origin under
        // Explorer's feet. No reservation on an initially empty desktop.
        bool retain=suspend && ReserveStageArea() && snapshot.Any(w=>StageAccess.CanJoin(Handle(w)));
        if(suspend)
        {
            if(!stageDesktopSuspended) minimizedTogether=false;
            if(stageGroupActive && stageGroup is {} group &&
                group.Members.All(k=>Desktop.IsIconic((nint)k.Id))) minimizedTogether=true;
        }
        if(suspend==stageDesktopSuspended && retain==keepDesktopOrigin) return;
        keepDesktopOrigin=retain;
        stageDesktopSuspended=suspend;
        CancelStageWork();
        stageReveal.Reset();
        UpdateGuard();
        if(!suspend && StageBoxLocked())
        {
            offerGroupReturn=stageGroup?.SuggestReturn(lastStageMain,focus)==true;
            if(focus!=null) WindowArranger.ExposeRestoredForeground(fg,visible.Select(Handle));
            if(stageGroupActive && stageGroup!=null) DeferStageGroup(returning:true,returnInput);
        }
        SyncStageSurface();
        if(suspend)
        {
            canvas.EnsureDesktop(true);
            return;
        }
        PublishStage(refreshThumbs:false);
        if(StageBoxLocked())
        {
            ScheduleForegroundSlotAlign(Desktop.GetForegroundWindow(),true);
            stageSettleTimer.Start();
        }
    }

    // An installer may sit inside the original rail or above a floating
    // control. Preserve its native size and focus and release the affected hit regions.
    void UpdateStageClearance(nint foreground)
    {
        if(check || disposed || live || full) return;
        ChengShell.Native.Rect? area=null;
        if(StageAccess.NeedsClearance(foreground) && WindowArranger.TryGetVisualRect(foreground,out var bounds))
            area=bounds;
        foreach(var view in views)
            if(view!=stage && view!=canvas && view!=control && view!=launcher)
                view.ClearForeground(area);
        bool yield=false;
        stage.ClearForeground(area);
        if(area is {} r && StagePinned() && !stageFolded && !WideStage())
        {
            var rail=CurrentBoxGeometry().RailRect;
            yield=r.Left<rail.Right+8 && r.Right>rail.Left-8 && r.Top<rail.Bottom && r.Bottom>rail.Top;
        }
        if(stageYield==yield) return;
        stageYield=yield;
        if(yield) CancelStageWork();
        SyncStageSurface();
    }

    StageBoxGeometry CurrentBoxGeometry(bool? requestedWide=null)
    {
        double scale=stage.Scale>0?stage.Scale:1d;
        int w=Desktop.GetSystemMetrics(0),h=Desktop.GetSystemMetrics(1);
        return StageBoxMetrics.Compute(
            w,h,scale,
            config.StageWidth,
            config.StageSide=="right",
            config.AutoHide,
            config.Size,
            wide:(requestedWide ?? stageWide) && ReserveStageArea());
    }

    (ushort LeftDip,ushort RightDip,byte TopDip,byte BottomDip) StageWorkAreaDips(bool active)
    {
        if(!active || !ReserveStageArea())
        {
            byte dockDip=(byte)(active && !config.AutoHide ? Math.Clamp(config.Size+35,0,200) : 0);
            byte topDip=(byte)(active && config.ReserveTopBar ? 36 : 0);
            return (0,0,topDip,dockDip);
        }
        var geo=CurrentBoxGeometry();
        return (geo.WorkLeftDip,geo.WorkRightDip,geo.WorkTopDip,geo.WorkBottomDip);
    }

    object RailBoundsPayload(StageBoxGeometry geo)
    {
        double scale=stage.Scale>0?stage.Scale:1d;
        double winLeftDip=stage.Left;
        double winTopDip=stage.Top;
        return new
        {
            left=Math.Round(geo.RailRect.Left/scale - winLeftDip,2),
            top=Math.Round(geo.RailRect.Top/scale - winTopDip,2),
            width=Math.Round(geo.RailRect.Width/scale,2),
            height=Math.Round(geo.RailRect.Height/scale,2),
            frameRadius=geo.FrameRadiusDip,
            outerRadius=geo.OuterRadiusDip
        };
    }

    void EnsureTopLayersAboveStage()
    {
        const uint flags=0x0001|0x0002|0x0010; // SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE
        nint topmost=(nint)(-1);
        // Keep StageWindow topmost even when folded so the high-contrast edge handle is never buried.
        if(stage.IsVisible)
        {
            SetWindowPos(stage.Handle,topmost,0,0,0,0,flags);
            stagePreviews.Raise();
        }
        foreach(var v in new Surface[]{top,dock,control,launcher})
            if(v.IsVisible && v.Topmost) SetWindowPos(v.Handle,topmost,0,0,0,0,flags);
    }

    (nint BackdropAnchor,nint ActiveMain,bool IsSplitMulti) ResolveStageAnchors()
    {
        var visible=StageWindows(CurrentWindows()).Where(w=>!w.Minimized).ToArray();
        if(visible.Length==0 || WindowArranger.IsDesktopRaisedAboveApps(visible.Select(Handle)))
            return (0,0,false);
        var main=visible.FirstOrDefault(w=>w.Active) ?? visible[0];
        if(stageGroupActive && stageGroup is {} group && group.Contains(Key(main)) &&
            group.Members.All(k=>visible.Any(w=>Key(w)==k)))
        {
            var lowest=visible.Last(w=>group.Contains(Key(w)));
            return (Handle(lowest),Handle(main),true);
        }
        return (Handle(main),Handle(main),false);
    }



    void SyncStageBackdropAndFrame()
    {
        if(check || stageBackdrop==null) return;
        var geo=CurrentBoxGeometry();
        double scale=stage.Scale>0?stage.Scale:1d;
        if(!StageExpanded() && !StageBoxLocked())
        {
            stageBackdrop.Hide();
            stageFrame?.UpdateBounds(geo,scale,false,0);

            return;
        }
        var (backdropAnchor,activeMain,isSplitMulti)=ResolveStageAnchors();
        if(backdropAnchor==0 || activeMain==0)
        {
            stageBackdrop.Hide();
            stageFrame?.UpdateBounds(geo,scale,false,0);

            return;
        }
        stageBackdrop.UpdateBounds(geo,scale,true,backdropAnchor);
        stageFrame?.UpdateBounds(geo,scale,true,activeMain,isSplitMulti,stageBackdrop.ComposedSurface,stageBackdrop.SurfaceVersion);

        EnsureTopLayersAboveStage();
    }

    void SyncStageSurface()
    {
        stage.RightSide=config.StageSide=="right";
        stage.StageWidth=config.StageWidth;
        var geo=CurrentBoxGeometry();
        double scale=stage.Scale>0?stage.Scale:1d;
        bool expanded=StageExpanded();
        bool showBigBox=(expanded || StageBoxLocked()) && !check;

        if(expanded!=railExpanded)
        {
            railExpanded=expanded;
            // Publish a new permission snapshot before the reveal. A detached
            // capture may finish later, but cannot write into this rail session.
            if(expanded) SendStageState();
            else stageSnapshots=new();
        }
        if(StageShouldShowWindow())
        {
            if(!stage.IsVisible) stage.Present(false);
            stage.Position(!(config.Replace && guard.Running));
        }
        else if(stage.IsVisible)
        {
            stage.Conceal();
        }

        stageBackdrop?.ApplyTheme(config.Dark,seed,config.Opacity);
        stageFrame?.ApplyTheme(config.Dark,seed);

        var (backdropAnchor,activeMain,isSplitMulti)=showBigBox ? ResolveStageAnchors() : (0,0,false);
        bool hasRealMain=showBigBox && backdropAnchor!=0 && activeMain!=0;
        stageBackdrop?.UpdateBounds(geo,scale,hasRealMain,backdropAnchor);
        stageFrame?.UpdateBounds(geo,scale,hasRealMain,activeMain,isSplitMulti,stageBackdrop?.ComposedSurface,stageBackdrop?.SurfaceVersion??0);
        if(stage.IsVisible) EnsureTopLayersAboveStage();
        UpdateDodge(true);

        top.Send("stageToggle",new {
            enabled=config.StageEnabled, expanded=expanded || WideStage(),
            canWiden=StageBoxLocked() && !stageYield,wide=WideStage()
        });


        stage.Send("stageConfig",new {
            enabled=config.StageEnabled,
            pinned=StagePinned(),
            side=config.StageSide,
            width=config.StageWidth,
            collapsed=!expanded,
            railBounds=RailBoundsPayload(geo)
        });
        SyncStageThumbCadence();
    }

    void BindStagePreviews(JsonElement value)
    {
        if(check || live || disposed || value.ValueKind!=JsonValueKind.Array ||
            value.GetArrayLength()>StageOrder.MaxCards) return;
        var ports=value.Deserialize<StagePreviews.Port[]>(Store.Json) ?? [];
        stagePreviews.SetPorts(ports);
        SyncStageThumbCadence();
    }

    // Changes to display affinity need not generate a shell window event.
    // Include the active window and split descriptions as well as the four
    // visible sources, even on a native rail with no software capture timer.
    void CheckPreviewAccess()
    {
        long now=Environment.TickCount64;
        if(disposed || check || !StageExpanded() || now<nextPreviewCheck) return;
        nextPreviewCheck=now+200;
        if(stageState.PreviewAccessChanged(groupPreviewAccess,id=>WindowSnapshots.CanPreview((nint)id)))
            PublishStage(refreshThumbs:false);
    }

    StageCard ProtectPreview(StageCard card)
    {
        if(card.TrayOnly || WindowSnapshots.CanPreview((nint)card.Id)) return card;
        stagePreviews.Forget(card.Id);
        stageSnapshots.Forget(card.Id);
        return card with {PreviewBlocked=true,Title=""};
    }

    void SyncStageThumbCadence()
    {
        if(check || !StageExpanded() || stageState.Cards.Length==0)
        {
            stagePreviews.Clear();
            stageThumbTimer.Stop();
            return;
        }
        stagePreviews.Sync(stage,stageState.Cards,k=>StageWindowFor(k)!=null);
        stagePreviews.Style(stage,stageBackdrop,config.Dark);
        stage.Send("stageLive",stageState.Cards.Where(stagePreviews.Bound).Select(c=>new {c.Id,c.Instance}).ToArray());
        if(stageState.Cards.All(c=>c.TrayOnly || c.PreviewBlocked || stagePreviews.Bound(c)))
        {
            stageThumbTimer.Stop();
            return;
        }
        var desired=TimeSpan.FromMilliseconds(stageHovering?500:1400);
        if(stageThumbTimer.Interval!=desired) stageThumbTimer.Interval=desired;
        if(!stageThumbTimer.IsEnabled) stageThumbTimer.Start();
    }

    void SendStageState()
    {
        var snapshot=StageWindows(CurrentWindows());
        var infos=snapshot.Select(w=>new StageWindowInfo(
            w.Id,w.Instance,w.Name,w.Title,w.Icon,w.Source,w.Active,w.Minimized)).ToArray();

        var unread=inbox.Items
            .GroupBy(i=>i.Source)
            .ToDictionary(g=>g.Key,g=>g.Count());

        var trayMeta=new Dictionary<Source,(string Name,string Icon)>();
        foreach(var src in new[]{Source.Weixin,Source.QQ})
        {
            var pin=pinnedApps.FirstOrDefault(p=>SourceRouting.IdentifyPin(p.Target,p.Label)==src);
            if(pin!=null) trayMeta[src]=(pin.Label,pin.Icon);
            else
            {
                var app=apps.FirstOrDefault(a=>SourceRouting.IdentifyPin(a.Target,a.Label)==src);
                if(app!=null) trayMeta[src]=(app.Label,app.Icon);
            }
        }

        var next=stageOrder.Build(infos,unread,trayMeta,stagePage);
        stageState=check?next:next with {
            Main=next.Main is {} primary?ProtectPreview(primary):null,
            Cards=next.Cards.Select(ProtectPreview).ToArray()
        };
        stagePage=stageState.Page;
        if(stageState.Main is {} main && lastStageMain==null) lastStageMain=Key(main);
        stage.Send("stageState",stageState);
        PublishStageGroup(snapshot);
    }

    void PublishStage(bool refreshThumbs=true)
    {
        if(!check && (stageDesktopSuspended || full)) return;
        SendStageState();
        if((StageExpanded() || StageBoxLocked()) && !check) SyncStageBackdropAndFrame();
        SyncStageThumbCadence();
        if(refreshThumbs && !check && StageExpanded() && stageThumbTimer.IsEnabled) _=RefreshFallbackAfterLayout();
    }

    async Task RefreshFallbackAfterLayout()
    {
        await Task.Delay(110);
        if(!disposed && stageThumbTimer.IsEnabled) await RefreshStageThumbs();
    }

    async Task RefreshStageThumbs()
    {
        if(stageThumbBusy || disposed || check || !StageExpanded()) return;
        var cards=stageState.Cards.Where(c=>!c.TrayOnly && !c.PreviewBlocked && !stagePreviews.Bound(c) && StageWindowFor(Key(c))!=null).ToArray();
        if(cards.Length==0) return;
        stageThumbBusy=true;
        try
        {
            var session=stageSnapshots;
            var thumbs=await Task.Run(()=>session.CaptureBatch(cards));
            if(!disposed && session==stageSnapshots && StageExpanded() && thumbs.Length>0)
            {
                var visible=thumbs.Where(t=>stageState.Cards.Any(c=>c.Id==t.Id && c.Instance==t.Instance &&
                    !c.PreviewBlocked && !stagePreviews.Bound(c) && StageWindowFor(Key(c))!=null &&
                    WindowSnapshots.CanPreview((nint)c.Id))).ToArray();
                if(visible.Length>0) stage.Send("stageThumbs",visible);
            }
        }
        catch(Exception e) { Program.Log(e); }
        finally { stageThumbBusy=false; }
    }

    StageRect CurrentMainStageRect()
    {
        if(StageBoxLocked()) return CurrentBoxGeometry().MainSlot;
        double scale=stage.Scale>0?stage.Scale:1;
        int w=Desktop.GetSystemMetrics(0),h=Desktop.GetSystemMetrics(1);
        bool active=config.Replace && guard.Running;
        int topPx=active && config.ReserveTopBar ? (int)Math.Ceiling(42*scale) : (int)Math.Ceiling(44*scale);
        int bottomPx=active
            ? (!config.AutoHide ? (int)Math.Ceiling((config.Size+38)*scale) : (int)Math.Ceiling(10*scale))
            : Math.Max(0,h-Desktop.WorkArea.Bottom);
        return StageLayout.MainWorkspace(
            new StageRect(0,0,w,h),
            false,
            config.StageSide=="right",
            0,
            topPx,
            bottomPx);
    }

    void ToggleWideStage()
    {
        if(!StageBoxLocked() || stageYield || stageArranging) return;
        if(stageGroupCheck!=null)
        {
            Hint("窗口正在恢复，请稍后切换宽度");
            return;
        }
        var main=CurrentStageMain();
        if(main==null || !StageAccess.CanMove(Handle(main)))
        {
            Hint("请先处理主窗的对话框，再切换宽度");
            return;
        }
        if(stageGroupActive && stageGroup is {} group)
        {
            // A modal dialog may disable a background member even while the
            // foreground is resizable. Commit the rail and work area together
            // only after every pane physically fits the proposed width.
            _=ApplyStageGroup(group,main,explicitRequest:false,requestedWide:!stageWide);
            return;
        }
        CancelStageWork();
        SetStageWidth(!stageWide);
        PublishStage();
        ScheduleStageReflow();
    }

    void SetStageWidth(bool wide)
    {
        stageWide=wide;
        lastAligned=null;
        UpdateGuard();
        SyncStageSurface();
    }

    void ToggleStageHotkey()
    {
        if(full) return;
        if(!config.StageEnabled)
        {
            stageFolded=false;
            Change(config with { StageEnabled=true });
            ScheduleForegroundSlotAlign(Desktop.GetForegroundWindow(),force:true);
            stageSettleTimer.Start();
            Hint("已开启窗口侧栏");
            return;
        }
        if(stageFolded || stageDesktopSuspended)
            _=ExpandStageBox();
        else if(StagePinned()) FoldStageBox(revealDesktop:false);
        else
        {
            if(stageReveal.Visible) stageReveal.Reset();
            else stageReveal.PinOpen(Environment.TickCount64);
            SyncStageSurface();
            if(stageReveal.Visible) _=RefreshStageThumbs();
        }
    }

    void SampleStageEdge(long now,System.Drawing.Point pt,bool pressed)
    {
        if(!StageAutoRevealActive()) return;
        int sw=Desktop.GetSystemMetrics(0),sh=Desktop.GetSystemMetrics(1);
        bool prior=stageReveal.Visible;
        bool next=stageReveal.Sample(now,config.StageSide=="right",pt.X,pt.Y,sw,sh,stage.Scale,config.StageWidth,pressed);
        if(prior!=next)
        {
            SyncStageSurface();
            if(next) _=RefreshStageThumbs();
        }
    }

    void HandleStageHover(bool hovering)
    {
        stageHovering=hovering;
        if(hovering && StageAutoRevealActive() && !stageReveal.Visible)
        {
            stageReveal.PinOpen(Environment.TickCount64);
            SyncStageSurface();
        }
        SyncStageThumbCadence();
        if(hovering && StageExpanded()) _=RefreshStageThumbs();
    }

    static bool TryReadStageKey(JsonElement value,out StageKey key)
    {
        key=default;
        if(value.ValueKind!=JsonValueKind.Object ||
            !value.TryGetProperty("id",out var id) || id.ValueKind!=JsonValueKind.Number ||
            !value.TryGetProperty("instance",out var instance) || instance.ValueKind!=JsonValueKind.Number ||
            !id.TryGetInt64(out long handle) || !instance.TryGetInt64(out long generation)) return false;
        key=new StageKey(handle,generation);
        return handle!=0 && generation>0;
    }

    async Task HandleStageAction(JsonElement v)
    {
        string action=v.TryGetProperty("action",out var act)?act.GetString()??"":"";
        switch(action)
        {
            case "togglePin":
                stageFolded=false;
                stageReveal.Reset();
                Change(config with { StagePinned=!config.StagePinned });
                if(config.StagePinned)
                {
                    ScheduleForegroundSlotAlign(Desktop.GetForegroundWindow(),force:true);
                    stageSettleTimer.Start();
                }
                Hint(StagePinned()?"窗口侧栏已常驻":"移到屏幕边缘展开侧栏");
                return;
            case "fold":
                FoldStageBox(revealDesktop:false);
                return;
            case "showDesktop":
                FoldStageBox(revealDesktop:true);
                return;
            case "unfold":
                if(StagePinned() || stageFolded || stageDesktopSuspended) await ExpandStageBox();
                else
                {
                    stageReveal.PinOpen(Environment.TickCount64);
                    SyncStageSurface();
                    _=RefreshStageThumbs();
                }
                return;
            case "nextPage":
                stagePage=stageState.PageCount>1 ? (stagePage+1)%stageState.PageCount : 0;
                PublishStage();
                return;
            case "prevPage":
                stagePage=stageState.PageCount>1 ? (stagePage-1+stageState.PageCount)%stageState.PageCount : 0;
                PublishStage();
                return;
            case "splitThree":
            case "resumeGroup":
            case "single":
                if(!check) await StageGroupAction(action);
                return;
        }

        if(check || !StageExpanded() || action is not ("close" or "swap" or "split" or "joinGroup")) return;
        if(v.TryGetProperty("trayOnly",out var tr) && tr.ValueKind==JsonValueKind.True)
        {
            if(action=="swap" && v.TryGetProperty("source",out var srcEl) &&
                Enum.TryParse<Source>(srcEl.GetString(),out var src) &&
                stageState.Cards.Any(c=>c.TrayOnly && c.Source==src)) Focus(src);
            return;
        }
        if(!TryReadStageKey(v,out var key)) return;
        if(!stageState.Cards.Any(c=>!c.TrayOnly && Key(c)==key) || StageWindowFor(key,move:true) is not {} target)
        {
            Hint("窗口已关闭或变化");
            return;
        }
        switch(action)
        {
            case "close":
                Desktop.PostMessage(Handle(target),0x10,0,0);
                break;
            case "swap":
                StageRect? originRect=null;
                if(v.TryGetProperty("rect",out var rc) && rc.ValueKind==JsonValueKind.Object &&
                    rc.TryGetProperty("x",out var rx) && rc.TryGetProperty("y",out var ry) &&
                    rc.TryGetProperty("width",out var rw) && rc.TryGetProperty("height",out var rh))
                {
                    double sc=stage.Scale>0 ? stage.Scale : 1d;
                    int ox=(int)Math.Round((stage.Left+rx.GetDouble())*sc);
                    int oy=(int)Math.Round((stage.Top+ry.GetDouble())*sc);
                    int ow=(int)Math.Round(rw.GetDouble()*sc);
                    int oh=(int)Math.Round(rh.GetDouble()*sc);
                    if(ow>24 && oh>24) originRect=new StageRect(ox,oy,ox+ow,oy+oh);
                }
                await FocusStageWindow(target,originRect);
                break;
            case "joinGroup":
                if(!stageArranging && stageGroupActive && stageGroup is {} pair &&
                    v.TryGetProperty("pair",out var expected) && expected.ValueKind==JsonValueKind.Array &&
                    expected.GetArrayLength()==2 && TryReadStageKey(expected[0],out var left) &&
                    TryReadStageKey(expected[1],out var right) &&
                    pair.WithThird([left,right],key) is {} trio && GroupVisible(pair) &&
                    CurrentStageMain() is {} currentMain && pair.Contains(Key(currentMain)))
                    await ApplyStageGroup(trio,target);
                break;
            case "split":
                var main=CurrentStageMain();
                if(main==null || Key(main)==key) await FocusStageWindow(target);
                else await ApplyStageGroup(new StageGroup(Key(main),key),target);
                break;
        }
    }

    async Task<bool> CheckStageSurface(string path,List<string> report)
    {
        stage.Present(false);
        var geo=CurrentBoxGeometry();
        var demo=new StageState(
            new StageCard(101,1,"浏览器","工作文档 - 浏览器","",null,false,0),
            [
                new StageCard(102,2,"QQ","交流群：左四小右大一严丝合缝","",Source.QQ,false,3),
                new StageCard(103,3,"微信","文件传输助手：最终效果样板图","",Source.Weixin,false,1),
                new StageCard(104,4,"Edge","Bilibili · 实时活帧预览","",null,false,0),
                new StageCard(105,5,"文件资源管理器","ChengShell · src","",null,false,0)
            ],
            1,0,2);
        stage.Send("stageConfig",new {
            enabled=true,pinned=true,side="left",width=config.StageWidth,collapsed=false,
            railBounds=RailBoundsPayload(geo)
        });
        stage.Send("stageState",demo);
        bool cardsReady=await WaitForView(stage,"document.querySelectorAll('.atomCard').length===4");
        await Task.Delay(260);
        await stage.Capture(path,"stage");
        bool noLegacyPlaceholder=await stage.Inspect("!document.body.textContent.includes('实时准备中') && document.querySelectorAll('.cardBar').length===4 && document.querySelectorAll('.appChip').length===0")=="true";
        var aligned=await stage.Inspect("""
            (()=>{
              const shell=document.querySelector('#stageShell').getBoundingClientRect()
              const head=document.querySelector('#railHead').getBoundingClientRect()
              const cards=[...document.querySelectorAll('.atomCard')].map(c=>c.getBoundingClientRect())
              return cards.length===4 && Math.abs(head.top-shell.top)<=1 && Math.abs(cards[3].bottom-shell.bottom)<=1.5
            })()
            """)=="true";
        var firstPt=JsonSerializer.Deserialize<double[]>(await stage.Inspect(
            "(()=>{const r=document.querySelector('.atomCard').getBoundingClientRect();return [r.x+r.width/2,r.y+r.height/2]})()"));
        bool cardHit=firstPt is [var sx,var sy] && Hits(stage,sx,sy);
        bool clearRight=!Hits(stage,Math.Min(stage.Width-12,geo.MainSlot.Left/(stage.Scale>0?stage.Scale:1)+24),stage.Height/2);
        int expandedGlass=stage.GlassCount;
        bool backdropReady=stageBackdrop!=null && stageBackdrop.Handle!=0 && stageFrame!=null && stageFrame.Handle!=0;
        stage.Send("stageReveal",false);
        await Task.Delay(260);
        bool foldedClear=!Hits(stage,120,stage.Height/2);
        var pillPt=JsonSerializer.Deserialize<double[]>(await stage.Inspect(
            "(()=>{const r=document.querySelector('#edgePill').getBoundingClientRect();return [r.x+r.width/2,r.y+r.height/2]})()"));
        bool pillHit=pillPt is [var px,var py] && Hits(stage,px,py);
        int foldedGlass=stage.GlassCount;
        stage.Conceal();
        report.Add($"stageCards={cardsReady} stageAligned={aligned} stageNoPlaceholder={noLegacyPlaceholder} stageCardHit={cardHit} stageClearRight={clearRight} stageExpandedGlass={expandedGlass} stageBackdropReady={backdropReady} stageFoldedClear={foldedClear} stagePillHit={pillHit} stageFoldedGlass={foldedGlass}");
        return cardsReady && aligned && noLegacyPlaceholder && cardHit && clearRight && expandedGlass>=5 && backdropReady && foldedClear && pillHit && foldedGlass==1;
    }
}
