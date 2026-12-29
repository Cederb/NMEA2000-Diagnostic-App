using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class VesselTopologyTests
{
    internal static void Run()
    {
        var packets=VesselFaultExample.Build(true);
        var scan=StudySlice.Build(packets);
        var map=VesselTopology.Build(scan);
        var start=VesselFaultExample.Start;
        var heading=map.Devices.Single(d=>d.Network=="Bridge"&&d.Source=="SA 35");
        var battery=map.Devices.Single(d=>d.Network=="Bridge"&&d.Source=="SA 36");
        Check(heading.Firmware=="1.5"&&heading.Serial=="SIM-35"&&heading.Signals.Contains("navigation.heading"),
            $"Heading inventory {heading.Firmware} {heading.Serial} {string.Join(',',heading.Signals)}");
        Check(!heading.ActiveAt(start.AddSeconds(15))&&heading.ActiveAt(start.AddSeconds(16.35)),"Source activity during dropout");
        var link=map.Links.Single(l=>l.Kind=="Gateway"&&l.Metric=="navigation.heading");
        Check(link.Evidence=="Candidate"&&link.From==heading.Id&&link.Count>=3&&link.OffsetMs is >=145 and <=155,
            "Candidate direction · "+link);
        Check(map.Changes.Any(c=>c.DeviceId==heading.Id&&c.Kind=="Claim repeated"),"Reannouncement missing");
        Check(map.Changes.SelectMany(c=>c.Points).Concat(map.Links.SelectMany(l=>l.Points)).All(e=>
            packets.Any(p=>p.Network==e.Network&&p.Sequence==e.Sequence&&p.Utc==e.Utc)),"Missing packet evidence");
        Check(VesselTopology.Build(scan with {Truncated=true}).Partial,"Truncated scan reported complete");
        try{VesselTopology.Build(scan,new CancellationToken(true));throw new Exception("Ignored cancellation");}catch(OperationCanceledException){}
        Claims();
        string folder=Directory.CreateDirectory(Path.Combine(Runner.OutputDirectory,"map69")).FullName;
        var notes=new TopologyNotes(1,[new(heading.Id,"Compass","Mast","Navigation")],
            [new(battery.Id,heading.Id,"Power",""),new(heading.Id,battery.Id,"Consumer","navigation.heading")]);
        var file=Path.Combine(folder,"compass.vessel-map.json");
        notes.Save(file);
        var opened=TopologyNotes.Load(file);
        Check(opened.Labels.SequenceEqual(notes.Labels)&&opened.Resolve(map).Length==2&&
            opened.Resolve(map).All(e=>e.Evidence=="Manual"&&e.Points.Length==0),"Private relationships");
        Check(opened.Resolve(map with {Devices=[heading]}).Length==0,"Unmatched equipment linked");
        try{notes.Save(file);throw new Exception("Overwrote private notes");}catch(IOException){}
        try{(notes with {Relations=[new(heading.Id,heading.Id,"Power","")]}).Validate();throw new Exception("Self-link");}
        catch(InvalidDataException){}
        string wrong=Path.Combine(folder,"invalid.json");
        File.WriteAllText(wrong,"{\"Version\":1,\"Labels\":[],\"Relations\":[],\"Ignore\":true}");
        try{TopologyNotes.Load(wrong);throw new Exception("Unknown field imported");}catch(InvalidDataException){}
        var recording=Path.Combine(folder,"incident.marine");
        using(var output=new MarineWriter(recording))
        {
            foreach(var p in packets)output.Append(p);
            output.FinishAsync().GetAwaiter().GetResult();
        }
        using var form=MarineCentre.Desktop(false);
        form.ShowInTaskbar=false;form.StartPosition=FormStartPosition.Manual;form.Location=new Point(-27000,-27000);
        Exception? error=null;
        form.Shown+=(_,_)=>form.BeginInvoke(new Action(async()=>{
            try{await Exercise(form,recording,map,heading);}
            catch(Exception e){error=e;}
            finally{form.Close();}
        }));
        Application.Run(form);
        if(error!=null)throw new Exception("Vessel topology",error);
    }
    static void Claims()
    {
        MarinePacket Packet(int i,uint id,byte[] data)=>new("Test","nmea2000",i,VesselFaultExample.Start.AddMilliseconds(i*100),data){CanId=id};
        byte[] Name(uint n)=>BitConverter.GetBytes(BenchNode.VirtualName+n);
        MarinePacket[] packets=[
            Packet(1,0x18eeff23,Name(35)),Packet(2,0x18eeff24,Name(36)),
            Packet(3,0x18ea2423,[0x14,0xf0,0x01]),Packet(4,0x18ef2423,[1,2,3,4,5,6,7,8]),
            Packet(5,0x18eeff25,Name(35)),Packet(6,0x09f11223,[1,32,12,255,127,255,127,252]),
            Packet(7,0x18eeff23,Name(38))];
        var topology=VesselTopology.Build(StudySlice.Build(packets));
        Check(topology.Devices.Count(d=>d.Source=="SA 35")==2,"Two identities folded together");
        foreach(var kind in new[]{"Address changed","Address reused","Possible duplicate","Possible conflict"})
            Check(topology.Changes.Any(c=>c.Kind==kind),"Missing "+kind);
        Check(topology.Links.Any(e=>e.Kind=="Request"&&e.Evidence=="Observed"&&e.Metric=="PGN 126996")&&
            topology.Links.Any(e=>e.Kind=="Addressed")&&topology.Links.All(e=>e.Kind!="Consumer"),"Addressed traffic misclassified");
    }
    static async Task Exercise(MarineCentre form,string file,VesselTopology map,VesselTopology.Device heading)
    {
        static T Get<T>(Control parent,string name) where T:Control=>(T)parent.Controls.Find(name,true).Single();
        async Task Until(Func<bool> done,string reason)
        {
            var watch=Stopwatch.StartNew();
            while(!done()&&watch.Elapsed.TotalSeconds<25)await Task.Delay(40);
            Check(done(),reason+" · "+Get<Label>(form,"fleetStatus").Text);
        }
        form.OpenRecordingPaths([file],cursor:VesselFaultExample.Start.AddSeconds(16.45),investigate:true);
        await Until(()=>form.OwnedForms.OfType<MarineCentre.StudyWindow>().Any(),"Open example");
        form.OwnedForms.OfType<MarineCentre.StudyWindow>().Single().Close();
        form.OpenVesselTopology();
        var view=form.OwnedForms.OfType<MarineCentre.VesselTopologyWindow>().Single();
        view.Location=new(-27000,-27000);
        var grid=Get<DataGridView>(view,"topologySources");
        await Until(()=>Get<Button>(view,"topologyAnalyze").Enabled&&Get<Label>(view,"topologyStatus").Text.Length>0,"Analyzing topology");
        Check(grid.RowCount==map.Devices.Length,"Source count · "+Get<Label>(view,"topologyStatus").Text);
        Get<TextBox>(view,"topologySearch").Text="Test heading";
        Check(grid.RowCount==1&&Get<Label>(view,"topologyIdentity").Text.Contains("SIM-35"),"Source search");
        Get<TextBox>(view,"topologySearch").Clear();
        VesselWorkspaceTests.Render(view,"preview69-topology");
        Get<ComboBox>(view,"topologyShow").SelectedIndex=2;
        var follow=Get<Button>(view,"topologyFollow");
        Check(follow.Enabled,"Follow matching gateway");
        follow.PerformClick();
        Check(grid.CurrentRow?.Cells[0].Value?.ToString()=="Gateway","Gateway peer navigation");
        using(var editor=new VesselTopologyEditor(heading,map,TopologyNotes.Empty,ViewStyle.For(false),form.Font))
        {
            editor.ShowInTaskbar=false;editor.StartPosition=FormStartPosition.Manual;editor.Location=new(-27000,-27000);
            editor.Show(view);
            Get<TextBox>(editor,"equipmentName").Text="Compass";
            Get<Button>(editor,"equipmentConsumer").PerformClick();
            VesselWorkspaceTests.Render(editor,"preview69-labels");
            Get<Button>(editor,"equipmentApply").PerformClick();
            Check(editor.Result.Labels.Single().Name=="Compass"&&editor.Result.Resolve(map).Length==1,"Equipment links missing");
            editor.Close();
        }
        Get<Button>(view,"topologyLocate").PerformClick();
        await Until(()=>form.OwnedForms.Any(f=>f.Name=="diagnosticTimeline"),"Locate evidence");
        form.StartExample(false);
        await Until(()=>view.IsDisposed,"Map retained after source switch");
    }
}
