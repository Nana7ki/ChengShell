using System.Runtime.InteropServices;

namespace ChengShell.Host;

internal sealed class Vitals
{
    [StructLayout(LayoutKind.Sequential)]
    struct MemoryStatus
    {
        public uint Size,Load;
        public ulong Total,Available,PageFile,FreePageFile,Virtual,FreeVirtual,Extended;
    }
    [DllImport("kernel32")] static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("kernel32")] static extern bool GetSystemTimes(out long idle,out long kernel,out long user);
    long lastIdle,lastTotal;
    bool sampled;
    public object Read(object network)
    {
        double? cpu=null;
        if(GetSystemTimes(out long idle,out long kernel,out long user))
        {
            var total=kernel+user; // Kernel includes the idle threads.
            if(lastTotal!=0 && total>lastTotal && idle>=lastIdle)
                cpu=Math.Round(Math.Clamp(100d*(1-(idle-lastIdle)/(double)(total-lastTotal)),0,100),1);
            lastIdle=idle;
            lastTotal=total;
        }
        MemoryStatus state=new(){Size=(uint)Marshal.SizeOf<MemoryStatus>()};
        double? memory=GlobalMemoryStatusEx(ref state) && state.Total>0 ?
            Math.Round(100d*(1-state.Available/(double)state.Total),1):null;
        // Share the top bar's NIC counter deltas. Its other fields (input
        // language, power, etc.) never cross the widget boundary.
        var net=JsonSerializer.SerializeToElement(network,Store.Json);
        long? Rate(string key)=>sampled && net.TryGetProperty(key,out var rate) ? rate.GetInt64() : null;
        var value=new {cpu,memory,down=Rate("down"),up=Rate("up")};
        sampled=true;
        return value;
    }
}
