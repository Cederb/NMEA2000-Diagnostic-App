using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    readonly List<LiveConnection> connections=[];
    List<LiveConnection> receivers=>connections.Where(c=>c.Open).ToList();
    readonly Dictionary<string,string> equipmentNames=[];
    readonly List<string> pins=[];
    readonly Dictionary<int,string> savedFilters=[];
    readonly Dictionary<int,int[]> columnLayout=[];
    string vesselName="",recordingFault="";
    bool inLiveRun;
    internal IReadOnlyList<LiveConnection> Connections=>connections;
    LiveConnection? Picked=>Selected?.Model as LiveConnection;
    static string ProtocolName(string key)=>key switch
    {
        "nmea2000"=>"NMEA 2000","nmea0183"=>"NMEA 0183","vedirect"=>"VE.Direct","ydraw"=>"Yacht Devices RAW",
        "j1939"=>"J1939","raw"=>"Raw CAN","modbus"=>"Modbus",_=>SerialProfiles.Known(key)?SerialProfiles.Label(key):CanProfiles.Find(key).Name
    };
    void Deliver(LiveConnection input,MarinePacket p)
    {
        var item=run.AcceptPacket(p);
        if(p.Gap!=MarinePacket.OperatorStop)input.Observe(item);
        if(p.Gap==null && !item.Rejected && remembered.Add((input,input.Generation)))RememberQuickConnection(input);
        if(p.Gap!=null && p.Gap!=MarinePacket.OperatorStop)Activity(p.Network,"Interruption",p.Gap);
    }
    void PublishLive()
    {
        var now=DateTime.UtcNow;
        run.Publish(now>run.Now?now:run.Now);
        PollIncidentMonitor(now);
    }
    internal LiveConnection Stage(InputOptions input,LiveConnection? replace=null)
    {
        VesselSetup.ValidateSet(connections.Where(c=>c!=replace).Select(c=>c.Options).Append(input));
        if(replace!=null){replace.Edit(input);return replace;}
        var entry=new LiveConnection(input);
        connections.Add(entry);
        return entry;
    }
    internal void StartConnection(LiveConnection input,bool allowPolling,string? recordTo=null)
    {
        if(background?.Conflicts(input.Options)==true)throw new InvalidOperationException("The background watch is using this channel.");
        if(!connections.Contains(input) || input.Open || input.Options.NeedsPolling && !allowPolling)
            throw new InvalidOperationException("Choose a stopped input and explicitly approve any polling.");
        if(bench.Running)throw new InvalidOperationException("Stop the bench before starting live inputs.");
        if(recordTo!=null && (writer!=null||receivers.Count!=0))throw new InvalidOperationException("Stop current inputs before starting a new recording.");
        // Reserve the destination first. The receiver can queue packets immediately on start.
        MarineWriter? pending=recordTo==null?null:new(recordTo);
        try
        {
            StartReceiver(input,allowPolling,pending??writer);
            if(pending!=null)
            {
                var file=pending;pending=null;
                AttachRecording(file,recordTo!);
            }
        }
        finally {pending?.Dispose();}
    }
    void StartReceiver(LiveConnection input,bool allowPolling,MarineWriter? recorder)
    {
        if(!inLiveRun)
        {
            Reset(keepMedia:true);inLiveRun=true;
            foreach(var pair in configuredLinks)run.Diagnostics.Link(pair);
        }
        StopSharing();
        input.Start(allowPolling,recorder:recorder);
        mode="Live inputs";
        Activity(input.Options.Network,input.Polling?"Start polling":"Start",input.Controller);
        Message("Opening "+input.Options.Network+" · "+input.Channel);
        Buttons();Render();
    }
    async Task ToggleInput(LiveConnection input)
    {
        bool poll=input.Options.NeedsPolling;
        if(input.Open && !input.Finished){await StopConnection(input);return;}
        if(poll && !MarineEditor.ConfirmPolling(this,style,input.Options))return;
        if(input.Open)await StopConnection(input,true);
        StartConnection(input,poll);
        if(!poll&&connections.Count==1)InspectInput(input);
    }
    internal async Task StopConnection(LiveConnection input,bool retry=false)
    {
        StopSharing();
        var ending=incident?.Includes(input)==true?StopIncidentMonitorAsync():Task.CompletedTask;
        await input.Stop(p=>Deliver(input,p));
        await ending;
        Activity(input.Options.Network,"Stop",retry?"Retry requested":"Capture stopped");
        PublishLive();
        if(receivers.Count==0 && !retry){await FinishFile();mode="Stopped · frozen";}
        Message(input.Options.Network+" stopped");Buttons();Render();
    }
    void AllStopped()
    {
        if(receivers.Count!=0 || writer!=null)throw new InvalidOperationException("Stop inputs and finish recording first.");
        if(bench.Running)throw new InvalidOperationException("Stop the running bench first.");
    }
    void FreshRun()
    {
        AllStopped();
        if(run.Inputs.Length>0 && MessageBox.Show(this,"Clear current evidence and keep the vessel setup? Saved recordings are unchanged.",
            "New capture",MessageBoxButtons.OKCancel)!=DialogResult.OK)return;
        Reset();mode="Ready · inputs stopped";Navigate(9);
    }
    void ConfigureInput(LiveConnection? existing,bool duplicate=false,bool guided=false,int family=0,InputChoice? choice=null)
    {
        playing=false;Buttons();
        if(existing is {Open:true} && !duplicate){Message("Stop this input before editing.",true);return;}
        try
        {
            string? type=null;
            LiveConnection? replace=duplicate?null:existing;
            InputOptions? input;
            bool retry;
            do
            {
                retry=false;
                if(guided)
                {
                    type=MarineEditor.ChooseHardware(this,style,family,type);
                    if(type==null)return;
                }
                input=MarineEditor.Input(this,style,connections.Count+1,existing?.Options,duplicate,type,true,
                    o=>VesselSetup.ValidateSet(connections.Where(c=>c!=replace).Select(c=>c.Options).Append(o)),
                    guided?()=>retry=true:null,choice?.Protocol,choice?.Link);
            }while(retry);
            if(input==null)return;
            var item=Stage(input,replace);
            Navigate(9);FocusItem(item.Options.Network);
            Message("Saved in this workspace · input stopped. Save the vessel setup to keep it.");
        }
        catch(Exception ex){Message(ex.Message,true);}
    }
    void RemoveInput()
    {
        if(Picked is not {} input || input.Open)return;
        if(input.Started)throw new InvalidOperationException("Begin a new capture before removing a recorded lane.");
        connections.Remove(input);Render();Buttons();
    }
    void ScopeInput(int target)
    {
        if(Picked is not {} input)return;
        Remember();ShowPage(target,"",input.Options.Network);
    }
    void MoreInput()
    {
        if(Picked is not {} item)return;
        var menu=new ContextMenuStrip();
        menu.Items.Add("Duplicate…",null,(_,_)=>FollowStep(()=>ConfigureInput(item,true))).Enabled=connections.Count<16;
        menu.Items.Add("Save vessel setup…",null,(_,_)=>FollowStep(SaveSetup));
        menu.Items.Add("Remove input",null,(_,_)=>FollowStep(RemoveInput)).Enabled=!item.Open && !item.Started;
        menu.Closed+=(_,_)=>menu.Dispose();
        var button=actions.Controls["fleetMoreInput"]!;
        menu.Show(button,0,button.Height);
    }
    void UpdateConnections()
    {
        var input=Picked;
        foreach(Button b in actions.Controls)
        {
            bool compact=body.ClientSize.Width<P(880);
            b.Visible=b.Name switch
            {
                "fleetGuided" or "fleetByDevice"=>true,
                "fleetStartRecording"=>connections.Count==1&&input is {Open:false,Options.NeedsPolling:false}&&!CanRestart,
                "fleetDuplicate" or "fleetRemoveInput"=>!compact&&input!=null,
                "fleetMoreInput"=>compact&&input!=null,
                "fleetAdapterTraffic" or "fleetInputSignals"=>input?.Started==true && inLiveRun,
                _=>input!=null
            };
            switch(b.Name)
            {
                case "fleetToggle":
                    bool stopNow=input is {Open:true,Finished:false};
                    string text=stopNow?(input!.Polling?"Stop polling":writer!=null&&receivers.Count==1?"Disconnect & save":receivers.Count>1?"Disconnect "+input.Options.Network:"Disconnect"):
                        input?.Options.NeedsPolling==true?"Start polling…":input?.Finished==true?"Retry":"Start input";
                    b.Text=b.AccessibleName=text;b.Enabled=input!=null && !busy && !bench.Running;
                    style.StyleButton(b,input!=null);
                    if(input?.Options.NeedsPolling==true){b.ForeColor=style.Warn;b.FlatAppearance.BorderColor=style.Warn;}
                    break;
                case "fleetStartRecording": b.Enabled=!busy&&!bench.Running;break;
                case "fleetEditInput": b.Enabled=input is {Open:false};break;
                case "fleetRemoveInput": b.Enabled=input is {Open:false,Started:false};break;
                case "fleetDuplicate": b.Enabled=input!=null && connections.Count<16;break;
                case "fleetAdapterTraffic":case "fleetInputSignals": b.Enabled=input?.Started==true && inLiveRun;break;
                case "fleetByDevice": b.Enabled=connections.Count<16;break;
                case "fleetGuided": b.Enabled=connections.Count<16;style.StyleButton(b,input==null);break;
            }
        }
    }

    GatewayPair[] configuredLinks=[];
    internal VesselSetup SnapshotSetup()
    {
        SaveLivePreferences();
        return new(vesselName,connections.Select(c=>c.Options).ToArray()){
            Rules=run.Diagnostics.Rules,Comparisons=configuredLinks.ToArray(),Pins=pins.ToArray(),
            Aliases=new(equipmentNames),Circuits=new(circuits),CapacityAh=run.CapacityAh,ChargeSign=run.ChargeSign,
            Tiles=tiles,Night=night,Filters=new(savedFilters),Columns=new(columnLayout)};
    }
    void SaveLivePreferences()
    {
        if(inLiveRun)configuredLinks=run.Diagnostics.Links.ToArray();
    }
    internal void RestoreSetup(VesselSetup setup)
    {
        AllStopped();setup.Validate();
        var staged=setup.Inputs.Select(o=>new LiveConnection(o)).ToArray();
        if(!PreserveJob())return;
        Reset();
        connections.Clear();connections.AddRange(staged);
        job=new(setup.Vessel);dirty=false;tiles=setup.Tiles;
        vesselName=setup.Vessel;Text="Marine diagnostics   ·   "+vesselName;
        run.Diagnostics.Rules=setup.Rules;run.CapacityAh=setup.CapacityAh;run.ChargeSign=setup.ChargeSign;
        configuredLinks=setup.Comparisons.ToArray();
        pins.Clear();pins.AddRange(setup.Pins);
        static void Copy<K,V>(Dictionary<K,V> to,Dictionary<K,V> from) where K:notnull
        {to.Clear();foreach(var pair in from)to[pair.Key]=pair.Value;}
        Copy(equipmentNames,setup.Aliases);Copy(circuits,setup.Circuits);Copy(savedFilters,setup.Filters);Copy(columnLayout,setup.Columns);
        ApplyMarineStyle(setup.Night);
        mode="Setup loaded · stopped";Navigate(9);Message(vesselName+" · Review endpoints before starting.");
    }
    void SaveSetup()
    {
        using var e=new MarineEditor(style,"Save vessel setup","Includes connection addresses, local labels, rules and dashboard. Store this file privately. Loading it leaves all inputs stopped.","Choose file…");
        var name=e.Line("Vessel",vesselName);
        if(!e.Edit(this,()=>{(SnapshotSetup() with {Vessel=name.Text.Trim()}).Validate();}))return;
        using var file=new SaveFileDialog {Filter="Vessel setup|*.vessel.json",DefaultExt="vessel.json",FileName="Boat.vessel.json"};
        if(file.ShowDialog(this)!=DialogResult.OK)return;
        if(!file.FileName.EndsWith(".vessel.json",StringComparison.OrdinalIgnoreCase))throw new IOException("Use a .vessel.json file.");
        var copy=SnapshotSetup() with {Vessel=name.Text.Trim()};
        copy.Save(file.FileName);
        if(!dirty && job.Vessel==vesselName && job.Checks.All(c=>c.Status=="Pending"))
            job=job with {Vessel=copy.Vessel};
        vesselName=copy.Vessel;Text="Marine diagnostics   ·   "+vesselName;
        Message("Saved vessel setup · "+vesselName);
    }
    void LoadSetup()
    {
        AllStopped();
        using var file=new OpenFileDialog{Filter="Vessel setup|*.vessel.json|JSON|*.json"};
        if(file.ShowDialog(this)!=DialogResult.OK)return;
        var setup=VesselSetup.Load(file.FileName);
        if(MessageBox.Show(this,$"Load {setup.Vessel} with {setup.Inputs.Length} stopped inputs?\n\nThis replaces the open setup and current analysis. Unsaved setup changes will be lost.",
            "Open vessel setup",MessageBoxButtons.OKCancel)!=DialogResult.OK)return;
        RestoreSetup(setup);
    }
    void SetupMenu()
    {
        var menu=new ContextMenuStrip();
        void Item(string text,Action action,bool enabled=true)
        {
            var it=menu.Items.Add(text);it.Enabled=enabled;
            it.Click+=(_,_)=>{try{action();}catch(Exception e){Message(e.Message,true);}};
        }
        bool idle=receivers.Count==0&&!bench.Running;
        Item("Open vessel setup…",LoadSetup,idle);
        Item("Save setup as…",SaveSetup);
        Item("New capture · keep setup",FreshRun,idle);
        menu.Items.Add(new ToolStripSeparator());
        Item("Diagnostic rules…",EditRules);
        Item("Battery calculation…",EnergySettings);
        Item(night?"Day theme":"Night theme",()=>{ApplyMarineStyle(!night);Render();});
        menu.Items.Add(new ToolStripSeparator());
        Item("Connections",()=>Navigate(9));
        Item("Recordings…",OpenLibrary);
        menu.Closed+=(_,_)=>menu.Dispose();
        menu.Show(setupButton,0,setupButton.Height);
    }
}
