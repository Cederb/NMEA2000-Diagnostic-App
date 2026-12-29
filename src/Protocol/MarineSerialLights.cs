using System;
using System.Collections.Generic;
using System.Text;
using static Nmea.Diagnostics.VesselSystem;

namespace Nmea.Diagnostics;

public static partial class MarineSerial
{
    // Do not infer DMX boundaries from USB reads or host idle time. The receiver
    // must supply BREAK events, or one complete start-code + slots per datagram.
    sealed class DmxFramer:ISerialFramer
    {
        readonly byte[] frame=new byte[513];
        int used;
        bool discard;
        public void Feed(ReadOnlySpan<byte> data,Action<byte[]> publish,Action<string> gap)
        {
            if(discard)return;
            if(data.Length>frame.Length-used)
            {
                discard=true;
                gap("DMX512 exceeds 512 slots · check BREAK detection");
                return;
            }
            data.CopyTo(frame.AsSpan(used));
            used+=data.Length;
        }
        public void Idle(Action<byte[]> publish,Action<string> gap){ }
        public void Break(Action<byte[]> publish,Action<string> gap)
        {
            if(used!=0 && !discard)
            {
                if(frame[0]==0)publish(frame[..used]);
                else if(frame[0]!=0xcc)gap($"Unsupported DMX start code 0x{frame[0]:X2}");
            }
            used=0;discard=false;
        }
    }

    static DecodedPacket Dmx(MarinePacket p)
    {
        var b=p.Data;
        if(b.Length is <2 or >513 || b[0]!=0)return DecodedPacket.Reject("Expected DMX zero start code and 1–512 slots");
        // Share one immutable hex string between every channel in this frame.
        var metadata=p with {Data=[]};
        string wire=Convert.ToHexString(b);
        var values=new MarineValue[b.Length-1];
        int nonzero=0;
        for(int i=1;i<b.Length;i++)
        {
            if(b[i]!=0)nonzero++;
            values[i-1]=MarineInput.Reading(metadata,Switching,"DMX512","dmx.level",$"Slot {i}","",b[i],
                definition:"DMX512 · raw 0–255 · fixture mapping required",instance:i) with {RawHex=wire};
        }
        return new("DMX512",$"{values.Length} slots · {nonzero} nonzero",values);
    }

    static int RdmSize(ReadOnlySpan<byte> b,bool idle)
    {
        // Regular null-start-code DMX traffic can share this line with RDM.
        if(b[0]!=0xcc || b.Length>1 && b[1]!=1)return -2;
        if(b.Length<3)return 0;
        if(b[2]<24 || b.Length>=24 && b[23]!=b[2]-24)return -1;
        return b.Length>=b[2]+2?b[2]+2:0;
    }
    static DecodedPacket Rdm(MarinePacket p)
    {
        var b=p.Data;
        if(b.Length<26 || RdmSize(b,false)!=b.Length || (Sum(b.AsSpan(0,b.Length-2))&65535)!=Big(b,b.Length-2))
            return DecodedPacket.Reject("Invalid RDM message length, PDL or checksum");
        int cc=b[20],pid=Big(b,21),length=b[23];
        if(cc is not (0x10 or 0x11 or 0x20 or 0x21 or 0x30 or 0x31))
            return DecodedPacket.Reject("Unknown RDM command class");
        bool reply=(cc&1)!=0;
        string uid=Convert.ToHexString(b.AsSpan(reply?9:3,6));
        string fixture=$"RDM {uid[..4]}:{uid[4..]} · {Big(b,18)}";
        string operation=(cc>>4) switch {1=>"Discovery",2=>"GET",_=>"SET"};
        string description=$"{operation} {(reply?"reply":"request")} · PID {pid:X4} · transaction {b[15]}";
        List<MarineValue> values=[];
        if(reply && b[16]==2)
        {
            if(length!=2)return DecodedPacket.Reject("Invalid RDM NACK reason");
            int reason=Big(b,24);
            values.Add(MarineInput.Reading(p,Switching,fixture,"rdm.nack","NACK reason","",reason,
                definition:description,alarm:true));
            return new("RDM",$"{fixture} · {description} · NACK {reason}",values);
        }
        // Only a completed GET ACK is a reported fixture value. Requests, discovery
        // and SET/ACK_TIMER/ACK_OVERFLOW records remain visible as packet evidence.
        if(cc!=0x21 || b[16]!=0)return new("RDM",$"{fixture} · {description}",[]);
        void Add(string metric,string label,int n)=>values.Add(MarineInput.Reading(p,Switching,fixture,
            "rdm."+metric,label,"",n,definition:description));
        switch(pid)
        {
            case 0x0060 when length==19:
                Add("model","Model ID",Big(b,26));
                Add("footprint","DMX footprint",Big(b,34));
                Add("personality","Current personality",b[36]);
                if(Big(b,38)!=65535)Add("address","DMX address",Big(b,38));
                Add("subdevices","Sub-devices",Big(b,40));
                Add("sensors","Sensors",b[42]);
                break;
            case 0x0080 or 0x0081 or 0x0082 or 0x00c0 when length<=32:
                string label=pid switch {0x80=>"Model",0x81=>"Manufacturer",0x82=>"Fixture label",_=>"Firmware"};
                var name=Encoding.Latin1.GetString(b,24,length).TrimEnd('\0');
                foreach(char c in name)if(char.IsControl(c))return DecodedPacket.Reject("Invalid RDM label text");
                values.Add(MarineInput.Reading(p,Switching,fixture,$"rdm.text{pid:X4}",label,"",null,name,description));
                break;
            case 0x00f0 when length==2 && Big(b,24) is >=1 and <=512:
                Add("address","DMX address",Big(b,24));
                break;
            case 0x0201 when length==9:
                values.Add(MarineInput.Reading(p,Switching,fixture,"rdm.sensor",$"Sensor {b[24]}","raw",
                    (short)Big(b,25),definition:description+" · sensor definition required",instance:b[24]));
                break;
            case 0x1000 when length==1 && b[24]<=1:
                Add("identify","Identify mode",b[24]);
                break;
            case 0x0060 or 0x0080 or 0x0081 or 0x0082 or 0x00c0 or 0x00f0 or 0x0201 or 0x1000:
                return DecodedPacket.Reject($"Invalid RDM payload for PID {pid:X4}");
        }
        return new("RDM",$"{fixture} · {description}",values);
    }
}
