using Xunit;

namespace ChengShell.Core.Tests;

public class FocusSessionTests
{
    [Theory]
    [InlineData(15)]
    [InlineData(25)]
    [InlineData(45)]
    public void PauseResumeAndExpireExactlyOnce(int minutes)
    {
        var session=new FocusSession();
        Assert.True(session.Change("select",minutes,0));
        Assert.True(session.Change("start",0,100));
        Assert.False(session.Change("start",0,222));
        Assert.True(session.Change("pause",0,850));
        Assert.Equal(new FocusState(FocusPhase.Paused,minutes,minutes*60000-750),session.Read(5000));
        Assert.False(session.Expire(5000));
        Assert.True(session.Change("start",0,5000));
        long deadline=5000+minutes*60000-750;
        Assert.False(session.Expire(deadline-1));
        Assert.True(session.Expire(deadline));
        Assert.False(session.Expire(deadline+1));
        Assert.Equal(new FocusState(FocusPhase.Finished,minutes,0),session.Read(deadline+1));
        Assert.True(session.Change("start",0,deadline+2));
        Assert.Equal(minutes*60000,session.Read(deadline+2).RemainingMs);
    }

    [Fact] public void DelayedPresetCannotResetRunningSession()
    {
        var session=new FocusSession();
        session.Change("start",0,0);
        Assert.False(session.Change("select",15,90));
        Assert.Equal(new FocusState(FocusPhase.Running,25,1499900),session.Read(100));
    }

    [Fact] public void InvalidPresetAndStaleActionsDoNotExtendSession()
    {
        var session=new FocusSession();
        Assert.False(session.Change("pause",0,12));
        session.Change("start",0,100);
        Assert.False(session.Change("select",int.MaxValue,140));
        Assert.False(session.Change("other",25,200));
        Assert.Equal(1499900,session.Read(200).RemainingMs);
        Assert.True(session.Change("reset",0,205));
        Assert.Equal(new FocusState(FocusPhase.Ready,25,1500000),session.Read(300));
    }

    [Fact] public void UrgencyAndDeadlineDoNotDependOnDispatcherTick()
    {
        var session=new FocusSession();
        var message=new Notice(Source.Codex,Channel.Session,"完成","");
        session.Change("start",0,0);
        Assert.False(session.AllowsPopup(message,1499999));
        Assert.True(session.AllowsPopup(message with {Priority=2},1499999));
        Assert.True(session.AllowsPopup(message,1500000));
        Assert.True(session.Change("pause",0,1800000));
        Assert.Equal(FocusPhase.Finished,session.Read(1800000).Phase);
    }

    [Fact] public void FocusNeverChangesManualMuteOrDiscardsUnread()
    {
        var inbox=new Inbox();
        inbox.Muted.Add(Source.QQ);
        var session=new FocusSession();
        var notice=new Notice(Source.Weixin,Channel.Toast,"通知","正文");
        session.Change("start",0,0);
        Assert.True(inbox.Push(notice,20));
        Assert.False(session.AllowsPopup(notice,20));
        session.Change("pause",0,30);
        Assert.True(session.AllowsPopup(notice,31));
        Assert.Equal(notice,Assert.Single(inbox.Items));
        Assert.False(inbox.Push(notice with {Source=Source.QQ},40));
    }
}
