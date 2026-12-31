using ChengShell.Core;
using Xunit;

namespace ChengShell.Core.Tests;

public class DesktopReturnTests
{
    readonly StageKey old=new(43,1),main=new(44,2),second=new(45,3);

    [Fact]
    public void ACancelledCaptureDoesNotResurrectAWindowUnderTheDesktop()
    {
        var gate=new DesktopReturn();
        Assert.Equal(DesktopState.Desktop,gate.Observe(0,true,[old],null));
        Assert.Equal(DesktopState.Desktop,gate.Observe(100,false,[old],null));
        Assert.Equal(DesktopState.BehindDesktop,gate.Observe(500,false,[old],old));
        Assert.Equal(DesktopState.BehindDesktop,gate.Observe(5000,false,[old],old));
        Assert.Equal(DesktopState.Active,gate.Observe(6000,false,[old],old,deliberate:true));
    }

    [Fact]
    public void AShowDesktopRoundTripWaitsForTheLastRestoredMember()
    {
        var gate=new DesktopReturn();
        Assert.Equal(DesktopState.Active,gate.Observe(10,false,[main,second],main));
        Assert.Equal(DesktopState.Desktop,gate.Observe(30,true,[old,second],null));
        Assert.Equal(DesktopState.Desktop,gate.Observe(50,true,[old],null));
        Assert.Equal(DesktopState.Restoring,gate.Observe(90,false,[old,main],main));
        Assert.Equal(DesktopState.Restoring,gate.Observe(210,false,[old,main,second],second));
        Assert.Equal(DesktopState.Restoring,gate.Observe(255,false,[old,main,second],main));
        Assert.Equal(DesktopState.Restoring,gate.Observe(350,false,[old,main,second],main));
        Assert.Equal(DesktopState.Active,gate.Observe(415,false,[old,main,second],main));
    }

    [Fact]
    public void TheSameHandleWithANewIdentityDoesNotStayBehindTheDesktop()
    {
        var gate=new DesktopReturn();
        Assert.Equal(DesktopState.Desktop,gate.Observe(1,true,[old],null));
        var fresh=new StageKey(old.Id,2);
        Assert.Equal(DesktopState.Restoring,gate.Observe(11,false,[fresh],fresh));
        Assert.Equal(DesktopState.Active,gate.Observe(180,false,[fresh],fresh));
    }

    [Fact]
    public void FirstInputSampleSurvivesAFlurryOfWindowsAndAnEmptyForeground()
    {
        var gate=new DesktopReturn();
        var group=new StageGroup(main,second);
        gate.Observe(0,true,[],null);
        Assert.Equal(DesktopState.Restoring,gate.Observe(10,false,[main],main,input:100));
        Assert.Equal(DesktopState.Desktop,gate.Observe(50,false,[main,second],null,input:101));
        Assert.Equal(DesktopState.Restoring,gate.Observe(105,false,[main,second,old],old,input:102));
        Assert.Equal(DesktopState.Active,gate.Observe(280,false,[main,second,old],old,input:102));
        Assert.False(group.CanReturnTo(second,true,gate.ReconcileInput,102));
        Assert.True(group.SuggestReturn(second,old));
    }

    [Fact]
    public void AClickOrMissingFirstSampleNeverAuthorizesFocusCorrection()
    {
        var gate=new DesktopReturn();
        gate.Observe(0,true,[],null);
        Assert.Equal(DesktopState.Active,gate.Observe(40,false,[main,second,old],old,deliberate:true,input:110));
        Assert.Null(gate.ReconcileInput);
        gate.Observe(60,true,[],null);
        gate.Observe(90,false,[main],null,input:null);
        gate.Observe(130,false,[main,second,old],old,input:125);
        Assert.Equal(DesktopState.Active,gate.Observe(340,false,[main,second,old],old,input:125));
        Assert.Null(gate.ReconcileInput);
    }

    [Fact]
    public void SameInputAcrossChangingFocusAllowsRecoveryExactlyOnce()
    {
        var gate=new DesktopReturn();
        gate.Observe(0,true,[old],null,input:30);
        gate.Observe(20,false,[old],old,input:50);
        gate.Observe(100,false,[main,old],main,input:60);
        gate.Observe(120,false,[main,second,old],old,input:60);
        Assert.Equal(DesktopState.Active,gate.Observe(285,false,[main,second,old],old,input:60));
        Assert.Equal(60u,gate.ReconcileInput);
        gate.Observe(300,false,[main,second,old],old,input:60);
        Assert.Null(gate.ReconcileInput);
    }

    [Fact]
    public void AnotherShowDesktopCancelsAnUnsettledReturn()
    {
        var gate=new DesktopReturn();
        Assert.Equal(DesktopState.Desktop,gate.Observe(0,true,[],null));
        Assert.Equal(DesktopState.Restoring,gate.Observe(10,false,[main],main));
        Assert.Equal(DesktopState.Desktop,gate.Observe(30,true,[],null));
        Assert.Equal(DesktopState.Restoring,gate.Observe(250,false,[main],main));
        gate.Reset();
        Assert.Equal(DesktopState.Active,gate.Observe(254,false,[main],main));
    }
}
