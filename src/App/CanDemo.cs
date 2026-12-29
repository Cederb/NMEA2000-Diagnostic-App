using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace Nmea.Diagnostics;

internal static class CanDemo
{
    // One deterministic mixed-width trace for both the demo and the distributable CSV.
    internal static void Write(string path)
    {
        using var output=new StreamWriter(new FileStream(path,FileMode.CreateNew,FileAccess.Write),new UTF8Encoding(false));
        output.WriteLine(CsvRecorder.CanHeader);
        var can=new CanSettings(new(250,false),"jk-v21");
        var context=new AdapterContext("SYNTHETIC") { Can=can };
        int sequence=0;
        var origin=new DateTime(2026,1,1,12,0,0,DateTimeKind.Utc);
        void Send(int second,uint id,byte[] bytes)
        {
            var f=new Frame(Guid.Empty,++sequence,origin.AddSeconds(second),second*TimeSpan.TicksPerSecond,
                context,id,id>0x7FF,false,8,bytes);
            output.WriteLine(CsvRecorder.FormatRow(f,second,"")+CsvRecorder.CanColumns(can));
        }
        for(int i=0;i<=30;i++)
        {
            var totals=new byte[8];
            totals[4]=76;
            BinaryPrimitives.WriteUInt16LittleEndian(totals,(ushort)(524+i/10));
            BinaryPrimitives.WriteUInt16LittleEndian(totals.AsSpan(2),(ushort)(4000+80-i));
            Send(i,0x2F4,totals);
            Send(i,0x18F128F4,[0xF0,0x02,0xDE,0x03,0x20,0x01,0x9A,0]);
            Send(i,0x18F428F4,[(byte)i,0x89,1,0,0,0,99,0]);
            Send(i,0x18F528F4,[0x13,0,0,0,0,0,0,0]);
            Send(i,0x18F228F4,[7,74,73,79,255,255,0,0]);
            Send(i,0x18F328F4,[(byte)(i is >=12 and <=16 ? 2 : 0),0,0,0,0,0,0,0]);
            for(int group=0;group<4;group++)
            {
                var cells=new byte[8];
                for(int j=0;j<4;j++)
                    BinaryPrimitives.WriteUInt16LittleEndian(cells.AsSpan(2*j),
                        (ushort)(3270+i*2/3+(group*3+j*5)%13));
                Send(i,0x18E028F4u+(uint)(group<<16),cells);
            }
        }
    }
}
