using System.IO.Pipes;

namespace ChengShell.Host;

sealed class Guardian : IDisposable
{
    readonly string id=WatchdogFrame.Prefix+Guid.NewGuid().ToString("N");
    readonly DispatcherTimer timer=new(DispatcherPriority.Send){Interval=TimeSpan.FromMilliseconds(100)};
    NamedPipeServerStream? pipe;
    Process? watcher;
    Task writing=Task.CompletedTask;
    bool armed,modern;
    readonly RecoveryLedger ledger=new();
    byte[] Packet(WatchdogCommand command)
    {
        var frame=ledger.Prepare(command);
        return modern?frame.Encode():command.Encode();
    }
    Action? recover;
    public WatchdogCommand Command {get;set;}
    public bool Running=>armed && watcher!=null && !watcher.HasExited && pipe?.IsConnected==true;
    public async Task Arm(string file,Action stop)
    {
        pipe=new(id,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly,
            WatchdogFrame.BufferSize,WatchdogFrame.BufferSize);
        using var timeout=new CancellationTokenSource(12000);
        watcher=Process.Start(new ProcessStartInfo(file,$"{Environment.ProcessId} {id}"){UseShellExecute=false,CreateNoWindow=true})
            ?? throw new IOException("Watchdog");
        var connect=pipe.WaitForConnectionAsync(timeout.Token);
        var exited=watcher.WaitForExitAsync(timeout.Token);
        if(await Task.WhenAny(connect,exited)==exited) throw new IOException("Watchdog refused to arm. Check Ctrl+Alt+R.");
        await connect;
        byte[] reply=new byte[1];
        await pipe.ReadExactlyAsync(reply,timeout.Token);
        if(reply[0] is not (1 or 2)) throw new InvalidDataException();
        modern=reply[0]==2;
        byte[] ack=new byte[WatchdogFrame.Size];
        Task? receipt=modern?pipe.ReadExactlyAsync(ack.AsMemory()).AsTask():null;
        var iconsOriginallyVisible=Taskbar.DesktopIconsVisible();
        var originalArea=Taskbar.GetWorkArea();
        var originallyHidden=Taskbar.Trays().Where(h=>!Taskbar.IsWindowVisible(h)).ToArray();
        recover=()=>
        {
            if((ledger.Trays || ledger.Icons) && (!watcher.HasExited || watcher.ExitCode!=0))
                Taskbar.EmergencyShow(originallyHidden,iconsOriginallyVisible,originalArea,ledger.Trays,ledger.Icons);
        };
        timer.Tick+=(_,_)=>{
            try
            {
                if(Running)
                {
                    // Bound both backlog and dispatcher work if the peer stops draining.
                    if(!writing.IsCompleted) return;
                    writing.GetAwaiter().GetResult();
                    if(receipt?.IsCompleted==true)
                    {
                        receipt.GetAwaiter().GetResult();
                        WatchdogFrame.Consume(ack,out var applied,ack:true);
                        ledger.Confirm(applied);
                        receipt=pipe.ReadExactlyAsync(ack.AsMemory()).AsTask();
                    }
                    if(Command.Replace && !ledger.Trays)
                    {
                        originalArea=Taskbar.GetWorkArea();
                        originallyHidden=Taskbar.Trays().Where(h=>!Taskbar.IsWindowVisible(h)).ToArray();
                    }
                    if(Command.HideDesktopIcons && !ledger.Icons) iconsOriginallyVisible=Taskbar.DesktopIconsVisible();
                    writing=pipe.WriteAsync(Packet(Command).AsMemory()).AsTask()
                        .WaitAsync(TimeSpan.FromMilliseconds(Recovery.DeadlineMs));
                    return;
                }
            }
            catch(Exception e) when(e is IOException or InvalidDataException or InvalidOperationException or TimeoutException) { Program.Log(e); }
            timer.Stop();
            if(watcher.WaitForExit(80)) RecoverIfNeeded();
            stop();
        };
        armed=true;
        timer.Start();
    }
    void RecoverIfNeeded()
    {
        var restore=recover;
        recover=null;
        try { restore?.Invoke(); }
        catch(Exception e) { Program.Log(e); }
    }
    public void Dispose()
    {
        timer.Stop();
        try
        {
            // A disconnect also triggers Restore. Never queue shutdown behind a stuck write.
            if(Running && writing.IsCompletedSuccessfully)
                pipe!.WriteAsync(Packet(Command with { Shutdown=true }).AsMemory()).AsTask()
                    .WaitAsync(TimeSpan.FromMilliseconds(60)).GetAwaiter().GetResult();
        }
        catch(Exception e) when(e is IOException or InvalidOperationException or TimeoutException) { Program.Log(e); }
        armed=false;
        pipe?.Dispose();
        pipe=null;
        if(watcher!=null)
        {
            watcher.WaitForExit(800);
            RecoverIfNeeded();
        }
        watcher?.Dispose();
        watcher=null;
    }
}
