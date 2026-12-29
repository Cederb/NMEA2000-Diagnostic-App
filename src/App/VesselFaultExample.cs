using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Nmea.Diagnostics;

// Synthetic UTC and test identities only. Model a supply disturbance with
// independent electrical, heading, gateway and propulsion observations.
internal static class VesselFaultExample
{
    internal static readonly DateTime Start=new(2026,1,2,12,0,0,DateTimeKind.Utc);
    internal const int LengthMs=30000;
    internal static MarinePacket[] Build(bool faulty)
    {
        List<MarinePacket> packets=[];
        DateTime Time(int ms)=>Start.AddMilliseconds(ms);
        void Nmea(int ms,int pgn,int address,byte[] payload,int sequence=0)
        {
            int priority=pgn is 127250 or 127488 or 127489?2:6;
            uint id=(uint)((priority<<26)|(pgn<<8)|address|(pgn==60928?0xff00:0));
            foreach(var frame in BenchNode.Split(payload,sequence&7,payload.Length>8))
                packets.Add(new("Bridge","nmea2000",0,Time(ms++),frame){CanId=id});
        }
        void Engine(int ms,uint id,byte[] payload)=>packets.Add(new("Engines","j1939",0,Time(ms),payload){CanId=id});
        void Gateway(int ms,string body)=>packets.Add(new("Gateway","nmea0183",0,Time(ms),
            Encoding.ASCII.GetBytes("$"+body+"*"+SentenceDecoder.Checksum(body))));
        void Claim(int ms,int address)
        {
            var name=new byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(name,BenchNode.VirtualName+(uint)address);
            Nmea(ms,60928,address,name);
        }
        void Identity(int ms,int address,string model,string version)
        {
            var product=Enumerable.Repeat((byte)255,134).ToArray();
            void Put(int pos,string text)
            {
                Encoding.ASCII.GetBytes(text).CopyTo(product,pos);
                product[pos+text.Length]=0;
            }
            BinaryPrimitives.WriteUInt16LittleEndian(product,2100);
            BinaryPrimitives.WriteUInt16LittleEndian(product.AsSpan(2),(ushort)(60000+address));
            Put(4,model);Put(36,version);Put(68,"Fixture A");Put(100,"SIM-"+address);
            Nmea(ms,126996,address,product);
        }

        Claim(0,35);Claim(2,36);Claim(4,37);
        Identity(256,35,"Test heading",faulty?"1.5":"1.4");
        Identity(279,36,"Test battery","2.1");
        Identity(308,37,"Test engine interface","3.0");
        Engine(0,0x18eeff00,[1,0,192,21,0,0,0,192]);

        // Both heading streams share a slowly turning sensor. A changed
        // delivery rate and gateway latency can be measured with matched values.
        if(faulty)Claim(16000,35);
        int headingStep=faulty?200:100,lag=faulty?150:30;
        int sid=0;
        for(int ms=300;ms+lag<=LengthMs;ms+=headingStep)
        {
            if(faulty&&ms is >=12200 and <16300)continue;
            double heading=42+ms*.003;
            int raw=(int)Math.Round(heading*Math.PI/180*10000);
            Nmea(ms,127250,35,[(byte)(sid++%253),(byte)raw,(byte)(raw>>8),255,127,255,127,252]);
            Gateway(ms+lag,FormattableString.Invariant($"IIHDT,{heading:F1},T"));
        }

        for(int ms=400;ms<=LengthMs;ms+=100)
        {
            bool sag=faulty&&ms is >=12000 and <14500;
            var battery=new byte[8];
            BinaryPrimitives.WriteInt16LittleEndian(battery.AsSpan(1),sag?(short)920:(short)1260);
            BinaryPrimitives.WriteInt16LittleEndian(battery.AsSpan(3),sag?(short)-1800:(short)-45);
            BinaryPrimitives.WriteUInt16LittleEndian(battery.AsSpan(5),29515);
            battery[7]=(byte)(ms/100%253);
            Nmea(ms,127508,36,battery);
        }
        for(int ms=350;ms<=LengthMs;ms+=100)
        {
            // SAE J1939 EEC1, SPN 190 and the corresponding translated RPM.
            int speed=1400*8;
            Engine(ms,0x0cf00400,[0,160,169,(byte)speed,(byte)(speed>>8),255,255,255]);
            if((ms-350)%200==0)
            {
                int rpm=1400*4;
                Nmea(ms+15,127488,37,[0,(byte)rpm,(byte)(rpm>>8),255,255,127,255,255]);
            }
            if((ms-350)%1000==0)Gateway(ms+55,"ERRPM,E,1,1400,0,A");
        }
        for(int ms=600;ms<=LengthMs;ms+=500)
        {
            bool low=faulty&&ms is >=12100 and <14600;
            var dynamicData=Enumerable.Repeat((byte)255,26).ToArray();
            dynamicData[0]=0;
            BinaryPrimitives.WriteUInt16LittleEndian(dynamicData.AsSpan(1),3200);
            BinaryPrimitives.WriteUInt16LittleEndian(dynamicData.AsSpan(3),3662);
            BinaryPrimitives.WriteUInt16LittleEndian(dynamicData.AsSpan(5),35615);
            BinaryPrimitives.WriteInt16LittleEndian(dynamicData.AsSpan(7),low?(short)930:(short)1370);
            BinaryPrimitives.WriteInt16LittleEndian(dynamicData.AsSpan(9),47);
            BinaryPrimitives.WriteUInt32LittleEndian(dynamicData.AsSpan(11),36000+(uint)(ms/1000));
            dynamicData[20]=low?(byte)32:(byte)0;
            dynamicData[21]=dynamicData[22]=dynamicData[23]=0;
            dynamicData[24]=39;dynamicData[25]=40;
            // Last frame delivers status at exactly 12.100 / 14.600 s.
            Nmea(ms-3,127489,37,dynamicData,ms/500);
        }
        var counters=new Dictionary<string,long>();
        return packets.OrderBy(p=>p.Utc).Select(p=>p with {Sequence=counters[p.Network]=counters.GetValueOrDefault(p.Network)+1}).ToArray();
    }
}
