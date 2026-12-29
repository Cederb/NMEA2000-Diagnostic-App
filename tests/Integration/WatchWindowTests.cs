using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class WatchWindowTests
{
    static readonly InputOptions gps=new("Navigation","nmea0183","UDP","127.0.0.1",17001,0);
    static readonly InputOptions bank=new("Battery monitor","vedirect","TCP","127.0.0.1",17002,0);
    static readonly InputOptions poll=new("Meter","modbus","TCP","127.0.0.1",502,0,Register:new(1,0,"battery.voltage",.1));
    static T Find<T>(Control parent,string name) where T:Control=>(T)parent.Controls.Find("watch"+name,true).Single();
    static void Reject(Action action)
    {
        try{action();}catch(Exception e)when(e is IOException or ArgumentException or InvalidDataException){return;}
        throw new Exception("Invalid monitoring profile accepted.");
    }
    internal static void Run()
    {
        string folder=Directory.CreateDirectory(Path.Combine(Runner.OutputDirectory,"watch-profiles-"+Guid.NewGuid().ToString("N"))).FullName;
        var profile=new WatchProfile("Overnight check",[gps,bank],folder,30,64,1024,12,3,15,60,true,true,true);
        profile.Validate();
        var json=profile.ToJson();
        Check(WatchProfile.Parse(json).ToJson()==json,"Trusted profile round trip");
        string path=Path.Combine(folder,"overnight.watch.json");
        profile.Save(path);
        Reject(()=>profile.Save(path));
        Check(WatchProfile.Load(path).ToJson()==profile.Portable().ToJson(),"Portable profile retained automation");
        string hostile=Path.Combine(folder,"external.watch.json");File.WriteAllText(hostile,json);
        Check(WatchProfile.Load(hostile) is {Resume:false,StartAtSignIn:false,PreventSleep:false},"File granted startup");
        Reject(()=>WatchProfile.Parse(json.Replace("\"name\":","\"privateAgentKey\":")));
        Reject(()=>WatchProfile.Parse(json.Replace("\"name\":","\"name\":\"Duplicate\",\"name\":")));
        Reject(()=>WatchProfile.Parse(json.Replace("\"version\": 1","\"version\": 2")));
        Reject(()=>WatchProfile.Parse(new string('x',WatchProfile.MaximumSize+1)));
        Reject(()=>(profile with {Inputs=[poll]}).Validate());
        Reject(()=>(profile with {Inputs=[gps,gps]}).Validate());
        Reject(()=>(profile with {Inputs=[gps,gps with {Network="Other"}]}).Validate());
        Reject(()=>(profile with {Inputs=[]}).Validate());
        Reject(()=>(profile with {Folder=@"\\bogus\folder"}).Validate());
        Reject(()=>(profile with {BudgetMiB=2}).Validate());
        Reject(()=>(profile with {KeepSegments=-1}).Validate());
        Reject(()=>(profile with {SegmentMinutes=0}).Validate());
        Reject(()=>(profile with {RetryLimit=1001}).Validate());
        Reject(()=>(profile with {QuietSeconds=86401}).Validate());
        TestDashboard(profile);
    }
    static void TestDashboard(WatchProfile profile)
    {
        int opened=0,stopped=0,disabled=0,hidden=0;
        var now=DateTime.UtcNow;
        WatchSnapshot? snapshot=null;
        var actions=new WatchWindow.Actions(()=>snapshot,()=>null,()=>"Automatic startup off",
            _=>{opened++;return Task.CompletedTask;},()=>{stopped++;return Task.CompletedTask;},
            _=>throw new Exception("Unexpected automatic setup"),()=>disabled++,()=>hidden++);
        using var form=new WatchWindow(actions,[gps,bank,poll])
        {ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new Point(-27000,-27000)};
        form.Show();Application.DoEvents();
        var sources=Find<CheckedListBox>(form,"Inputs");
        Check(sources.Items.Count==2&&sources.CheckedItems.Count==2,"Unsupported active input available");
        Check(!Find<CheckBox>(form,"SignIn").Checked&&!Find<CheckBox>(form,"Resume").Checked&&!Find<CheckBox>(form,"Awake").Checked&&
            !Find<CheckBox>(form,"Prune").Checked&&!Find<CheckBox>(form,"Retry").Checked,"Nonconsensual monitoring default");
        Find<TextBox>(form,"Folder").Text=profile.Folder;
        Check(form.Selection().Inputs.Length==2,"Initial selection");
        form.ShowProfile(profile);Application.DoEvents();
        Check(form.Selection().ToJson()==profile.ToJson(),"Automatic profile lost fields");
        Find<Button>(form,"Disable").PerformClick();
        Check(disabled==1&&!form.Selection().Resume&&!form.Selection().StartAtSignIn,"Disable startup");
        form.ShowProfile(profile.Portable());
        Find<TextBox>(form,"Folder").Text=@"C:\Marine logs\Night recordings";
        Application.DoEvents();
        VesselWorkspaceTests.Render(form,"preview67-setup");
        snapshot=new(true,"Input interrupted",null,now.AddHours(-2),null,@"C:\Marine logs\Night recordings\Watch-example",
            100234,100221,1,2,27182088,19500000000,TimeSpan.FromHours(22.5),4,0,false,
            [new("Navigation","nmea0183","Receiving",98234,0,0,0,now,null,false),
                new("Battery monitor","vedirect","Retry pending",2000,1,2,1,now.AddSeconds(-58),now.AddSeconds(12),false)],
            [new("Battery monitor",now.AddMinutes(-60),now.AddMinutes(-58),"No packets"),
                new("Battery monitor",now.AddMinutes(-1),null,"Receiver failed")]);
        form.RefreshDashboard();Application.DoEvents();
        Check(Find<Button>(form,"Stop").Visible&&!Find<Button>(form,"Start").Visible&&!Find<TabPage>(form,"Setup").Enabled&&
            Find<DataGridView>(form,"Receivers").Rows.Count==2&&Find<TextBox>(form,"Intervals").Text.Contains("ongoing"),
            "Missing receiver status, interval or controls");
        VesselWorkspaceTests.Render(form,"preview67-dashboard");
        Find<Button>(form,"Tray").PerformClick();
        Check(hidden==1,"Tray action");
        form.Close();
        Check(opened==0&&stopped==0,"Monitoring settings or dashboard changed worker lifetime");
    }
}
