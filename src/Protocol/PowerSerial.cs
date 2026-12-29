using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Text;
using static Nmea.Diagnostics.VesselSystem;

namespace Nmea.Diagnostics;

// Listeners consume the bytes observed on a bus or an adapter's host side. They never
// originate requests. Decoder state belongs to one input and is discarded on a gap.
public static partial class PowerSerial
{
    public static readonly string[] Keys=["pylon485","jkserial","jkpb","vedirecthex","vebusmk3"];
    public static string Label(string key)=>key switch
    {
        "pylon485"=>"Pylontech LV · RS485",
        "jkserial"=>"JK BMS · legacy 4E57",
        "jkpb"=>"JK-PB · RS485 Modbus",
        "vedirecthex"=>"Victron VE.Direct HEX",
        "vebusmk3"=>"Victron VE.Bus · MK2/MK3 serial",
        _=>throw new ArgumentException("Unknown power interface.")
    };
    public static int Baud(string key)=>key switch
    {
        "vedirecthex"=>19200,"vebusmk3"=>2400,"jkserial" or "jkpb" or "pylon485"=>115200,
        _=>throw new ArgumentException("Unknown power interface.")
    };
    public static string Format(string key)=>"8N1";
    public static IMarineDecoder Create(string key)=>key switch
    {
        "pylon485"=>new Pylon(),
        "jkserial"=>new LegacyJk(),
        "jkpb"=>new JkPb(),
        "vedirecthex"=>new VeHex(),
        "vebusmk3"=>new Mk(),
        _=>throw new ArgumentException("Unknown power interface.")
    };
    public static ISerialFramer Framer(string key)=>key switch
    {
        "pylon485"=>new Line((byte)'~',13),
        "vedirecthex"=>new Line((byte)':',10),
        "jkserial" or "jkpb" or "vebusmk3"=>new Binary(key),
        _=>throw new ArgumentException("Unknown power interface.")
    };

    static ushort Be(ReadOnlySpan<byte> b)=>BinaryPrimitives.ReadUInt16BigEndian(b);
    static short SignedBe(ReadOnlySpan<byte> b)=>BinaryPrimitives.ReadInt16BigEndian(b);
    static int Be24(ReadOnlySpan<byte> b)=>(b[0]<<16)|Be(b[1..]);
    static int Sum(ReadOnlySpan<byte> b)
    {
        int n=0;
        foreach(byte x in b)n+=x;
        return n;
    }
    static bool TryHex(ReadOnlySpan<byte> ascii,out byte[] payload)
    {
        payload=[];
        if(ascii.Length%2!=0 || ascii.Length>4096)return false;
        foreach(byte digit in ascii)if(!char.IsAsciiHexDigit((char)digit))return false;
        payload=Convert.FromHexString(Encoding.ASCII.GetString(ascii));
        return true;
    }
    static bool Consecutive(MarinePacket? last,MarinePacket p)=>last!=null && p.Network==last.Network &&
        p.Sequence==last.Sequence+1 && p.Utc>=last.Utc && (p.Utc-last.Utc).TotalSeconds<=2;

    sealed class Output(MarinePacket packet,string origin,string description)
    {
        readonly List<MarineValue> signals=[];
        public void Add(string metric,string label,string unit,double value,bool alarm=false,VesselSystem system=Batteries,
            long? request=null,string? detail=null)
        {
            var reading=MarineInput.Reading(packet,system,origin,metric,label,unit,value,
                definition:detail==null?description:description+" · "+detail,alarm:alarm);
            signals.Add(request is long seq?reading with {Frames=[seq,packet.Sequence]}:reading);
        }
        public void Cell(int index,int mv,long? request=null)
        {
            if(mv is >0 and <65535)Add("battery.cellVoltage",$"Cell {index}","mV",mv,request:request);
        }
        public DecodedPacket Packet(string? summary=null)=>
            new(Label(packet.Protocol),summary??$"{origin} · {signals.Count} readings",signals);
    }

    sealed class Line(byte start,byte end):ISerialFramer
    {
        readonly byte[] buffer=new byte[4096];
        int used;
        long last;
        public void Feed(ReadOnlySpan<byte> data,Action<byte[]> publish,Action<string> gap)
        {
            Idle(publish,gap);
            last=Environment.TickCount64;
            foreach(byte b in data)
            {
                if(b==start)
                {
                    if(used!=0)gap("Interrupted power message");
                    used=0;
                }
                else if(used==0)continue;
                if(used==buffer.Length){used=0;gap("Oversized power message");continue;}
                buffer[used++]=b;
                if(b!=end)continue;
                publish(buffer[..used]);
                used=0;
            }
        }
        public void Idle(Action<byte[]> publish,Action<string> gap)
        {
            if(used>0 && Environment.TickCount64-last>=2000){used=0;gap("Incomplete power message");}
        }
        public void Break(Action<byte[]> publish,Action<string> gap)
        {
            used=0;gap("Break on serial power input");
        }
    }

    // An FC03 request has eight bytes. A reply is odd-length and may also start
    // with an address-like byte count. Check the CRC of the candidate request.
    static bool Rtu(ReadOnlySpan<byte> b)=>ModbusMeter.ValidRtuCrc(b);

    sealed class Binary(string key):ISerialFramer
    {
        readonly byte[] buffer=new byte[4096];
        int used;
        long last;
        bool lost;

        // Returns -1 for an impossible start, zero for more header bytes.
        int Length(ReadOnlySpan<byte> b)
        {
            if(key=="jkserial")
            {
                if(b[0]!=0x4e || b.Length>1 && b[1]!=0x57)return -1;
                if(b.Length<4)return 0;
                int size=Be(b[2..])+2;
                return size is >=20 and <=4096?size:-1;
            }
            if(key=="vebusmk3")
            {
                int n=b[0]&0x7f;
                if(n<2 || b.Length>1 && b[1] is not (0xff or 0x20 or 0x41 or 0x3c))return -1;
                return n+2;
            }
            if(b[0] is 0 or >247)return -1;
            if(b.Length<2)return 0;
            if(b[1]==0x83)return 5;
            if(b[1]!=3)return -1;
            if(b.Length<3)return 0;
            if(b.Length>=8 && Rtu(b[..8]))return 8;
            return b[2] is >=2 and <=250 && (b[2]&1)==0?5+b[2]:8;
        }
        void Drop(int n)
        {
            used-=n;
            buffer.AsSpan(n,used).CopyTo(buffer);
        }
        void Parse(Action<byte[]> publish,Action<string> gap,bool ended)
        {
            while(used!=0)
            {
                int n=Length(buffer.AsSpan(0,used));
                if(n==0 || n>used)
                {
                    if(!ended)break;
                    n=-1;
                }
                if(n<0)
                {
                    if(!lost){gap("Serial framing lost · "+Label(key));lost=true;}
                    Drop(1);
                    continue;
                }
                byte[] frame=buffer[..n];
                bool ok=key switch
                {
                    "jkpb"=>Rtu(frame),
                    "jkserial"=>JkCheck(frame),
                    _=>Sum(frame)%256==0
                };
                if(ok || !lost)publish(frame);
                lost=!ok;
                Drop(ok?n:1);
            }
        }
        public void Feed(ReadOnlySpan<byte> data,Action<byte[]> publish,Action<string> gap)
        {
            Idle(publish,gap);
            last=Environment.TickCount64;
            foreach(byte b in data)
            {
                buffer[used++]=b;
                Parse(publish,gap,false);
            }
        }
        public void Idle(Action<byte[]> publish,Action<string> gap)
        {
            if(used!=0 && Environment.TickCount64-last>=2000)Parse(publish,gap,true);
        }
        public void Break(Action<byte[]> publish,Action<string> gap)
        {
            used=0;lost=false;gap("Break on serial power input");
        }
    }
}
