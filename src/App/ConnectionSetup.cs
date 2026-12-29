using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace Nmea.Diagnostics;

// This file is data only. It contains no worker state, recording paths, commands or grants.
internal sealed record VesselSetup(string Vessel,InputOptions[] Inputs)
{
    public int Version {get;init;}=1;
    public MarineRuleSettings Rules {get;init;}=new();
    public GatewayPair[] Comparisons {get;init;}=[];
    public Dictionary<string,string> Aliases {get;init;}=[];
    public Dictionary<string,string> Circuits {get;init;}=[];
    public string[] Pins {get;init;}=[];
    public Dictionary<int,string> Filters {get;init;}=[];
    public Dictionary<int,int[]> Columns {get;init;}=[];
    public double? CapacityAh {get;init;}
    public int ChargeSign {get;init;}
    public bool Tiles {get;init;}=true;
    public bool Night {get;init;}
    static readonly JsonSerializerOptions Format=new(){WriteIndented=true,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        IgnoreReadOnlyProperties=true,MaxDepth=16};
    const int Limit=1024*1024;
    internal static void ValidateSet(IEnumerable<InputOptions> options)
    {
        List<InputOptions> checkedInputs=[];
        foreach(var entry in options)
        {
            if(entry==null || checkedInputs.Count>=16)throw new InvalidDataException("A setup supports up to 16 inputs.");
            entry.Validate();
            foreach(var prior in checkedInputs)
            {
                if(prior.Network.Equals(entry.Network,StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException($"Input name already used by {prior.Network}.");
                if(entry.Conflicts(prior))throw new ArgumentException($"Channel already assigned to {prior.Network}. Choose a different endpoint.");
            }
            checkedInputs.Add(entry);
        }
    }
    internal void Validate()
    {
        static bool Text(string? t,int size)=>!string.IsNullOrWhiteSpace(t) && t.Length<=size && !t.Any(char.IsControl);
        if(Version!=1 || !Text(Vessel,100) || Inputs==null || Rules==null || Comparisons==null || Comparisons.Length>128 ||
            Pins==null || Pins.Length>32 || Pins.Any(p=>!Text(p,1024)) || Pins.Distinct().Count()!=Pins.Length ||
            Filters==null || Filters.Any(p=>p.Key is <0 or >14 || !Text(p.Value,256)) ||
            Columns==null || Columns.Any(p=>p.Key is <0 or >14 || p.Value==null || p.Value.Length>16 || p.Value.Any(v=>v is <0 or >10000) || !p.Value.Any(v=>v>0)) ||
            CapacityAh is <=0 or >1000000 || !double.IsFinite(CapacityAh??0) || ChargeSign is <-1 or >1)
            throw new InvalidDataException("Invalid vessel setup or unsupported version.");
        foreach(var names in new[]{Aliases,Circuits})
            if(names==null || names.Count>1024 || names.Any(x=>!Text(x.Key,1024)||!Text(x.Value,100)))
                throw new InvalidDataException("Invalid equipment or circuit labels.");
        ValidateSet(Inputs);
        Rules.Validate();
        var check=new MarineDiagnostics();
        foreach(var pair in Comparisons)
        {
            if(pair==null || !Text(pair.Original,1024) || !Text(pair.Translated,1024))throw new InvalidDataException("Invalid comparison.");
            check.Link(pair);
        }
        if(check.Links.Count()!=Comparisons.Length)throw new InvalidDataException("Duplicate comparison.");
    }
    internal void Save(string path)
    {
        Validate();
        string json=JsonSerializer.Serialize(this,Format);
        if(Encoding.UTF8.GetByteCount(json)>Limit)throw new InvalidDataException("Setup exceeds 1 MiB.");
        OutputFiles.Write(path,w=>w.Write(json));
    }
    internal static VesselSetup Load(string path)
    {
        using var stream=File.OpenRead(path);
        if(stream.Length>Limit)throw new InvalidDataException("Setup exceeds 1 MiB.");
        var setup=JsonSerializer.Deserialize<VesselSetup>(stream,Format)??throw new InvalidDataException("Empty setup.");
        setup.Validate();
        return setup;
    }
}

internal sealed class LiveConnection(InputOptions options)
{
    internal InputOptions Options {get;private set;}=options;
    MarineReceiver? worker;
    FlightInbox? flight;
    internal void SetFlight(FlightInbox? value){flight=value;worker?.SetFlight(value);}
    internal bool Open=>worker!=null;
    internal void SetRecorder(MarineWriter? recorder)=>worker?.SetRecorder(recorder);
    internal MarineReceiver? PollingWorker=>Polling?worker:null;
    internal bool Owns(MarineReceiver candidate)=>ReferenceEquals(worker,candidate);
    internal void RequestStop()=>worker?.RequestStop();
    internal long Lost=>priorLoss+(worker?.Lost??0);
    long priorLoss;
    internal DateTime LastArrival {get;private set;}
    internal long Generation {get;private set;}
    internal bool Finished=>worker?.Finished==true;
    internal string Status=>worker?.Status??"Stopped";
    internal bool Polling=>Open && !Finished && Options.NeedsPolling;
    internal DateTime LastValid {get;private set;}
    internal DateTime LastUtc {get;private set;}
    internal long Sequence {get;private set;}
    internal long Count {get;private set;}
    internal long Rejected {get;private set;}
    internal string LastProblem {get;private set;}="";
    internal string Latest {get;private set;}="";
    internal bool Started {get;private set;}
    long intervalCount;
    DateTime interval;
    double rate;
    bool lastBad;
    internal string Driver=>Options.YachtModel??Options.SerialServer??(Options.IsAdapter?CanAdapters.Features(Options.Transport).Driver:Options.Transport);
    internal string Channel=>Options.Port==0?Options.Endpoint:$"{Options.Transport} {Options.Endpoint}:{Options.Port}";
    internal string Controller=>Options.Register is {} m?(m.MonitorOnly?"Listen only":Polling?"Polling":"Read")+" · "+m.ReadLabel:
        WaveNetwork.IsGateway(Options.Transport)?"Gateway controls CAN":Options.IsAdapter?(Open && !Finished?"Listen-only requested · Unverified":"Listen-only on start"):"Receive only";
    string SerialLine=>$"{Options.Baud} baud"+(Options.LineFormat!=null?" · "+Options.LineFormat:"");
    internal string Settings=>Options.Register is {} m?(m.SerialRtu?"RTU · "+SerialLine:m.RtuOverTcp?"RTU over TCP":"Modbus TCP")+
            (m.Map!=null?" · "+m.ReadLabel:$" · unit {m.Unit} · register {m.Address} · {m.Metric} × {m.Scale}"):
        Options.Protocol=="ydraw"?(Options.LocalSerial?SerialLine+" · ":"")+"RAW · "+(Options.GatewayClock?"Gateway intervals":"PC arrival time"):
        Options.Framing is {} f?(Options.LocalSerial?SerialLine+" · ":"")+"Raw · "+f.Mode+
            (f.Mode=="Idle"?$" {f.IdleMs} ms":f.Mode=="Fixed length"?$" {f.Size} bytes":f.Mode=="Byte delimiter"?$" 0x{f.Size:X2}":""):
        Options.IsAdapter?$"{Options.Can?.Bus.Kbps??250} kbit/s"+(Options.Can?.Bus.DataKbps is int d?$" · FD {d/1000} Mbit/s":"")+
            (Options.Baud>0?$" · {Options.Baud} baud":""):Options.Baud>0?SerialLine:Options.Protocol=="nmea2000"?"250 kbit/s · 29-bit":Options.Protocol;
    internal string Health(DateTime now,double timeout)=>!Open?"Stopped":Finished?"Offline":Status=="Opening"?"Opening":
        lastBad?"Invalid data":LastValid==default?"Waiting":(now-LastValid).TotalSeconds>=timeout?"Quiet":Polling?"Polling":"Receiving";
    internal string Advice(string state)=>state switch
    {
        "Stopped"=>Options.Register is {MonitorOnly:true}?"Listen for matching requests and replies from another controller.":Options.NeedsPolling?"Start polling sends read requests. Confirm this bus has no other master.":"Start this input when ready.",
        "Opening"=>"Opening the selected endpoint.",
        "Offline"=>Status+" · Check the endpoint, driver and channel availability before retrying.",
        "Invalid data"=>LastProblem+" · Check protocol, frame format and serial settings.",
        "Quiet" or "Waiting"=>WaveNetwork.IsGateway(Options.Transport)?"Check gateway channel, conversion mode, forwarding and CAN bitrate.":
            Options.Register is {MonitorOnly:true}?"Waiting for a matching RTU request and reply. Check unit, address and serial format.":
            Options.YachtModel!=null?"Check gateway IP, port, server data format, direction and message filters.":
            Options.LocalSerial?"Check the COM port, baud, parity, stop bits and sender.":
            Options.Register!=null?"Check unit ID, register and gateway framing.":Options.IsAdapter?"Check CAN bitrate, wiring and whether a sender is active.":"Check the sender, port, serial format and delimiters.",
        _=>Latest
    };
    internal double Rate(DateTime now)
    {
        if(!Open || Finished)return 0;
        var elapsed=(now-interval).TotalSeconds;
        if(elapsed>=1){rate=intervalCount/elapsed;interval=now;intervalCount=0;}
        return rate;
    }
    internal void Edit(InputOptions next)
    {
        next.Validate();
        if(Open)throw new InvalidOperationException("Stop this input before editing.");
        if(Started && (Options.Network!=next.Network || Options.Can!=next.Can || Options.Protocol!=next.Protocol || Options.Register!=next.Register || Options.Framing!=next.Framing || Options.GatewayClock!=next.GatewayClock))
            throw new InvalidOperationException("Keep the name and decoder for recorded evidence. Duplicate the input or begin a new run to change them.");
        Options=next;
    }
    internal void ClearHistory()
    {
        if(Open)throw new InvalidOperationException("Stop inputs before clearing.");
        Sequence=Count=Rejected=intervalCount=priorLoss=0;LastArrival=default;LastUtc=LastValid=default;Latest=LastProblem="";Started=lastBad=false;
    }
    internal void Start(bool allowPolling,Func<string,IFrameSource>? factory=null,Func<IRs485Port>? serialFactory=null,MarineWriter? recorder=null)
    {
        if(Open)throw new InvalidOperationException("This input is already open.");
        if(Options.NeedsPolling && !allowPolling)throw new InvalidOperationException("Start polling explicitly for this meter.");
        worker=new(Options,factory,Sequence,LastUtc,serialFactory,allowPolling,recorder,flight);
        Generation++;LastArrival=default;
        Started=true;lastBad=false;LastValid=default;interval=DateTime.UtcNow;intervalCount=0;rate=0;
    }
    internal void Drain(Action<MarinePacket> consume,int limit=2048)
    {
        while(limit-->0 && worker!=null && worker.Read(out var p))
        {
            if(p==null)continue;
            Sequence=p.Sequence;LastUtc=p.Utc;
            consume(p);
        }
    }
    internal void Observe(MarineWire wire)
    {
        if(wire.Packet.Gap==null){Count++;intervalCount++;LastArrival=DateTime.UtcNow;}
        lastBad=wire.Rejected;
        if(wire.Rejected){Rejected++;LastProblem=wire.Detail;}
        else {LastValid=wire.Packet.Utc;Latest=wire.Detail;}
    }
    internal async Task Stop(Action<MarinePacket> consume)
    {
        if(worker==null)return;
        var closing=worker;
        await closing.DisposeAsync();
        try {Drain(consume,int.MaxValue);}
        finally {priorLoss+=closing.Lost;worker=null;}
        // End a lane explicitly, even when stopping between two packets. A new
        // receiver starts above this sequence and with the same decoder contract.
        if(Sequence>0)
        {
            LastUtc=DateTime.UtcNow>LastUtc?DateTime.UtcNow:LastUtc;
            var marker=new MarinePacket(Options.Network,Options.Protocol,++Sequence,LastUtc,[])
                {Can=Options.Can,Register=Options.Register,Gap=MarinePacket.OperatorStop};
            closing.RecordOperatorStop(marker);
            consume(marker);
        }
    }
}
