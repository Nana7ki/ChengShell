using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;

namespace ChengShell.Native;

// A session-private page file mapping. No files, titles, paths, or screen
// contents. The owner is the only writer and the guard reads only after exit.
public sealed class PlacementJournal : IDisposable
{
    const int Capacity=512, Stride=128;
    const long Bytes=Capacity*Stride;
    readonly MemoryMappedFile file;
    readonly MemoryMappedViewAccessor view;
    readonly Dictionary<long,int> offsets=[];
    readonly Stack<int> free=new();
    int next;

    [StructLayout(LayoutKind.Sequential)]
    internal struct Entry
    {
        public long Started;
        public int Pid;
        public uint Thread,Class,Dpi;
        public int Flags,Show,Zoomed,MinX,MinY,MaxX,MaxY,X,Y;
        public Rect Normal;
        public WindowPlacementSnapshot Snapshot=>new(Flags,Show,MinX,MinY,MaxX,MaxY,Normal,Zoomed!=0,X,Y);
        public bool SameOwner(int pid,uint thread,long started,uint atom,uint dpi)=>
            Pid>0 && Pid==pid && Started!=0 && Started==started && Thread!=0 && Thread==thread &&
            Class!=0 && Class==atom && Dpi!=0 && Dpi==dpi;
    }

    static string Name(string session)=>@"Local\"+session+".positions.v1";
    PlacementJournal(MemoryMappedFile map,MemoryMappedFileAccess access)
    {
        file=map;
        try { view=file.CreateViewAccessor(0,Bytes,access); }
        catch { file.Dispose(); throw; }
    }

    public static PlacementJournal Create(string session)=>
        new(MemoryMappedFile.CreateNew(Name(session),Bytes),MemoryMappedFileAccess.ReadWrite);

    public static PlacementJournal? Open(string session)
    {
        try
        {
            return new(MemoryMappedFile.OpenExisting(Name(session),MemoryMappedFileRights.Read),
                MemoryMappedFileAccess.Read);
        }
        catch(FileNotFoundException) { return null; } // Pre-journal owner.
    }

    [DllImport("user32")] static extern uint GetWindowThreadProcessId(nint h,out int pid);
    [DllImport("user32",EntryPoint="GetClassLongW")] static extern uint ClassValue(nint h,int index);
    [DllImport("user32")] static extern uint GetDpiForWindow(nint h);
    [DllImport("user32")] static extern bool GetWindowRect(nint h,out Rect r);
    [DllImport("user32")] static extern bool IsWindowEnabled(nint h);
    [DllImport("user32")] static extern nint GetWindow(nint h,int relation);
    [DllImport("user32")] static extern int GetWindowLongW(nint h,int index);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(nint h,int key,out Rect r,int size);
    [DllImport("kernel32")] static extern nint OpenProcess(uint access,bool inherit,int pid);
    [DllImport("kernel32")] static extern bool CloseHandle(nint handle);
    [DllImport("kernel32")] static extern bool GetProcessTimes(nint h,out long start,out long exit,out long k,out long u);

    static long Started(int pid)
    {
        nint process=OpenProcess(0x1000,false,pid);
        if(process==0) return 0;
        try { return GetProcessTimes(process,out long started,out _,out _,out _)?started:0; }
        finally { CloseHandle(process); }
    }

    public void Remember(nint hwnd,WindowPlacementSnapshot saved)
    {
        uint thread=GetWindowThreadProcessId(hwnd,out int pid);
        long start=Started(pid);
        if(thread==0 || start==0 || !Taskbar.IsWindowVisible(hwnd)) return;
        Store(hwnd,new Entry {
            Started=start,Pid=pid,Thread=thread,Class=ClassValue(hwnd,-32),Dpi=GetDpiForWindow(hwnd),
            Flags=saved.Flags,Show=saved.ShowCmd,Zoomed=saved.WasZoomed?1:0,Normal=saved.NormalRect,
            MinX=saved.MinX,MinY=saved.MinY,MaxX=saved.MaxX,MaxY=saved.MaxY,
            X=saved.WorkspaceX,Y=saved.WorkspaceY
        });
    }

    internal void Store(long id,Entry record)
    {
        if(id==0 || offsets.ContainsKey(id)) return;
        if(!free.TryPop(out int offset))
        {
            if(next>=Bytes) return;
            offset=next;
            next+=Stride;
        }
        // Commit the handle last. Termination mid-write leaves an empty slot.
        view.Write(offset+8,ref record);
        Thread.MemoryBarrier();
        view.Write(offset,id);
        offsets.Add(id,offset);
    }

    public void Forget(long id)
    {
        if(!offsets.Remove(id,out int offset)) return;
        view.Write(offset,0L);
        free.Push(offset);
    }

    public void Clear()
    {
        foreach(int offset in offsets.Values) view.Write(offset,0L);
        offsets.Clear();
        free.Clear();
        next=0;
    }

    internal IEnumerable<(long Id,Entry Record)> Entries()
    {
        for(int offset=0;offset<Bytes;offset+=Stride)
        {
            long id=view.ReadInt64(offset);
            if(id==0) continue;
            view.Read(offset+8,out Entry record);
            yield return (id,record);
        }
    }

    internal static bool IsStageFrame(Rect r,Taskbar.Rect area)
    {
        // A stage pane reaches one horizontal and one vertical edge. Never
        // move a detached user window just because it existed at startup.
        return r.Left>=area.Left-1 && r.Right<=area.Right+1 &&
            r.Top>=area.Top-1 && r.Bottom<=area.Bottom+1 &&
            (Math.Abs(r.Left-area.Left)<=1 || Math.Abs(r.Right-area.Right)<=1) &&
            (Math.Abs(r.Top-area.Top)<=1 || Math.Abs(r.Bottom-area.Bottom)<=1);
    }

    internal int Recover(Taskbar.Rect area)
    {
        int posted=0;
        foreach(var (id,record) in Entries())
        {
            var h=(nint)id;
            if(!Taskbar.IsWindowVisible(h) || !IsWindowEnabled(h) || GetWindow(h,4)!=0 ||
                (GetWindowLongW(h,-16)&0x40040000)!=0x40000 ||
                (GetWindowLongW(h,-20)&0x08000088)!=0 || Taskbar.ClassName(h)=="#32770") continue;
            uint thread=GetWindowThreadProcessId(h,out int pid);
            if(!record.SameOwner(pid,thread,Started(pid),ClassValue(h,-32),GetDpiForWindow(h))) continue;
            if(!WindowPlacements.IsIconic(h))
            {
                if(DwmGetWindowAttribute(h,9,out var frame,16)!=0 || !IsStageFrame(frame,area))
                    if(!GetWindowRect(h,out frame) || !IsStageFrame(frame,area)) continue;
            }
            // Never activate a minimized application on emergency exit.
            if(WindowPlacements.RestorePlacement(h,record.Snapshot,keepMinimized:true)) posted++;
        }
        return posted;
    }

    public void Dispose()
    {
        view.Dispose();
        file.Dispose();
    }
}
