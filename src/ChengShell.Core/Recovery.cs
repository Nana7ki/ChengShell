namespace ChengShell.Core;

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

// v2 is negotiated before any takeover. A v1 peer only sees its original four bytes.
public readonly record struct WatchdogFrame(long Revision,WatchdogCommand Command)
{
    public const string Prefix="ChengShell.ack2.";
    public const int Size=12;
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
            if(!WatchdogCommand.TryDecode(header,out var cmd) || revision<=0 || ack && cmd.Shutdown ||
                revision<last.Revision || revision==last.Revision && cmd!=last.Command)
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
    bool SuppressNativeToasts,byte DockReserveDip,byte TopReserveDip,bool Shutdown=false)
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
