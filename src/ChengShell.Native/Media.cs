using Windows.Media.Control;
using Windows.Storage.Streams;
using NAudio.CoreAudioApi;

namespace ChengShell.Native;

public record Track(string Title,string Artist,string Cover,bool Playing,string? Color);
public sealed class Media(Action<Track> publish) : IDisposable
{
    GlobalSystemMediaTransportControlsSessionManager? manager;
    GlobalSystemMediaTransportControlsSession? session;
    readonly object gate=new();
    bool disposed;
    int generation;
    public async Task Connect()
    {
        var next=await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        lock(gate)
        {
            if(disposed || manager!=null) return;
            manager=next;
            manager.CurrentSessionChanged+=Changed;
        }
        Switch();
    }
    void Changed(GlobalSystemMediaTransportControlsSessionManager sender,CurrentSessionChangedEventArgs args)=>Switch();
    void Switch()
    {
        lock(gate)
        {
            if(disposed) return;
            Unsubscribe();
            session=manager?.GetCurrentSession();
            if(session!=null)
            {
                session.MediaPropertiesChanged+=Metadata;
                session.PlaybackInfoChanged+=Playback;
            }
        }
        Update();
    }
    void Metadata(GlobalSystemMediaTransportControlsSession sender,MediaPropertiesChangedEventArgs e)=>Update();
    void Playback(GlobalSystemMediaTransportControlsSession sender,PlaybackInfoChangedEventArgs e)=>Update();
    async void Update()
    {
        int rev;
        GlobalSystemMediaTransportControlsSession? s;
        lock(gate)
        {
            if(disposed) return;
            rev=++generation;
            s=session;
        }
        if(s==null) { publish(new("","","",false,null)); return; }
        try
        {
            var props=await s.TryGetMediaPropertiesAsync();
            var playing=s.GetPlaybackInfo().PlaybackStatus==GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
            string cover="";
            string? color=null;
            if(props.Thumbnail!=null)
            {
                using var data=await props.Thumbnail.OpenReadAsync();
                if(data.Size is >0 and <12000000)
                {
                    using var reader=new DataReader(data);
                    var count=await reader.LoadAsync((uint)data.Size);
                    var bytes=new byte[count];
                    reader.ReadBytes(bytes);
                    using var stream=new MemoryStream(bytes);
                    (cover,color)=Pictures.Thumbnail(stream,220);
                }
            }
            if(rev==Volatile.Read(ref generation)) publish(new(props.Title,props.Artist,cover,playing,color));
        }
        catch(Exception) { if(rev==Volatile.Read(ref generation)) publish(new("","","",false,null)); }
    }
    public async Task<bool> Control(string cmd)
    {
        var s=session;
        if(s==null) return false;
        return cmd switch { "prev"=>await s.TrySkipPreviousAsync(),"next"=>await s.TrySkipNextAsync(),
            "toggle"=>await s.TryTogglePlayPauseAsync(), _=>false };
    }
    void Unsubscribe()
    {
        if(session==null) return;
        session.MediaPropertiesChanged-=Metadata;
        session.PlaybackInfoChanged-=Playback;
    }
    public void Dispose()
    {
        lock(gate)
        {
            if(disposed) return;
            disposed=true;
            generation++;
            if(manager!=null) manager.CurrentSessionChanged-=Changed;
            Unsubscribe();
            session=null;
            manager=null;
        }
    }
}

public record Output(string Id,string Label);
public record Mixer(Output[] Devices,string Current,int Volume,bool Muted);
public static class Audio
{
    public static Mixer Read()
    {
        using var enumerator=new MMDeviceEnumerator();
        var devices=new List<Output>();
        foreach(var output in enumerator.EnumerateAudioEndPoints(DataFlow.Render,DeviceState.Active))
        {
            using(output) devices.Add(new(output.ID,output.FriendlyName));
        }
        using var d=enumerator.GetDefaultAudioEndpoint(DataFlow.Render,Role.Multimedia);
        return new(devices.ToArray(),d.ID,(int)Math.Round(100*d.AudioEndpointVolume.MasterVolumeLevelScalar),d.AudioEndpointVolume.Mute);
    }
    public static float Peak()
    {
        using var e=new MMDeviceEnumerator();
        using var d=e.GetDefaultAudioEndpoint(DataFlow.Render,Role.Multimedia);
        return d.AudioMeterInformation.MasterPeakValue;
    }
    public static (int Volume,bool Muted) Volume(int? level)
    {
        using var e=new MMDeviceEnumerator();
        using var d=e.GetDefaultAudioEndpoint(DataFlow.Render,Role.Multimedia);
        var v=d.AudioEndpointVolume;
        if(level.HasValue)
        {
            int clamped=Math.Clamp(level.Value,0,100);
            v.MasterVolumeLevelScalar=clamped/100f;
            if(clamped>0 && v.Mute) v.Mute=false;
        }
        else v.Mute=!v.Mute;
        return ((int)Math.Round(100*v.MasterVolumeLevelScalar),v.Mute);
    }
    public static void Select(string id)
    {
        if(!Read().Devices.Any(d=>d.Id==id)) throw new ArgumentException(nameof(id));
        var policy=(IPolicyConfig)new PolicyConfig();
        try { foreach(int role in new[]{0,1,2}) Marshal.ThrowExceptionForHR(policy.Default(id,role)); }
        finally { Marshal.ReleaseComObject(policy); }
        if(Read().Current!=id) throw new InvalidOperationException("音频输出未切换");
    }
    // IPolicyConfig (Vista and later). Only slot 10 is invoked.
    [ComImport,Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")] class PolicyConfig { }
    [ComImport,Guid("F8679F50-850A-41CF-9C72-430F290290C8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig
    {
        void GetMixFormat(); void GetDeviceFormat(); void ResetDeviceFormat(); void SetDeviceFormat();
        void GetProcessingPeriod(); void SetProcessingPeriod(); void GetShareMode(); void SetShareMode();
        void GetPropertyValue(); void SetPropertyValue();
        [PreserveSig] int Default([MarshalAs(UnmanagedType.LPWStr)]string id,int role);
    }
}
