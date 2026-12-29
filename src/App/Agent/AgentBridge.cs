using System;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Nmea.Diagnostics;

// MCP stays on stdio. This single-listener, one-request-at-a-time IPC hop exists
// only while the operator shares one particular Marine run.
internal sealed class AgentBridge : IDisposable
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe,out uint process);
    const string prefix="Nmea.Diagnostics.Share.";
    readonly CancellationTokenSource stop=new();
    readonly NamedPipeServerStream pipe;
    readonly Task listener;
    internal string Address { get; }=Guid.NewGuid().ToString("N");
    internal CancellationToken Lifetime {get;}
    internal bool Running=>!listener.IsCompleted && !Lifetime.IsCancellationRequested;
    internal AgentBridge(Func<AgentCall,CancellationToken,Task<AgentReply>> handle)
    {
        Lifetime=stop.Token;
        pipe=new NamedPipeServerStream(prefix+Address,PipeDirection.InOut,1,PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly|PipeOptions.FirstPipeInstance);
        listener=Task.Run(()=>Listen(handle));
    }
    async Task Listen(Func<AgentCall,CancellationToken,Task<AgentReply>> handle)
    {
        while(!Lifetime.IsCancellationRequested)
        {
            try {await pipe.WaitForConnectionAsync(Lifetime);}
            catch(Exception){break;}
            try
            {
                using var expiry=CancellationTokenSource.CreateLinkedTokenSource(Lifetime);
                expiry.CancelAfter(6000);
                var raw=await new AgentLines(pipe,131072).Read(expiry.Token);
                if(raw==null)continue;
                var call=JsonSerializer.Deserialize<AgentCall>(raw,AgentReply.Json);
                if(call==null||string.IsNullOrEmpty(call.Name))continue;
                if(GetNamedPipeClientProcessId(pipe.SafePipeHandle,out var pid))call=call with {Pid=(int)pid};
                var response=await handle(call,expiry.Token).WaitAsync(expiry.Token);
                if(!expiry.IsCancellationRequested)
                {
                    await AgentLines.Write(pipe,response,expiry.Token);
                    // Wait for the client to read the reply and close. Disconnect can discard unread bytes.
                    if(await pipe.ReadAsync(new byte[1],expiry.Token)!=0)continue;
                }
            }
            catch(Exception){ /* A broken or malformed client must not stop subsequent clients. */ }
            finally
            {
                try {pipe.Disconnect();}catch(Exception){}
            }
        }
    }

    internal static async Task<AgentReply> Send(string address,AgentCall call,CancellationToken cancel)
    {
        try
        {
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(8000);
            using var client=new NamedPipeClientStream(".",prefix+address,PipeDirection.InOut,
                PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly,System.Security.Principal.TokenImpersonationLevel.Identification);
            await client.ConnectAsync(1600,timeout.Token).ConfigureAwait(false);
            await AgentLines.Write(client,call,timeout.Token).ConfigureAwait(false);
            var bytes=await new AgentLines(client,1048576).Read(timeout.Token).ConfigureAwait(false);
            if(bytes!=null && JsonSerializer.Deserialize<AgentReply>(bytes,AgentReply.Json) is {} response &&
                response.Body.ValueKind==JsonValueKind.Object)return response;
        }
        catch(Exception)when(!cancel.IsCancellationRequested){}
        return AgentReply.Unavailable();
    }
    public void Dispose()
    {
        stop.Cancel();
        pipe.Dispose();
        _=listener.ContinueWith(_=>stop.Dispose(),TaskScheduler.Default);
    }
}
