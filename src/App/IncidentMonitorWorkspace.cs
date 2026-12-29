using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    IncidentMonitor? incident;
    IncidentMonitorWindow? monitorWindow;
    Task monitorClosing=Task.CompletedTask;
    string IncidentBanner=>incident is {Armed:true} m?
        (m.Error!=null?"Monitor storage stopped":m.Snapshot().Collecting?"Monitor capturing":"Monitor armed")+" · Tools → Incident monitor to stop   ·   ":"";
    internal IncidentSnapshot? IncidentSummary()=>incident?.Snapshot();
    internal IncidentMonitor? Incident=>incident;
    internal void OpenIncidentMonitor()
    {
        if(busy||closing)return;
        if(monitorWindow==null||monitorWindow.IsDisposed)
        {
            monitorWindow=new(this);
            AttachInspectionHeader(monitorWindow);
            monitorWindow.Show(this);
        }
        else {monitorWindow.WindowState=FormWindowState.Normal;monitorWindow.Activate();}
    }
    internal void ArmIncidentMonitor(LiveConnection input,IncidentSettings settings,string folder)=>
        ArmIncidentMonitor([input],settings,folder);
    internal void ArmIncidentMonitor(LiveConnection[] inputs,IncidentSettings settings,string folder)
    {
        if(busy||closing||!monitorClosing.IsCompleted||incident?.Armed==true)
            throw new InvalidOperationException("Wait for the previous capture to finish.");
        if(!inLiveRun||inputs.Length==0||inputs.Any(input=>!connections.Contains(input)||!input.Open||input.Finished))
            throw new InvalidOperationException("Choose running inputs first.");
        settings.Validate();
        var media=IncidentMedia(settings);
        incident=new(inputs,settings,folder,DateTime.UtcNow,run.ForReplay(),media);
        Activity("Flight recorder","Armed",inputs.Length+" inputs · Private "+(media==null?"packet capture":"packets and media"));
        Footer();
    }
    void PollIncidentMonitor(DateTime now)
    {
        if(incident is not {Armed:true} watch||closing)return;
        if(!watch.Matches||watch.Inputs.Any(i=>!i.Open)){_=StopIncidentMonitorAsync();return;}
        if(busy||finalizing||bench.Running)return;
        var input=watch.Inputs.FirstOrDefault(i=>watch.RetryDue(i,now,i.Finished&&i.Status.StartsWith("Stopped · ",StringComparison.Ordinal)));
        if(input==null)return;
        // Only a terminal receiver exception is eligible. A stopped operator
        // session, change of endpoint or an active protocol can never restart.
        if(!IncidentMonitor.CanRetry(input.Options))return;
        Execute(async()=>{
            watch.Retrying(input);
            await input.Stop(p=>Deliver(input,p));
            if(closing||watch!=incident||!watch.Armed||!watch.Matches||!connections.Contains(input)||input.Open)return;
            try
            {
                StartConnection(input,false);
                watch.Reconnected(input);
                Activity(input.Options.Network,"Reconnect","Incident monitor · receive only");
            }
            catch
            {
                await StopIncidentMonitorAsync();
                throw;
            }
        });
    }
    internal Task StopIncidentMonitorAsync()
    {
        if(incident is not {Armed:true} current)return monitorClosing;
        monitorClosing=current.StopAsync(DateTime.UtcNow);
        if(!closing&&!IsDisposed){Activity("Incident monitor","Stopped","Finalizing watch");Footer();}
        return monitorClosing;
    }
    void DisposeIncidentMonitor()
    {
        if(incident is {Armed:true} current)monitorClosing=current.StopAsync(DateTime.UtcNow);
        monitorWindow?.Dispose();monitorWindow=null;
        incident=null;
    }
}
