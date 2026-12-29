using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class ModbusMapTests
{
    static string Csv(params string[] rows)=>ModbusMap.Header+"\n"+string.Join('\n',rows);
    static MeterRegister Map(params string[] rows)=>ModbusMapEditor.Meter(Csv(rows));
    static MeterRegister Sample()=>Map("2,1,7,BOOL,BE,switch.pump,,1,0,0=Off|1=Running","2,1,8,BOOL,BE,switch.alarm,,1,0,0=Clear|1=!High level",
        "3,2,9,BOOL,BE,switch.float,,1,0,","4,3,200,U16,BE,battery.voltage,V,0.1,0,",
        "4,3,201,S16,BE,battery.current,A,0.01,0,","5,4,0,F32,SWAP,shore.voltage,V,1,0,");
    static void Reject(Action action)
    {
        try{action();}catch(ArgumentException){return;}
        throw new Exception("Invalid Modbus operation accepted");
    }
    static MarinePacket Pair(MeterRegister meter,byte[] command,byte[] reply)=>new("Modbus","modbus",1,DateTime.UtcNow,[..command,..reply]){Register=meter};
    static byte[] Crc(params byte[] data)
    {
        int crc=65535;
        foreach(byte b in data)
        {
            crc^=b;
            for(int i=0;i<8;i++)crc=(crc&1)!=0?(crc>>1)^0xa001:crc>>1;
        }
        return [..data,(byte)crc,(byte)(crc>>8)];
    }
    static byte[] Tcp(byte[] request,params byte[] values)=>[request[0],request[1],0,0,0,(byte)(3+values.Length),
        request[6],request[7],(byte)values.Length,..values];
    internal static void Run()
    {
        Validation();Decode();Monitoring();Profiles();Editor();
        Task.Run(async()=>await Task.WhenAll(Loopback(false,false),Loopback(true,false),Loopback(true,true),Serial()))
            .WaitAsync(TimeSpan.FromSeconds(18)).GetAwaiter().GetResult();
    }

    static void Validation()
    {
        string row="1,3,0,U16,BE,battery.voltage,V,1,0,";
        foreach(string bad in new[]{row.Replace("1,3,","0,3,"),row.Replace("1,3,","1,5,"),row.Replace("1,3,","1,1,"),
            row.Replace("0,U16","65535,U32"),row.Replace("U16","BOOL"),row.Replace("BE","XX"),
            row.Replace("V,1","V,0"),row.Replace("V,1","V,NaN"),row+"bad",row+"0=x|0=y",row+",ignored",
            row.Replace("battery","=cmd")})
            Reject(()=>Map(bad));
        Reject(()=>Map(row,row));Reject(()=>Map(new string('x',8193)));
        var many=Enumerable.Range(0,65).Select(i=>$"1,3,{i},U16,BE,x{i},,1,0,").ToArray();
        Reject(()=>Map(many));
        var last=Map(many[..64]);
        Check(ModbusMeter.Plan(last).Blocks.Single().Count==64,"64-point map");
        Reject(()=>ModbusMeter.Validate(Map(row.Replace("1,3,","248,3,")) with {SerialRtu=true}));
        Reject(()=>ModbusMeter.Validate(Sample() with {MonitorOnly=true}));
        Reject(()=>ModbusMeter.Validate(ModbusMapEditor.Meter(ModbusMap.Inventory)));
        Reject(()=>ModbusMeter.Request(1,ModbusMapEditor.Meter(ModbusMap.Inventory) with {SerialRtu=true,MonitorOnly=true}));
        Reject(()=>ModbusMeter.Request(2,Sample(),4));
        var map=Sample();
        Check(ModbusMeter.Plan(map).Blocks.SequenceEqual(new ModbusRead[]{new(2,1,7,2),new(3,2,9,1),new(4,3,200,2),new(5,4,0,2)}),"Group by device and adjacent range");
        var options=new InputOptions("Meter","modbus",InputOptions.Usb485,"COM99",0,9600,Register:map with {SerialRtu=true,MonitorOnly=true}){LineFormat="8E1"};
        var setup=new VesselSetup("Generator",[options]);
        string path=Path.Combine(Runner.OutputDirectory,Guid.NewGuid()+".json");
        setup.Save(path);
        Check(VesselSetup.Load(path).Inputs.Single()==options,"Map snapshot changed on restore");
    }
    static void Decode()
    {
        var meter=Sample();
        var decoder=new ModbusMeter();
        var reads=new List<MarinePacket>();
        byte[][] values=[[3],[1],[0,127,255,156],[0,0,67,102]];
        for(int i=0;i<values.Length;i++)
        {
            var cmd=ModbusMeter.Request(123,meter,i);
            var pair=Pair(meter,cmd,Tcp(cmd,values[i])) with {Sequence=i+1,ModbusLatencyMs=12.5};
            reads.Add(pair);
            var decoded=decoder.Decode(pair);
            Check(!decoded.Rejected && decoded.Summary.Contains("ms"),"Modbus response and latency missing");
            var corrupt=pair.Data.ToArray();corrupt[13]++;
            Check(decoder.Decode(pair with {Data=corrupt}).Rejected,"Accepted wrong TCP transaction");
            Check(decoder.Decode(Pair(meter,cmd,[0,123,0,0,0,3,cmd[6],(byte)(cmd[7]|0x80),2])).Summary.Contains("exception 2"),"Exception code");
        }
        var file=Path.Combine(Runner.OutputDirectory,Guid.NewGuid()+".marine");
        using(var writer=new MarineWriter(file))foreach(var pair in reads)writer.Append(pair);
        var run=new MarineRun();
        foreach(var p in MarineTape.Read(file,"Modbus"))run.Accept(p);
        run.Publish(reads[^1].Utc);
        Check(run.Signals.Length==6 && run.Signals.Single(s=>s.Metric=="switch.alarm") is {Alarm:true,Text:"High level"} &&
            run.Signals.Single(s=>s.Metric=="shore.voltage").Value==230 &&
            run.Signals.Single(s=>s.Metric=="battery.current").Value==-1,"Map replay or signal identity");
        MarineValue Word(string type,string order,byte[] data)
        {
            var m=Map($"1,3,0,{type},{order},sensor.value,,1,0,");
            var req=ModbusMeter.Request(0,m);
            return decoder.Decode(Pair(m,req,Tcp(req,data))).Signals.Single();
        }
        Check(Word("S32","LE",[254,255,255,255]).Value==-2,"Signed 32");
        Check(Word("U32","BYTE",[0,0,9,0]).Value==9,"Byte swap");
        Check(Word("F64","BE",[63,248,0,0,0,0,0,0]).Value==1.5,"Float 64");
        Check(Word("S64","SWAP",[255,254,255,255,255,255,255,255]).Value==-2,"Signed 64");
        Check(Word("U64","BE",[255,255,255,255,255,255,255,255]).Text=="18446744073709551615","Exact unsigned 64");
        Check(Word("BIT15","BYTE",[0,128]).Value==1,"Word bitfield");
    }
    static void Monitoring()
    {
        var meter=Sample() with {SerialRtu=true,MonitorOnly=true};
        var monitor=new RtuMonitor(meter);
        List<byte[]> pairs=[];
        monitor.Feed([..Crc(2,1,0,0,0,9),..Crc(2,1,2,128,1),..Crc(3,2,0,8,0,2),..Crc(3,2,1,2)],10,pairs.Add);
        Check(pairs.Count==2,"FC01 and FC02 acquisition");
        var decoder=new ModbusMeter();
        var first=Pair(meter,pairs[0],[]);
        Check(decoder.Decode(first).Signals.All(s=>s.Value==1),"Bit numbering across bytes");
        Check(decoder.Decode(first with {Register=meter with {MonitorOnly=false}}).Rejected,"Unexpected polling block accepted");
        var inventory=meter with {Map=ModbusMap.Inventory};
        var all=new RtuMonitor(inventory);
        byte[] request=Crc(247,2,0,0,7,208);
        byte[] response=Crc([247,2,250,..new byte[250]]);
        all.Feed([..request,..response],100,pairs.Add);
        Check(pairs.Count==3 && decoder.Decode(Pair(inventory,pairs.Last(),[])).Signals.Single().Source=="Unit 247","Discovery of maximum FC02");
        all.Feed([..Crc(12,6,0,0,0,1),..Crc(12,6,0,0,0,1)],110,pairs.Add);
        Check(pairs.Count==3,"Unexpected write function");
        List<string> gaps=[];
        all.Feed(request,120,(b,_)=>pairs.Add(b),gaps.Add);
        all.Feed([],2121,(b,_)=>pairs.Add(b),gaps.Add);
        Check(gaps.Single().Contains("247"),"Missing passive response");
        all.Feed(response,2123,pairs.Add);
        Check(pairs.Count==3,"Expired request observed");
    }

    static void Profiles()
    {
        var profiles=ModbusMapEditor.Profiles;
        var decoder=new ModbusMeter();
        var energy=Map(profiles[0].Rows);
        var cmd=ModbusMeter.Request(2,energy);
        var readings=decoder.Decode(Pair(energy,cmd,Tcp(cmd,8,252,0,0,3,232,0,0,8,252,0,0))).Signals;
        Check(readings.Count==3 && readings[0].Value==230 && readings[1].Value==1 && readings[2].Value==230,"ET112 template");
        var over=decoder.Decode(Pair(energy,cmd,Tcp(cmd,255,255,127,255,3,232,0,0,8,252,0,0)));
        Check(over.Signals[0] is {Value:null,Validity:FieldValidity.Unavailable,Text:"Overflow"} && over.Signals[1].Value==1,"ET112 overflow");
        var fuel=Map(profiles[1].Rows);
        cmd=ModbusMeter.Request(3,fuel);
        Check(Math.Abs(decoder.Decode(Pair(fuel,cmd,Tcp(cmd,4,133))).Signals.Single().Value!.Value-57.85)<1e-8,"DFM flow");
        cmd=ModbusMeter.Request(4,fuel,1);
        readings=decoder.Decode(Pair(fuel,cmd,Tcp(cmd,0,65,0,1,19,40))).Signals;
        Check(readings[0].Value==25 && Math.Abs(readings[1].Value!.Value-70.44)<1e-8,"DFM temperature and total");
        Check(ModbusMeter.Plan(Map(profiles[2].Rows)).Blocks.Count==2,"DSE generator contiguous ranges");
        Reject(()=>Map(profiles[3].Rows));
    }
    static async Task<MarinePacket> Next(MarineReceiver receiver,CancellationToken cancel)
    {
        while(true)
        {
            if(receiver.Read(out var p))return p!;
            await Task.Delay(5,cancel);
        }
    }
    static async Task Loopback(bool tunnel,bool monitor)
    {
        using var limit=new CancellationTokenSource(9000);
        var cancel=limit.Token;
        using var server=new TcpListener(IPAddress.Loopback,0);server.Start();
        var register=Sample() with {RtuOverTcp=tunnel,MonitorOnly=monitor};
        var input=new InputOptions("Pilot","modbus","TCP","127.0.0.1",((IPEndPoint)server.LocalEndpoint).Port,0,Register:register);
        await using var receiver=new MarineReceiver(input);
        using var remote=await server.AcceptTcpClientAsync(cancel);
        var network=remote.GetStream();
        for(int i=0;i<2;i++)
        {
            byte[] expected=ModbusMeter.Request((ushort)(i+1),register,i);
            if(monitor)await network.WriteAsync(expected,cancel);
            else
            {
                byte[] sent=new byte[expected.Length];
                await network.ReadExactlyAsync(sent,cancel);
                Check(sent.SequenceEqual(expected),"Mapped polling order");
            }
            byte[] answer=tunnel?Crc(expected[0],expected[1],1,1):Tcp(expected,1);
            await network.WriteAsync(answer.AsMemory(0,2),cancel);
            await network.WriteAsync(answer.AsMemory(2),cancel);
            var packet=await Next(receiver,cancel);
            Check(packet.Gap==null && !new ModbusMeter().Decode(packet).Rejected && (monitor || packet.ModbusLatencyMs>=0),"TCP read");
            if(monitor)Check(remote.Available==0,"Passive listener sent data");
        }
    }
    sealed class SerialPort : IRs485Port
    {
        internal readonly Queue<byte> Rx=[];
        internal int Sent;
        public void Open(string port){}
        public void ConfigureRs485(int baud,string format){}
        public ReceiveStatus Query()=>new(Rx.Count);
        public int Read(byte[] buffer,int count){buffer[0]=Rx.Dequeue();return 1;}
        public int Write(byte[] request)
        {
            Check(request.SequenceEqual(Crc(1,4,0,0,0,6)),"Unexpected USB read");
            foreach(var b in request.Concat(Crc(1,4,12,8,252,0,0,3,232,0,0,8,252,0,0)))Rx.Enqueue(b);
            Sent++;return request.Length;
        }
        public void Dispose(){}
    }
    static async Task Serial()
    {
        using var limit=new CancellationTokenSource(6000);
        var register=Map(ModbusMapEditor.Profiles[0].Rows) with {SerialRtu=true};
        var port=new SerialPort();
        var input=new InputOptions("AC","modbus",InputOptions.Usb485,"COM99",0,9600,Register:register){LineFormat="8N1"};
        await using var receiver=new MarineReceiver(input,serialFactory:()=>port,allowSerialPolling:true);
        var packet=await Next(receiver,limit.Token);
        Check(new ModbusMeter().Decode(packet).Signals.Count==3 && packet.ModbusLatencyMs>=0 && port.Sent==1,"Active USB FC04 block");
    }
    static void Editor()
    {
        using var editor=new ModbusMapEditor(ViewStyle.For(false),null);
        editor.ShowInTaskbar=false;editor.StartPosition=FormStartPosition.Manual;editor.Location=new Point(-27000,-27000);
        editor.Show();
        T Item<T>(string name) where T:Control=>(T)editor.Controls.Find(name,true).Single();
        Item<Button>("ModbusAppend").PerformClick();
        var fields=Item<DataGridView>("ModbusFields");
        Check(fields.Rows.Count==3,"Load profile");
        Item<ComboBox>("ModbusProfile").SelectedIndex=1;Item<Button>("ModbusAppend").PerformClick();
        Check(fields.Rows.Count==6,"Append second device");
        var choice=Item<CheckBox>("ModbusObserve");choice.Checked=true;
        Check(!fields.Enabled,"Observer should not edit map");choice.Checked=false;
        VesselWorkspaceTests.Render(editor,"modbus-register-map");
        Item<Button>("ModbusUse").PerformClick();
        Check(editor.Result!=null && ModbusMap.Parse(editor.Result).Blocks.Count==3,"Save map editor");
        editor.Close();
    }
}
