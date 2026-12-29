using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class OperatingTests
{
    static void Reject(Action action)
    {
        try{action();}catch(Exception e)when(e is IOException or ArgumentException or InvalidDataException){return;}
        throw new Exception("Invalid operating profile accepted.");
    }
    internal static void Run()
    {
        var root=Directory.CreateDirectory(Path.Combine(Runner.OutputDirectory,"conditions-"+Guid.NewGuid().ToString("N"))).FullName;
        var folder=Directory.CreateDirectory(Path.Combine(root,"Test vessel")).FullName;
        var paths=new[]{"Sea trial","Monday","Tuesday"}.Select(n=>Path.Combine(root,n+".marine")).ToArray();
        for(int i=0;i<paths.Length;i++)
        {
            using var writer=new MarineWriter(paths[i]);
            foreach(var p in VesselFaultExample.Build(i>0))writer.Append(p with {Utc=p.Utc.AddDays(i)});
        }
        var index=HistoryIndex.Build(paths,Path.Combine(root,"cache"));
        var first=index.Recordings[0];var second=index.Recordings[1];
        var healthy=OperatingReport.Read(index,first,null,null,default);
        var faulty=OperatingReport.Read(index,second,null,null,default);
        var reference=VesselBaseline.Create(healthy);
        var library=new OperatingLibrary(folder);
        Reject(()=>new OperatingLibrary(@"\\remote\library"));
        foreach(var name in new[]{"","..","unsafe\\output","x:y","aux","console.","LPT1","COM1.log","/home",new string('x',81)})
            Reject(()=>library.FileFor(name));
        Reject(()=>library.Save("Partial",reference with {Partial=true}));
        var saved=library.Save("Cruising",reference);
        Reject(()=>library.Save("Cruising",reference));
        Reject(()=>saved.Save("cruising",reference));
        var loaded=saved.Load("Cruising");
        Check(loaded.Summary==reference.Summary&&saved.Contains("cruising"),"Baseline library round trip");
        var report=OperatingReport.Compare(loaded,faulty);
        Check(report.Changes.Select(f=>(f.Kind,f.Observation)).SequenceEqual(loaded.Compare(faulty).Select(f=>(f.Kind,f.Observation))),
            "Reusing the selected snapshot changed the result");
        var range=report.Changes.First(f=>f.Kind=="baseline_range"&&f.Observation.Contains("battery.voltage"));
        var voltage=report.Signals.Single(f=>f.Title=="battery.voltage"&&f.Evidence[0].Network=="Bridge");
        var hit=index.Locate(second.Id,voltage.Evidence[0]);
        Check(hit!=null&&hit.Utc==second.Start.AddSeconds(12)&&range.Evidence[0].Sequence==index.Resolve(hit).Sequence,
            "Reference or selected signal evidence points to wrong packet");
        var other=loaded with {Inputs=loaded.Inputs.Select(b=>b with {Protocol="other"}).ToArray()};
        Check(OperatingReport.Compare(other,faulty).Signals.Length==0,"Matched unrelated protocols");
        var shortSlice=OperatingReport.Read(index,second,second.Start.AddSeconds(1),second.Start.AddSeconds(3),default);
        Check(shortSlice.Start>=second.Start.AddSeconds(1)&&shortSlice.End<=second.Start.AddSeconds(3),"UTC interval ignored");
        try{OperatingReport.Read(index,second,null,null,new CancellationToken(true));throw new Exception("Missing cancellation");}
        catch(OperationCanceledException){}
        Exercise(index,folder,false);Exercise(index,folder,true);
    }
    static void Exercise(HistoryIndex index,string folder,bool compare)
    {
        HistoryHit? located=null;
        using var form=new RecurringWindow(index,ViewStyle.For(false),h=>located=h)
        {ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new Point(-27000,-27000)};
        Exception? error=null;
        form.Shown+=(_,_)=>form.BeginInvoke(new Action(async()=>{
            try
            {
                await Review(form,folder,compare);
                Check(located!=null&&form.DialogResult==DialogResult.OK,"Missing evidence callback.");
                var packet=index.Resolve(located!);
                if(compare)Check(located!.Recording==index.Recordings[1].Id&&packet.Utc==index.Recordings[1].Start.AddSeconds(12),"Wrong selected signal.");
            }
            catch(Exception e){error=e;}
            finally{if(!form.IsDisposed)form.Close();}
        }));
        form.ShowDialog();
        if(error!=null)throw error;
    }
    static async Task Review(RecurringWindow form,string folder,bool compare)
    {
        T Find<T>(string name) where T:Control=>(T)form.Controls.Find("patterns"+name,true).Single();
        var rows=Find<DataGridView>("Results");
        string Status()=>Find<Label>("Summary").Text;
        await form.Work;
        Check(rows.Rows.Count>0&&Find<ComboBox>("Examples").Items.Count>=2&&Find<Button>("Inspect").Enabled,"Recurring review · "+Status());
        if(!compare)
        {
            rows.CurrentCell=rows[0,rows.RowCount-1];
            var changed=(RecurringPattern)rows.CurrentRow!.Tag!;
            Check(Find<TextBox>("Explanation").Text.Contains(changed.Events[0].Detail),"Selected finding retained previous evidence.");
            rows.CurrentCell=rows[0,0];
            Find<ComboBox>("Examples").SelectedIndex=1;
            VesselWorkspaceTests.Render(form,"preview70-faults");
            await form.OpenPacket();return;
        }
        Find<Button>("Operating").PerformClick();
        await form.OpenLibrary(folder);
        var mode=Find<ComboBox>("Mode");
        Check(mode.Text=="Cruising"&&Find<Button>("Compare").Enabled,"Mode selection · "+Status());
        mode.Text="Engine idling at berth";
        await form.SaveReference();
        Check(new OperatingLibrary(folder).Contains(mode.Text),"Custom reference · "+Status());
        Find<ComboBox>("Recording").SelectedIndex=2;
        mode.Text="Cruising";await form.Analyze();
        Check(rows.Rows.Count>0,"Comparison results · "+Status());
        Find<CheckBox>("Signals").Checked=true;
        Find<TextBox>("Filter").Text="battery.voltage";
        Check(rows.Rows.Count>0&&Find<Button>("Inspect").Enabled,"Matched channels · "+Status());
        VesselWorkspaceTests.Render(form,"preview70-conditions");
        await form.OpenPacket();
    }
}
