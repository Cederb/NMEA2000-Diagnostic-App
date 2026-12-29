using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class RecordingLibraryTests
{
    internal static void Run()
    {
        string path=Path.Combine(Runner.OutputDirectory,"private-history.json");
        var data=RecordingLibrary.Load(path);
        string file=Path.Combine(Runner.OutputDirectory,"Private-vessel.marine");
        using(var writer=new MarineWriter(file))
            foreach(var p in MarineExample.Create(default))writer.Append(p);
        var item=RecordingLibrary.Read(file);
        var first=data.Remember(item.Info,item.Identity,"Private boat");
        Check(first.Info.Packets>100&&first.Info.Parts==1,"Archive metadata");
        var time=first.Info.Start.AddSeconds(5);
        data.Update(first.Key,time,new(time,"Sensitive GPS note"));
        data=RecordingLibrary.Load(path);
        var saved=data.Entries.Single();
        Check(saved.Notes.Single().Text=="Sensitive GPS note"&&saved.ResumeUtc==time,"Saved cursor and bookmark");
        string redacted=RecordingLibrary.Summary(saved.Info);
        Check(!redacted.Contains("Private-vessel")&&!redacted.Contains("Private boat")&&!redacted.Contains("Sensitive")&&!redacted.Contains("Backbone"),"Private metadata escaped");
        try{data.Remember(item.Info,"different","Other",saved.Key);throw new Exception("Relinked wrong recording");}
        catch(InvalidDataException){}
        var copy=Path.Combine(Runner.OutputDirectory,"moved");
        Directory.CreateDirectory(copy);
        var next=Path.Combine(copy,Path.GetFileName(file));
        File.Copy(file,next);File.Copy(file+".index.json",next+".index.json");
        var relocated=RecordingLibrary.Read(next);
        var relocatedEntry=data.Remember(relocated.Info,relocated.Identity,"Other",saved.Key);
        Check(relocatedEntry.Notes.Length==1&&relocatedEntry.Key==saved.Key&&relocatedEntry.SameFile(next),"Relink lost notes");
        string compare=MarineCentre.CompareRecordings(saved,relocatedEntry,true,default);
        Check(compare.Contains("Δ 0"),"Matching replay comparison");
        data.Remove(null);
        Check(RecordingLibrary.Load(path).Entries.Count==0&&File.Exists(next)&&File.Exists(file),"Clearing history affected recording files");

        using var form=MarineCentre.Desktop(false);
        form.ShowInTaskbar=false;form.StartPosition=FormStartPosition.Manual;form.Location=new Point(-27000,-27000);
        Exception? error=null;
        form.Shown+=(_,_)=>form.BeginInvoke(new Action(async()=>{
            try{await Exercise(form,file);}
            catch(Exception e){error=e;}
            finally{form.Close();}
        }));
        Application.Run(form);
        if(error!=null)throw new Exception("Recording workflow",error);
    }
    static async Task Exercise(MarineCentre form,string example)
    {
        T Find<T>(string name) where T:Control=>(T)form.Controls.Find("fleet"+name,true).Single();
        async Task Until(Func<bool> ready,string reason)
        {
            var watch=Stopwatch.StartNew();
            while(!ready()&&watch.Elapsed.TotalSeconds<18)await Task.Delay(25);
            Check(ready(),reason+" · "+Find<Label>("Status").Text);
        }
        form.Size=form.MinimumSize;form.PerformLayout();
        Check(Find<TableLayoutPanel>("Landing").Parent!.Parent!.Left<form.Font.Height,"Reserved rail whitespace on Start");
        Check(Find<Panel>("CommandArea").Height<=(int)(form.Font.Height*4.5),"Toolbar has excess height on Start");
        int port;
        using(var listener=new UdpClient(new IPEndPoint(IPAddress.Loopback,0)))
            port=((IPEndPoint)listener.Client.LocalEndPoint!).Port;
        var endpoint=new InputOptions("Helm","nmea0183","UDP","127.0.0.1",port,0);
        string tape=Path.Combine(Runner.OutputDirectory,"library-quiet.marine");
        form.StartSingle(endpoint,tape);
        var c=form.Connections.Single();
        await Until(()=>c.Status!="Opening"&&Find<Button>("ReceiverHealth").Text.Contains("Waiting"),"Waiting state");
        Check(Find<Button>("FileHealth").Text.Contains("0 saved")&&!Find<Button>("FileHealth").Text.Contains("REC"),"Empty writer misreported");
        VesselWorkspaceTests.Render(form,"preview50-waiting");
        using var sender=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        async Task Send(string body)=>await sender.SendAsync(Encoding.ASCII.GetBytes("$"+body+"*"+SentenceDecoder.Checksum(body)),new IPEndPoint(IPAddress.Loopback,port));
        await Send("IIHDT,55.2,T");
        await Until(()=>c.Count==1&&Find<Button>("FileHealth").Text.Contains("1 saved"),"Packet not saved");
        Check(Find<FlowLayoutPanel>("Navigation").Width<form.Font.Height*5,"Compact navigation does not reclaim width");
        Check(Find<Button>("Record").Text=="Stop recording"&&Find<Button>("Stop").Text.Contains("save"),"Ambiguous stop actions");
        VesselWorkspaceTests.Render(form,"preview50-compact-live");
        var details=Find<Button>("Fold").Parent!;
        var drawer=Find<SplitContainer>("EvidenceDrawer");
        Check(details.Visible && details.Height>=form.Font.Height && drawer.Bottom<=details.Top && drawer.Right>=details.Right,
            "First reading clipped evidence controls · "+drawer.Bounds+" / "+details.Bounds);
        Find<Button>("Record").PerformClick();
        await Until(()=>Find<Button>("Record").Enabled&&Find<Button>("Record").Text.Contains("Start"),"File finalization");
        Check(c.Open&&Find<Label>("AlertText").Text.Contains("Saved"),"Stop recording disconnected input or hid outcome");
        await Send("IIHDT,73.2,T");
        await Until(()=>c.Count==2,"No later readings");
        Check(MarineArchive.Inspect(tape).Packets==1,"Later packet leaked into closed file");
        var failed=Path.Combine(Runner.OutputDirectory,"library-fault.marine");
        form.BeginRecording(failed,path=>new MarineWriter(path,500000,255L*1024*1024,beforeFlush:()=>throw new IOException("Injected full disk")));
        await Send("IIHDT,84.2,T");
        await Until(()=>Find<Label>("AlertText").Text.Contains("Recording incomplete")&&Find<Button>("Record").Enabled&&
            Find<Button>("Record").Text.Contains("Start"),"Missing disk failure outcome");
        Check(c.Open&&!c.Finished&&Find<Button>("ReviewFile").Visible,"File failure interrupted capture");
        form.AgentNavigate(7,null);
        Check(Find<Panel>("Alert").Visible,"File error disappeared during navigation");
        VesselWorkspaceTests.Render(form,"preview50-failed");
        Find<Button>("DismissFile").PerformClick();
        await form.StopConnection(c);
        form.OpenRecordingPaths([example]);
        await Until(()=>Find<Button>("Open").Enabled&&Find<Label>("Mode").Text=="REPLAY","Load file set");
        Find<Button>("Library").PerformClick();await Task.Delay(150);
        var library=form.OwnedForms.Single(f=>f.Name=="fleetRecordingLibrary");
        var grid=(DataGridView)library.Controls.Find("libraryItems",true).Single();
        Check(grid.RowCount==3,"File history including partial recording");
        VesselWorkspaceTests.Render(library,"preview50-library");
        library.Close();
        form.AgentNavigate(1,null);form.PerformLayout();
        Check(Find<Panel>("CommandArea").Height<form.Font.Height*5,"Unexpected replay toolbar whitespace");
        VesselWorkspaceTests.Render(form,"preview50-compact-signals");
    }
}
