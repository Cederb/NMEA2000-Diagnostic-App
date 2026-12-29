using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Nmea.Diagnostics;

internal sealed record BenchBurst(int Ms,int Address,int Pgn,uint Id,byte[][] Parts);

// The two local identities are for isolated simulation. A qualified fixture must supply
// its own assigned identity. Received NAMEs are never used as our identity.
internal sealed class BenchNode(int address,ulong name,string model,bool engine)
{
    internal const ulong VirtualName=0xC082A0FFE0001234;
    internal int Address=>address;
    internal bool Contested {get;private set;}
    internal bool Ready(int ms)=>claimAt>=0 && !Contested && ms-claimAt>=250;
    int claimAt=-1,lastBeat=-60000,counter;
    readonly Dictionary<int,int> sequences=[];
    readonly Dictionary<(int,int),int> lastReply=[];
    internal BenchBurst Claim(int ms)
    {
        if(Contested)throw new InvalidOperationException("Address conflict. Stop and choose a free address.");
        claimAt=ms;
        var payload=new byte[8];
        BinaryPrimitives.WriteUInt64LittleEndian(payload,name);
        return Encode(ms,60928,payload);
    }
    internal BenchBurst? Heartbeat(int ms)
    {
        if(!Ready(ms)||ms-lastBeat<60000)return null;
        lastBeat=ms;
        return Encode(ms,126993,[0x60,0xea,(byte)(counter++%253),0xcc,255,255,255,255]);
    }
    internal BenchBurst Request(int ms,int destination,int pgn)
    {
        if(!Ready(ms)||destination is <0 or >253 || destination==address || pgn is not (60928 or 126996 or 126464))
            throw new InvalidOperationException("Discovery permits only addressed identity and PGN list queries after claiming.");
        return Encode(ms,59904,[(byte)pgn,(byte)(pgn>>8),(byte)(pgn>>16)],destination);
    }
    internal BenchBurst[] Receive(int ms,uint id,ReadOnlySpan<byte> bytes)
    {
        var h=Header.Decode(id,true)!;
        // Local echoes must be removed by the interface before this boundary.
        if(h.Source==address){Contested=true;return [];}
        if(!Ready(ms)||h.Pgn!=59904||h.Destination!=address && h.Destination!=255 ||
            h.Source>=254||bytes.Length!=3)return [];
        int pgn=bytes[0]|bytes[1]<<8|bytes[2]<<16;
        if(pgn is not (60928 or 126996 or 126464))return [];
        if(lastReply.TryGetValue((h.Source,pgn),out int prev)&&ms-prev<1000)return [];
        lastReply[(h.Source,pgn)]=ms;
        if(pgn==60928)
        {
            byte[] data=new byte[8];BinaryPrimitives.WriteUInt64LittleEndian(data,name);
            return [Encode(ms,pgn,data)];
        }
        if(pgn==126996)
        {
            var b=Enumerable.Repeat((byte)255,134).ToArray();
            void Put(int pos,string text)
            {
                var value=Encoding.ASCII.GetBytes(text);
                value.AsSpan(0,Math.Min(31,value.Length)).CopyTo(b.AsSpan(pos));
                b[pos+Math.Min(31,value.Length)]=0;
            }
            Put(4,model);Put(36,"Preview 42");Put(68,"Isolated test");Put(100,"TEST-"+address);
            return [Encode(ms,pgn,b)];
        }
        static byte[] List(byte type,int[] pgns)=>[type,..pgns.SelectMany(p=>new byte[]{(byte)p,(byte)(p>>8),(byte)(p>>16)})];
        return [Encode(ms,126464,List(0,engine?[59904,60928,126464,126993,126996,127488,127489]:
            [59904,60928,126464,126993,126996])),Encode(ms,126464,List(1,[59904,60928,126464,126993,126996]))];
    }
    internal BenchBurst Telemetry(int ms,BenchMessage m)
    {
        if(!engine||!Ready(ms)||!(m.Pgn==127488&&m.Payload.Length==8||m.Pgn==127489&&m.Payload.Length==26)||
            m.Instance is <0 or >1||m.Payload[0]!=m.Instance)
            throw new InvalidOperationException("Invalid engine telemetry or unresolved address.");
        return Encode(ms,m.Pgn,m.Payload);
    }
    BenchBurst Encode(int ms,int pgn,byte[] payload,int destination=255)
    {
        int priority=pgn switch{127488 or 127489=>2,126993=>7,_=>6};
        uint id=(uint)((priority<<26)|(pgn<<8)|address|(pgn is 59904 or 60928?destination<<8:0));
        bool fast=payload.Length>8 || pgn is 126996 or 126464;
        int seq=sequences.GetValueOrDefault(pgn);
        if(fast)sequences[pgn]=(seq+1)&7;
        return new(ms,address,pgn,id,Split(payload,seq,fast));
    }
    internal static byte[][] Split(byte[] payload,int seq,bool fast)
    {
        if(!fast)return [[..payload]];
        List<byte[]> parts=[];
        for(int pos=0;pos<payload.Length;)
        {
            var b=Enumerable.Repeat((byte)255,8).ToArray();
            b[0]=(byte)(seq<<5|parts.Count);
            int header=pos==0?2:1;
            if(pos==0)b[1]=(byte)payload.Length;
            int n=Math.Min(8-header,payload.Length-pos);
            payload.AsSpan(pos,n).CopyTo(b.AsSpan(header));
            parts.Add(b);pos+=n;
        }
        return parts.ToArray();
    }
}
