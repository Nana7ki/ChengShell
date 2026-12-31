using Xunit;

namespace ChengShell.Core.Tests;

public sealed class WatcherPulseTests
{
    [Fact]
    public void AStalledWatcherCannotLeaveTheOnlyEmergencyHotkeyUnattended()
    {
        var pulse=new WatcherPulse(0);
        for(int tick=0;tick<WatcherPulse.DeadlineMs;tick+=50)
            Assert.False(pulse.Missing(tick,false));
        Assert.True(pulse.Missing(WatcherPulse.DeadlineMs,false));
        Assert.False(pulse.Missing(WatcherPulse.DeadlineMs+50,true));
    }

    [Fact]
    public void EmergencyUsesExistingEvidenceOfAMissingPump()
    {
        var pulse=new WatcherPulse(0);
        Assert.False(pulse.Missing(0,true));
        Assert.False(pulse.Missing(WatcherPulse.IntervalMs,false,true));
        Assert.False(pulse.Missing(2*WatcherPulse.IntervalMs,false));
        Assert.True(pulse.Missing(2*WatcherPulse.IntervalMs,false,true));
        Assert.False(pulse.Missing(2*WatcherPulse.IntervalMs,true,true));
    }

    [Fact]
    public void ASharedPauseIsNotEvidenceThatOneProcessDied()
    {
        var pulse=new WatcherPulse(10);
        Assert.False(pulse.Missing(100,true));
        Assert.False(pulse.Missing(500,false));
        Assert.False(pulse.Missing(9000,false));
        Assert.False(pulse.Missing(9100,true));
        Assert.False(pulse.Missing(9200,false));
    }

    [Fact]
    public void PulsesArePrivateToTheLiveHandshake()
    {
        Assert.NotEqual(WatchdogFrame.PulseSignal("first"),WatchdogFrame.PulseSignal("other"));
        Assert.NotEqual(WatchdogFrame.ExitSignal("first"),WatchdogFrame.PulseSignal("first"));
    }
}
