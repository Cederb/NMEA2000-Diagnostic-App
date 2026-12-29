using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class WatchWorkspaceTests
{
    internal static void Run()
    {
        var root=Directory.CreateDirectory(Path.Combine(Runner.OutputDirectory,"workspace-"+Guid.NewGuid().ToString("N"))).FullName;
        bool login=false;
        var state=new WatchStartup(root,on=>login=on);
        var settings=new WatchProfile("Overnight",[new("Compass","nmea0183","UDP","127.0.0.1",17001,0)],root,Resume:true);
        using(var lease=state.Claim())
        {
            try{using var collision=state.Claim();throw new Exception("Competing startup");}catch(IOException){}
            state.Apply(settings);
            Check(!login&&state.Candidate(false)==null&&state.Candidate(true)==null,"Unstarted resume");
            state.Started(settings);
            Check(state.Candidate(false)?.Name=="Overnight"&&state.Candidate(true)==null,"Interrupted restart");
            state.Finish();
            Check(state.Candidate(false)==null,"Intentional stop");
            state.Apply(settings with{StartAtSignIn=true});
            Check(login&&state.Candidate(true)!=null&&state.Candidate(false)==null,"Sign-in independent");
            state.Disable();
            Check(!login&&state.Profile==null,"Disable");
        }
        var files=new[]{"Healthy","Incident"}.Select(label=>{
            var path=Path.Combine(root,label+".marine");
            using(var output=new MarineWriter(path))
                foreach(var p in VesselFaultExample.Build(label=="Incident"))output.Append(p);
            return path;
        }).ToArray();
        using var owner=MarineCentre.Desktop(false);
        owner.ShowInTaskbar=false;owner.StartPosition=FormStartPosition.Manual;owner.Location=new(-26000,-26000);
        Exception? error=null;
        owner.Shown+=(_,_)=>owner.BeginInvoke(new Action(async()=>{
            try{await Exercise(owner,root,files);}
            catch(Exception e){error=e;}
            finally{owner.Close();}
        }));
        Application.Run(owner);
        if(error!=null)throw new Exception("History workflow",error);
    }
    static async Task Exercise(MarineCentre owner,string root,string[] files)
    {
        using var panel=new MarineCentre.HistoryWindow(owner,Path.Combine(root,"index"));
        panel.StartPosition=FormStartPosition.Manual;panel.Location=owner.Location;panel.ShowInTaskbar=false;panel.Show(owner);
        T Get<T>(string id)where T:Control=>(T)panel.Controls.Find("history"+id,true).Single();
        var rows=Get<DataGridView>("Results");
        var cancel=Get<Button>("Cancel");
        var status=Get<Label>("Status");
        async Task Wait()
        {
            var clock=Stopwatch.StartNew();
            do{await Task.Delay(20);}while(cancel.Enabled&&clock.ElapsedMilliseconds<25000);
            Check(!cancel.Enabled&&rows.Rows.Count>0,status.Text);
        }
        panel.Begin(files);await Wait();
        Check(panel.Index?.Recordings.Length==2&&Get<Button>("Next").Enabled,"Index and page");
        Get<Button>("Next").PerformClick();await Wait();
        Check(Get<Button>("Previous").Enabled,"Previous page · "+status.Text+" / "+Get<Button>("Next").Visible);
        Get<ComboBox>("Metric").SelectedItem="metric:battery.voltage";
        Get<ComboBox>("Predicate").SelectedIndex=1;Get<TextBox>("Threshold").Text="10.5";
        Get<CheckBox>("Recurring").Checked=true;Get<Button>("Search").PerformClick();await Wait();
        Check(rows.Rows.Cast<DataGridViewRow>().All(row=>row.Tag is HistoryHit {Value:<10.5}&&row.Cells[5].Value?.ToString()=="Incident.marine"),"Threshold across files · "+status.Text);
        using(var bitmap=new System.Drawing.Bitmap(panel.Width,panel.Height))
        {
            panel.DrawToBitmap(bitmap,new System.Drawing.Rectangle(System.Drawing.Point.Empty,bitmap.Size));
            bitmap.Save(Path.Combine(root,"history.png"));
        }
        await Task.Run(()=>{
            var mcp=new AgentSession(new(files)){HistoryFolder=Path.Combine(root,"index")};
            AgentReply Ask(string name,object o)=>mcp.Execute(new("marine_"+name,JsonSerializer.SerializeToElement(o)),CancellationToken.None);
            Check(!Ask("open",new{source="history"}).Failed,"MCP capture");
            string id=mcp.RunId;
            var result=Ask("search_history",new{runId=id,action="search",key="metric:battery.voltage",below=10.5,group="episodes"});
            Check(!result.Failed&&result.Body.GetProperty("data").GetProperty("items").GetArrayLength()>0&&!result.Body.ToString().Contains("Incident.marine"),result.Body.ToString());
            Check(Ask("search_history",new{runId=id,action="search",key="metric:navigation.latitude"}).Failed,"Protected metric");
            Check(!Ask("open",new{source="demo"}).Failed&&Ask("search_history",new{runId=id,action="streams"}).Failed,"New run invalidates history");
        });
    }
}
