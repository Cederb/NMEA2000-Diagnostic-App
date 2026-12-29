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

internal static class InspectionTests
{
    internal static void Run()
    {
        using var form=MarineCentre.Desktop(false);
        form.ShowInTaskbar=false;
        form.StartPosition=FormStartPosition.Manual;
        form.Location=new Point(-27000,-27000);
        Exception? error=null;
        form.Shown+=(_,_)=>form.BeginInvoke(new Action(async()=>{
            try {await Exercise(form);}
            catch(Exception e){error=e;}
            finally {form.Close();}
        }));
        Application.Run(form);
        if(error!=null)throw new Exception("Inspection failed",error);
    }

    static async Task Wait(Func<bool> done,string reason)
    {
        var clock=Stopwatch.StartNew();
        while(!done()&&clock.Elapsed.TotalSeconds<20)await Task.Delay(20);
        Check(done(),reason);
    }

    static async Task Exercise(MarineCentre form)
    {
        T Find<T>(string name) where T:Control=>(T)form.Controls.Find("fleet"+name,true).Single();
        void Click(string name)=>Find<Button>(name).PerformClick();
        var grid=Find<DataGridView>("Grid");
        var filter=Find<TextBox>("Search");
        form.StartExample(false);
        await Wait(()=>Find<Button>("Open").Enabled&&grid.RowCount>0,"Cannot load the multi-network example");
        form.AgentNavigate(1,null);
        filter.Text="this signal should be absent";
        Check(Find<Label>("Summary").Text.Contains("0 of ")&&Find<Label>("Summary").Text.Contains("Clear filters"),"Explain hidden results");
        filter.Text="engine.rpm";
        Check(grid.RowCount==5&&grid.Columns.Count==14&&grid.Columns[3].DisplayIndex==0,"Signal columns");
        Check(grid.Columns[4].DefaultCellStyle.Alignment==DataGridViewContentAlignment.MiddleRight&&
            grid.Columns[6].Visible&&grid.Columns[8].Visible,"Signal numbers, unit and age");
        Check(!Find<TextBox>("Evidence").Visible,"Start with a collapsed signal drawer");
        string source=grid[0,0].Value!.ToString()!;
        Click("Baseline");Click("Freeze");
        Check(grid.Columns[12].Visible&&grid[12,0].Value!.ToString()=="0"&&Find<Label>("Summary").Text.Contains("Display frozen"),
            "Baseline and frozen state");
        Click("Fold");
        Check(Find<SplitContainer>("EvidenceDrawer").Visible&&Find<TextBox>("Evidence").Text.Contains("Baseline"),"Expanded signal evidence");
        Click("Fold");Click("Find");
        Check(grid[1,grid.CurrentCell!.RowIndex].Value!.ToString()==source,"Selected packet must match the source");
        Click("Back");
        Check(filter.Text=="engine.rpm"&&Find<Label>("Summary").Text.Contains("Display frozen"),"Back to frozen display");
        Click("Freeze");Click("Baseline");
        Check(!grid.Columns[12].Visible,"Clear baseline");
        Click("Pin");grid.CurrentCell=grid[0,1];Click("Pin");
        form.AgentNavigate(11,null);Click("Sync");
        var comparison=form.OwnedForms.FirstOrDefault(f=>f.Name=="fleetComparison")??
            throw new Exception($"Missing comparison. {form.SnapshotSetup().Pins.Length} pinned. "+Find<Label>("Status").Text);
        var chartRows=(FlowLayoutPanel)comparison.Controls.Find("chartRows",true).Single();
        Check(chartRows.Controls.Count==2&&comparison.Controls.Find("seriesName",true).All(c=>c.Text.Contains("UTC")),
            "Comparison cursor and source times");
        VesselWorkspaceTests.Render(comparison,"inspection-comparison");
        comparison.Close();
        form.OpenProtocolTools("Backbone");
        var pgn=form.OwnedForms.Single(f=>f.Name=="sharedProtocol");
        var views=(DiagnosticViews)pgn.Controls.Find("diagnosticViews",true).Single();
        Check(views.Data.TotalFrames>0&&views.Data.Pgns.Count>0,"Read-only NMEA snapshot");
        form.OpenProtocolTools("Backbone");
        Check(form.OwnedForms.Count(f=>f.Name=="sharedProtocol")==1,"Duplicate inspector");
        pgn.Close();
        form.OpenProtocolTools("Engines");
        var engines=form.OwnedForms.OfType<CanForm>().Single();
        Check(!engines.Controls.Find("canConnect",true).Single().Visible&&!engines.Controls.Find("canRecord",true).Single().Visible&&
            ((DataGridView)engines.Controls.Find("canData",true).Single()).RowCount>0,"J1939 view must reuse the snapshot without transport controls");
        VesselWorkspaceTests.Render(engines,"inspection-engine");
        engines.Close();

        int port;
        using(var free=new UdpClient(new IPEndPoint(IPAddress.Loopback,0)))port=((IPEndPoint)free.Client.LocalEndPoint!).Port;
        var options=new InputOptions("Compass","nmea0183","UDP","127.0.0.1",port,0);
        form.RestoreSetup(new("Loopback",[options]));
        var receiver=form.Connections.Single();
        form.StartConnection(receiver,false);
        await Wait(()=>receiver.Status!="Opening","No loopback listener");
        string path=Path.Combine(Runner.OutputDirectory,$"inspection-{Guid.NewGuid():N}.marine");
        form.BeginRecording(path);
        form.AgentNavigate(1,null);
        using var sender=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        async Task Send(string degrees)
        {
            string body="IIHDT,"+degrees+",T";
            long count=receiver.Count;
            await sender.SendAsync(Encoding.ASCII.GetBytes("$"+body+"*"+SentenceDecoder.Checksum(body)),new IPEndPoint(IPAddress.Loopback,port));
            await Wait(()=>receiver.Count>count,"Datagram not received");
        }
        await Send("359.0");
        var value=grid[4,0].Value;
        Click("Baseline");Click("Freeze");
        form.OpenProtocolTools("Compass");
        var system=form.OwnedForms.Single(f=>f.Name=="sharedVessel");
        Check(!system.Controls.Find("vesselDemo",true).Single().Visible,"No demo in attached view");
        await Send("2.0");
        Check(receiver.Open&&receiver.Count==2&&Equals(value,grid[4,0].Value),"Opening tools or freezing interrupted capture");
        system.Close();
        Click("Freeze");
        Check(grid[12,0].Value?.ToString()=="+3","Heading change must wrap at 360 degrees");
        form.Size=form.MinimumSize;
        Check(grid.Columns[2].Visible&&grid.Columns[6].Visible&&grid.Columns[8].Visible,"Compact signal identity");
        VesselWorkspaceTests.Render(form,"inspection-compact");
        await form.StopConnection(receiver);
        Check(MarineTape.Read(path,"Loopback").Count(p=>p.Gap==null)==2,"Lost evidence while inspecting");
        form.RestoreSetup(new("Next",[]));form.AgentNavigate(1,null);
        Check(!grid.Columns[12].Visible&&grid.RowCount==0,"Session replacement leaked baseline");
    }
}
