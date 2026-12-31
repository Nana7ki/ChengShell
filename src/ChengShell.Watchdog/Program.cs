using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using ChengShell.Core;
using ChengShell.Native;

internal static class Program
{
    const string Signal=RestoreRequest.Signal;
    [StructLayout(LayoutKind.Sequential)]
    struct Msg { public nint Window; public uint Code; public nuint W; public nint L; public uint Time; public int X,Y; public uint Extra; }
    [DllImport("user32")] static extern bool RegisterHotKey(nint h,int id,uint modifiers,uint key);
    [DllImport("user32")] static extern bool PeekMessage(out Msg msg,nint h,uint min,uint max,uint remove);
    [DllImport("user32")] static extern nint DispatchMessage(ref Msg msg);
    [DllImport("user32")] static extern bool SetProcessDpiAwarenessContext(nint context);
    [DllImport("kernel32")] static extern uint WaitForSingleObject(nint handle,uint timeout);
    static int RequestRestore()
    {
        if(EventWaitHandle.TryOpenExisting(Signal,out var request))
        {
            using(request)
            {
                request.Set();
                // Only the live owner resets this event, after checking the
                // exact original rectangle and the new Explorer handles.
                long deadline=Environment.TickCount64+680;
                while(Environment.TickCount64<deadline)
                {
                    if(!request.WaitOne(0) && Taskbar.NativeDesktopVisible()) return 0;
                    Thread.Sleep(15);
                }
            }
        }
        if(!Taskbar.EmergencyShow()) return 4;
        if(EventWaitHandle.TryOpenExisting(Signal,out var pending))
            using(pending) if(pending.WaitOne(0)) return 4;
        return 0;
    }

    static void StopOwner(Process host,string pipe,bool hung,bool released)
    {
        if(host.HasExited) return;
        // This signal authorizes native window placement. Do not send it
        // merely because the asynchronous release has been queued.
        if(released && EventWaitHandle.TryOpenExisting(WatchdogFrame.ExitSignal(pipe),out var stop))
            using(stop) stop.Set();
        if(host.WaitForExit(hung ? 160 : 450)) return;
        try { host.Kill(); }
        catch(InvalidOperationException) when(host.HasExited) { return; }
        // Kill only requests termination. Explorer can be confirmed now,
        // without waiting for WebView2 and the OS to release every handle.
    }

    static void LogRecovery(string message)
    {
        // Only record unexpected exits, after recovery. No window identifiers.
        try
        {
            string log=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"..","data","diagnostics.log"));
            File.AppendAllText(log,$"{DateTime.Now:O} watchdog {message}\n");
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException) { }
    }

    static int Main(string[] args)
    {
        SetProcessDpiAwarenessContext(-4);
        if(args is ["--restore"])
        {
            try { return RequestRestore(); }
            catch(Exception) { return 4; }
        }
        if(args.Length!=2 || !int.TryParse(args[0],out int pid)) return 1;
        try
        {
            using var host=Process.GetProcessById(pid);
            var handle=host.Handle;
            using var emergency=new EventWaitHandle(false,EventResetMode.ManualReset,Signal,out bool first);
            if(!first || !RegisterHotKey(0,1,0x4003,0x52)) return 2;
            using var pipe=new NamedPipeClientStream(".",args[1],PipeDirection.InOut,PipeOptions.Asynchronous);
            pipe.Connect(4000);
            using var desktop=new Taskbar();
            using var standalone=StandaloneRestore.TryListen();
            byte[] bytes=new byte[128];
            int buffered=0;
            bool framed=false;
            long nextEnforce=0,settleUntil=0;
            WatchdogCommand latest=default;
            bool modern=args[1].StartsWith(WatchdogFrame.Prefix,StringComparison.Ordinal);
            WatchdogFrame current=default;
            long acknowledged=0;
            Task pendingAck=Task.CompletedTask;
            EventWaitHandle.TryOpenExisting(WatchdogFrame.PulseSignal(args[1]),out var peer);
            using var pulse=peer;
            using var positions=modern ? PlacementJournal.Open(args[1]) : null;
            pulse?.Set();
            long nextPulse=Environment.TickCount64+WatcherPulse.IntervalMs;
            pipe.WriteByte(modern?(byte)2:(byte)1);
            var guard=new Recovery(Environment.TickCount64);
            var read=pipe.ReadAsync(bytes.AsMemory()).AsTask();
            bool emergencyExit=false;
            try
            {
                while(!guard.Tripped)
                {
                    if(standalone?.Requested()==true) emergency.Set();
                    bool exit=emergency.WaitOne(0);
                    for(int i=0;i<128 && PeekMessage(out var msg,0,0,0,1);i++)
                    {
                        if(msg.Code==0x312) exit=true;
                        else DispatchMessage(ref msg);
                    }
                    if(exit) emergencyExit=true;
                    var now=Environment.TickCount64;
                    if(now>=nextPulse)
                    {
                        pulse?.Set();
                        nextPulse=now+WatcherPulse.IntervalMs;
                    }
                    bool ready=read.IsCompleted;
                    int n=ready ? read.GetAwaiter().GetResult() : 0;
                    buffered+=n;
                    WatchdogCommand request;
                    int consumed;
                    if(modern)
                    {
                        consumed=WatchdogFrame.Consume(bytes.AsSpan(0,buffered),out var frame,previous:current);
                        current=frame;
                        request=current.Command;
                    }
                    else consumed=WatchdogCommand.Consume(bytes.AsSpan(0,buffered),ref framed,out request);
                    guard.Step(now,WaitForSingleObject(handle,0)==258,consumed>0,exit || request.Shutdown,!ready || n>0);
                    if(guard.Tripped) break;
                    if(consumed>0)
                    {
                        buffered-=consumed;
                        Array.Copy(bytes,consumed,bytes,0,buffered);
                    }
                    if(ready) read=pipe.ReadAsync(bytes.AsMemory(buffered)).AsTask();
                    if(consumed>0)
                    {
                        if(request!=latest)
                        {
                            latest=request;
                            settleUntil=now+650;
                            nextEnforce=now+24;
                        }
                        desktop.Apply(request);
                    }
                    // Recheck promptly after the asynchronous area write and
                    // while Explorer reacts to a new reservation or tray state.
                    if(now>=nextEnforce || desktop.AwaitingArea)
                    {
                        desktop.Enforce();
                        nextEnforce=now+(now<settleUntil?32:150);
                    }
                    if(modern && pendingAck.IsCompleted)
                    {
                        pendingAck.GetAwaiter().GetResult();
                        if(current.Revision>acknowledged && desktop.Applied(current.Command))
                        {
                            pendingAck=pipe.WriteAsync(current.Encode(ack:true).AsMemory()).AsTask();
                            acknowledged=current.Revision;
                        }
                    }
                    Thread.Sleep(12);
                }
            }
            finally
            {
                bool ConfirmVisible()
                {
                    if(!desktop.ConfirmEmergencyRestore(()=>pulse?.Set())) return false;
                    if(emergencyExit)
                    {
                        emergency.Reset();
                        standalone?.Confirm();
                    }
                    return true;
                }
                var stageArea=desktop.ActiveStageArea;
                bool stopOwner=emergencyExit || guard.State==LineState.HeartbeatLost;
                if(stopOwner || (desktop.HoldingDesktop && guard.State!=LineState.RestoreRequested))
                {
                    bool confirmed=false;
                    bool hung=guard.State==LineState.HeartbeatLost;
                    try
                    {
                        desktop.BeginEmergencyRestore();
                        confirmed=ConfirmVisible();
                    }
                    finally
                    {
                        // An unconfirmed release keeps a responsive owner's
                        // independent disconnect fallback armed.
                        if(stopOwner && (confirmed || hung)) StopOwner(host,args[1],hung,confirmed);
                    }
                    if(!confirmed && !hung) throw new IOException("Emergency restore not confirmed");
                    if(stopOwner)
                    {
                        if(!host.HasExited && !host.WaitForExit(2000))
                        {
                            LogRecovery("Owner termination pending after Explorer restore");
                            throw new IOException("Owner did not exit");
                        }
                        if(!ConfirmVisible()) throw new IOException("Desktop regressed during owner exit");
                    }
                }
                else desktop.Restore();
                // A clean exit is a terminal restoration acknowledgement. If a
                // queued visibility change failed, leave the Host fallback armed.
                if(modern)
                {
                    long deadline=Environment.TickCount64+260;
                    while(!desktop.Applied(default))
                    {
                        if(Environment.TickCount64>=deadline) throw new IOException("Restore not confirmed");
                        Thread.Sleep(10);
                    }
                }
                // Explorer is released and verified first. Never compete with
                // a live owner's placement pass or wait for an application.
                int restored=0;
                if(stageArea is {} area && positions!=null && host.HasExited &&
                    (stopOwner || guard.State is LineState.OwnerExit or LineState.Disconnected))
                    restored=positions.Recover(area);
                if(guard.State is LineState.HeartbeatLost or LineState.OwnerExit or LineState.Disconnected)
                    LogRecovery($"{guard.State} placements={restored}");
            }
            return 0;
        }
        catch(Exception e)
        {
            // Do not write untrusted messages, window names or pipe identifiers.
            LogRecovery($"Incomplete {e.GetType().Name} {e.HResult:X8}");
            return 3;
        }
    }
}
