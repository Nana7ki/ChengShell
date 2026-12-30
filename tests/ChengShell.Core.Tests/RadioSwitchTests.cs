using ChengShell.Native;
using Xunit;
using Xunit.Abstractions;

namespace ChengShell.Core.Tests;

public class RadioSwitchTests(ITestOutputHelper log)
{
    sealed class Fake(PowerState initial) : IRadioAccess
    {
        public PowerState State=initial;
        public AccessDecision Grant=AccessDecision.Allowed,WriteResult=AccessDecision.Allowed;
        public int Requests,Reads;
        public List<(WirelessKind,bool)> Writes=[];
        public bool Ignore,Fail;
        public TaskCompletionSource<AccessDecision>? Pause;
        public Task<PowerState> Read(WirelessKind kind){Reads++;return Task.FromResult(State);}
        public Task<AccessDecision> Request(){Requests++;return Pause?.Task??Task.FromResult(Grant);}
        public Task<AccessDecision> Write(WirelessKind kind,bool enabled)
        {
            Writes.Add((kind,enabled));
            if(Fail)throw new UnauthorizedAccessException();
            if(!Ignore && WriteResult==AccessDecision.Allowed) State=enabled?PowerState.On:PowerState.Off;
            return Task.FromResult(WriteResult);
        }
    }

    [Theory]
    [InlineData(WirelessKind.WiFi,true)]
    [InlineData(WirelessKind.WiFi,false)]
    [InlineData(WirelessKind.Bluetooth,true)]
    [InlineData(WirelessKind.Bluetooth,false)]
    public async Task ToggleRequiresGrantAndReadback(WirelessKind kind,bool on)
    {
        var fake=new Fake(on?PowerState.Off:PowerState.On);
        var result=await new RadioSwitch(fake).Set(kind,on);
        Assert.Null(result.Error);
        Assert.Equal(on?PowerState.On:PowerState.Off,result.State);
        Assert.Equal(1,fake.Requests);
        Assert.Equal(2,fake.Reads);
        Assert.Equal((kind,on),Assert.Single(fake.Writes));
    }

    [Theory]
    [InlineData(PowerState.Missing)]
    [InlineData(PowerState.Restricted)]
    [InlineData(PowerState.Unknown)]
    [InlineData(PowerState.On)]
    public async Task UnavailableOrAlreadyOnSkipsAccess(PowerState power)
    {
        var fake=new Fake(power);
        var result=await new RadioSwitch(fake).Set(WirelessKind.WiFi,true);
        Assert.Equal(power==PowerState.On,result.Error==null);
        Assert.Equal(0,fake.Requests);
        Assert.Empty(fake.Writes);
    }
    [Fact]
    public async Task DeniedFailedAndStaleReadbackAreNeverReportedAsSuccess()
    {
        var denied=new Fake(PowerState.On){Grant=AccessDecision.Denied};
        foreach(var fake in new[]{denied,new Fake(PowerState.On){Fail=true},new Fake(PowerState.On){Ignore=true},
            new Fake(PowerState.On){WriteResult=AccessDecision.Failed}})
        {
            var result=await new RadioSwitch(fake).Set(WirelessKind.Bluetooth,false);
            Assert.NotNull(result.Error);
            Assert.NotEqual(PowerState.Off,result.State);
        }
        Assert.Empty(denied.Writes);
    }
    [Fact]
    public async Task ConcurrentRequestsCannotToggleTwice()
    {
        var fake=new Fake(PowerState.Off){Pause=new()};
        var service=new RadioSwitch(fake);
        var pending=service.Set(WirelessKind.WiFi,true);
        Assert.NotNull((await service.Set(WirelessKind.WiFi,true)).Error);
        fake.Pause.SetResult(AccessDecision.Allowed);
        Assert.Null((await pending).Error);
        Assert.Single(fake.Writes);
    }

    [Fact]
    public void MultipleAdaptersDoNotHideDisabledOrMixedStates()
    {
        Assert.Equal(PowerState.Missing,RadioSwitch.Aggregate([]));
        Assert.Equal(PowerState.On,RadioSwitch.Aggregate([PowerState.On,PowerState.On]));
        Assert.Equal(PowerState.Mixed,RadioSwitch.Aggregate([PowerState.On,PowerState.Off]));
        Assert.Equal(PowerState.Restricted,RadioSwitch.Aggregate([PowerState.On,PowerState.Restricted]));
    }

    [Fact]
    public void WireFormatMatchesThePanel()
    {
        var state=new WirelessPanel(PowerState.On,PowerState.Restricted,new("例子",true,false),[new("手柄",null)]);
        var json=System.Text.Json.JsonSerializer.SerializeToElement(state,Store.Json);
        Assert.Equal("On",json.GetProperty("wiFi").GetString());
        Assert.Equal("Restricted",json.GetProperty("bluetooth").GetString());
        Assert.Equal("例子",json.GetProperty("network").GetProperty("ssid").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null,json.GetProperty("devices")[0].GetProperty("connected").ValueKind);
    }

    [Fact]
    public async Task ReadOnlyDeviceStatus()
    {
        // Neither access requests nor power writes are used for this probe.
        var state=await Task.Run(()=>new Wireless().Snapshot(readSsid:false));
        log.WriteLine($"WiFi={state.WiFi} Bluetooth={state.Bluetooth} wlan={state.Network.Wireless} ethernet={state.Network.Ethernet} paired={state.Devices?.Length} connected={state.Devices?.Count(d=>d.Connected==true)}");
        Assert.True(Enum.IsDefined(state.WiFi) && Enum.IsDefined(state.Bluetooth));
        Assert.All(state.Devices??[],d=>Assert.False(string.IsNullOrWhiteSpace(d.Name)));
    }
}
