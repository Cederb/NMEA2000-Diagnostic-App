using System;
using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Threading;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class InstrumentReaderTests
{
    static DateTime At(int ms)=>VesselFaultExample.Start.AddMilliseconds(ms);
    static MediaSample Frame(int ms,byte[] picture)=>new(MediaKind.Video,ms/100+1,At(ms),100,picture);
    static byte[] Draw(Action<Graphics> paint)
    {
        using var bitmap=new Bitmap(320,180);
        using(var g=Graphics.FromImage(bitmap)){g.Clear(Color.Black);paint(g);}
        using var output=new MemoryStream();
        bitmap.Save(output,ImageFormat.Jpeg);
        return output.ToArray();
    }
    static void Reject<T>(Action action) where T:Exception
    {
        try{action();}catch(T){return;}
        throw new Exception($"Expected {typeof(T).Name}");
    }
    internal static void Run()
    {
        var areas=InstrumentRegion.Example;
        foreach(int tenths in new[]{80,92,104,115,126,133,147,158,160})
        {
            var sample=Frame(0,VesselFaultExampleTests.Display(tenths,tenths==92));
            var dial=InstrumentReader.Read(sample,areas[0]);
            Check(dial.Reliable&&dial.Value is double n&&Math.Abs(n-tenths*.1)<.06&&dial.Confidence>.65,
                $"Expected {tenths*.1} on dial · {dial}");
            var number=InstrumentReader.Read(sample,areas[1]);
            Check(number.Reliable&&number.Value==tenths/10d,$"Expected {tenths*.1} on screen · {number}");
            var lamp=InstrumentReader.Read(sample,areas[2]);
            Check(lamp.Reliable&&lamp.Text==(tenths==92?"amber":"off"),"Annunciator state and color");
        }
        var black=Draw(_=>{});
        foreach(string kind in new[]{"digits","ocr","dial"})
            Check(!InstrumentReader.Read(Frame(0,black),new(kind,10,10,160,160)).Reliable,"Missing signal guessed");
        var crossed=Draw(g=>{
            using var line=new Pen(Color.White,6);
            g.DrawLine(line,160,90,160,15);g.DrawLine(line,160,90,235,90);
        });
        Check(!InstrumentReader.Read(Frame(0,crossed),new("dial",80,10,160,160)).Reliable,"Ambiguous pointer");
        Reject<ArgumentException>(()=>InstrumentReader.Read(Frame(0,black),new("lamp",306,168,24,24)));
        Reject<ArgumentException>(()=>(areas[0] with {Width=int.MaxValue}).Validate());
        Reject<ArgumentException>(()=>(areas[0] with {AngleTo=double.NaN}).Validate());
        Reject<ArgumentException>(()=>(areas[1] with {Decimals=5}).Validate());
        Printed();
        Scan();
        Display(black);
    }
    static void Printed()
    {
        foreach(var dark in new[]{true,false})
        {
            var picture=Draw(g=>{
                if(dark)g.Clear(Color.White);
                g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
                using var font=new Font("Segoe UI",70,FontStyle.Bold,GraphicsUnit.Pixel);
                g.DrawString("12.6",font,dark?Brushes.Black:Brushes.White,8,18);
            });
            var area=new InstrumentRegion("ocr",5,15,230,110,Dark:dark);
            var result=InstrumentReader.Read(Frame(0,picture),area);
            Check(result.Reliable&&result.Value==12.6&&result.Confidence>.7,$"OCR {result}");
            Check(!InstrumentReader.Read(Frame(0,picture),area with {Decimals=2}).Reliable,"Conflicting decimal placement");
            Check(!InstrumentReader.Read(Frame(0,picture),area with {Digits=4}).Reliable,"Conflicting digit count");
        }
    }
    static void Scan()
    {
        var ring=new MediaRing();
        byte[] normal=VesselFaultExampleTests.Display(126,false),low=VesselFaultExampleTests.Display(92,true);
        for(int ms=12000;ms<15000;ms+=100)
        {
            ring.Push(Frame(ms,ms is >=12200 and <14700?low:normal));
            var data=new byte[3200];
            if(ms is 12300 or 12400 or 12700 or 12800)
                for(int i=0;i<1600;i++)BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(i*2),(short)(8000*Math.Sin(2*Math.PI*880*i/16000)));
            ring.Push(new(MediaKind.Audio,ms/100+1,At(ms),100,data));
        }
        var region=InstrumentRegion.Example[1];
        var scan=InstrumentReader.Scan(ring,region,At(12000),At(15000),default);
        Check(scan is {Reliable:30,Gaps:0,Truncated:false,Minimum:9.2,Maximum:12.6}&&scan.Readings[2].Utc==At(12200),"Known display transition");
        var heard=InstrumentReader.Sound(ring,At(12000),At(15000),.15,880,default);
        Check(heard is {Blocks:30,Gaps:0,Truncated:false,RepeatMs:400}&&heard.Pulses.Length==2&&
            heard.Pulses[0].Utc==At(12300)&&heard.Pulses.All(p=>p.DurationMs==200&&!p.Partial&&Math.Abs((p.FrequencyHz??0)-880)<10),"Alarm timing");
        Check(InstrumentReader.Sound(ring,At(12000),At(15000),.15,1200,default).Pulses.Length==0,"Wrong frequency");
        var half=InstrumentReader.Sound(ring,At(12400),At(12500),.15,null,default);
        Check(half.Pulses.Single().Partial,"Boundary observation");
        Reject<ArgumentException>(()=>InstrumentReader.Scan(ring,region,At(0),At(30001),default));
        Reject<ArgumentException>(()=>InstrumentReader.Sound(ring,At(0),At(60001),.1,null,default));
        Reject<ArgumentException>(()=>InstrumentReader.Sound(ring,At(0),At(100),.1,double.NaN,default));
        Reject<OperationCanceledException>(()=>InstrumentReader.Scan(ring,region,At(12000),At(15000),new(true)));
        int checks=0;
        Reject<InvalidDataException>(()=>InstrumentReader.Sound(ring,At(12000),At(15000),.1,null,default,()=>++checks<6));
        Reject<InvalidDataException>(()=>InstrumentReader.Scan(ring,region,At(12000),At(15000),default,()=>false));
        Check(InstrumentReader.Scan(ring,region,At(0),At(100),default) is {Truncated:true,Reliable:0,Minimum:null},"Empty window");
        var burst=new MediaRing();
        byte[] pcm=new byte[3200];
        BinaryPrimitives.WriteInt16LittleEndian(pcm,10000);
        burst.Push(new(MediaKind.Audio,1,At(0),100,pcm));
        burst.Push(new(MediaKind.Audio,3,At(200),100,pcm));
        var broken=InstrumentReader.Sound(burst,At(0),At(300),.1,null,default);
        Check(broken.Gaps==1&&broken.RepeatMs==null&&broken.Pulses.All(p=>p.Partial),"Never count pulses across loss");
    }
    static void Display(byte[] black)
    {
        var ring=new MediaRing();
        var bright=Draw(g=>g.Clear(Color.White));
        for(int i=0;i<12;i++)ring.Push(Frame(i*100,i is 7 or 8?black:bright));
        var screen=new InstrumentRegion("display",16,16,96,96);
        var scan=InstrumentReader.Scan(ring,screen,At(0),At(1100),default);
        Check(scan is {LongestStillMs:600,BlankIntervals:1,Restarts:1},"Observed blank and return sequence");
        var gap=new MediaRing();
        gap.Push(Frame(0,bright));gap.Push(Frame(100,black));gap.Push(Frame(300,bright));
        var cut=InstrumentReader.Scan(gap,screen,At(0),At(300),default);
        Check(cut is {Gaps:1,Restarts:0},"Gap mistaken for recovery");
    }
}
