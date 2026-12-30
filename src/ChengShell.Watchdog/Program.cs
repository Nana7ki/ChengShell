using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using ChengShell.Core;
using ChengShell.Native;

internal static class Program
{
    const string Signal=@"Local\ChengShell.Restore.v1";
    [StructLayout(LayoutKind.Sequential)]
    struct Msg { public nint Window; public uint Code; public nuint W; public nint L; public uint Time; public int X,Y; public uint Extra; }
    [DllImport("user32")] static extern bool RegisterHotKey(nint h,int id,uint modifiers,uint key);
    [DllImport("user32")] static extern bool PeekMessage(out Msg msg,nint h,uint min,uint max,uint remove);
    [DllImport("user32")] static extern nint DispatchMessage(ref Msg msg);
    [DllImport("user32")] static extern bool SetProcessDpiAwarenessContext(nint context);
    [DllImport("kernel32")] static extern uint WaitForSingleObject(nint handle,uint timeout);
    static int Main(string[] args)
    {
        SetProcessDpiAwarenessContext(-4);
        if(args is ["--restore"])
        {
            if(EventWaitHandle.TryOpenExisting(Signal,out var ev)) { using(ev) ev.Set(); }
            else Taskbar.EmergencyShow();
            return 0;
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
            byte[] bytes=new byte[128];
            int buffered=0;
            bool framed=false;
            long nextEnforce=0;
            bool modern=args[1].StartsWith(WatchdogFrame.Prefix,StringComparison.Ordinal);
            WatchdogFrame current=default;
            long acknowledged=0;
            Task pendingAck=Task.CompletedTask;
            pipe.WriteByte(modern?(byte)2:(byte)1);
            var guard=new Recovery(Environment.TickCount64);
            var read=pipe.ReadAsync(bytes.AsMemory()).AsTask();
            try
            {
                while(!guard.Tripped)
                {
                    bool exit=emergency.WaitOne(0);
                    for(int i=0;i<128 && PeekMessage(out var msg,0,0,0,1);i++)
                    {
                        if(msg.Code==0x312) exit=true;
                        else DispatchMessage(ref msg);
                    }
                    var now=Environment.TickCount64;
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
                    if(consumed>0) desktop.Apply(request);
                    if(now>=nextEnforce)
                    {
                        desktop.Enforce();
                        nextEnforce=now+150;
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
                desktop.Restore();
                if(guard.State==LineState.HeartbeatLost && !host.WaitForExit(160)) host.Kill();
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
            }
            return 0;
        }
        catch(Exception) { return 3; }
    }
}
