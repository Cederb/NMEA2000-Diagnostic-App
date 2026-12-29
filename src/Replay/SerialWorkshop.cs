using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;

namespace Nmea.Diagnostics;

// Synthetic independent examples, including requests needed to interpret
// stateful replies. The workshop is a recording source, never a transmitter.
public static class SerialWorkshop
{
    const string Bank="Battery monitor",Meter="VE.Direct meter";
    public static MarinePacket[] Create()
    {
        var start=new DateTime(2026,1,1,12,0,0,DateTimeKind.Utc);
        var packets=new List<MarinePacket>();
        var seq=new Dictionary<string,long>();
        var observed=new MeterRegister(1,0,"battery.voltage",0.1){SerialRtu=true,MonitorOnly=true};
        for(int i=0;i<15;i++)
        {
            var utc=start.AddSeconds(i);
            void Add(string name,string key,byte[] data,int ms=0)
            {
                seq[name]=seq.GetValueOrDefault(name)+1;
                var stamp=utc.AddMilliseconds(ms);
                packets.Add(new(name,key,seq[name],stamp,data)
                    {Register=key=="modbus"?observed:null,ArrivalUtc=key=="ydraw"?stamp.AddMilliseconds(4):null});
            }
            static byte[] Hex(string bytes)=>Convert.FromHexString(bytes);
            string raw=$"17:33:{21+i:00}.141 R 09F80115 A0 7D E6 18 C0 05 FB D5";
            Add("Wi-Fi gateway","ydraw",Encoding.ASCII.GetBytes(raw));
            Add(Bank,"jkpb",Hex("010312A600016151"));
            Add(Bank,"jkpb",Hex("0103020048B872"),20);
            Add(Meter,"vedirecthex",Encoding.ASCII.GetBytes(i is >=3 and <10?":7FF0F004C1DD7\n":":7FF0F00201C04\n"),25);
            Add("Unknown serial",SerialProfiles.Raw,Encoding.ASCII.GetBytes(raw+"\r\n"),30);
            Add("Wind sensor","gill","\u0002Q,229,002.74,M,00,\u000316"u8.ToArray());
            Add("Sailing instruments","fastnet",Hex("FF050C01EF4141003D5141FED48D48007E34"));
            Add("Diesel","j1587",Hex("80BE401F6EB464646064B5"));
            Add("Electric outboard","tqbus",Hex("AC3003CFAD"));
            Add("Electric outboard","tqbus",Hex("AC000005DC025809C400F0012C015E1EAD"),35);
            Add("Port tank","lls",Hex("3E0106FE00012C01B7"));
            Add("Fuel flow","dfm","Q=10000.250 B=60.5 t=20"u8.ToArray());
            Add("Deck lights","dmx",[0,(byte)(i*16),(byte)(224-i*16),80]);
            Add("Lighting controller","rdm",Hex("CC011A12340000000143210000000203000000002100F0020180032B"));
            Add("House bank","pylon485","~20014642E00201FD35\r"u8.ToArray());
            Add("House bank","pylon485","~20014600B0320001040CE40CE80CED0CDA010BA5FFF6CD145DC002C3500028F277\r"u8.ToArray(),40);
            Add("JK battery","jkserial",Hex("4E57003D000000000600017906010CE4020CEE80001A81001E8200658314008480C8854B860287001389000000008A00028B0001C001000000006800000C94"));
            if(i==0)
            {
                Add("Inverter interface","vebusmk3",Hex("05FF573604006B"));
                Add("Inverter interface","vebusmk3",Hex("08FF578E9C7F8F00006A"),10);
                Add("Inverter interface","vebusmk3",Hex("05FF573605006A"),15);
                Add("Inverter interface","vebusmk3",Hex("08FF578E64808F0000A1"),20);
            }
            Add("Inverter interface","vebusmk3",Hex("0F207F9A81790C510A00010014000088BA"),45);
            Add("RTU meter","modbus",Hex("010300000001840A0103020064B9AF"),50);
        }
        return MarineTape.Merge([packets.ToArray()],false);
    }

    public static void Open(MarineRun run,FleetReplay replay,CancellationToken cancel=default)
    {
        replay.Advance(run,replay.Start.AddSeconds(1),token:cancel);
        string Soc(string name)=>run.Signals.Single(s=>s.Network==name && s.Metric=="battery.soc").Id;
        run.Diagnostics.Link(new(Soc(Bank),Soc(Meter),1,0.5));
        replay.Advance(run,replay.Start.AddSeconds(7),token:cancel);
    }
}
