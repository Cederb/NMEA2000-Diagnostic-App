using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace Nmea.Diagnostics;

internal static class EngineDemo
{
    internal static void Write(string path)
    {
        using var output=new StreamWriter(new FileStream(path,FileMode.CreateNew,FileAccess.Write),new UTF8Encoding(false));
        output.WriteLine(CsvRecorder.CanHeader);
        var config=new CanSettings(new(250,true),"j1939");
        var context=new AdapterContext("SYNTHETIC") { Can=config };
        var origin=new DateTime(2026,1,1,12,0,0,DateTimeKind.Utc);
        int sequence=0;
        void Send(int time,int source,uint id,byte[] bytes)
        {
            var f=new Frame(Guid.Empty,++sequence,origin.AddMilliseconds(time),time*TimeSpan.TicksPerMillisecond,
                context,id+(uint)source,true,false,8,bytes);
            output.WriteLine(CsvRecorder.FormatRow(f,time/1000d,"")+CsvRecorder.CanColumns(config));
        }
        void Broadcast(int time,int source,int pgn,byte[] payload)
        {
            int count=(payload.Length+6)/7;
            Send(time,source,0x18ECFF00,[32,(byte)payload.Length,0,(byte)count,255,(byte)pgn,(byte)(pgn>>8),0]);
            for(int i=0;i<count;i++)
            {
                var chunk=new byte[8];
                Array.Fill(chunk,(byte)255);
                chunk[0]=(byte)(i+1);
                Array.Copy(payload,7*i,chunk,1,Math.Min(7,payload.Length-7*i));
                Send(time+(i+1)*60,source,0x18EBFF00,chunk);
            }
        }
        for(int sa=0;sa<2;sa++)
        {
            int t=sa*500;
            var bytes=new byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(bytes,0xC000000000000001UL|((sa==0?174UL:10UL)<<21));
            Send(t,sa,0x18EEFF00,bytes);
            Broadcast(t+20,sa,65259,Encoding.ASCII.GetBytes(sa==0 ?
                "Volvo Penta*D12*SIM-001*Port*" : "Cummins*QSM11*SIM-002*Starboard*"));
            Send(t+400,sa,0x18FECB00,[0,255,168,0,4,2,255,255]);
        }
        for(int second=1;second<=30;second++)
        {
            for(int sa=0;sa<2;sa++)
            {
                int t=second*1000+sa*200;
                int rpm=(1250+second*20-sa*40)*8;
                int rate=(16+second-sa*2)*20;
                Send(t,sa,0x0CF00400,[0,160,169,(byte)rpm,(byte)(rpm>>8),255,255,255]);
                Send(t,sa,0x0CF00300,[255,148,(byte)(41+second-sa*4),255,255,255,255,255]);
                bool alarm=sa==0 && second>=24;
                Send(t,sa,0x18FEEE00,[(byte)(alarm?145:112+second/2-sa*3),83,0x20,0x2E,255,255,90,255]);
                Send(t,sa,0x18FEEF00,[95,255,210,(byte)(alarm?25:95+sa*6),0,125,55,240]);
                Send(t,sa,0x18FEF200,[(byte)rate,(byte)(rate>>8),255,255,255,255,110,255]);
                Send(t,sa,0x18FEE500,[0x40,0x9C,0,0,0x90,0x42,0x03,0]);
                Send(t,sa,0x18FEF700,[255,255,255,255,0x2E,2,255,255]);
                if(alarm) Broadcast(t,sa,65226,[4,255,110,0,16,1,100,0,18,3]);
                else Send(t,sa,0x18FECA00,[0,255,0,0,0,0,255,255]);
            }
        }
    }
}
