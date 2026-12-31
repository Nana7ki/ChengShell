namespace ChengShell.Core;

// Shared by the stage layout and the standalone watchdog. A full four-sided
// stage footprint is distinct from a native AppBar reservation on any edge.
public static class StageInsets
{
    public const int OuterMarginDip=8, TopMarginDip=42, InnerPadDip=10, GapDip=10;
    public const int MinRailDip=176, MaxRailDip=272;
}

public enum LineState { Starting, Healthy, OwnerExit, HeartbeatLost, RestoreRequested, Disconnected }
public sealed class Recovery(long now)
{
    public const int DeadlineMs = 650;
    long last = now;
    public LineState State { get; private set; } = LineState.Starting;
    public bool Tripped => State is not (LineState.Starting or LineState.Healthy);

    public LineState Step(long tick, bool alive, bool beat = false, bool emergency = false, bool connected = true)
    {
        if (Tripped) return State;
        if (emergency) State = LineState.RestoreRequested;
        else if (!alive) State = LineState.OwnerExit;
        else if (!connected) State = LineState.Disconnected;
        else if (tick-last >= DeadlineMs) State = LineState.HeartbeatLost;
        else if (beat) { last=tick; State=LineState.Healthy; }
        return State;
    }
}

// Independent of the watcher heartbeat. A script can still request recovery
// from the owner when the watcher itself has stopped dispatching messages.
// A frozen watcher also owns the hotkey. The UI owner needs independent
// evidence that its message pump still runs, even when no command changed.
public sealed class WatcherPulse(long now)
{
    public const int IntervalMs=90, DeadlineMs=550;
    long last=now, previous=now;

    public bool Missing(long tick,bool received,bool restoreRequested=false)
    {
        // Do not turn a pause of both processes (sleep, suspend, debugging)
        // into evidence against just one of them.
        if(received || tick-previous>=DeadlineMs || tick<previous) last=tick;
        previous=tick;
        // A user-requested emergency need not wait for a full silent
        // interval once two consecutive pump signals have already been missed.
        return tick-last>=(restoreRequested ? 2*IntervalMs : DeadlineMs);
    }
}

public sealed class RestoreRequest
{
    public const string Signal=@"Local\ChengShell.Restore.v1";
    public const int GraceMs=300;
    long? since;

    public bool IsOverdue(long now,bool requested,bool ownerStopping)
    {
        if(!requested || ownerStopping)
        {
            since=null;
            return false;
        }
        return now-(since??=now)>=GraceMs;
    }
}

// v2 is negotiated before any takeover. A v1 peer only sees its original four bytes.
public readonly record struct WatchdogFrame(long Revision,WatchdogCommand Command)
{
    public const string Prefix="ChengShell.ack2.";
    public static string PulseSignal(string pipeName)=>@"Local\"+pipeName+".pulse";
    public static string ExitSignal(string pipeName)=>@"Local\"+pipeName+".stop";
    public const int Size=16;
    // Explicit duplex buffers let either peer publish while the other is
    // between reads (Explorer enforcement, UI dispatcher or pipe teardown).
    public const int BufferSize=4096;
    public byte[] Encode(bool ack=false)
    {
        if(Revision<=0 || ack && Command.Shutdown) throw new InvalidDataException();
        var bytes=new byte[Size];
        Command.Encode().CopyTo(bytes,0);
        if(ack) bytes[0]=0xAC;
        System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(4),Revision);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(12),Command.StageLeftDip);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(14),Command.StageRightDip);
        return bytes;
    }

    public static int Consume(ReadOnlySpan<byte> data,out WatchdogFrame last,bool ack=false,WatchdogFrame previous=default)
    {
        last=previous;
        int used=0;
        Span<byte> header=stackalloc byte[4];
        while(data.Length>=Size)
        {
            data[..4].CopyTo(header);
            if(header[0]!=(ack?0xAC:WatchdogCommand.Magic)) throw new InvalidDataException("Watchdog header");
            header[0]=WatchdogCommand.Magic;
            long revision=System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(data[4..]);
            ushort left=System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(data[12..]);
            ushort right=System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(data[14..]);
            if(!WatchdogCommand.TryDecode(header,out var cmd) || revision<=0 || ack && cmd.Shutdown)
                throw new InvalidDataException("Watchdog revision");
            cmd=cmd with { StageLeftDip=left, StageRightDip=right };
            if(revision<last.Revision || revision==last.Revision && cmd!=last.Command)
                throw new InvalidDataException("Watchdog revision");
            last=new(revision,cmd);
            used+=Size;
            if(cmd.Shutdown) break;
            data=data[Size..];
        }
        return used;
    }
}

// The UI thread owns this ledger. A write may already affect Explorer, even
// if it fails part-way through. Only the latest verified state can drop a duty.
public sealed class RecoveryLedger
{
    public WatchdogFrame Current {get;private set;}
    public bool Trays {get;private set;}
    public bool Icons {get;private set;}
    // Only a coordinated shutdown can use the watcher's exit code as a
    // release acknowledgement. An unexpected zero exit is still a failure.
    public bool RequiresFallback(bool expectedStop,bool cleanExit)=>
        (Trays || Icons) && (!expectedStop || !cleanExit);
    public WatchdogFrame Prepare(WatchdogCommand desired)
    {
        if(Current.Revision==0 || Current.Command!=desired)
            Current=new(checked(Current.Revision+1),desired);
        Trays|=desired.Replace;
        Icons|=desired.HideDesktopIcons;
        return Current;
    }
    public bool Confirm(WatchdogFrame applied)
    {
        if(applied.Revision<=0 || applied!=Current || applied.Command.Shutdown) return false;
        Trays=applied.Command.Replace;
        Icons=applied.Command.HideDesktopIcons;
        return true;
    }
}

public readonly record struct WatchdogCommand(bool Replace,bool ReserveTopBar,bool HideDesktopIcons,
    bool SuppressNativeToasts,byte DockReserveDip,byte TopReserveDip,bool Shutdown=false,
    ushort StageLeftDip=0,ushort StageRightDip=0)
{
    public const byte Magic=0xA3;
    public byte[] Encode()=>[Magic,(byte)((Replace?1:0)|(ReserveTopBar?2:0)|(HideDesktopIcons?4:0)|
        (SuppressNativeToasts?8:0)|(Shutdown?128:0)),DockReserveDip,TopReserveDip];

    public static WatchdogCommand FromLegacyByte(byte b)=>b switch
    {
        255=>new(false,false,false,false,0,0,true),
        0=>default,
        _=>new(true,true,false,false,(byte)(b-1),40)
    };

    // Once a peer has sent a frame, malformed bytes must never be interpreted
    // as legacy takeover commands. The caller retains the incomplete suffix.
    public static int Consume(ReadOnlySpan<byte> bytes,ref bool framed,out WatchdogCommand latest)
    {
        latest=default;
        int used=0;
        while(used<bytes.Length)
        {
            var tail=bytes[used..];
            if(tail[0]==Magic && tail.Length==1) break;
            // A legacy dock height of 162 also encodes as Magic.
            if(tail[0]==Magic && (tail[1]&0x70)==0)
            {
                if(tail.Length<4) break;
                if(!TryDecode(tail[..4],out latest)) throw new InvalidDataException();
                framed=true;
                used+=4;
            }
            else
            {
                if(framed && tail[0]!=255) throw new InvalidDataException("Invalid watchdog frame");
                latest=FromLegacyByte(tail[0]);
                used++;
            }
            if(latest.Shutdown) break;
        }
        return used;
    }

    public static bool TryDecode(ReadOnlySpan<byte> data,out WatchdogCommand command)
    {
        command=default;
        bool found=false,framed=false;
        while(!data.IsEmpty)
        {
            if(data[0]!=Magic)
            {
                if(data[0]==255 || !framed) command=FromLegacyByte(data[0]);
                data=data[1..];
            }
            else
            {
                if(data.Length<4) break;
                byte flags=data[1];
                if((flags&0x70)!=0)
                {
                    data=data[4..];
                    continue;
                }
                framed=true;
                command=new((flags&1)!=0,(flags&2)!=0,(flags&4)!=0,(flags&8)!=0,
                    data[2],data[3],(flags&128)!=0);
                data=data[4..];
            }
            found=true;
            if(command.Shutdown) break;
        }
        return found;
    }
}
