#nullable enable
using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

// A detached CMD can open a local pipe with "type nul" without loading
// PowerShell. Neither peer reads or writes a payload, even when one hangs.
internal sealed class StandaloneRestore : IDisposable
{
    internal const string Channel="ChengShell.Restore.v2";
    [DllImport("kernel32")]
    static extern bool GetNamedPipeClientSessionId(SafePipeHandle pipe,out uint session);

    readonly NamedPipeServerStream request,ack;
    readonly Task incoming;
    readonly uint session;
    bool? accepted;
    Task? receipt;

    StandaloneRestore(NamedPipeServerStream request,NamedPipeServerStream ack,uint session)
    {
        this.request=request;
        this.ack=ack;
        this.session=session;
        incoming=request.WaitForConnectionAsync();
    }

    static NamedPipeServerStream Open(string name)=>new(name,PipeDirection.In,1,PipeTransmissionMode.Byte,
        PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly,4096,4096);

    internal static StandaloneRestore? TryListen(string name=Channel)
    {
        NamedPipeServerStream? request=null,ack=null;
        try
        {
            using var self=Process.GetCurrentProcess();
            uint session=(uint)self.SessionId;
            if(session==0) return null;
            // Reserve both names exclusively. Keep the ACK instance occupied
            // until the measured desktop passes verification. Closing the
            // client does not make that instance available again.
            ack=Open(name+".ack");
            var occupied=ack.WaitForConnectionAsync();
            using var slot=new NamedPipeClientStream(".",name+".ack",PipeDirection.Out,PipeOptions.CurrentUserOnly);
            slot.Connect(50);
            if(!occupied.Wait(80)) throw new TimeoutException();
            request=Open(name+".request");
            return new(request,ack,session);
        }
        catch(Exception)
        {
            // Optional endpoint. ACL/name conflicts never disable Ctrl+Alt+R
            // or the existing event-based recovery command.
            request?.Dispose();
            ack?.Dispose();
            return null;
        }
    }

    internal static bool SameSession(uint owner,uint client)=>owner!=0 && owner==client;

    internal bool Requested()
    {
        if(!incoming.IsCompletedSuccessfully) return false;
        // Never re-arm a rejected request. A caller in a different session
        // cannot race a later caller to get this watcher's ACK.
        accepted??=GetNamedPipeClientSessionId(request.SafePipeHandle,out var client) && SameSession(session,client);
        return accepted.Value;
    }

    internal void Confirm()
    {
        if(accepted!=true || receipt!=null) return;
        try
        {
            ack.Disconnect();
            receipt=ack.WaitForConnectionAsync();
        }
        catch(IOException) { /* let the command fall back */ }
        catch(InvalidOperationException) { /* the instance is unavailable */ }
    }

    public void Dispose()
    {
        try
        {
            // Allow a client one short scheduling delay if the owner has
            // already exited. A missing client cannot delay the next launch.
            if(receipt is { IsCompleted:false }) receipt.Wait(90);
        }
        catch(AggregateException) { }
        finally
        {
            request.Dispose();
            ack.Dispose();
        }
    }
}
