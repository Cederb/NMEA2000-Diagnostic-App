using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    Button foldDetails=null!,copyDetails=null!;
    bool detailsHidden=true,trafficDetailsHidden,dockRight,changingDrawer;
    bool EvidenceHidden
    {
        get=>page==7?trafficDetailsHidden:detailsHidden;
        set{if(page==7)trafficDetailsHidden=value;else detailsHidden=value;}
    }
    int drawerWidth=305,drawerHeight=128;
    SplitContainer? evidenceDrawer;
    MarineWire[]? heldPackets;
    DateTime heldAt;
    void ToggleTraffic()
    {
        if(page!=7||busy)return;
        if(heldPackets==null)
        {
            heldAt=run.Now;
            heldPackets=lastSnapshot=run.Traffic.ToArray();snapshotNumber++;
            Render();
        }
        else
        {
            heldPackets=lastSnapshot=null;
            Render();
            if(rows.Count!=0)FocusItem(rows[0].Id,0);
        }
    }
    void ConfigureEvidence(Panel bar)
    {
        Button ActionButton(string name,string label,int width,Action action)
        {
            var b=ViewUi.Button(name,label,action);
            b.AutoSize=false;b.MinimumSize=Size.Empty;b.Width=P(width);b.Dock=DockStyle.Right;
            b.Padding=Padding.Empty;style.StyleButton(b);bar.Controls.Add(b);
            return b;
        }
        copyDetails=ActionButton("fleetCopy","Copy details",106,()=>{
            if(busy||detail.TextLength==0)return;
            try
            {
                Clipboard.SetText(detail.SelectionLength==0?detail.Text:detail.SelectedText);
                Message(detail.SelectionLength==0?"Details copied to the clipboard.":"Selection copied to the clipboard.");
            }
            catch(Exception e){Message(e.Message,true);}
        });
        tips.SetToolTip(copyDetails,"Copy the selection or all details. This can include private vessel and position data.");
        foldDetails=ActionButton("fleetFold","Hide details",112,ToggleDetails);
        tips.SetToolTip(foldDetails,"Show or hide details  ·  Ctrl+E");
    }
    void ToggleDetails()
    {
        if(busy||landing.Visible||Selected==null&&page!=10)return;
        EvidenceHidden=!EvidenceHidden;LayoutEvidence();
    }
    void ConfigureEvidenceDrawer()
    {
        var data=body.GetControlFromPosition(0,3)!;
        var pad=detail.Parent!;
        body.Controls.Remove(data);body.Controls.Remove(pad);
        body.RowStyles[5]=new(SizeType.Absolute,0);
        evidenceDrawer=new SplitContainer
        {
            Name="fleetEvidenceDrawer",AccessibleName="Resize signal and packet details",Dock=DockStyle.Fill,
            Margin=Padding.Empty,Orientation=Orientation.Horizontal,SplitterWidth=P(6),Panel2Collapsed=true,
            Panel1MinSize=0,Panel2MinSize=0,FixedPanel=FixedPanel.Panel2
        };
        evidenceDrawer.Panel1.Controls.Add(data);evidenceDrawer.Panel2.Controls.Add(pad);
        body.Controls.Add(evidenceDrawer,0,3);
        evidenceDrawer.SplitterMoved+=(_,_)=>{
            if(changingDrawer||evidenceDrawer.Panel2Collapsed||!evidenceDrawer.Visible)return;
            if(evidenceDrawer.Orientation==Orientation.Vertical)
                drawerWidth=Math.Clamp(evidenceDrawer.Panel2.ClientSize.Width*96/DeviceDpi,190,800);
            else drawerHeight=Math.Clamp(evidenceDrawer.Panel2.ClientSize.Height*96/DeviceDpi,74,500);
        };
        evidenceDrawer.Resize+=(_,_)=>LayoutEvidence();
    }
    void LayoutEvidence()
    {
        if(foldDetails==null||body.RowStyles.Count!=6||evidenceDrawer==null||changingDrawer||evidenceDrawer.IsDisposed)return;
        changingDrawer=true;
        try
        {
        bool any=!(page==0&&IdleSession&&!Filtered)&&(page==10||Selected!=null);
        bool show=any&&!EvidenceHidden;
        int height=any?Math.Max(P(31),Font.Height+P(8)):0;
        var caption=state.Parent!;
        // The caption is hidden on an empty page. The first packet can arrive
        // after multiple compact-layout changes while its bounds are stale.
        // Replace the row style so the table invalidates its cached row sizes.
        if(body.RowStyles[4].Height!=height||caption.Visible!=any)
        {
            caption.Visible=any;
            body.RowStyles[4]=new(SizeType.Absolute,height);
            body.PerformLayout();
        }
        foldDetails.Text=foldDetails.AccessibleName=EvidenceHidden?"Show details":"Hide details";
        copyDetails.Visible=show && Selected!=null;
        if(show)
        {
            var split=evidenceDrawer;
            bool side=dockRight&&body.ClientSize.Width>=P(940);
            var next=side?Orientation.Vertical:Orientation.Horizontal;
            if(split.Orientation!=next)split.Orientation=next;
            split.Panel2Collapsed=false;
            int space=(side?split.ClientSize.Width:split.ClientSize.Height)-split.SplitterWidth;
            int size=side?Math.Min(P(drawerWidth),Math.Max(P(190),space-P(675))):
                Math.Min(P(drawerHeight),Math.Max(P(68),space/3));
            int at=Math.Max(0,space-size);
            if(space>0&&split.SplitterDistance!=at)split.SplitterDistance=at;
        }
        else evidenceDrawer.Panel2Collapsed=true;
        if(any&&evidenceDrawer.Bottom>caption.Top)body.PerformLayout();
        }
        finally {changingDrawer=false;}
    }
    void StartSearch(string term="",ResultGroup group=ResultGroup.All)
    {
        if(page!=14 || category!=group)
        {
            if(page==14 && term.Length==0 && group==ResultGroup.All)term=search.Text;
            Remember();ShowPage(14,term,group:group);
        }
        search.Focus();search.SelectAll();
    }
    void BrowseCatalog(string term)
    {
        if(busy||closing)return;
        try
        {
            using var dialog=MainForm.CreateCatalog(this,style,term);
            dialog.ShowDialog(this);
        }
        catch(Exception ex){Message(ex.GetBaseException().Message,true);}
    }
    void RelatedSignal()
    {
        if(Selected?.Model is not MarineValue v)return;
        if(!run.Signals.Any(s=>s.Id==v.Id)){Message("No current reading for this finding. Try Show packet instead.");return;}
        AgentNavigate(1,v.Id);
    }
    void RelatedEquipment()
    {
        if(Selected?.Model is MarineValue v)AgentNavigate(12,EquipmentKey(v));
    }
    void RelatedNetwork(int target)
    {
        if(Selected?.Model is not FeedStatus f)return;
        Remember();ShowPage(target,"",f.Network);
    }
    void ClearScope()
    {
        var key=Selected?.Id;
        Remember();scope=null;Render();
        if(key!=null)FocusItem(key);
    }
    sealed record Shortcut(Action Open);
    internal void StartExample(bool serial)
    {
        if(busy||closing||bench.Running||receivers.Count!=0){Message("Stop live inputs and the bench before opening an example.");return;}
        if(serial)Execute(LoadSerialWorkshop);
        else Execute(async()=>{await LoadExample();Navigate(3);});
    }
    IEnumerable<Item> Shortcuts(string term)
    {
        // Only navigation and local dialogs. Never start, stop, send, share or
        // change a vessel configuration from the search box.
        var words=term.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        bool Matches(string text)=>words.All(w=>text.Contains(w,StringComparison.OrdinalIgnoreCase));
        Item Tool(string title,string hint,Action open)=>new("tool/"+title,["Tool","—",title,hint],
            title+"\r\n"+hint,new Shortcut(open));
        bool lookup=int.TryParse(term.StartsWith("PGN ",StringComparison.OrdinalIgnoreCase)?term[4..]:term,out int n)
            && n>0 && Canboat.Entries.Any(e=>e.Pgn==n);
        if(lookup)
            yield return Tool("PGN "+n,"Look up its fields, units and variants in the offline catalog.",()=>BrowseCatalog(n.ToString()));
        (int Page,string Hint,string Tags)[] routes=[
            (9,"Configure and monitor inputs.","yacht devices yden ydnr ydwg wifi wi-fi ethernet raw serial rs422 rs-422 usb-rs422 fastnet j1587 j1708 torqeedo tqbus lls dfm dmx rdm gill jk bms pylontech ve.bus mk3 victron vedirect hex usb rs485 usb-rs485 usb-rs-485 rs-485 com rtu parity ethernet serial can fd tcp udp adapter port bitrate polling modbus waveshare ucan canable pcan slcan kvaser connect receive hardware nmea 0183"),
            (0,"View network traffic and activity.","overview networks session packets"),
            (10,"Trace paths between inputs and equipment.","wiring diagram map links"),
            (12,"Inspect sources and edit local labels.","devices equipment aliases names sensors"),
            (11,"Monitor pinned signals and trends.","favorites favourites instruments tiles charts dashboard"),
            (1,"Find a reading, graph it or pin it.","measurements values live data voltage"),
            (2,"Investigate active and past findings.","faults fault history issues alarms errors warnings stale"),
            (3,"Compare readings across networks.","translate translation mismatch difference pair"),
            (4,"Check power sources, batteries and runtime.","bank battery electrical current power generator victron"),
            (5,"Review energy measurements over time.","watts consumption history"),
            (6,"Inspect circuits and transitions.","switch lights czone relays"),
            (7,"Review packets and raw bytes.","frames hex payload can rejected"),
            (8,"Open an inspection or prepare a report.","job report service checklist export"),
            (13,"Review local events and sharing permissions.","mcp agent ai permissions revoke access audit")
        ];
        foreach(var r in routes)
            if(Matches(pages[r.Page]+" "+r.Hint+" "+r.Tags))
                yield return Tool(pages[r.Page],r.Hint,()=>Navigate(r.Page));
        if(Matches("PGN catalog canboat lookup database dictionary definition field victron register vreg"))
            yield return Tool("PGN catalog","Browse offline PGNs and Victron registers.",()=>BrowseCatalog(""));
        if(Matches("camera microphone webcam media sound audio video record synchronized view gauge alarm"))
            yield return Tool("Camera & microphone","Preview devices or review media at the packet time.",OpenMedia);
        if(Matches("diagnostic timeline synchronized playback cursors events markers waveform annotations graph"))
            yield return Tool("Diagnostic timeline","Review signals, faults and media together.",()=>{
                if(replay!=null)OpenTimeline();else Message("Open a recording first. Choose Timeline in the playback bar.");
            });
        if(Matches("instrument panel dial calibration alarm OCR gauge lamp display digits measure"))
            yield return Tool("Inspect instrument panel","Measure a gauge, indicator or alarm using authorized media.",OpenInstruments);
        if(Matches("vessel topology equipment map links power firmware conflicts gateways"))
            yield return Tool("Vessel topology","Trace observed links, gateway candidates and equipment changes.",OpenVesselTopology);
        if(Matches("investigate faults correlation baseline comparison healthy vessel history change"))
            yield return Tool("Investigate faults","Compare a scan with healthy operation and trace possible causes to packets.",OpenStudy);
        if(primary&&Matches("unattended monitoring overnight watch startup tray passive multi day"))
            yield return Tool("Unattended monitoring","Record passive inputs in the background and track storage and interruptions.",OpenLongWatch);
        if(Matches("search recording history index signals recurring voltage patterns operating conditions baseline long recordings watch segments"))
            yield return Tool("Search recording history","Search across completed segments and locate the original evidence.",OpenHistory);
        if(Matches("incident monitor flight recorder overnight unattended threshold circular buffer pre trigger post capture retry rule"))
            yield return Tool("Incident monitor","Capture faults across live inputs with optional camera and microphone.",OpenIncidentMonitor);
        if(Matches("recover incident events saved flight recordings power failure watch"))
            yield return Tool("Review incidents","Open or recover the event recordings in a watch folder.",()=>ReviewFlights(null));
        if(Matches("equipment tests sequence simulation expectation validation pass fail response gauge panel"))
            yield return Tool("Equipment tests","Define a sequence and check observed responses against tolerances.",OpenEquipmentTest);
        if(Matches("workshop service report technician export PDF HTML evidence"))
            yield return Tool("Service report","Review the evidence, privacy settings and technician notes before export.",OpenWorkshopReport);
        if(Matches("Active output transmit send replay CAN serial test messages"))
            yield return Tool("Active output","Review a bench target and messages without sending.",()=>{
                if(CanPrepareOutput)OpenOutput();else Message("Stop polling or simulation before preparing output.");
            });
        if(Matches("Test bench simulation navigation wind engine gauges autopilot virtual output"))
            yield return Tool("Test bench","Open the simulator and review a scenario.",()=>{
                if(benchButton.Enabled)OpenBench();else Message("Stop input receivers before opening the bench.");
            });
        if(Matches("Vessel setup profile load save configuration import export settings night day theme dark"))
            yield return Tool("Vessel setup","Open or save a setup and change the workspace theme.",SetupMenu);
        if(Matches("Serial workshop demo simulation 16 inputs batteries instruments"))
            yield return Tool("Serial workshop","Open the simulated battery comparison and 16 inputs.",()=>StartExample(true));
        if(Matches("Gateway demo simulation 6 engines rpm"))
            yield return Tool("Gateway demo","Compare engine speeds across a simulated gateway.",()=>StartExample(false));
        if(Matches("Open recordings log files marine replay csv import"))
            yield return Tool("Open recordings","Select one or more files for replay.",()=>{
                if(open.Enabled)OpenFiles();else Message("Stop live inputs and the bench before opening recordings.");
            });
        if(Matches("Recording library history recent sessions files"))
            yield return Tool("Recordings","Find a previous recording or review interruptions.",OpenLibrary);
        if(primary&&Matches("Single bus NMEA 2000 analyzer analyzers protocol tools J1939 engine battery bms raw CAN specialist JK PGN"))
            yield return Tool("Protocol tools","Inspect inputs in this session or choose a separate analyzer.",()=>{
                if(run.Inputs.Length>0)OpenProtocolTools();else if(current.Enabled)SpecialistMenu();
            });
    }
}
