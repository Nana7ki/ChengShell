namespace ChengShell.Host;

sealed partial class Shell
{
    // Foreground events, WebView callbacks and native resize completions arrive in
    // different orders. A delayed correction belongs to one exact user action.
    void CancelStageWork()
    {
        Interlocked.Increment(ref stageRevision);
        stageAlignTimer.Stop();
        stageSettleTimer.Stop();
        stageGroupCheck=null;
        pendingAlign=null;
        pendingAlignForce=false;
        stageArranging=false;
    }

    long BeginStageWork()
    {
        CancelStageWork();
        stageArranging=true;
        return stageRevision;
    }

    bool Current(long revision)=>revision==Volatile.Read(ref stageRevision) && !disposed;

    AppWindow? CurrentStageMain()
    {
        var visible=StageWindows(CurrentWindows()).Where(w=>!w.Minimized).ToArray();
        return visible.FirstOrDefault(w=>w.Active)
            ?? visible.FirstOrDefault(w=>Key(w)==lastStageMain)
            ?? visible.FirstOrDefault();
    }

    bool GroupVisible(StageGroup group)=>group.Members.All(k=>
        StageWindowFor(k) is {} w && !Desktop.IsIconic(Handle(w)));

    void DeferStageGroup(bool returning,uint? returnInput=null)
    {
        if(stageGroupCheck==null || returning)
            stageGroupCheck=(Environment.TickCount64,returning,returnInput);
        if(!stageSettleTimer.IsEnabled) stageSettleTimer.Start();
    }

    void SettleStageGroup()
    {
        var pending=stageGroupCheck;
        stageGroupCheck=null;
        if(pending is not {} wait || !stageGroupActive || stageGroup is not {} group ||
            stageArranging || stageYield) return;
        var visible=StageWindows(CurrentWindows()).Where(w=>!w.Minimized).ToArray();
        var focused=visible.FirstOrDefault(w=>w.Active);
        // Explorer may restore an unrelated app to the foreground. Reconcile
        // only after the entire prior group came back and no newer input arrived.
        var previous=lastGroupFocus is {} prior && wait.Returning &&
            group.CanReturnTo(prior,minimizedTogether,wait.Input,WindowArranger.InputTick())
            ? visible.FirstOrDefault(w=>Key(w)==prior) : null;
        var decision=StageGroup.Decide(wait.Returning,Environment.TickCount64-wait.Since,
            GroupVisible(group),focused!=null && group.Contains(Key(focused)),previous!=null);
        if(decision==StageGroupDecision.Wait)
        {
            stageGroupCheck=wait;
            stageSettleTimer.Start();
            return;
        }
        if(decision==StageGroupDecision.Keep) return;
        if(decision==StageGroupDecision.Reconcile && previous!=null && focused!=null &&
            Desktop.GetForegroundWindow()==Handle(focused) && StageAccess.CanMove(Handle(focused)) &&
            StageWindowFor(Key(previous),move:true)!=null && !Desktop.IsIconic(Handle(previous)) &&
            wait.Input==WindowArranger.InputTick() && Desktop.SetForegroundWindow(Handle(previous)) &&
            Desktop.GetForegroundWindow()==Handle(previous))
        {
            focused=previous;
            decision=StageGroupDecision.Reflow;
        }
        if(decision==StageGroupDecision.Reflow && focused!=null && !Desktop.IsZoomed(Handle(focused)))
        {
            _=ApplyStageGroup(group,focused,explicitRequest:false);
            return;
        }
        // A foreground request may legitimately be denied. Leave the OS
        // choice alone and offer a single, explicit way back to this group.
        offerGroupReturn|=wait.Returning && minimizedTogether && GroupVisible(group);
        stageGroupActive=false;
        lastAligned=null;
        PublishStageGroup(StageWindows(CurrentWindows()));
    }

    void PublishStageGroup(AppWindow[] snapshot)
    {
        if(stageGroup is {} saved && saved.Members.Any(k=>!snapshot.Any(w=>Key(w)==k)))
        {
            stageGroup=null;
            stageGroupActive=false;
            lastAligned=null;
        }
        if(!stageArranging && stageGroupActive && stageGroup is {} active && !stageDesktopSuspended &&
            !stageFolded && stageGroupCheck==null)
        {
            var focused=snapshot.FirstOrDefault(w=>w.Active && !w.Minimized);
            if(!GroupVisible(active) && StageBoxLocked()) DeferStageGroup(returning:false);
            else if((focused!=null && !active.Contains(Key(focused))) ||
                active.Members.Any(k=>snapshot.Any(w=>Key(w)==k && w.Minimized)))
            {
                stageGroupActive=false;
                lastAligned=null;
            }
        }
        if(stageGroup==null) { lastGroupFocus=null; offerGroupReturn=false; }
        else if(stageGroupActive && stageGroupCheck==null && !stageDesktopSuspended &&
            snapshot.FirstOrDefault(w=>w.Active && !w.Minimized) is {} current && stageGroup.Contains(Key(current)))
            lastGroupFocus=Key(current);
        var members=stageGroup?.Members ?? [];
        var apps=members.Select(k=>snapshot.First(w=>Key(w)==k)).ToArray();
        groupPreviewAccess.Clear();
        foreach(var w in apps)
        {
            bool allowed=WindowSnapshots.CanPreview(Handle(w));
            groupPreviewAccess[Key(w)]=allowed;
            if(!allowed)
            {
                stagePreviews.Forget(w.Id);
                stageSnapshots.Forget(w.Id);
            }
        }
        var names=apps.Select(w=>apps.Count(a=>a.Name==w.Name)>1 &&
            groupPreviewAccess[Key(w)] && !string.IsNullOrWhiteSpace(w.Title)
            ? w.Title.ReplaceLineEndings(" ") : w.Name).ToArray();
        stage.Send("stageGroup",new {count=names.Length,active=stageGroupActive,names,members});
        top.Send("stageGroup",new {active=stageGroupActive,offer=offerGroupReturn && !stageGroupActive,members});
    }

    void RememberStagePlacement(AppWindow window)
    {
        var key=Key(window);
        if(!stageSavedPlacements.ContainsKey(key) && WindowArranger.CapturePlacement(Handle(window)) is {} snap)
        {
            stageSavedPlacements[key]=snap;
            guard.Positions?.Remember(Handle(window),snap);
        }
    }

    void RememberBeforeLock()
    {
        if(!config.StageEnabled || !config.StagePinned || !config.Replace || check || live) return;
        foreach(var window in StageWindows(CurrentWindows()).Where(w=>!w.Minimized))
            RememberStagePlacement(window);
    }

    void ForgetStageWindow(long id)
    {
        foreach(var k in stageSavedPlacements.Keys.Where(k=>k.Id==id).ToArray())
            stageSavedPlacements.Remove(k);
        guard.Positions?.Forget(id);
        stageDesktopMinimized.RemoveAll(k=>k.Id==id);
        stagePreviews.Forget(id);
        stageSnapshots.Forget(id);
        if(stageGroup?.Members.Any(k=>k.Id==id)==true)
        {
            stageGroup=null;
            stageGroupActive=false;
            lastAligned=null;
            CancelStageWork();
        }
    }

    void RestoreStageSavedPlacements()
    {
        var foreground=Desktop.GetForegroundWindow();
        foreach(var (key,snap) in stageSavedPlacements.ToArray())
        {
            // Never unminimize something the user had already put away.
            if(StageWindowFor(key,move:true) is not {} w) continue;
            bool minimized=Desktop.IsIconic(Handle(w));
            bool revealed=stageDesktopMinimized.Contains(key);
            if(minimized && !revealed && snap.ShowCmd==2) continue;
            WindowArranger.RestorePlacement(Handle(w),snap,keepMinimized:!revealed);
        }
        stageSavedPlacements.Clear();
        guard.Positions?.Clear();
        stageDesktopMinimized.Clear();
        stageDesktopMain=null;
        stageGroupActive=false;
        lastAligned=null;
        if(foreground!=0 && Taskbar.IsWindowVisible(foreground) && !Desktop.IsIconic(foreground))
            Desktop.SetForegroundWindow(foreground);
    }

    async Task ReleaseStageLayout()
    {
        CancelStageWork();
        var revision=stageRevision;
        // Wait for the guard to release the notch rather than assuming that a
        // timer tick means the work area has changed.
        for(int i=0;i<24 && Current(revision) && !StageBoxLocked();i++)
        {
            var r=Desktop.WorkArea;
            if(r.Left==0 && r.Right==Desktop.GetSystemMetrics(0)) break;
            await Task.Delay(25);
        }
        if(Current(revision) && !StageBoxLocked()) RestoreStageSavedPlacements();
    }

    void ScheduleForegroundSlotAlign(nint hwnd,bool force=false)
    {
        if(check || live || disposed) return;
        var foreground=Desktop.GetForegroundWindow();
        if(hwnd!=0 && foreground!=hwnd) return;
        UpdateStageClearance(foreground);
        if(WindowArranger.IsDesktopWindow(foreground) || stageDesktopSuspended)
        {
            EvaluateStageDesktopState(CurrentWindows());
            if(WindowArranger.IsDesktopWindow(foreground)) return;
        }
        if(!StageBoxLocked() || stageArranging || stageYield) return;
        var w=CurrentWindows().FirstOrDefault(x=>Handle(x)==foreground);
        if(w==null || !StageAccess.CanMove(foreground)) return;
        if(pendingAlign!=Key(w)) pendingAlignForce=false;
        pendingAlign=Key(w);
        pendingAlignForce|=force;
        stageAlignTimer.Stop();
        stageAlignTimer.Start();
    }

    async Task AlignForegroundToSlot(StageKey key,bool force)
    {
        if(!StageBoxLocked() || stageArranging || stageYield || disposed || stageGroupCheck!=null) return;
        if(Desktop.GetAsyncKeyState(1)<0)
        {
            ScheduleForegroundSlotAlign((nint)key.Id,force);
            return;
        }
        if(StageWindowFor(key,move:true) is not {} w || Desktop.GetForegroundWindow()!=Handle(w) ||
            Desktop.IsIconic(Handle(w))) return;
        if(stageGroupActive && stageGroup is {} group)
        {
            if(!GroupVisible(group))
            {
                DeferStageGroup(returning:false);
                return;
            }
            if(group.Contains(key) && !Desktop.IsZoomed(Handle(w)))
            {
                lastGroupFocus=lastStageMain=key;
                if(groupArea!=CurrentMainStageRect()) await ApplyStageGroup(group,w,explicitRequest:false);
                return;
            }
            stageGroupActive=false;
            force=true;
            PublishStageGroup(StageWindows(CurrentWindows()));
        }
        lastStageMain=key;
        var slot=CurrentBoxGeometry().MainSlot;
        force|=key!=lastAligned;
        if(WindowArranger.MatchesSlot(Handle(w),slot,1))
        {
            lastAligned=key;
            return;
        }
        if(!force && !Desktop.IsZoomed(Handle(w)) && WindowArranger.IsWithinSlot(Handle(w),slot,2)) return;
        RememberStagePlacement(w);
        var revision=stageRevision;
        await PlaceStageMain(w,slot,revision,force);
        if(!Current(revision)) return;
        if(WindowArranger.MatchesSlot(Handle(w),slot,1)) lastAligned=key;
        SyncStageBackdropAndFrame();
    }

    async Task<bool> WithStageLane(long revision,Func<bool> change)
    {
        if(!await stagePlacementLane.WaitAsync(500)) return false;
        try
        {
            if(!Current(revision)) return false;
            return await Task.Run(change);
        }
        catch(Exception e) { Program.Log(e); return false; }
        finally { stagePlacementLane.Release(); }
    }

    Task<bool> PlaceStageMain(AppWindow target,StageRect slot,long revision,bool force=true)
        => WithStageLane(revision,()=>{
            var h=Handle(target);
            if(!Current(revision) || Desktop.GetForegroundWindow()!=h || !WindowSearch.IsCurrent(target,[target]) ||
                !StageAccess.CanMove(h) || !WindowArranger.Responsive(h) || !Current(revision)) return false;
            WindowArranger.FitMaximizedToStage(h,slot,force,
                current:()=>Current(revision) && Desktop.GetForegroundWindow()==h && WindowSearch.IsCurrent(target,[target]));
            return WindowArranger.MatchesSlot(h,slot,1);
        });

    async Task FocusStageWindow(AppWindow target,StageRect? originCardPx=null)
    {
        if(StageWindowFor(Key(target),move:true)==null) return;
        var prior=CurrentStageMain();
        long revision=BeginStageWork();
        try
        {
            if(!check && !live && StageBoxLocked())
            {
                var geo=CurrentBoxGeometry();
                var from=originCardPx ?? new StageRect(geo.RailRect.Left,geo.RailRect.Top+36,geo.RailRect.Right,Math.Min(geo.RailRect.Bottom,geo.RailRect.Top+220));
                stageTransition?.Play(from,geo.MainSlot,stage.Scale>0 ? stage.Scale : 1d);
            }
            if(!await Activate(target))
            {
                stageTransition?.Hide();
                if(Current(revision)) Hint("窗口未能激活，保留现有布局");
                return;
            }
            if(!Current(revision) || StageWindowFor(Key(target),move:true)==null) return;
            stageGroupActive=offerGroupReturn=false;
            if(prior!=null && Key(prior)!=Key(target)) stageOrder.Touch(prior.Id,prior.Instance);
            stageOrder.Touch(target.Id,target.Instance);
            lastStageMain=Key(target);
            if(StageBoxLocked())
            {
                RememberStagePlacement(target);
                if(await PlaceStageMain(target,CurrentBoxGeometry().MainSlot,revision)) lastAligned=Key(target);
                if(!Current(revision)) return;
                _=CorrectStageMain(target,revision);
            }
            else
            {
                stageReveal.Reset();
                SyncStageSurface();
            }
            stagePage=0;
            PublishStage();
        }
        finally { if(Current(revision)) stageArranging=false; }
    }

    async Task CorrectStageMain(AppWindow target,long revision)
    {
        foreach(int delay in new[]{130,350})
        {
            await Task.Delay(delay);
            if(!Current(revision) || !StageBoxLocked() || stageGroupActive || stageYield ||
                Desktop.GetForegroundWindow()!=Handle(target) || Desktop.GetAsyncKeyState(1)<0 ||
                StageWindowFor(Key(target),move:true)==null) return;
            var slot=CurrentBoxGeometry().MainSlot;
            if(!WindowArranger.MatchesSlot(Handle(target),slot,1))
            {
                await PlaceStageMain(target,slot,revision);
                if(Current(revision)) SyncStageBackdropAndFrame();
            }
        }
    }

    async Task TopGroupAction(JsonElement value)
    {
        if(check || !StageBoxLocked() || stageYield || stageArranging || stageGroupCheck!=null ||
            stageGroup is not {} group || (!WideStage() && !offerGroupReturn) ||
            value.ValueKind!=JsonValueKind.Object || !value.TryGetProperty("members",out var members) ||
            members.ValueKind!=JsonValueKind.Array || members.GetArrayLength()!=group.Members.Count ||
            !value.TryGetProperty("active",out var active) || active.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            active.GetBoolean()!=stageGroupActive) return;
        var expected=new List<StageKey>(members.GetArrayLength());
        foreach(var member in members.EnumerateArray())
            if(TryReadStageKey(member,out var key)) expected.Add(key); else return;
        if(group.Matches(expected)) await StageGroupAction(stageGroupActive?"single":"resumeGroup");
    }

    async Task StageGroupAction(string action)
    {
        if((!StageExpanded() && !WideStage()) || stageArranging || stageYield) return;
        var main=CurrentStageMain();
        if(action=="single")
        {
            if(stageGroupActive && main!=null) await FocusStageWindow(main);
            return;
        }
        if(action=="resumeGroup")
        {
            if(stageGroup is {} previous)
                await ApplyStageGroup(previous,StageWindowFor(previous.ResumeTarget(lastGroupFocus)));
            return;
        }
        var others=stageState.Cards.Where(c=>!c.TrayOnly && c.Id!=main?.Id)
            .Select(c=>StageWindowFor(Key(c),move:true)).OfType<AppWindow>().Take(2).ToArray();
        if(main==null || others.Length!=2)
        {
            Hint("需要三个可并排的应用窗口");
            return;
        }
        await ApplyStageGroup(new StageGroup(Key(main),Key(others[0]),Key(others[1])),others[1]);
    }

    async Task ApplyStageGroup(StageGroup group,AppWindow? focus,bool explicitRequest=true,bool? requestedWide=null)
    {
        var windows=group.Members.Select(k=>StageWindowFor(k,move:true)).OfType<AppWindow>().ToArray();
        if(windows.Length!=group.Members.Count || focus==null || !group.Contains(Key(focus)) ||
            (requestedWide!=null && windows.Any(w=>Desktop.IsIconic(Handle(w)))))
        {
            if(requestedWide!=null) Hint("请先处理对照窗的弹窗或最小化状态，再切换宽度");
            else if(explicitRequest) Hint("对照窗口已关闭或暂不可用");
            return;
        }
        long revision=BeginStageWork();
        var prior=CurrentStageMain();
        var before=windows.Select(w=>WindowArranger.CapturePlacement(Handle(w))).ToArray();
        try
        {
            if(before.Any(s=>s==null))
            {
                if(requestedWide!=null) Hint("无法读取窗口位置，已保留原宽度");
                return;
            }
            foreach(var w in windows) RememberStagePlacement(w);
            if(explicitRequest && !await Activate(focus))
            {
                if(Current(revision)) Hint("窗口未能激活，保留现有布局");
                return;
            }
            if(!Current(revision)) return;
            // Preserve focus and the exact left/right role when resuming a pair.
            var area=requestedWide.HasValue ? CurrentBoxGeometry(requestedWide).MainSlot : CurrentMainStageRect();
            int gap=StageBoxMetrics.ScaleDip(8,stage.Scale);
            bool ok=await WithStageLane(revision,()=>ArrangeStageGroup(group,windows,area,gap,revision));
            if(!Current(revision)) return;
            if(!ok)
            {
                // Roll back only this attempt. A failed split must not wake a
                // card that was originally minimized, or override a newer focus.
                bool restoreFocus=explicitRequest && prior!=null && windows.Any(w=>Handle(w)==Desktop.GetForegroundWindow());
                bool rolledBack=true;
                for(int i=0;i<windows.Length;i++)
                    rolledBack&=StageWindowFor(Key(windows[i]),move:true)!=null &&
                        WindowArranger.RestorePlacement(Handle(windows[i]),before[i]!,snapshotState:true);
                if(restoreFocus && StageWindowFor(Key(prior!),move:true) is {} previous)
                    Desktop.SetForegroundWindow(Handle(previous));
                if(!explicitRequest && requestedWide==null)
                {
                    stageGroupActive=false;
                    lastAligned=null;
                    ScheduleStageReflow();
                }
                await Refresh();
                if(Current(revision))
                {
                    SyncStageBackdropAndFrame();
                    Hint(!rolledBack?"窗口未响应，请稍后重试":requestedWide!=null?
                        "这组窗口暂时放不下，可先回到单窗再切换宽度":"这组窗口放不下，已退出此次并排");
                }
                return;
            }
            stageGroup=group;
            groupArea=area;
            stageGroupActive=true;
            offerGroupReturn=false;
            lastGroupFocus=lastStageMain=Key(focus);
            lastAligned=null;
            if(requestedWide is {} wide) SetStageWidth(wide);
            foreach(var w in windows) stageOrder.Touch(w.Id,w.Instance);
            await Refresh();
            if(!Current(revision)) return;
            PublishStage();
            top.Send("clearHint",true);
        }
        finally { if(Current(revision)) stageArranging=false; }
    }

    bool ArrangeStageGroup(StageGroup group,AppWindow[] windows,StageRect area,int gap,long revision)
    {
        bool Safe(AppWindow w)=>Current(revision) && WindowSearch.IsCurrent(w,windows) && StageAccess.CanMove(Handle(w));
        if(!windows.All(w=>Safe(w) && WindowArranger.Responsive(Handle(w)))) return false;
        var minimum=new (int Width,int Height)[windows.Length];
        for(int attempt=0;attempt<3;attempt++)
        {
            var rects=group.Arrange(area,gap,minimum);
            if(rects==null) return false;
            for(int i=0;i<windows.Length;i++)
            {
                var w=windows[i];
                if(!Safe(w)) return false;
                if(!WindowArranger.MatchesSlot(Handle(w),rects[i],1) &&
                    !WindowArranger.Place(Handle(w),rects[i],activate:false,current:()=>Safe(w))) return false;
            }
            if(!Current(revision)) return false;
            // Pull every member directly behind the foreground member so
            // unrelated apps cannot sit in the gap or cover a background pane.
            if(!windows.Any(w=>Handle(w)==Desktop.GetForegroundWindow())) return false;
            var front=Desktop.GetForegroundWindow();
            foreach(var w in windows)
                if(Handle(w)!=front && Safe(w) && !WindowArranger.StackBehind(Handle(w),front)) return false;
            Thread.Sleep(attempt==0?42:70);
            bool fits=true;
            for(int i=0;i<windows.Length;i++)
            {
                var h=Handle(windows[i]);
                if(!Safe(windows[i]) || !WindowArranger.TryGetVisualRect(h,out var r)) return false;
                if(WindowArranger.MatchesSlot(h,rects[i],1)) continue;
                fits=false;
                if(r.Right-r.Left>rects[i].Width) minimum[i].Width=r.Right-r.Left;
                if(r.Bottom-r.Top>rects[i].Height) minimum[i].Height=r.Bottom-r.Top;
            }
            if(fits) return true;
        }
        return false;
    }

    void ScheduleStageReflow()
    {
        lastAligned=null;
        stageSettleTimer.Stop();
        stageSettleTimer.Start();
    }

    void FoldStageBox(bool revealDesktop)
    {
        CancelStageWork();
        if(!revealDesktop) stageWide=false;
        stageFolded=true;
        stageReveal.Reset();
        stageFoldGraceUntil=Environment.TickCount64+4200;
        stageDesktopMinimized.Clear();
        stageDesktopMain=null;
        if(revealDesktop)
        {
            stageDesktopMain=CurrentStageMain() is {} main ? Key(main) : lastStageMain;
            foreach(var w in StageWindows(CurrentWindows()))
            {
                if(w.Minimized || !StageAccess.CanMove(Handle(w))) continue;
                RememberStagePlacement(w);
                stageDesktopMinimized.Add(Key(w));
            }
        }
        UpdateGuard();
        SyncStageSurface();
        stageTransition?.Hide();
        if(!revealDesktop)
        {
            _=ReleaseStageLayout();
            Hint("已收起侧栏并还原窗口");
            return;
        }
        foreach(var k in stageDesktopMinimized)
            if(StageWindowFor(k,move:true) is {} w) WindowArranger.MinimizeQuietly(Handle(w));
        canvas.EnsureDesktop(true);
        Hint("已显露桌面 · 点击边缘把手返回");
    }

    async Task ExpandStageBox()
    {
        CancelStageWork();
        stageFolded=false;
        stageFoldGraceUntil=0;
        top.Send("clearHint",true);
        var returning=stageDesktopMinimized.ToArray();
        var target=stageDesktopMain ?? lastStageMain;
        stageDesktopMinimized.Clear();
        stageDesktopMain=null;
        var visible=CurrentStageMain();
        var last=target is {} key?StageWindowFor(key,move:true):null;
        // After a normal fold the user may already have moved on. Only our
        // explicit desktop reveal owns the previous focus and minimized list.
        var main=(returning.Length>0 ? last ?? visible : visible ?? last)
            ?? StageWindows(CurrentWindows()).FirstOrDefault(w=>StageAccess.CanMove(Handle(w)));
        if(main==null)
        {
            stageDesktopSuspended=true;
            UpdateGuard();
            SyncStageSurface();
            Hint("打开应用后即可展开侧栏");
            return;
        }
        desktopReturnTimer.Stop();
        desktopReturn.Reset();
        behindDesktop=0;
        stageDesktopSuspended=keepDesktopOrigin=false;
        if(!StagePinned()) stageReveal.PinOpen(Environment.TickCount64);
        long revision=BeginStageWork();
        UpdateGuard();
        try
        {
            // Restore only the apps minimized by our own reveal action. Do not
            // mutate every background placement to a copy of the main rectangle.
            foreach(var k in returning.Reverse())
                if(k!=Key(main) && StageWindowFor(k,move:true) is {} w && Desktop.IsIconic(Handle(w)))
                    Desktop.ShowWindowAsync(Handle(w),4);
            if(returning.Length>0 || Desktop.IsIconic(Handle(main)))
                if(!await Activate(main) || !Current(revision)) return;
            SyncStageSurface();
            if(stageGroupActive && stageGroup is {} group && group.Contains(Key(main)))
                await ApplyStageGroup(group,main,explicitRequest:false);
            else if(StagePinned()) await FocusStageWindow(main);
        }
        finally
        {
            if(Current(revision)) stageArranging=false;
            if(!disposed && !stageFolded)
            {
                await Refresh();
                if(!disposed && !stageFolded) SyncStageSurface();
            }
        }
    }
}
