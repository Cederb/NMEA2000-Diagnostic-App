using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class UsbRs485Tests
{
    static readonly byte[] Request=[1,3,0,0,0,1,132,10],Response=[1,3,2,0,100,185,175];
    static readonly MeterRegister Register=new(1,0,"battery.voltage",0.1){SerialRtu=true,MonitorOnly=true};
    static readonly InputOptions Listen=new("Meter","modbus",InputOptions.Usb485,"COM91",0,19200,Register:Register){LineFormat="8E1"};
    static readonly InputOptions Poll=Listen with {Register=Register with {MonitorOnly=false}};
    static readonly InputOptions Text=Listen with {Network="Bridge",Protocol="nmea0183",Register=null,LineFormat="8N1",Baud=4800};

    sealed class Port : IRs485Port
    {
        internal readonly Queue<byte> Rx=new();
        internal readonly List<byte[]> Sent=[];
        internal Action<Port>? Reply;
        internal string? PortName,Format;
        internal int Baud,Fragment=2;
        internal bool Closed,Short;
        internal SerialErrors Error;
        internal int? Failure;
        public void Open(string port)=>PortName=port;
        public void ConfigureRs485(int baud,string format){Baud=baud;Format=format;}
        internal void Feed(byte[] data){foreach(var b in data)Rx.Enqueue(b);}
        public ReceiveStatus Query()
        {
            var status=new ReceiveStatus(Rx.Count,Error,Failure);
            Error=SerialErrors.None;
            return status;
        }
        public int Read(byte[] buffer,int count)
        {
            int n=Math.Min(Fragment,count);
            for(int i=0;i<n;i++)buffer[i]=Rx.Dequeue();
            return n;
        }
        public int Write(byte[] request)
        {
            Sent.Add(request.ToArray());
            Reply?.Invoke(this);
            return request.Length-(Short?1:0);
        }
        public void Dispose()=>Closed=true;
    }
    static void Reject(Action action)
    {
        try{action();}catch(Exception e)when(e is InvalidOperationException or ArgumentException){return;}
        throw new Exception("Invalid USB-RS485 operation accepted");
    }
    internal static void Run()
    {
        Settings();
        Matching();
        Task.Run(Receive).WaitAsync(TimeSpan.FromSeconds(15)).GetAwaiter().GetResult();
    }
    static void Settings()
    {
        foreach(var format in InputOptions.Formats)(Listen with {LineFormat=format}).Validate();
        foreach(var rate in InputOptions.UsbRates)(Text with {Baud=rate}).Validate();
        foreach(var key in new[]{"nmea0183","vedirect","ydraw"})(Text with {Protocol=key}).Validate();
        foreach(var bad in new[]{Listen with {Port=502},Listen with {Baud=1},Listen with {LineFormat="7N1"},
            Listen with {Endpoint="127.0.0.1"},Listen with {Endpoint="COM0"},Listen with {Endpoint="COM1:dev"},
            Listen with {LineFormat=null},Listen with {SerialServer=InputOptions.SerialServers[0]},Listen with {Register=null},
            Listen with {Register=Register with {SerialRtu=false}},Listen with {Register=Register with {Unit=248}},
            Listen with {Register=Register with {RtuOverTcp=true}},Listen with {Protocol="ydraw"},
            Text with {Protocol="raw"},Text with {Transport="Serial"},Poll with {Transport="TCP",Endpoint="localhost",Port=502,LineFormat=null}})
            Reject(bad.Validate);
        var serial=Text with {Endpoint="com91",Transport="Serial",LineFormat=null};
        Reject(()=>VesselSetup.ValidateSet([Listen,serial]));
        Reject(()=>VesselSetup.ValidateSet([serial,Listen]));
        Reject(()=>VesselSetup.ValidateSet([Listen,Text]));
        Check(!Listen.NeedsPolling && Poll.NeedsPolling && new LiveConnection(Listen).Controller.Contains("Listen"),"Polling mislabelled");
        var setup=new VesselSetup("Test",[Listen,Poll with {Network="Poll",Endpoint="COM92",LineFormat="8O2"}]);
        var file=Path.Combine(Runner.OutputDirectory,"usb-"+Guid.NewGuid()+".json");
        setup.Save(file);
        Check(VesselSetup.Load(file).Inputs.SequenceEqual(setup.Inputs),"Serial configuration round trip");
        Reject(()=>new LiveConnection(Poll).Start(false,serialFactory:()=>new Port()));
        Reject(()=>new MarineReceiver(Poll,serialFactory:()=>new Port()));
    }
    static void Matching()
    {
        var reader=new RtuMonitor(Register);
        List<byte[]> pairs=[];
        var other=ModbusMeter.Request(0,Register with {Address=1});
        reader.Feed([..Response,..other,..Response,..Request,..other,..Response],0,pairs.Add);
        reader.Feed(Request,20,pairs.Add);
        reader.Feed(Response,3000,pairs.Add);
        reader.Feed(Request,3010,pairs.Add);
        reader.Reset();
        reader.Feed(Response,3020,pairs.Add);
        Check(pairs.Count==0,"Stale reply or wrong register paired");
        reader.Feed([..Request,1,131,2,192,241,..Request,..Response,..Request,..Response],3050,pairs.Add);
        Check(pairs.Count==3 && pairs[0].Length==13 && pairs[1].Length==15,"Multiple exchanges in a USB read");
        var decoder=new ModbusMeter();
        var p=new MarinePacket("Meter","modbus",1,DateTime.UtcNow,pairs[0]){Register=Register};
        Check(decoder.Decode(p).Summary.Contains("exception 2"),"RTU exception");
        for(int i=0;i<15;i++)
        {
            var corrupt=pairs[1].ToArray();
            corrupt[i]^=1;
            Check(decoder.Decode(p with {Data=corrupt}).Rejected,"Corrupt serial RTU byte accepted");
        }
        var middle=Register with {Address=1};
        var block=new RtuMonitor(middle);
        pairs.Clear();
        block.Feed([1,3,0,0,0,3,5,203,1,3,6,0],3100,pairs.Add);
        block.Feed([1,0,100,0,200,92,252],3110,pairs.Add);
        p=p with {Register=middle,Data=pairs.Single()};
        Check(decoder.Decode(p).Signals.Single().Value==10,"Wrong word in observed block");
        Check(decoder.Decode(p with {Register=middle with {Address=3}}).Rejected,"Read beyond observed block");
        Check(decoder.Decode(p with {Register=middle with {MonitorOnly=false}}).Rejected,"Accepted a block as a polled reply");
        var end=Register with {Address=124};
        pairs.Clear();
        new RtuMonitor(end).Feed([1,3,0,0,0,125,133,235,1,3,250,..new byte[248],0,100,9,3],3120,pairs.Add);
        Check(decoder.Decode(p with {Register=end,Data=pairs.Single()}).Signals.Single().Value==10,"Maximum FC03 block");
    }
    static async Task<MarinePacket> Next(MarineReceiver receiver)
    {
        using var limit=new CancellationTokenSource(6000);
        while(true)
        {
            if(receiver.Read(out var p))return p!;
            await Task.Delay(5,limit.Token);
        }
    }
    static async Task Receive()
    {
        var serial=new Port{Fragment=1};
        serial.Feed("$GPRMC,123519,A,4807.038,N,01131.000,E,022.4,084.4,230394,003.1,W*6A\r\n"u8.ToArray());
        await using(var stream=new MarineReceiver(Text,serialFactory:()=>serial))
            Check(new SentenceDecoder().Decode(await Next(stream)).Signals.Any(s=>s.Metric=="navigation.sog" && s.Value==22.4),"USB text");
        Check(serial.Closed && serial is {PortName:"COM91",Format:"8N1",Baud:4800,Sent.Count:0},"Wrong serial setup or text write");
        var passive=new Port{Fragment=1,Error=SerialErrors.Parity};
        passive.Feed([..Response,..Request,..Response]);
        var connection=new LiveConnection(Listen);
        connection.Start(false,serialFactory:()=>passive);
        List<MarinePacket> packets=[];
        try
        {
            using var timeout=new CancellationTokenSource(3000);
            while(packets.Count<2){connection.Drain(packets.Add);await Task.Delay(5,timeout.Token);}
            Check(!connection.Polling && packets[0].Gap=="Parity" && packets[1].Register==Register,"Listen-only error recovery");
        }
        finally{await connection.Stop(packets.Add);}
        Check(passive is {Closed:true,Sent.Count:0,PortName:"COM91",Format:"8E1",Baud:19200},"Listen-only transmitted or port left open");
        var file=Path.Combine(Runner.OutputDirectory,"rs485-"+Guid.NewGuid()+".marine");
        using(var writer=new MarineWriter(file))foreach(var p in packets)writer.Append(p);
        var decoded=new ModbusMeter().Decode(MarineTape.Read(file,"Meter")[1]);
        Check(decoded.Kind.Contains("observed") && decoded.Signals.Single().Value==10,"USB replay lost register or source");
        foreach(bool echo in new[]{true,false})
        {
            var port=new Port{Fragment=echo?1:15,Reply=p=>{if(echo)p.Feed(Request);p.Feed(Response);}};
            await using(var receiver=new MarineReceiver(Poll,serialFactory:()=>port,allowSerialPolling:true))
            {
                var value=new ModbusMeter().Decode(await Next(receiver));
                Check(value.Signals.Single().Value==10 && value.Kind.Contains("polled"),"Polled voltage");
            }
            Check(port.Closed && port.Sent.Single().SequenceEqual(Request),"Unexpected Modbus transmission");
        }
        var busy=new Port();busy.Feed(Request);
        foreach(var port in new[]{busy,new Port{Short=true},new Port{Failure=31},new Port{Reply=p=>p.Feed([2,3,2,0,100,185,175])}})
        {
            await using(var receiver=new MarineReceiver(Poll,serialFactory:()=>port,allowSerialPolling:true))
                Check((await Next(receiver)).Gap!=null,"Line fault did not stop polling");
            Check(port.Closed && port.Sent.Count<=1,"Kept sending after error");
        }
        Check(busy.Sent.Count==0,"Poll transmitted onto a busy port");
    }
}
