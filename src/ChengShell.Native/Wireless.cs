using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;
using Windows.Networking.Connectivity;

namespace ChengShell.Native;

public sealed class Wireless : IRadioAccess
{
    const string Connected="System.Devices.Aep.IsConnected",Container="System.Devices.ContainerId";
    static readonly TimeSpan timeout=TimeSpan.FromSeconds(5);
    static RadioKind NativeKind(WirelessKind kind)=>kind switch
    {
        WirelessKind.WiFi=>RadioKind.WiFi,
        WirelessKind.Bluetooth=>RadioKind.Bluetooth,
        _=>throw new ArgumentOutOfRangeException(nameof(kind))
    };
    static PowerState State(IEnumerable<Radio> devices,WirelessKind kind)=>
        RadioSwitch.Aggregate(devices.Where(r=>r.Kind==NativeKind(kind)).Select(r=>r.State switch
        {
            RadioState.On=>PowerState.On, RadioState.Off=>PowerState.Off,
            RadioState.Disabled=>PowerState.Restricted, _=>PowerState.Unknown
        }));
    static AccessDecision Decision(RadioAccessStatus status)=>status switch
    {
        RadioAccessStatus.Allowed=>AccessDecision.Allowed,
        RadioAccessStatus.DeniedBySystem or RadioAccessStatus.DeniedByUser=>AccessDecision.Denied,
        _=>AccessDecision.Failed
    };
    static Task<IReadOnlyList<Radio>> Radios()=>Radio.GetRadiosAsync().AsTask().WaitAsync(timeout);
    public async Task<PowerState> Read(WirelessKind kind)=>State(await Radios(),kind);

    // Only the explicit control-center action calls these methods. The access
    // request runs on the WPF dispatcher so Windows can present consent.
    public async Task<AccessDecision> Request()=>Decision(await Radio.RequestAccessAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30)));
    public async Task<AccessDecision> Write(WirelessKind kind,bool enabled)
    {
        var devices=(await Radios()).Where(r=>r.Kind==NativeKind(kind)).ToArray();
        if(devices.Length==0)return AccessDecision.Failed;
        var requested=enabled?RadioState.On:RadioState.Off;
        foreach(var radio in devices)
        {
            if(radio.State==requested)continue;
            var result=Decision(await radio.SetStateAsync(requested).AsTask().WaitAsync(timeout));
            if(result!=AccessDecision.Allowed)return result;
        }
        return AccessDecision.Allowed;
    }

    public static Connections Network(bool readSsid)
    {
        bool wifi=false,ethernet=false;
        string? ssid=null;
        try
        {
            foreach(var profile in NetworkInformation.GetConnectionProfiles())
            {
                if(profile.GetNetworkConnectivityLevel()==NetworkConnectivityLevel.None)continue;
                if(profile.NetworkAdapter?.IanaInterfaceType==6)ethernet=true;
                if(!profile.IsWlanConnectionProfile)continue;
                wifi=true;
                if(!readSsid)continue;
                try {ssid??=profile.WlanConnectionProfileDetails?.GetConnectedSsid();}
                catch(Exception) { /* Location access can hide the SSID. */ }
            }
        }
        catch(Exception)
        {
            return new(null,false,false){Available=false};
        }
        return new(ssid,wifi,ethernet);
    }

    static async Task<PairedDevice[]?> Paired()
    {
        try
        {
            var classic=BluetoothDevice.GetDeviceSelectorFromPairingState(true);
            var le=BluetoothLEDevice.GetDeviceSelectorFromPairingState(true);
            var groups=await Task.WhenAll(new[]{classic,le}.Select(selector=>
                DeviceInformation.FindAllAsync(selector,new[]{Connected,Container},DeviceInformationKind.AssociationEndpoint)
                    .AsTask().WaitAsync(timeout)));
            return groups.SelectMany(x=>x).Where(d=>!string.IsNullOrWhiteSpace(d.Name))
                .GroupBy(d=>d.Properties.TryGetValue(Container,out var id) && id is Guid key && key!=Guid.Empty?key.ToString():d.Id)
                .Select(g=>g.Select(d=>new PairedDevice(d.Name.Trim(),
                    d.Properties.TryGetValue(Connected,out var state)?state as bool? : null)).MaxBy(x=>x.Connected)!)
                .OrderByDescending(d=>d.Connected).ThenBy(d=>d.Name).ToArray();
        }
        catch(Exception) {return null;}
    }
    public async Task<WirelessPanel> Snapshot(bool readSsid=true)
    {
        var network=Network(readSsid);
        PowerState wifi,bluetooth;
        try
        {
            var devices=await Radios();
            wifi=State(devices,WirelessKind.WiFi);
            bluetooth=State(devices,WirelessKind.Bluetooth);
        }
        catch(UnauthorizedAccessException) {wifi=bluetooth=PowerState.Restricted;}
        catch(Exception) {wifi=bluetooth=PowerState.Unknown;}
        var paired=bluetooth==PowerState.Missing?[]:await Paired();
        return new(wifi,bluetooth,network,paired);
    }
}
