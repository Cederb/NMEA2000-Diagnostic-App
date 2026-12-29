using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace Nmea.Diagnostics;

// These are passive byte-stream decoders. Serial settings are suggestions,
// not a promise of electrical compatibility with a particular adapter.
public static partial class MarineSerial
{
    sealed record Profile(string Label,int Baud,string Format,Func<IMarineDecoder> Decoder,Func<ISerialFramer> Framer);
    static readonly Dictionary<string,Profile> Profiles=new(StringComparer.Ordinal)
    {
        ["gill"]=new("Gill WindSonic · ASCII",9600,"8N1",()=>new Stateless(Gill),()=>new Scanner(GillSize)),
        ["fastnet"]=new("B&G Fastnet · broadcast",28800,"8O2",()=>new Stateless(Fastnet),()=>new Scanner(FastnetSize)),
        ["j1587"]=new("J1587 · J1708 interface",9600,"8N1",()=>new Stateless(J1587),()=>new Scanner(J1587Size)),
        ["tqbus"]=new("Torqeedo TQ Bus · telemetry",19200,"8N1",()=>new Torque(),()=>new Scanner(TorqueSize)),
        ["lls"]=new("Omnicomm LLS · tank level",19200,"8N1",()=>new Stateless(p=>Fuel(p,false)),()=>new Scanner((b,idle)=>FuelSize(b,idle,false))),
        ["dfm"]=new("Technoton DFM COM · fuel flow",9600,"8N1",()=>new Stateless(p=>Fuel(p,true)),()=>new Scanner((b,idle)=>FuelSize(b,idle,true))),
        ["dmx"]=new("DMX512 · lighting slots",250000,"8N2",()=>new Stateless(Dmx),()=>new DmxFramer()),
        ["rdm"]=new("RDM · fixture diagnostics",250000,"8N2",()=>new Stateless(Rdm),()=>new Scanner(RdmSize))
    };
    public static string[] Keys=>[..Profiles.Keys];
    static Profile Lookup(string key)=>Profiles.TryGetValue(key,out var profile)?profile:
        throw new ArgumentException("Unknown serial instrument profile.",nameof(key));
    public static string Label(string key)=>Lookup(key).Label;
    public static int Baud(string key)=>Lookup(key).Baud;
    public static string Format(string key)=>Lookup(key).Format;
    public static IMarineDecoder Create(string key)=>Lookup(key).Decoder();
    public static ISerialFramer Framer(string key)=>Lookup(key).Framer();

    sealed class Stateless(Func<MarinePacket,DecodedPacket> decode):IMarineDecoder
    {
        public DecodedPacket Decode(MarinePacket packet)=>decode(packet);
    }

    // Positive = complete frame. Zero = incomplete. Discard noise (-1) or a known delimiter (-2).
    delegate int FrameSize(ReadOnlySpan<byte> data,bool idle);
    sealed class Scanner(FrameSize size):ISerialFramer
    {
        readonly byte[] window=new byte[512];
        int used,skipped;
        public void Feed(ReadOnlySpan<byte> data,Action<byte[]> publish,Action<string> gap)
        {
            foreach(byte b in data)
            {
                window[used++]=b;
                Drain(false,publish,gap);
            }
        }
        public void Idle(Action<byte[]> publish,Action<string> gap)=>Drain(true,publish,gap);
        void Drain(bool idle,Action<byte[]> publish,Action<string> gap)
        {
            void Report()
            {
                if(skipped!=0){gap($"Skipped {skipped} unframed bytes");skipped=0;}
            }
            while(used>0)
            {
                int count=size(window.AsSpan(0,used),idle);
                if(count==0 && !idle && used<window.Length)return;
                if(count<=0)
                {
                    if(count!=-2 && ++skipped>=4096)Report();
                    count=1;
                }
                else
                {
                    Report();
                    publish(window[..count]);
                }
                used-=count;
                window.AsSpan(count,used).CopyTo(window);
            }
            if(idle)Report();
        }
    }

    static int Big(ReadOnlySpan<byte> bytes,int index)=>BinaryPrimitives.ReadUInt16BigEndian(bytes[index..]);
    static int Little(ReadOnlySpan<byte> bytes,int index)=>BinaryPrimitives.ReadUInt16LittleEndian(bytes[index..]);
    static int Sum(ReadOnlySpan<byte> bytes)
    {
        int value=0;
        foreach(byte b in bytes)value+=b;
        return value;
    }
    static byte Maxim(ReadOnlySpan<byte> bytes)
    {
        byte crc=0;
        foreach(byte b in bytes)
        {
            crc^=b;
            for(int bit=0;bit<8;bit++)crc=(byte)((crc>>1)^((crc&1)!=0?0x8c:0));
        }
        return crc;
    }
}
