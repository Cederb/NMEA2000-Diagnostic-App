using System;
using System.Buffers.Binary;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class VesselFaultExampleTests
{
    internal static void Run()
    {
        foreach(bool faulty in new[]{false,true})
        {
            var packets=VesselFaultExample.Build(faulty);
            var utc=VesselFaultExample.Start;
            string folder=Directory.CreateDirectory(Path.Combine(Runner.OutputDirectory,"Boat-investigation")).FullName;
            string path=Path.Combine(folder,faulty?"Incident.marine":"Healthy.marine");
            using(var output=new MarineWriter(path))
            {
                foreach(var p in packets)output.Append(p);
                output.ExpectMedia(3);
                using var media=new FlightCompanion(path,output.RunId,0,0);
                var normal=Display(126,false);
                var low=Display(92,false);
                var warning=Display(92,true);
                var clearing=Display(126,true);
                if(faulty)File.WriteAllBytes(Path.Combine(Runner.OutputDirectory,"preview63-voltmeter.jpg"),warning);
                for(int ms=0;ms<VesselFaultExample.LengthMs;ms+=100)
                {
                    bool lamp=faulty&&ms is >=12300 and <14800;
                    bool drop=faulty&&ms is >=12200 and <14700;
                    var image=drop?(lamp?warning:low):(lamp?clearing:normal);
                    var pcm=new byte[3200];
                    if(faulty&&ms is 12300 or 12400 or 12700 or 12800)
                    {
                        for(int i=0;i<1600;i++)
                        {
                            int sample=(ms-12300)%400*16+i;
                            double fade=Math.Clamp(Math.Min(sample,3199-sample)/80d,0,1);
                            short value=(short)(7200*fade*Math.Sin(2*Math.PI*880*sample/16000));
                            BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan(i*2),value);
                        }
                    }
                    int sequence=ms/100+1;
                    media.Write(new(MediaKind.Video,sequence,utc.AddMilliseconds(ms),100,image));
                    media.Write(new(MediaKind.Audio,sequence,utc.AddMilliseconds(ms),100,pcm));
                }
                media.Complete();
            }
            var info=MarineArchive.Inspect(path);
            Check(info.Complete&&info.Packets==packets.Length&&info.Start==utc&&info.End==utc.AddSeconds(30),"Incomplete boat recording");
            var tape=FleetReplay.Open([path],false,default);
            var run=new MarineRun();
            void Seek(int ms)=>tape.Advance(run,utc.AddMilliseconds(ms));
            MarineValue Signal(string network,string metric)=>run.Signals.Single(v=>v.Network==network&&v.Metric==metric);
            void Value(string network,string metric,double expected)
            {
                var value=Signal(network,metric);
                Check(!value.Stale&&value.Value is double n&&Math.Abs(n-expected)<.01,$"{network} {metric} · {value.Value} expected {expected}");
            }
            Seek(11999);
            Value("Bridge","battery.voltage",12.6);
            Value("Engines","engine.rpm",1400);
            Value("Bridge","engine.rpm",1400);
            Value("Gateway","engine.rpm",1400);
            Seek(12000);
            Value("Bridge","battery.voltage",faulty?9.2:12.6);
            Seek(12100);
            Check(Signal("Bridge","nmea2000.127489.Status 1").Alarm==faulty,"Low system voltage flag");
            Seek(13600);
            Check((Signal("Bridge","navigation.heading").Utc<utc.AddSeconds(12.2))==faulty,"Heading absence");
            Seek(14600);
            Check(!Signal("Bridge","nmea2000.127489.Status 1").Alarm,"Warning clear");
            Value("Bridge","battery.voltage",12.6);
            Seek(16450);
            Value("Bridge","navigation.heading",faulty?90.9:91.2);
            Value("Gateway","navigation.heading",faulty?90.9:91.2);
            Seek(30000);
            Check(run.Inputs.Length==3&&run.Inputs.All(f=>f.Rejected==0),"Rejected fixture inputs");
            var claims=packets.Count(p=>p.CanId==0x18eeff23);
            Check(claims==(faulty?2:1),"Heading address claims");
            using var recording=MediaArchive.Open(path,info.RunId)!;
            Check(recording.Track(MediaKind.Video)?.Count==300&&recording.Track(MediaKind.Audio)?.Count==300,"Missing media");
            var onset=utc.AddMilliseconds(12300);
            using var frame=MediaReview.Decode(recording.At(MediaKind.Video,onset)!);
            Check((frame.GetPixel(397,257).R>210)==faulty,"Lamp indication");
            var audio=recording.At(MediaKind.Audio,onset)!;
            Check((MediaAudio.Level(audio.Data).Peak>.2)==faulty,"Alarm onset");
            if(faulty)Check(Math.Abs((MediaHealth.Spectrum(audio.Data).Hz??0)-880)<10,"Tone frequency");
            Check(MediaAudio.Level(recording.At(MediaKind.Audio,onset.AddTicks(-1))!.Data).Peak==0,"Early alarm");
            Console.WriteLine($"{Path.GetFileName(path)} · {packets.Length} packets · 3 inputs · 300 video frames and audio blocks");
        }
    }

    // Fixed geometry makes calibrated measurements independent of font layout.
    internal static byte[] Display(int tenths,bool warning)
    {
        using var bitmap=new Bitmap(640,360);
        using var g=Graphics.FromImage(bitmap);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        g.Clear(Color.FromArgb(8,21,32));
        using var label=new Font("Segoe UI",16,FontStyle.Bold,GraphicsUnit.Pixel);
        using var scale=new Font("Segoe UI",19,FontStyle.Bold,GraphicsUnit.Pixel);
        using var center=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center};
        using var ink=new SolidBrush(Color.FromArgb(168,195,211));
        using var panel=new SolidBrush(Color.FromArgb(4,13,22));
        using var rim=new Pen(Color.FromArgb(58,86,103),2);
        using var mark=new Pen(Color.White,3);
        using var aqua=new SolidBrush(Color.FromArgb(52,236,215));
        using var needle=new Pen(aqua,7){EndCap=LineCap.Round};
        using var amber=new SolidBrush(Color.FromArgb(255,168,45));
        void Text(string s,float x,float y,Font font,Brush brush)=>g.DrawString(s,font,brush,x,y,center);
        PointF Point(double volts,float r)
        {
            double theta=(volts-12)*33.75*Math.PI/180;
            return new(174+r*(float)Math.Sin(theta),180-r*(float)Math.Cos(theta));
        }
        g.FillEllipse(panel,26,32,296,296);
        g.DrawEllipse(rim,26,32,296,296);
        for(int i=0;i<=40;i++)
        {
            double volts=8+i*.2;
            g.DrawLine(i%5==0?mark:rim,Point(volts,140),Point(volts,i%5==0?125:133));
            if(i%5!=0)continue;
            var p=Point(volts,107);
            Text(((int)volts).ToString(),p.X,p.Y,scale,Brushes.White);
        }
        Text("VOLTS",174,271,label,ink);
        g.DrawLine(needle,new PointF(174,180),Point(tenths/10d,113));
        g.FillEllipse(aqua,162,168,24,24);
        g.FillEllipse(panel,168,174,12,12);
        g.DrawLine(rim,342,36,342,324);
        Text("SUPPLY VOLTAGE   /   V",480,56,label,ink);
        g.FillRectangle(panel,355,82,250,130);
        g.DrawRectangle(rim,355,82,250,130);
        using var bright=new Pen(Color.White,8){StartCap=LineCap.Round,EndCap=LineCap.Round};
        using var dim=new Pen(Color.FromArgb(24,43,59),8){StartCap=LineCap.Round,EndCap=LineCap.Round};
        int[] digits=[63,6,91,79,102,109,125,7,127,111];
        for(int i=0;i<3;i++)
        {
            int bits=digits[tenths/(i==0?100:i==1?10:1)%10],x=366+i*74,y=95;
            Pen Segment(int bit)=>(bits&(1<<bit))!=0?bright:dim;
            g.DrawLine(Segment(0),x+17,y+7,x+57,y+7);
            g.DrawLine(Segment(1),x+63,y+15,x+63,y+44);
            g.DrawLine(Segment(2),x+63,y+60,x+63,y+89);
            g.DrawLine(Segment(3),x+17,y+97,x+57,y+97);
            g.DrawLine(Segment(4),x+11,y+60,x+11,y+89);
            g.DrawLine(Segment(5),x+11,y+15,x+11,y+44);
            g.DrawLine(Segment(6),x+17,y+52,x+57,y+52);
        }
        g.FillEllipse(Brushes.White,509,187,10,10);
        g.FillEllipse(warning?amber:panel,378,238,38,38);
        g.DrawEllipse(rim,377,237,40,40);
        Text("LOW VOLTAGE",509,257,scale,warning?amber:ink);
        Text("SIMULATED PANEL",480,306,label,ink);
        using var stream=new MemoryStream();
        bitmap.Save(stream,ImageFormat.Jpeg);
        return stream.ToArray();
    }
}
