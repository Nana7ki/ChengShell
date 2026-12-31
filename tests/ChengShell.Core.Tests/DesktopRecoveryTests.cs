using ChengShell.Native;
using Xunit;
using WorkRect = ChengShell.Native.Taskbar.Rect;

namespace ChengShell.Core.Tests;

public class DesktopRecoveryTests
{
    static WorkRect Area(int l,int t,int r,int b) => new() { Left=l, Top=t, Right=r, Bottom=b };

    [Fact]
    public void OwnerCanOnlyRetireItsJournalAfterTheLastAreaWrite()
    {
        var writer=new TaskCompletionSource();
        int ticks=0,checks=0;
        var ready=Taskbar.FinishRelease(writer.Task,()=>{
            checks++;
            return writer.Task.IsCompleted;
        },()=>{
            if(++ticks==2) writer.SetResult();
        });
        Assert.True(ready);
        Assert.Equal(2,ticks);
        Assert.Equal(1,checks);
    }

    [Fact]
    public void AWriteThatFinishesDuringVerificationRequiresAnotherPhysicalRead()
    {
        var writer=new TaskCompletionSource();
        int reads=0;
        Assert.False(Taskbar.FinishRelease(writer.Task,()=>{
            if(++reads==1) { writer.SetResult(); return true; }
            return false;
        },null));
        Assert.Equal(2,reads);
    }

    [Fact]
    public void AStuckWriterCannotBeAcknowledgedEvenWithAViableFallback()
    {
        var writer=new TaskCompletionSource();
        int reads=0;
        Assert.False(Taskbar.FinishRelease(writer.Task,()=>++reads>0,null));
        Assert.True(reads>0);
        writer.SetResult();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void FailedInitialWriteNeedsIndependentConfirmation(bool recovered)
    {
        var writer=Task.FromException(new InvalidOperationException());
        Assert.Equal(recovered,Taskbar.FinishRelease(writer,()=>recovered,null));
    }

    [Theory]
    [InlineData(40,0,0,60)]
    [InlineData(0,48,0,60)]
    [InlineData(0,0,72,60)]
    [InlineData(28,0,40,60)]
    public void AppBarReservationsAreNotStageDamage(int left,int top,int right,int bottom)
    {
        // Read the display size only. Never mutate a live taskbar, window or work area.
        int w=Desktop.GetSystemMetrics(0),h=Desktop.GetSystemMetrics(1);
        Assert.False(Taskbar.IsContaminatedStageArea(Area(left,top,w-right,h-bottom)));
    }

    [Fact]
    public void RefuseCoordinatesOutsideThePrimaryMonitor()
    {
        int w=Desktop.GetSystemMetrics(0),h=Desktop.GetSystemMetrics(1);
        Assert.True(Taskbar.IsContaminatedStageArea(Area(-5,0,w,h)));
        Assert.True(Taskbar.IsContaminatedStageArea(Area(0,-1,w,h)));
        Assert.True(Taskbar.IsContaminatedStageArea(Area(0,0,w+1,h)));
        Assert.True(Taskbar.IsContaminatedStageArea(Area(0,0,w,h+1)));
    }

    [Theory]
    [InlineData(96,176,false,true)]
    [InlineData(120,252,false,true)]
    [InlineData(120,272,true,true)]
    [InlineData(144,176,false,false)]
    [InlineData(168,215,true,false)]
    [InlineData(192,272,false,false)]
    public void RejectStageEvenIfExplorerHasAlreadyReshownTheTray(uint dpi,int width,bool right,bool autoHideDock)
    {
        var slot=StageBoxMetrics.Compute(1920,1200,dpi/96d,width,right,autoHideDock,52).MainSlot;
        var rect=Area(slot.Left,slot.Top,slot.Right,slot.Bottom);
        var native=Area(0,0,1920,1140);
        Assert.True(Taskbar.IsContaminatedStageArea(rect,1920,1200,dpi));
        var saved=Taskbar.SelectNativeArea(rect,native,1920,1200,dpi,true);
        Assert.True(saved.Dirty);
        Assert.Equal(native,saved.Bounds);
    }

    [Theory]
    [InlineData(0,1140,1920,1200,0,0,1920,1140)]
    [InlineData(0,0,1920,60,0,60,1920,1200)]
    [InlineData(0,0,60,1200,60,0,1920,1200)]
    [InlineData(1850,0,1920,1200,0,0,1850,1200)]
    public void NativeTrayEdgeAndAutohide(int l,int t,int r,int b,int x,int y,int right,int bottom)
    {
        var tray=Area(l,t,r,b);
        Assert.Equal(Area(x,y,right,bottom),Taskbar.TrayLimits(1920,1200,tray,false));
        Assert.Equal(Area(0,0,1920,1200),Taskbar.TrayLimits(1920,1200,tray,true));
    }

    [Fact]
    public void TrustNativeAppBarsUntilDisplayOrDpiChanges()
    {
        var trayLimit=Area(0,0,1920,1140);
        var current=Area(40,54,1880,1100);
        var saved=Taskbar.SelectNativeArea(current,trayLimit,1920,1200,120,true);
        Assert.False(saved.Dirty);
        Assert.Equal(current,saved.Bounds);
        Assert.True(saved.Matches(1920,1200,120));
        Assert.False(saved.Matches(1920,1200,144));
        Assert.False(saved.Matches(1920,1080,120));
        Assert.False(saved.Matches(2560,1200,120));
    }

    [Theory]
    [InlineData(0,0,1920,1200,true)]
    [InlineData(0,0,1920,1100,false)]
    [InlineData(0,0,0,0,true)]
    [InlineData(0,0,2048,1140,true)]
    [InlineData(300,20,100,720,true)]
    public void NeverSnapshotAnInvalidHiddenOrOverlappingDesktop(int l,int t,int r,int b,bool visible)
    {
        var native=Area(0,0,1920,1140);
        var saved=Taskbar.SelectNativeArea(Area(l,t,r,b),native,1920,1200,120,visible);
        Assert.True(saved.Dirty);
        Assert.Equal(native,saved.Bounds);
    }

    [Theory]
    [InlineData(false,true,true)]
    [InlineData(true,false,true)]
    [InlineData(true,true,null)]
    [InlineData(true,true,false)]
    public void NeverAcknowledgeMissingExplorerOrHiddenWindows(bool primary,bool all,bool? icons)
    {
        var desired=Area(0,0,1920,1140);
        Assert.False(Taskbar.Restored(primary,all,icons,desired,desired));
    }

    [Fact]
    public void EveryEdgeMustMatchTheOriginalArea()
    {
        var desired=Area(40,0,1920,1140);
        Assert.True(Taskbar.Restored(true,true,true,desired,desired));
        Assert.False(Taskbar.Restored(true,true,true,Area(0,0,1920,1140),desired));
        Assert.False(Taskbar.Restored(true,true,true,Area(40,1,1920,1140),desired));
        Assert.False(Taskbar.Restored(true,true,true,Area(40,0,1919,1140),desired));
        Assert.False(Taskbar.Restored(true,true,true,Area(40,0,1920,1200),desired));
        Assert.False(Taskbar.Restored(true,true,true,default,default));
    }

    [Fact]
    public void AStalledWatcherOnlyTriggersOwnerRecoveryForASustainedScriptRequest()
    {
        var request=new RestoreRequest();
        Assert.False(request.IsOverdue(0,false,false));
        Assert.False(request.IsOverdue(5000,false,false));
        Assert.False(request.IsOverdue(5001,true,false));
        Assert.False(request.IsOverdue(5000+RestoreRequest.GraceMs,true,false));
        Assert.True(request.IsOverdue(5001+RestoreRequest.GraceMs,true,false));
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(true,true)]
    public void AcknowledgementOrWithdrawalCancelsForcedWatcherExit(bool requested,bool stopping)
    {
        var request=new RestoreRequest();
        Assert.False(request.IsOverdue(1,true,false));
        Assert.False(request.IsOverdue(1+RestoreRequest.GraceMs,requested,stopping));
        Assert.False(request.IsOverdue(2+RestoreRequest.GraceMs,true,false));
        Assert.False(request.IsOverdue(3+RestoreRequest.GraceMs,true,true));
    }

    [Fact]
    public void OwnerExitSignalsAreScopedToOnePipe()
    {
        string a=WatchdogFrame.ExitSignal(WatchdogFrame.Prefix+Guid.NewGuid().ToString("N"));
        string b=WatchdogFrame.ExitSignal(WatchdogFrame.Prefix+Guid.NewGuid().ToString("N"));
        Assert.NotEqual(a,b);
        Assert.NotEqual(RestoreRequest.Signal,a);
        Assert.StartsWith(@"Local\",a);
    }

    [Theory]
    [InlineData(true,false)]
    [InlineData(false,true)]
    [InlineData(true,true)]
    public void UnexpectedZeroExitNeverSilentlyDropsHeldRecoveryDuties(bool trays,bool icons)
    {
        var ledger=new RecoveryLedger();
        Assert.False(ledger.RequiresFallback(false,false));
        var held=ledger.Prepare(new(trays,false,icons,false,0,0));
        Assert.True(ledger.Confirm(held));
        Assert.True(ledger.RequiresFallback(false,true));
        Assert.True(ledger.RequiresFallback(false,false));
        Assert.True(ledger.RequiresFallback(true,false));
        Assert.False(ledger.RequiresFallback(true,true));
        var release=ledger.Prepare(default);
        Assert.True(ledger.RequiresFallback(false,true));
        Assert.True(ledger.Confirm(release));
        Assert.False(ledger.RequiresFallback(false,true));
    }
}
