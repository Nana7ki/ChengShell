using System.IO.Pipes;

namespace ChengShell.Host;

sealed class Guardian : IDisposable
{
    readonly string id=WatchdogFrame.Prefix+Guid.NewGuid().ToString("N");
    System.Threading.Timer? timer;
    int queued;
    // A native WM_TIMER can be starved by a long stream of shell messages.
    // Only the UI thread may acknowledge health. A blocked dispatcher still
    // trips the original recovery deadline even though the timer runs elsewhere.
    void StartPump(Action beat)
    {
        var dispatcher=Dispatcher.CurrentDispatcher;
        timer=new System.Threading.Timer(_=>{
            if(Interlocked.Exchange(ref queued,1)!=0 || dispatcher.HasShutdownStarted) return;
            try
            {
                dispatcher.BeginInvoke(DispatcherPriority.Send,new Action(()=>{
                    try { if(timer!=null && armed) beat(); }
                    finally { Volatile.Write(ref queued,0); }
                }));
            }
            catch(InvalidOperationException) when(dispatcher.HasShutdownStarted) { }
        },null,0,80);
    }

    void StopPump()=>Interlocked.Exchange(ref timer,null)?.Dispose();
    NamedPipeServerStream? pipe;
    Process? watcher;
    EventWaitHandle? exitRequest,emergency,pulse;
    readonly RestoreRequest restoreRequest=new();
    Task writing=Task.CompletedTask;
    bool armed,modern,watcherStopping;
    readonly RecoveryLedger ledger=new();
    byte[] Packet(WatchdogCommand command)
    {
        var frame=ledger.Prepare(command);
        return modern?frame.Encode():command.Encode();
    }
    Action? recover;
    public WatchdogCommand Command {get;set;}
    public bool Running=>armed && watcher!=null && !watcher.HasExited && pipe?.IsConnected==true;
    public PlacementJournal? Positions {get;private set;}
    public void ClosePositions()
    {
        Positions?.Dispose();
        Positions=null;
    }

    public async Task Arm(string file,Action stop,IReadOnlyDictionary<StageKey,WindowPlacementSnapshot> initial)
    {
        Positions=PlacementJournal.Create(id);
        foreach(var (key,placement) in initial) Positions.Remember((nint)key.Id,placement);
        pipe=new(id,PipeDirection.InOut,1,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly,
            WatchdogFrame.BufferSize,WatchdogFrame.BufferSize);
        exitRequest=new EventWaitHandle(false,EventResetMode.ManualReset,WatchdogFrame.ExitSignal(id));
        pulse=new EventWaitHandle(false,EventResetMode.AutoReset,WatchdogFrame.PulseSignal(id));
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
        // An older watcher won't signal before its handshake. Keep the
        // existing protocol for that pair without inventing a missing beat.
        var liveness=pulse.WaitOne(0)?new WatcherPulse(Environment.TickCount64):null;
        if(modern) EventWaitHandle.TryOpenExisting(RestoreRequest.Signal,out emergency);
        byte[] ack=new byte[WatchdogFrame.Size];
        Task? receipt=modern?pipe.ReadExactlyAsync(ack.AsMemory()).AsTask():null;
        Taskbar.NativeArea? originalArea=null;
        bool unexpected=false;
        recover=()=>
        {
            if(ledger.RequiresFallback(!unexpected,watcher.HasExited && watcher.ExitCode==0))
            {
                // The watcher died without confirming release. Never re-hide a
                // tray or icon view inherited from a previous failed session.
                if(!Taskbar.EmergencyShow(originalArea,restoreTrays:ledger.Trays))
                    throw new IOException("Explorer recovery not confirmed");
                // A suspended watcher cannot acknowledge the command. Only its
                // verified successor may release the request after it has exited.
                if(watcher.HasExited && emergency?.WaitOne(0)==true && Taskbar.NativeDesktopVisible())
                    emergency.Reset();
            }
        };
        void Beat()
        {
            bool stopping=exitRequest?.WaitOne(0)==true;
            long now=Environment.TickCount64;
            bool requested=emergency?.WaitOne(0)==true;
            bool overdue=restoreRequest.IsOverdue(now,requested,stopping);
            bool stalled=liveness?.Missing(now,pulse.WaitOne(0),requested)==true;
            if(stopping)
            {
                // The watcher has already released the work area. Let the
                // owner restore its windows, without waiting on one another.
                StopPump();
                watcherStopping=true;
                stop();
                return;
            }
            if(stalled && !overdue && pulse.WaitOne(0))
            {
                liveness!.Missing(now,true);
                return;
            }
            if(overdue || stalled)
            {
                Program.Log(overdue?"Recovery request not acknowledged":"Watcher heartbeat lost");
                StopPump();
                // Only the Process object returned by Start for this pipe.
                // Never resolve the watcher again by name or PID.
                try
                {
                    if(!watcher.HasExited && exitRequest?.WaitOne(0)!=true &&
                        (emergency?.WaitOne(0)==true || stalled && !pulse.WaitOne(0)))
                    {
                        watcher.Kill();
                        watcher.WaitForExit(80);
                    }
                }
                catch(Exception e) when(e is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    Program.Log(e);
                }
                watcherStopping=true;
                unexpected=true;
                RecoverIfNeeded();
                stop();
                return;
            }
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
                    if(Command.Replace && !ledger.Trays) originalArea=Taskbar.CaptureNativeArea();
                    writing=pipe.WriteAsync(Packet(Command).AsMemory()).AsTask()
                        .WaitAsync(TimeSpan.FromMilliseconds(Recovery.DeadlineMs));
                    return;
                }
            }
            catch(Exception e) when(e is IOException or InvalidDataException or InvalidOperationException or TimeoutException) { Program.Log(e); }
            StopPump();
            unexpected=true;
            if(watcher.WaitForExit(80)) RecoverIfNeeded();
            stop();
        }
        armed=true;
        StartPump(Beat);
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
        StopPump();
        try
        {
            // A disconnect also triggers Restore. Never queue shutdown behind a stuck write.
            if(!watcherStopping && Running && writing.IsCompletedSuccessfully)
                pipe!.WriteAsync(Packet(Command with { Shutdown=true }).AsMemory()).AsTask()
                    .WaitAsync(TimeSpan.FromMilliseconds(60)).GetAwaiter().GetResult();
        }
        catch(Exception e) when(e is IOException or InvalidOperationException or TimeoutException) { Program.Log(e); }
        armed=false;
        pipe?.Dispose();
        pipe=null;
        exitRequest?.Dispose();
        exitRequest=null;
        pulse?.Dispose();
        pulse=null;
        emergency?.Dispose();
        emergency=null;
        if(watcher!=null)
        {
            if(!watcherStopping) watcher.WaitForExit(800);
            if(!watcherStopping || watcher.HasExited) RecoverIfNeeded();
        }
        watcher?.Dispose();
        watcher=null;
    }
}
