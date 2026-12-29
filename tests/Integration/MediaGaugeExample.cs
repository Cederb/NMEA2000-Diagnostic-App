using System;
using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

// A reproducible example for checking the displayed response and audio against a
// known network transition. Each tick is 100 ms. No physical inputs or outputs.
internal static class MediaGaugeExample
{
    internal static readonly DateTime Start=new(2026,1,1,12,0,0,DateTimeKind.Utc);
    static int Heading(int tick)=>20+2*Math.Clamp(Math.Min(tick-10,110-tick),0,40);
    internal static string Create()
    {
        string folder=Directory.CreateDirectory(Path.Combine(Runner.OutputDirectory,"Heading-delay")).FullName;
        string path=Path.Combine(folder,"Heading.marine");
        using var bus=new MarineWriter(path);
        bus.ExpectMedia(3);
        using var media=new MediaWriter(path,bus.RunId);
        for(int i=0;i<=120;i++)
        {
            DateTime utc=Start.AddMilliseconds(100*i);
            int raw=(int)Math.Round(Heading(i)*Math.PI*10000/180);
            bus.Append(new MarinePacket("Test compass","nmea2000",i+1,utc,
                [(byte)i,(byte)raw,(byte)(raw>>8),255,127,255,127,252]){CanId=0x09F11228});
            media.Offer(new(MediaKind.Video,i+1,utc,100,Dial(Heading(i-3))));
            byte[] pcm=new byte[3200];
            if(i is 48 or 49 or 52 or 53)
                for(int sample=0;sample<1600;sample++)
                {
                    int t=i%2*1600+sample;
                    double fade=Math.Min(1,Math.Min(t,3199-t)/80d);
                    short value=(short)(5600*fade*Math.Sin(2*Math.PI*880*t/16000));
                    BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(2*sample),value);
                }
            media.Offer(new(MediaKind.Audio,i+1,utc,100,pcm));
        }
        media.FinishAsync().GetAwaiter().GetResult();
        bus.FinishAsync().GetAwaiter().GetResult();
        Check(media.Progress is {Saved:242,Dropped:0,Gaps:0},"Example lost samples");
        using var read=MediaArchive.Open(path,bus.RunId)!;
        var replay=FleetReplay.Open([path],false,default);
        var run=new MarineRun();
        var trigger=Start.AddMilliseconds(4500);
        replay.Advance(run,trigger);
        Check(run.Signals.Any(v=>v.Value is double heading&&Math.Abs(heading-90)<0.1),"The test bus must reach 90 degrees at 4.5 s");
        var alarm=trigger.AddMilliseconds(300);
        Check(MediaAudio.Level(read.At(MediaKind.Audio,alarm)!.Data).Peak>0.15&&
            MediaAudio.Level(read.At(MediaKind.Audio,alarm.AddTicks(-1))!.Data).Peak==0,"Alarm time");
        // Inspect the needle at radius 69 px. JPEG encoders and font rasterization
        // need not reproduce identical bitstreams when rendering the same dial.
        using var early=MediaReview.Decode(read.At(MediaKind.Video,trigger)!);
        using var late=MediaReview.Decode(read.At(MediaKind.Video,alarm)!);
        Check(early.GetPixel(249,173).G>150&&early.GetPixel(249,180).G<80&&
            late.GetPixel(249,173).G<80&&late.GetPixel(249,180).G>150,"Gauge response time");
        return path;
    }

    static byte[] Dial(int degrees)
    {
        using var image=new Bitmap(640,360);
        using var g=Graphics.FromImage(image);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        g.Clear(Color.FromArgb(8,26,40));
        using var label=new Font("Segoe UI",16,FontStyle.Bold,GraphicsUnit.Pixel);
        using var mark=new Font("Segoe UI",19,FontStyle.Bold,GraphicsUnit.Pixel);
        using var number=new Font("Segoe UI",84,FontStyle.Bold,GraphicsUnit.Pixel);
        using var light=new SolidBrush(Color.FromArgb(174,209,221));
        using var aqua=new SolidBrush(Color.FromArgb(67,221,202));
        using var amber=new SolidBrush(Color.FromArgb(255,185,80));
        using var line=new Pen(Color.FromArgb(45,76,93),2);
        using var fine=new Pen(light,1.3f);
        using var major=new Pen(Brushes.White,3);
        using var center=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center};
        void Text(string s,Font font,Brush b,float x,float y)=>g.DrawString(s,font,b,x,y,center);
        PointF Point(double angle,float radius)
        {
            double theta=angle*Math.PI/180;
            return new(180+(float)Math.Sin(theta)*radius,180-(float)Math.Cos(theta)*radius);
        }
        g.DrawEllipse(line,25,25,310,310);
        for(int i=0;i<360;i+=5)
        {
            bool cardinal=i%90==0;
            g.DrawLine(i%30==0?major:fine,Point(i,148),Point(i,i%30==0?132:141));
            if(i%30==0)
            {
                var p=Point(i,112);
                Text(cardinal?"NESW"[i/90].ToString():i.ToString(),cardinal?mark:label,cardinal?Brushes.White:light,p.X,p.Y);
            }
        }
        g.FillPolygon(aqua,new PointF[]{Point(degrees,95),Point(degrees+90,12),Point(degrees-90,12)});
        g.FillPolygon(light,new PointF[]{Point(degrees+180,51),Point(degrees+90,12),Point(degrees-90,12)});
        g.FillEllipse(Brushes.White,172,172,16,16);
        g.DrawLine(line,356,42,356,318);
        Text("TRUE HEADING",mark,light,495,79);
        Text($"{degrees:D3}°",number,Brushes.White,495,148);
        Text(degrees>=90?"90° LIMIT REACHED":"BELOW 90° LIMIT",label,degrees>=90?amber:aqua,495,221);
        g.DrawLine(line,390,263,600,263);
        Text("SIMULATED DISPLAY",label,light,495,291);
        using var buffer=new MemoryStream();
        image.Save(buffer,ImageFormat.Jpeg);
        return buffer.ToArray();
    }
}
