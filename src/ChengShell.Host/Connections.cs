namespace ChengShell.Host;

sealed partial class Shell
{
    readonly Wireless wireless=new();
    readonly RadioSwitch radioSwitch;
    bool changingRadio;
    int wirelessVersion;

    async Task RefreshWireless(string? error=null)
    {
        if(disposed || changingRadio)return;
        int version=++wirelessVersion;
        try
        {
            var state=await Task.Run(()=>wireless.Snapshot(readSsid:!check));
            // Do not persist personal identifiers to a self-check screenshot.
            if(check)state=state with {Devices=state.Devices?.Select((d,i)=>d with {Name=$"蓝牙设备 {i+1}"}).ToArray()};
            if(disposed || version!=wirelessVersion)return;
            control.Send("wireless",new {state,error});
        }
        catch(Exception e)
        {
            Program.Log(e);
            if(!disposed && version==wirelessVersion)control.Send("wireless",new {error="暂时无法读取，请刷新或打开系统设置"});
        }
    }

    async Task ChangeRadio(JsonElement value)
    {
        if(check || disposed || changingRadio || !control.IsVisible)return;
        var name=value.GetProperty("kind").GetString();
        if(name is not ("WiFi" or "Bluetooth")) return;
        var enabled=value.GetProperty("enabled").GetBoolean();
        var kind=Enum.Parse<WirelessKind>(name);
        ++wirelessVersion;
        changingRadio=true;
        RadioResult result;
        try {result=await radioSwitch.Set(kind,enabled);}
        finally {changingRadio=false;}
        await RefreshWireless(result.Error);
    }
}
