using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class FlightReviewTests
{
    internal static void Run()
    {
        var folder=Directory.CreateDirectory(Path.Combine(Runner.OutputDirectory,"Watch-example")).FullName;
        var start=new DateTime(2026,1,1,12,30,0,DateTimeKind.Utc);
        string name="Event-0001-20260101-123001-000.marine";
        using(var writer=new MarineWriter(Path.Combine(folder,name)))
        {
            for(int i=0;i<30;i++)
                foreach(var network in new[]{"Bridge","Flybridge"})
                writer.Append(new MarinePacket(network,"nmea2000",i+1,start.AddMilliseconds(100*i),
                    [0,0x5c,0x3d,255,127,255,127,252]){CanId=0x09F11228});
            writer.FinishAsync().GetAwaiter().GetResult();
        }
        var events=FlightEntry.Scan(folder,out int n);
        Check(n==0&&events.Length==1&&events[0].Cursor==start.AddSeconds(1)&&events[0].Info.Networks.Length==2,"Recover trigger time without notes");
        var summary=Path.Combine(folder,"summary.json");
        File.WriteAllText(summary,"{");
        Check(FlightEntry.Scan(folder,out n).Length==1&&n==1,"Broken summary hid completed recording");
        string[] names=[name,@"..\private.marine"];
        var rows=names.Select(f=>new{File=f,Reason="Advanced rule",Shortened=true,TriggerUtc=start.AddSeconds(6)});
        File.WriteAllText(summary,JsonSerializer.Serialize(new{Events=rows}));
        var item=FlightEntry.Scan(folder,out n).Single();
        Check(item.Info.Packets==60&&item.Shortened&&item.Trigger==start.AddSeconds(6)&&item.Cursor==start.AddMilliseconds(2900),
            "Event time outside capture should stay visible but replay at available cursor");
        using var form=MarineCentre.Desktop(false);
        form.ShowInTaskbar=false;form.StartPosition=FormStartPosition.Manual;form.Location=new Point(-27000,-27000);
        Exception? error=null;
        form.Shown+=(_,_)=>form.BeginInvoke(new Action(async()=>{
            try
            {
                using var review=new MarineCentre.FlightReview(form,folder);
                review.StartPosition=FormStartPosition.Manual;review.Location=new Point(-27000,-27000);
                review.Show(form);
                for(int i=0;i<150&&review.Selected==null;i++)await Task.Delay(20);
                Check(review.Selected?.Cause=="Advanced rule","Cannot select incident");
                review.Controls.Find("reviewLocation",true).Single().Text="Watch-example";
                VesselWorkspaceTests.Render(review,"preview62-review");
                review.Close();
                form.OpenIncidentMonitor();
                var monitor=form.OwnedForms.OfType<MarineCentre.IncidentMonitorWindow>().Single();
                monitor.Location=new Point(-27000,-27000);
                await Task.Yield();
                monitor.SetAdvanced(FlightRule.Parse("""{"join":"all","conditions":[{"kind":"below","metric":"battery.voltage","unit":"V","limit":11}]}"""));
                Check(!monitor.Controls.Find("watchArm",true).Single().Enabled&&!monitor.Controls.Find("watchVideo",true).Single().Enabled&&
                    !monitor.Controls.Find("watchAudio",true).Single().Enabled,"Cannot enable an input or a device from a saved rule");
                VesselWorkspaceTests.Render(monitor,"preview62-monitor");
            }
            catch(Exception e){error=e;}
            finally{form.Close();}
        }));
        Application.Run(form);
        if(error!=null)throw new InvalidOperationException("Flight review",error);
    }
}
