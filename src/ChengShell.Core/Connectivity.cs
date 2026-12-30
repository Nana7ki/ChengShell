namespace ChengShell.Core;

public enum WirelessKind { WiFi, Bluetooth }
public enum PowerState { Unknown, Missing, Off, On, Restricted, Mixed }
public enum AccessDecision { Allowed, Denied, Failed }
public record PairedDevice(string Name,bool? Connected);
public record Connections(string? Ssid,bool Wireless,bool Ethernet)
{
    public bool Available {get;init;}=true;
}
public record WirelessPanel(PowerState WiFi,PowerState Bluetooth,Connections Network,PairedDevice[]? Devices);
public record RadioResult(PowerState State,string? Error);
public interface IRadioAccess
{
    Task<PowerState> Read(WirelessKind kind);
    Task<AccessDecision> Request();
    Task<AccessDecision> Write(WirelessKind kind,bool enabled);
}

public sealed class RadioSwitch(IRadioAccess access)
{
    readonly SemaphoreSlim gate=new(1,1);
    public static PowerState Aggregate(IEnumerable<PowerState> values)
    {
        var distinct=values.Distinct().ToArray();
        if(distinct.Length==0)return PowerState.Missing;
        if(distinct.Contains(PowerState.Restricted))return PowerState.Restricted;
        if(distinct.Contains(PowerState.Unknown))return PowerState.Unknown;
        return distinct.Length==1?distinct[0]:PowerState.Mixed;
    }
    public async Task<RadioResult> Set(WirelessKind kind,bool enabled)
    {
        if(!Enum.IsDefined(kind))throw new ArgumentOutOfRangeException(nameof(kind));
        if(!await gate.WaitAsync(0))return new(PowerState.Unknown,"正在切换，请稍候");
        try
        {
            var target=enabled?PowerState.On:PowerState.Off;
            var state=await access.Read(kind);
            if(state==target)return new(state,null);
            if(state is not (PowerState.On or PowerState.Off or PowerState.Mixed))
                return new(state,"设备不可用，请在 Windows 设置中查看");
            var decision=await access.Request();
            if(decision==AccessDecision.Allowed) decision=await access.Write(kind,enabled);
            // The request result isn't proof that the physical radio changed.
            for(int i=0;i<5;i++)
            {
                state=await access.Read(kind);
                if(decision!=AccessDecision.Allowed)return new(state,decision==AccessDecision.Denied?
                    "Windows 未允许切换，请打开系统设置":"切换失败，请检查设备");
                if(state==target)return new(state,null);
                if(i<4)await Task.Delay(150);
            }
            return new(state,"尚未确认切换，请刷新状态");
        }
        catch(UnauthorizedAccessException){return new(PowerState.Restricted,"没有切换权限，请打开系统设置");}
        catch(Exception){return new(PowerState.Unknown,"暂时无法切换，请打开系统设置");}
        finally {gate.Release();}
    }
}
