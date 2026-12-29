using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    // One session owns input, time and evidence. These windows consume the same
    // immutable snapshot objects as the workspace and never construct a receiver.
    readonly Dictionary<(string Network,bool Vessel),(Form Window,Action Refresh)> protocolWindows=[];
    readonly Dictionary<Form,Action> inspectionHeaders=[];
    int inspectionGeneration;
    void AttachInspectionHeader(Form window)
    {
        var strip=ViewUi.Tools("sharedSession");
        strip.Padding=new(P(8),P(4),P(8),P(4));
        var stopRequests=ViewUi.Button("sharedStopPolling","Stop polling",StopActive);
        var revoke=ViewUi.Button("sharedStopSharing","Stop sharing",()=>{StopSharing();Footer();});
        var activity=ViewUi.Caption("");
        activity.UseMnemonic=false;
        strip.Controls.AddRange([stopRequests,revoke,activity]);
        window.Controls.Add(strip);
        strip.SendToBack();
        if(window is VesselDashboard vessel)vessel.AttachSessionStrip(strip);
        void Refresh()
        {
            if(strip.IsDisposed)return;
            bool sending=connections.Any(c=>c.Polling)||stoppingRequests||benchActive;
            string grant=AgentStatus();
            string progress=recordingFault!=""?recordingFault:recordAlert!=""?recordAlert:
                writer!=null?fileButton.Text:recordOutcome;
            stopRequests.Visible=sending;
            stopRequests.Enabled=!stoppingRequests;
            stopRequests.Text=stopRequests.AccessibleName=haltButton.Text;
            revoke.Visible=grant.Length>0;
            strip.Visible=sending||grant.Length>0||progress.Length>0;
            strip.BackColor=sending?operationStrip.BackColor:style.Surface;
            style.StyleButton(stopRequests);style.StyleButton(revoke);
            stopRequests.ForeColor=stopRequests.FlatAppearance.BorderColor=style.Warn;
            activity.ForeColor=sending?style.Warn:recordingFault!=""||recordAlert!=""?style.Error:style.Ink;
            activity.MaximumSize=new(Math.Max(P(140),window.ClientSize.Width-P(58)-
                (sending?stopRequests.Width:0)-(grant.Length==0?0:revoke.Width)),0);
            activity.Text=string.Join("    ·    ",new[]{sending?operation.Text:"",grant,progress}.Where(s=>s.Length>0));
        }
        inspectionHeaders[window]=Refresh;
        window.FormClosed+=(_,_)=>inspectionHeaders.Remove(window);
        window.ClientSizeChanged+=(_,_)=>Refresh();
        Refresh();
    }
    void UpdateInspectionHealth()
    {
        foreach(var update in inspectionHeaders.Values.ToArray())update();
    }
    void CloseProtocolTools()
    {
        foreach(var tool in protocolWindows.Values.ToArray())tool.Window.Close();
        protocolWindows.Clear();
    }
    void UpdateProtocolTools()
    {
        foreach(var tool in protocolWindows.Values.ToArray())
            if(!tool.Window.IsDisposed&&!tool.Window.Disposing)tool.Refresh();
    }
    void AddProtocolTools(ContextMenuStrip menu)
    {
        menu.Items.Add("Current session").Enabled=false;
        if(run.Inputs.Length==0)
            menu.Items.Add("Connect or replay a network to inspect its data").Enabled=false;
        foreach(var feed in run.Inputs)
        {
            string caption=feed.Network.Replace("&","&&")+" · "+ProtocolName(feed.Protocol).Replace("&","&&");
            menu.Items.Add(caption,null,(_,_)=>FollowStep(()=>OpenProtocolTools(feed.Network)));
            if(IsCanNetwork(feed.Protocol))
                menu.Items.Add("   Vessel systems · "+feed.Network.Replace("&","&&"),null,
                    (_,_)=>FollowStep(()=>OpenProtocolTools(feed.Network,true)));
        }
    }
    static bool IsCanNetwork(string protocol)=>protocol is "nmea2000" or "ydraw"||CanProfiles.All.Any(c=>c.Key==protocol);
    AnalysisSnapshot AnalysisFor(string network)=>run.SnapshotFor(network)??
        (following&&network=="Current"?last?.Data:null)??AnalysisSnapshot.Empty;
    internal void OpenProtocolTools(string? network=null,bool vessel=false)
    {
        if(busy||closing)return;
        if(network==null&&run.Inputs.Length>1){SpecialistMenu();return;}
        var input=run.Inputs.FirstOrDefault(x=>network==null||x.Network==network);
        if(input==null){Message("Select a network with received data.");return;}
        string name=input.Network;
        vessel|=!IsCanNetwork(input.Protocol);
        var key=(name,vessel);
        if(protocolWindows.TryGetValue(key,out var existing)&&!existing.Window.IsDisposed)
        {
            existing.Window.WindowState=FormWindowState.Normal;existing.Window.Activate();return;
        }
        Form window;
        Action refresh;
        string SourceText()
        {
            var c=connections.FirstOrDefault(x=>x.Options.Network==name);
            return $"{name} · {ProtocolName(input.Protocol)} · "+
                (c?.Open==true&&inLiveRun?c.Health(DateTime.UtcNow,run.Diagnostics.Rules.StaleSeconds):mode)+" · "+Stamp(run.Now)+" UTC";
        }
        if(vessel)
        {
            var dashboard=new VesselDashboard(style){DemoEnabled=false};
            window=dashboard;
            void OpenTarget(Action open)
            {
                if(busy||closing)return;
                dashboard.Close();
                try{open();Activate();}
                catch(Exception e){Message(e.Message,true);}
            }
            dashboard.DiagnosticsRequested+=dashboard.Close;
            dashboard.EquipmentRequested+=()=>OpenTarget(()=>{Remember();ShowPage(12,"",name);});
            dashboard.Inspect+=v=>OpenTarget(()=>AgentNavigate(1,v.Id));
            dashboard.ShowFinding+=id=>OpenTarget(()=>AgentNavigate(2,name+id));
            refresh=()=>{
                var stats=AnalysisFor(name);
                var readings=run.Signals.Where(v=>v.Network==name).ToArray();
                var feed=run.Inputs.FirstOrDefault(x=>x.Network==name);
                string? counts=feed==null?"Awaiting this input":IsCanNetwork(feed.Protocol)?null:
                    $"{feed.Count:N0} packets · {feed.Rejected:N0} rejected · {readings.Length:N0} readings";
                dashboard.Present(vesselName,SourceText(),stats,readings,counts);
            };
        }
        else if(input.Protocol is "nmea2000" or "ydraw")
        {
            var view=new DiagnosticViews{PgnName=PgnCatalog.Name};
            view.SetPreferences(night,true);
            var child=new Form{Font=Font,BackColor=style.Background,ForeColor=style.Ink,AutoScaleMode=AutoScaleMode.Dpi,
                StartPosition=FormStartPosition.CenterParent,ClientSize=new(Math.Min(P(1180),ClientSize.Width),Math.Min(P(760),ClientSize.Height)),
                MinimumSize=new(P(750),P(440))};
            window=child;
            var tools=ViewUi.Tools("sharedNmeaTools");
            tools.Controls.AddRange([
                ViewUi.Button("sharedReport","Network report…",()=>ShareReport(child,AnalysisFor(name))),
                ViewUi.Button("sharedSystems","Vessel systems",()=>OpenProtocolTools(name,true)),
                ViewUi.Button("sharedCatalog","PGN catalog…",()=>BrowseCatalog("")),
                ViewUi.Button("sharedBack","Back to workspace",child.Close)
            ]);
            ViewUi.StyleTools(tools,style);
            child.Controls.Add(view);child.Controls.Add(tools);
            Guid lease=Guid.NewGuid();
            view.ExportFrames=frames=>ExportSnapshotFrames(child,frames);
            view.ExportIncident+=instant=>{
                var selected=AnalysisFor(name).RawFrames.Where(f=>Math.Abs((f.Utc-instant).TotalSeconds)<=15).ToArray();
                ExportSnapshotFrames(child,selected);
            };
            view.JumpToTime+=time=>{if(!busy&&replay!=null)SeekTo(time);};
            view.FrameRequested+=seq=>{if(!busy){ViewEvidence(name+"#"+seq);Activate();}};
            view.IntervalRequested+=m=>{if(!busy){ViewEvidence(name+"#"+m.Sequence);Activate();}};
            bool wasReady=false;
            refresh=()=>{
                var data=AnalysisFor(name);
                if(data!=AnalysisSnapshot.Empty&&!wasReady)view.Navigate("devices");
                wasReady=data!=AnalysisSnapshot.Empty;
                child.Text="Shared session · "+SourceText();
                view.Apply(data,lease,inspectionGeneration,run.Now,replay!=null,SourceText(),(run.Now-run.Start).TotalSeconds);
            };
        }
        else
        {
            var can=new CanForm(dark:night,vesselName:vesselName,loadSettings:false,sharedProfile:input.Protocol);
            window=can;
            int generation=-1;
            refresh=()=>{
                can.PresentSession(AnalysisFor(name),SourceText(),generation!=inspectionGeneration);
                generation=inspectionGeneration;
            };
        }
        window.Name=vessel?"sharedVessel":"sharedProtocol";
        window.Text=name+" · "+(vessel?"Vessel systems":ProtocolName(input.Protocol))+" · Shared session";
        window.ShowInTaskbar=ShowInTaskbar;
        if(Location.X< -10000){window.StartPosition=FormStartPosition.Manual;window.Location=Location;}
        AttachInspectionHeader(window);
        protocolWindows[key]=(window,refresh);
        window.FormClosed+=(_,_)=>protocolWindows.Remove(key);
        try {refresh();window.Show(this);}
        catch {protocolWindows.Remove(key);inspectionHeaders.Remove(window);window.Dispose();throw;}
    }

    void ShareReport(Form owner,AnalysisSnapshot data)
    {
        if(busy||closing||data==AnalysisSnapshot.Empty)return;
        try
        {
            var now=run.Now;
            var profile=new VesselProfile{Name=vesselName,Dark=night};
            string source=replay==null?"Shared session":"Replay";
            var shell=new Form{Text="Report privacy · review before saving",StartPosition=FormStartPosition.CenterParent,
                Font=Font,BackColor=style.Background,ForeColor=style.Ink,ClientSize=new(P(855),P(545))};
            using var preview=MainForm.BuildReportPreview(shell,style,privateCopy=>
                DiagnosticReport.Render(data,source,profile,now,privateCopy),out var selection);
            if(preview.ShowDialog(owner)!=DialogResult.OK)return;
            var (html,full)=selection();
            using var picker=new SaveFileDialog {Filter="Printable report|*.html",FileName=full?"Network-private.html":"Network-redacted.html"};
            if(picker.ShowDialog(owner)!=DialogResult.OK)return;
            if(!picker.FileName.EndsWith(".html",StringComparison.OrdinalIgnoreCase))throw new IOException("Choose an HTML file.");
            OutputFiles.Write(picker.FileName,w=>w.Write(html));
        }
        catch(Exception e){Message(e.Message,true);}
    }
    void ExportSnapshotFrames(Form owner,IReadOnlyList<Frame> selected)
    {
        if(busy||closing)return;
        if(selected.Count==0){MessageBox.Show(owner,"No matching frames remain in the snapshot. Open the saved recording to recover earlier evidence.");return;}
        var frames=selected.ToArray();
        if(MessageBox.Show(owner,$"Export {frames.Length:N0} retained frames? The selection can omit earlier evidence. CSV includes raw identifiers and possible locations.",
            "Export private traffic",MessageBoxButtons.OKCancel)!=DialogResult.OK)return;
        using var picker=new SaveFileDialog{Filter="Private traffic|*.csv",FileName="Traffic-selection.csv"};
        if(picker.ShowDialog(owner)!=DialogResult.OK)return;
        try
        {
            if(File.Exists(picker.FileName)||!picker.FileName.EndsWith(".csv",StringComparison.OrdinalIgnoreCase))
                throw new IOException("Choose a new CSV file.");
            LogTools.ExportSelection(picker.FileName,frames);
            Message($"Exported {frames.Length:N0} frames.");
        }
        catch(Exception e){MessageBox.Show(owner,e.Message,"Export failed");}
    }
}
