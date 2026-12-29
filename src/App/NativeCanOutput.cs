using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace Nmea.Diagnostics;

// Some native SDK calls have no timeout argument, and CANlib handles must
// remain on their opening thread. Keep one private worker and allow only
// one outstanding submission. A timeout ends this session without retries.
internal sealed class NativeCanOutput : IExchangePort
{
    internal static bool Supports(string driver)=>driver is "PCAN" or "Kvaser" or "UCAN" or WavePort.Classic or WavePort.Fd;
    internal static bool Fd(string driver)=>driver==WavePort.Fd;
    internal static bool Remote(string driver)=>Supports(driver);

    static INativeCanTransmitter Create(InputOptions target)
    {
        string name=target.Endpoint;
        if(WavePort.TryParse(name,out var port))
            return new WaveChannel(WavePool.Shared,port,target.Can?.Bus.DataKbps);
        return target.Transport switch
        {
            "UCAN"=>new GsUsbTransmitter(name),
            "PCAN"=>new PeakChannel(int.Parse(name.AsSpan(8),CultureInfo.InvariantCulture)),
            "Kvaser"=>new KvaserChannel(name),
            _=>throw new ArgumentException("Unsupported native CAN output.")
        };
    }

    sealed record Submission(ParsedPacket Frame,TaskCompletionSource Done);
    static readonly ConcurrentDictionary<string,byte> leases=new(StringComparer.OrdinalIgnoreCase);
    readonly Func<InputOptions,INativeCanTransmitter> create;
    readonly BlockingCollection<Submission> commands=new(1);
    readonly CancellationTokenSource stop=new();
    readonly int sendTimeout;
    Thread? worker;
    InputOptions? target;
    Exception? releaseError,receiveError;
    OutputInbox? inbox;
    public void Observe(OutputInbox sink)=>inbox=sink;
    public bool Poll(CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(Volatile.Read(ref receiveError) is {} e)throw new IOException("Native receive failed.",e);
        return false;
    }
    int disposed,inFlight;

    internal NativeCanOutput():this(Create) { }
    internal NativeCanOutput(Func<InputOptions,INativeCanTransmitter> create,int sendTimeout=500)
    {
        this.create=create;
        this.sendTimeout=sendTimeout;
    }

    static TaskCompletionSource Signal()=>new(TaskCreationOptions.RunContinuationsAsynchronously);
    void Run(InputOptions options,TaskCompletionSource ready)
    {
        INativeCanTransmitter? channel=null;
        TaskCompletionSource pending=ready;
        bool leased=false;
        try
        {
            stop.Token.ThrowIfCancellationRequested();
            leased=leases.TryAdd(options.Endpoint,0);
            if(!leased)throw new IOException("This adapter is busy or a previous output call is still closing.");
            channel=create(options);
            stop.Token.ThrowIfCancellationRequested();
            channel.OpenOutput(options.Can?.Bus.Kbps??250,stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            if(channel is GsUsbTransmitter gs&&inbox!=null)gs.Observe(inbox.Frame,inbox.Issue);
            ready.SetResult();
            while(!stop.IsCancellationRequested)
            {
                if(!commands.TryTake(out var command,inbox==null?Timeout.Infinite:0,stop.Token))
                {
                    bool more=channel switch
                    {
                        IVendorChannel vendor=>vendor.Poll(inbox!.Frame,inbox!.Issue),
                        GsUsbTransmitter usb=>usb.Poll(),
                        _=>false
                    };
                    if(!more)stop.Token.WaitHandle.WaitOne(2);
                    continue;
                }
                pending=command.Done;
                stop.Token.ThrowIfCancellationRequested();
                channel.Send(command.Frame,stop.Token);
                pending.SetResult();
            }
        }
        catch(OperationCanceledException) when(stop.IsCancellationRequested){pending.TrySetCanceled(stop.Token);}
        catch(Exception ex)
        {
            Volatile.Write(ref receiveError,ex);
            pending.TrySetException(ex);
            stop.Cancel();
            while(commands.TryTake(out var queued))queued.Done.TrySetException(ex);
        }
        finally
        {
            try {channel?.Dispose();}
            catch(Exception ex){releaseError=ex;}
            if(leased)leases.TryRemove(options.Endpoint,out _);
        }
    }

    void Wait(Task completion,int milliseconds,CancellationToken cancel)
    {
        try {completion.WaitAsync(TimeSpan.FromMilliseconds(milliseconds),cancel).GetAwaiter().GetResult();}
        catch(TimeoutException ex)
        {
            stop.Cancel();
            throw new TimeoutException("Native CAN call timed out. Delivery is unconfirmed. Verify the adapter before retrying.",ex);
        }
        catch {stop.Cancel();throw;}
    }

    public void Open(InputOptions options,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(worker!=null || Volatile.Read(ref disposed)!=0)throw new InvalidOperationException("Use a new CAN output session.");
        options.Validate();
        if(!Supports(options.Transport) || CanAdapters.Driver(options.Endpoint)!=options.Transport ||
            options.Can?.Bus.DataKbps!=null && !Fd(options.Transport))
            throw new InvalidDataException("Select a compatible native CAN channel and bit rate.");
        using var cancelOpen=cancel.Register(stop.Cancel);
        var ready=Signal();
        worker=new Thread(()=>Run(options,ready)){Name="Native CAN output",IsBackground=true};
        worker.Start();
        Wait(ready.Task,4000,cancel);
        target=options;
    }

    public void Send(MarinePacket packet,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if(target==null || stop.IsCancellationRequested || Volatile.Read(ref disposed)!=0)
            throw new InvalidOperationException("No active native CAN output session.");
        if(packet.Gap!=null || packet.CanId is not uint id || packet.Data==null || packet.Data.Length>64 ||
            target.Protocol is "nmea2000" or "j1939" && !packet.Extended)
            throw new InvalidDataException("Choose a CAN frame matching this output profile.");
        var frame=new ParsedPacket(id,packet.Extended,packet.RemoteDlc.HasValue,
            packet.RemoteDlc??CanFd.Code(packet.Data.Length),packet.Data.AsSpan().ToArray(),packet.Flags);
        VendorSource.ValidateOutput(frame,Fd(target.Transport) && target.Can?.Bus.DataKbps!=null);
        if(Interlocked.Exchange(ref inFlight,1)!=0)throw new InvalidOperationException("A native send is in progress.");
        try
        {
            using var cancelSend=cancel.Register(stop.Cancel);
            var done=Signal();
            if(!commands.TryAdd(new(frame,done)))throw new IOException("The native CAN worker is busy.");
            Wait(done.Task,sendTimeout,cancel);
        }
        finally {Volatile.Write(ref inFlight,0);}
    }

    public void Dispose()
    {
        if(Interlocked.Exchange(ref disposed,1)!=0)return;
        stop.Cancel();
        if(worker!=null && !worker.Join(500))
            throw new TimeoutException("Native CAN driver did not close in time. Stop requested. Check the adapter before reconnecting.");
        commands.Dispose();
        stop.Dispose();
        if(releaseError!=null)throw new IOException("Native CAN release failed. Check the adapter.",releaseError);
    }
}
