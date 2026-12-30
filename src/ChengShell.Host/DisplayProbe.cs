using System.Runtime.InteropServices;

namespace ChengShell.Host;

// Check-only reference: DwmFlush can keep pacing a desktop even if the
// adapter no longer blocks on vertical blank. Never use these values in place
// of rAF measurements or on the UI dispatcher.
static class DisplayProbe
{
    [DllImport("dxgi",ExactSpelling=true)]
    static extern int CreateDXGIFactory1(in Guid iid,out Factory factory);

    [ComImport,Guid("770AAE78-F26F-4DBA-A829-253C83D1B387"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface Factory
    {
        void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
        [PreserveSig] int EnumAdapters(uint index,out Adapter adapter);
    }
    [ComImport,Guid("2411E7E1-12AC-4CCF-BD14-9798E8534DC0"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface Adapter
    {
        void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
        [PreserveSig] int EnumOutputs(uint index,out Output output);
        [PreserveSig] int GetDesc(out AdapterDescription desc);
    }
    [ComImport,Guid("AE02EEDB-C735-4690-8D52-5A8DC20213AA"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface Output
    {
        void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
        [PreserveSig] int GetDesc(out Description desc);
        void GetDisplayModeList(); void FindClosestMatchingMode();
        [PreserveSig] int WaitForVBlank();
    }
    // x64 DXGI_ADAPTER_DESC: WCHAR[128], four UINTs, three SIZE_Ts, LUID.
    [StructLayout(LayoutKind.Explicit,Size=304)]
    struct AdapterDescription
    {
        [FieldOffset(296)] public ulong Luid;
    }
    [DllImport("user32")] static extern nint MonitorFromWindow(nint window,uint flags);
    // DXGI_OUTPUT_DESC starts with WCHAR DeviceName[32].
    [StructLayout(LayoutKind.Explicit,Size=96)]
    struct Description
    {
        [FieldOffset(64)] public int Left;
        [FieldOffset(68)] public int Top;
        [FieldOffset(80)] public int Attached;
        [FieldOffset(88)] public nint Monitor;
    }

    public static async Task<string> Read(nint window)
    {
        try { return await Task.Run(()=>Measure(MonitorFromWindow(window,2))).WaitAsync(TimeSpan.FromSeconds(2)); }
        catch(TimeoutException) {return "dxgi=timeout";}
        catch(Exception e) {return $"dxgi=0x{e.HResult:X}";}
    }

    static string Measure(nint monitor)
    {
        Marshal.ThrowExceptionForHR(CreateDXGIFactory1(typeof(Factory).GUID,out var factory));
        try
        {
            for(uint a=0;factory.EnumAdapters(a,out var adapter)==0;a++)
            {
                try
                {
                    for(uint i=0;adapter.EnumOutputs(i,out var output)==0;i++)
                    {
                        try
                        {
                            if(output.GetDesc(out var d)!=0 || d.Attached==0 || d.Monitor!=monitor) continue;
                            Marshal.ThrowExceptionForHR(adapter.GetDesc(out var info));
                            int early=0;
                            var clock=Stopwatch.StartNew();
                            for(int n=0;n<16;n++)
                            {
                                long start=Stopwatch.GetTimestamp();
                                int hr=output.WaitForVBlank();
                                if(hr!=0) return $"dxgi=0x{hr:X}";
                                if(Stopwatch.GetElapsedTime(start).TotalMilliseconds<1) early++;
                            }
                            return $"dxgiWaitMs={clock.Elapsed.TotalMilliseconds/16:F2} under1ms={early}/16 adapterLuid={info.Luid:X16} output={i} monitor=0x{monitor:X} origin={d.Left},{d.Top}";
                        }
                        finally { Marshal.ReleaseComObject(output); }
                    }
                }
                finally { Marshal.ReleaseComObject(adapter); }
            }
            return "dxgi=noMatchingOutput";
        }
        finally { Marshal.ReleaseComObject(factory); }
    }
}
