using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    readonly Dictionary<string,string> circuits=[];
    bool showChanges;
    string Help=>page switch
    {
        9=>"Choose Add input to set up USB, Ethernet or serial equipment. Open a saved setup from Vessel setup. Inputs stay stopped until you start them.",
        10=>"Select a network or source to inspect it. Paired readings are configured comparisons. Possible matches share a metric and unit. Physical wiring is unverified.",
        11=>"Open All signals and pin a reading. Save your dashboard with Vessel setup.",
        12=>"No equipment readings yet. Start an input or play a recording.",
        13=>"Activity includes receiver changes, polling and local AI access. No hardware controls are granted through MCP.",
        14=>"Enter part of a name, protocol, metric, PGN or identifier to search this workspace.",
        0=>"Inspect one input from Start or manage multiple receivers in Connections.",
        1=>"Choose a decoder for each network. Double-click a reading to locate the supporting packet.",
        2=>"No matching events. Rules use recent observations. A quiet screen cannot establish hardware health.",
        3=>"Pair two signals measuring the same quantity. Both must have the same unit and metric. Only compare equivalent instruments.",
        4 or 5=>"Waiting for electrical data. Power requires watts or current and voltage from the same bank. Verify the current direction.",
        6=>"No matching switch data. Only received reports are monitored. No controls are transmitted.",
        7=>"The last 4,096 packets appear here. Record live inputs to retain the complete stream.",
        _=>"Record an inspection and supporting evidence for each check. Hardware is pending until explicitly checked."
    };
    internal void AgentNavigate(int target,string? key)
    {
        if(target==15){OpenLibrary(key);return;}
        if(target==6 && showChanges)
        {
            Remember();showChanges=false;ShowPage(6,"");
        }
        else
        {
            if(target==page && key!=null && !Filtered && Selected?.Id!=key)Remember();
            Navigate(target);
        }
        if(key!=null && !FocusItem(key))
            throw new InvalidOperationException("The selected item is no longer available.");
    }
    void Navigate(int target)
    {
        if(target!=page || Filtered)Remember();
        ShowPage(target,"");
    }
    void ShowPage(int target,string term,string? network=null,ResultGroup group=ResultGroup.All)
    {
        heldPackets=null;
        page=target;rendering=true;started=true;category=group;
        scope=network;search.Text=term;
        search.PlaceholderText=page switch
        {
            14 when group==ResultGroup.Setup=>"Device or protocol",14=>"Tool, signal, PGN or packet",1=>"Signal, source or PGN",2=>"Finding, status or source",
            7=>"Protocol, PGN or data",8=>"Check or evidence",_=>"Filter this page  ·  Ctrl+F"
        };
        for(int i=0;i<pages.Length;i++)
        {
            style.StyleButton(navigation[i],i==page);
            navigation[i].FlatAppearance.BorderSize=i==page?1:0;
        }
        heading.Text=pages[page];
        actions.SuspendLayout();
        while(actions.Controls.Count>0) actions.Controls[0].Dispose();
        void Button(string id,string label,Action callback)
        {
            var b=ViewUi.Button("fleet"+id,label,()=>
            {
                if(busy)return;
                try {callback();}
                catch(Exception e){Message(e.GetBaseException().Message,true);}
            });
            actions.Controls.Add(b);style.StyleButton(b,actions.Controls.Count==1);
        }
        void Columns(params (string Name,int Weight)[] cols)
        {
            table.RowCount=0;table.Columns.Clear();
            foreach(var (name,weight) in cols)
                table.Columns.Add(new DataGridViewTextBoxColumn {HeaderText=name,MinimumWidth=P(page==9 && name=="Pkt/s"?54:page==9?70:78),
                    FillWeight=weight,SortMode=DataGridViewColumnSortMode.NotSortable});
        }
        switch(page)
        {
            case 0:
                Columns(("Network",18),("Protocol",16),("Packets",11),("Rejected",11),("Last UTC",15),("Latest activity",29));
                Button("Values","Signals",()=>RelatedNetwork(1));Button("Devices","Equipment",()=>RelatedNetwork(12));
                Button("Faults","Check faults",()=>RelatedNetwork(2));Button("Raw","Traffic",()=>RelatedNetwork(7));
                Button("Rules","Rules…",EditRules);Button("OverviewConnections","Connections",()=>Navigate(9));break;
            case 1:
                Columns(("Network",106),("System",110),("Source",165),("Signal",166),("Value",100),("Status",95),
                    ("Unit",60),("Rate",70),("Age",74),("Trend",83),("Min",76),("Max",76),("Change",83),("PGN / SPN",116));
                Button("Find","Show packet",FindPacket);Button("Source","Source",RelatedEquipment);
                Button("Pin","Pin signal",TogglePin);Button("Detach","Chart",DetachChart);
                Button("Freeze","Freeze display",ToggleSignalFreeze);
                Button("Baseline","Set baseline",ToggleBaseline);
                Button("Compare","Compare…",Pair);
                Button("SignalMore","More ▾",SignalMenu);break;
            case 2:
                Columns(("First UTC",13),("Finding",24),("State",12),("Level",10),("Confidence",14),("Duration",10),("Source",17));
                Button("Find","Show packet",FindPacket);Button("Reading","View signal",RelatedSignal);Button("InspectPair","View pair",CompareFinding);
                if(replay!=null)Button("Onset","Go to onset",ReviewOnset);
                Button("Rules","Rules…",EditRules);
                Button("Active","Active only",()=>search.Text="Active");Button("All","All events",()=>search.Clear());break;
            case 3:
                Columns(("Original",22),("Translated",22),("Result",17),("Difference",13),("Offset",10),("Pairs",7),("Pearson r",9));
                Button("Pair","Pair signals…",Pair);
                Button("Original","Original packet",()=>PairPacket(true));Button("Translated","Translated packet",()=>PairPacket(false));
                Button("Unpair","Remove pair",()=>{if(Selected?.Model is GatewayPair p){run.Diagnostics.Unlink(p.Translated);RefreshRules();}});
                Button("Faults","Fault history",()=>Navigate(2));break;
            case 4:
                Columns(("Input / equipment",29),("Role or signal",16),("Reading",16),("+ Wh",12),("− Wh",12),("Runtime",15));
                Button("EnergySetup","Bank settings…",EnergySettings);Button("Timeline","View history",()=>Navigate(5));
                Button("Banks","Bank and cell data",()=>{Navigate(1);search.Text="Batteries";});break;
            case 5:
                Columns(("UTC",14),("Source",26),("Role",16),("Power",15),("+ Wh",14),("− Wh",15));
                Button("Balance","Energy flow",()=>Navigate(4));break;
            case 6:
                if(showChanges) Columns(("UTC",15),("Network",14),("Source",24),("Circuit",22),("From",12),("To",13));
                else Columns(("Network",14),("Bank / source",28),("Circuit",21),("Reading",14),("State",14),("PGN",9));
                Button("Changes",showChanges?"Current state":"Transitions",ToggleChanges);
                Button("Alias","Label circuit…",LabelCircuit);Button("Find","Show packet",FindPacket);break;
            case 7:
                Columns(("UTC",15),("Network",14),("No.",9),("Kind",13),("Message",28),("Raw data",21));
                Button("Hold","Hold view",ToggleTraffic);Button("Bytes","Inspect bytes…",InspectBytes);
                Button("SourceReadings","Source signals",SourceReadings);
                Button("PacketPgn","PGN fields…",()=>{if(SelectedPgn() is {} pgn)BrowseCatalog(pgn.ToString());});
                Button("Errors","Rejected only",()=>search.Text="Rejected");Button("Clear","All packets",()=>search.Clear());break;
            case 8:
                Columns(("Inspection",41),("Outcome",15),("Checked UTC",18),("Evidence",26));
                Button("Job","Job details…",EditJob);Button("Check","Inspect…",EditCheck);
                Button("Load","Open job…",LoadJob);Button("Save","Save job…",SaveJob);
                Button("Export","Service report…",ExportReport);break;
            case 9:
                Columns(("Input",18),("Protocol",16),("Interface / channel",24),("State",14),("Pkt/s",9),("Age",10),("Rejects",12));
                table.Columns[5].ToolTipText="Time since the last valid packet";
                Button("Guided","＋ Add input…",()=>ConfigureInput(null,guided:true));
                Button("ByDevice","Find input…",FindInput);
                Button("Toggle","Start input",()=>{if(Picked is {} input)Execute(()=>ToggleInput(input));});
                Button("StartRecording","Start and record…",()=>{if(Picked is {} input)StartStopped(input,true);});
                Button("EditInput","Edit…",()=>ConfigureInput(Picked));
                Button("Duplicate","Duplicate…",()=>ConfigureInput(Picked,true));
                Button("InputSignals","Signals",()=>ScopeInput(1));
                Button("AdapterTraffic","Traffic",()=>ScopeInput(7));
                Button("RemoveInput","Remove",RemoveInput);Button("MoreInput","More ▾",MoreInput);
                break;
            case 10:
                Button("MapExpand",expandSources?"Group by network":"Expand sources",()=>{expandSources=!expandSources;var text=search.Text;ShowPage(10,text);});
                Button("MapInputs","Connections",()=>Navigate(9));
                Button("MapCompare","Check translations",()=>Navigate(3));
                Button("MapEquipment","Equipment",()=>Navigate(12));break;
            case 11:
                Columns(("Network",16),("System",14),("Source",20),("Signal",19),("Reading",16),("State",15));
                Button("Layout",tiles?"Table":"Tiles",()=>{tiles=!tiles;Render();});
                Button("Sync","Compare charts",OpenComparison);
                Button("Pin","Pin signal",TogglePin);Button("Up","Move up",()=>ShiftPin(-1));Button("Down","Move down",()=>ShiftPin(1));
                Button("Detach","Live chart",DetachChart);Button("Find","Show packet",FindPacket);
                Button("Browse","All signals",()=>Navigate(1));break;
            case 12:
                Columns(("Network",17),("Equipment",26),("Protocol",17),("Signals",10),("Condition",15),("Last UTC",15));
                Button("EquipmentValues","View signals",OpenEquipment);
                Button("Rename","Label equipment…",RenameEquipment);
                Button("Paths","Topology",()=>Navigate(10));break;
            case 13:
                Columns(("Time UTC",16),("Operation",20),("Source",23),("Detail",41));
                Button("Access","AI permissions…",AgentSettings);
                Button("RevokeAccess","Revoke AI",()=>{StopSharing();Render();});
                Button("ActiveInputs","Connections",()=>Navigate(9));break;
            case 14:
                Columns(("Type",12),(category==ResultGroup.Setup?"Interface":category==ResultGroup.All?"Source / link":"Network",17),("Result",31),("Details",40));
                Button("Category",categoryNames[(int)category]+" ▾",GroupMenu);
                Button("Go","Open result",OpenSelected);Button("Catalog","PGN catalog…",()=>BrowseCatalog(search.Text.Trim()));break;
        }
        if(page is 1 or 2 or 7 or 12)Button("Scope","All sources",ClearScope);
        PrepareInspectionColumns();
        ApplyColumns();
        actions.ResumeLayout(true);rendering=false;
        Buttons();Render();
    }

    static string Stamp(DateTime t)=>t==default?"—":t.ToString("HH:mm:ss.fff");
    static string ReadingState(MarineValue v)=>v.Stale?"Stale":v.Tentative?"Unverified":v.Alarm?"Alert":
        v.Validity==FieldValidity.Valid?"Current":v.Validity.ToString();
    static string Evidence(MarineValue v)
    {
        string frames=v.Frames.Count==0?"#"+v.Sequence:string.Join(", ",v.Frames.Select(id=>"#"+id));
        return $"{v.Network}  ·  {v.Protocol}  ·  {v.Source}  ·  {v.Label}   {v.Display}  ·  {ReadingState(v)}\r\n"+
            $"{Stamp(v.Utc)} UTC  ·  {frames}  ·  {v.Metric}  ·  {PgnAndSpn(v)}  ·  {v.Definition}\r\n{GroupedHex(v.RawHex)}";
    }
    string Circuit(MarineValue v)=>circuits.GetValueOrDefault(v.Id,v.Label);
    void Render()
    {
        if(IsDisposed||closing)return;
        RefreshInspection();
        bool followNewest=page==7&&heldPackets==null&&table.CurrentCell?.RowIndex==0&&table.FirstDisplayedScrollingRowIndex==0;
        var id=followNewest?null:Selected?.Id;
        int top=Math.Max(0,table.FirstDisplayedScrollingRowIndex);
        rendering=true;
        rows.Clear();
        string term=search.Text.Trim();
        void Add(string key,string[] cells,string details,object? model=null,Severity level=Severity.Info,GatewayPair? link=null,DateTime? firstUtc=null)
        {
            if(page is 1 or 11 && term is "Alert" or "Unverified" or "Stale")
            {
                if(cells[5]!=term)return;
            }
            else if(page==9 && term is "Offline" or "Quiet" or "Invalid data" or "Polling")
            {
                if(term=="Polling"?model is not LiveConnection {Polling:true}:cells[3]!=term)return;
            }
            else if(page==2 && (term.Equals("Active",StringComparison.OrdinalIgnoreCase) || term is "Recovered" or "Interrupted"))
            {
                if(!cells[2].Equals(term,StringComparison.OrdinalIgnoreCase))return;
            }
            else if(page==2 && term is "Error" or "Warning")
            {
                if(cells[3]!=term)return;
            }
            else if(page==7 && term.Equals("Rejected",StringComparison.OrdinalIgnoreCase))
            {
                if(model is not MarineWire {Rejected:true})return;
            }
            else if(term.Length>0 && !cells.Any(c=>c.Contains(term,StringComparison.OrdinalIgnoreCase)) &&
                !details.Contains(term,StringComparison.OrdinalIgnoreCase))return;
            rows.Add(new(key,cells,details,model,level,link,firstUtc));
        }
        string message="";
        int active=run.Diagnostics.History.Count(f=>f.State=="Active")+run.Findings.Count(i=>i.Finding.State==FindingState.Active);
        switch(page)
        {
            case 0:
                foreach(var i in run.Inputs)
                {
                    var r=receivers.FirstOrDefault(r=>r.Options.Network==i.Network);
                    string activity=r?.Finished==true?r.Status:i.Status;
                    Add(i.Network,[i.Network,ProtocolName(i.Protocol),i.Count.ToString("N0"),i.Rejected.ToString(),Stamp(i.Last),activity],
                        $"{i.Network}   ·   {i.Protocol}   ·   {i.Last:u}\r\n{r?.Status??mode}\r\n{i.Status}",i,
                        r?.Finished==true?Severity.Error:i.Rejected>0?Severity.Warning:Severity.Info);
                }
                foreach(var r in receivers.Where(r=>!run.Inputs.Any(i=>i.Network==r.Options.Network)))
                    Add(r.Options.Network,[r.Options.Network,r.Options.Protocol,"0","0","—",r.Status],
                        r.Status+" · Waiting for packets.",r,r.Finished?Severity.Error:Severity.Info);
                message=$"{run.Signals.Length:N0} readings    ·    {active} active findings    ·    {run.Inputs.Sum(i=>i.Count):N0} packets";
                break;
            case 1:
                foreach(var v in SignalRows.Where(v=>scope==null || v.Network==scope || EquipmentScope(v)==scope)
                    .OrderBy(v=>v.Network).ThenBy(v=>v.System).ThenBy(v=>v.Source).ThenBy(v=>v.Label))
                    Add(v.Id,SignalCells(v),SignalEvidence(v),v,
                        v.Stale?Severity.Warning:v.Alarm?Severity.Error:Severity.Info);
                SortSignals();
                message=SignalSummary();break;
            case 2:
                foreach(var f in run.Diagnostics.History)
                {
                    var primary=scope==null?f.Evidence.FirstOrDefault():f.Evidence.FirstOrDefault(v=>v.Network==scope);
                    if(scope!=null && primary==null)continue;
                    string name=primary!=null && f.Check is "Reported alert" or "Update overdue" or "Source difference"?
                        primary.Label+" · "+f.Check:f.Check;
                    Add(f.Id+f.Started.Ticks,[Stamp(f.Started),name,f.State,f.Severity.ToString(),f.Confidence,$"{f.Duration.TotalSeconds:0.#} s",
                        primary==null?"—":primary.Network+" · "+primary.Source],
                        $"Next check  ·  {f.Action}\r\n{f.Cause}\r\n{f.Severity} · {f.Confidence} · {f.Started:u} – {f.Last:u}\r\n"+
                        string.Join("\r\n",f.Evidence.Select(Evidence)),primary,f.State=="Active"?f.Severity:Severity.Info,f.Link,f.Started);
                }
                foreach(var entry in run.Findings)
                {
                    if(scope!=null && entry.Network!=scope)continue;
                    var f=entry.Finding;
                    string label=f.Code=="MissingStream"?"Missing stream":f.Code;
                    string source=entry.Network;
                    if(f.Stream is {} stream){label+=" · PGN "+stream.Pgn;source+=" · SA "+stream.Source;}
                    Add(entry.Network+f.Id,[Stamp(f.FirstUtc),label,f.State.ToString(),f.Severity.ToString(),"Network",
                        $"{(f.LastUtc-f.FirstUtc).TotalSeconds:0.#} s",source],
                        $"{source}  ·  {label}  ·  {f.Code}\r\n{f.Reason}\r\n{f.NextCheck}\r\n{f.Severity} · {entry.Network} · #{f.FirstSequence} – #{f.LastSequence}",entry,
                        f.State==FindingState.Active?f.Severity:Severity.Info,firstUtc:f.FirstUtc);
                }
                message=$"{rows.Count(r=>r.Cells[2]=="Active")} active here    ·    Interrupted means evidence was lost";break;
            case 3:
                var index=run.Signals.GroupBy(v=>v.Id).ToDictionary(g=>g.Key,g=>g.Last());
                foreach(var link in run.Diagnostics.Links)
                {
                    var c=run.Diagnostics.Compare(link,index);
                    var a=index.GetValueOrDefault(link.Original);var b=index.GetValueOrDefault(link.Translated);
                    string Name(MarineValue? v)=>v==null?"Missing":v.Network+" · "+v.Display;
                    Add(link.Translated,[Name(a),Name(b),c.State,c.Difference is double d?$"{d:0.###} {a?.Unit}":"—",
                        c.SkewSeconds is double s?$"{s:0.###} s":"—",c.Pairs.ToString(),c.Correlation?.ToString("0.###")??"—"],
                        $"Tolerance ±{link.Tolerance} {a?.Unit}  ·  max capture offset {link.MaxSkewSeconds} s\r\n"+
                        (a==null?link.Original:Evidence(a))+"\r\n"+(b==null?link.Translated:Evidence(b)),
                        link,c.State=="Matched"?Severity.Info:Severity.Warning);
                }
                message="Translated minus original    ·    Offset measures the difference in capture times";break;
            case 4:case 5:
                foreach(var flow in page==4?run.Flows.OrderByDescending(f=>f.Watts.HasValue).AsEnumerable():run.Energy.History)
                {
                    string power=flow.Watts is double w?$"{w:0.##} W":"Unknown";
                    string pos=flow.InWh.ToString("0.###"),neg=flow.OutWh.ToString("0.###");
                    Add(flow.Id+(page==4?"":flow.Utc.Ticks.ToString()),page==4?
                        [flow.Source,flow.Role,power,pos,neg,flow.Hours is double h?$"{h:0.##} h":"—"]:
                        [Stamp(flow.Utc),flow.Source,flow.Role,power,pos,neg],
                        $"{flow.Source} · {flow.Utc:u}\r\n{flow.Detail}\r\nNet {flow.InWh-flow.OutWh:0.###} Wh. Integration skips gaps over 5 s. Each meter is independent.",flow);
                }
                if(page==4)
                    foreach(var v in run.Signals.Where(v=>v.System is VesselSystem.Batteries or VesselSystem.Generators or VesselSystem.Electrical &&
                        v.Metric!="battery.cellVoltage" && !v.Metric.EndsWith(".power")))
                        Add(v.Id,[v.Network+" · "+v.Source,v.Label,v.Display,"—","—","—"],Evidence(v),v,v.Stale?Severity.Warning:Severity.Info);
                message="Bank + charging    ·    − discharging    ·    Totals are sampled per meter";break;
            case 6:
                if(showChanges)
                    foreach(var c in run.Switches.Changes)
                        Add(c.After.Id+c.After.Sequence,[Stamp(c.After.Utc),c.After.Network,c.After.Source,Circuit(c.After),c.Before.Display,c.After.Display],
                            Evidence(c.Before)+"\r\n"+Evidence(c.After),c.After);
                else foreach(var v in run.Signals.Where(x=>x.System==VesselSystem.Switching))
                    Add(v.Id,[v.Network,v.Source,Circuit(v),v.Display,ReadingState(v),v.Pgn?.ToString()??"—"],Evidence(v),v,
                        v.Stale?Severity.Warning:v.Alarm?Severity.Error:Severity.Info);
                message="Monitor only    ·    Labels apply to this run    ·    Transitions reflect sampled reports";break;
            case 7:
                foreach(var entry in heldPackets??run.Traffic)
                {
                    var p=entry.Packet;
                    if(scope!=null && p.Network!=scope)continue;
                    string raw=p.Protocol is "nmea0183" or "ydraw"?Encoding.ASCII.GetString(p.Data):Convert.ToHexString(p.Data);
                    string note=p.ArrivalUtc.HasValue?$"\r\nPC arrival {p.ArrivalUtc:HH:mm:ss.fff} UTC · gateway intervals · {p.ClockNote}":
                        p.ModbusLatencyMs.HasValue?$"\r\nRequest to response {p.ModbusLatencyMs:0.##} ms":
                        p.Protocol==SerialProfiles.Raw?"\r\n"+SerialProfiles.Ascii(p.Data.AsSpan(0,Math.Min(256,p.Data.Length))):"";
                    Add(p.Network+"#"+p.Sequence,[Stamp(p.Utc),p.Network,p.Sequence.ToString(),entry.Kind,entry.Detail,GroupedHex(raw)],
                        $"{p.Network}#{p.Sequence}   ·   {p.Utc:u}   ·   {p.Protocol}   ·   {entry.Detail}{note}\r\n{raw}",entry,
                        entry.Rejected?Severity.Warning:Severity.Info);
                }
                message=heldPackets==null?"Newest first   ·   Double-click for bytes   ·   Hold view freezes only this list":
                    $"Held at {Stamp(heldAt)} UTC   ·   Only this view is paused";
                if(heldPackets==null && PassiveProfileHint(scope) is {} clue)message=clue;
                break;
            case 8:
                string jobName=string.Join("   ·   ",new[]{job.Vessel,job.Reference,job.Technician}.Where(s=>!string.IsNullOrWhiteSpace(s)));
                foreach(var check in job.Checks)
                    Add(check.Name,[check.Name,check.Status,check.Inspected?.ToString("u")??"—",check.Evidence],
                        $"{jobName}\r\n{check.Name}   ·   {check.Status}\r\n"+
                        (check.Evidence==""?"Pending manual inspection. Double-click to enter findings.":check.Evidence),check,
                        check.Status=="Fail"?Severity.Error:check.Status=="Pending"?Severity.Warning:Severity.Info);
                message=$"{job.Vessel}    ·    {job.Summary}    ·    {job.Checks.Count(x=>x.Status=="Pending")} pending";
                break;
            case 9:
                var now=DateTime.UtcNow;
                foreach(var c in connections)
                {
                    var o=c.Options;
                    string health=c.Health(now,run.Diagnostics.Rules.StaleSeconds);
                    string age=c.LastValid==default?"—":$"{Math.Max(0,(now-c.LastValid).TotalSeconds):0.#} s";
                    string endpoint=c.Driver==o.Transport && o.Port!=0?c.Channel:c.Driver+" · "+c.Channel;
                    string display=o.SocketAddress() is {} socket?$"{socket.Kind} {socket.Host}:{socket.Port}":endpoint;
                    string statusText=c.Options.NeedsPolling && !c.Open?"Poll off":health;
                    string packets=c.Count==1?"1 packet":$"{c.Count:N0} packets";
                    string activity=c.Open && c.Status!=health && !c.Finished?"    ·    "+c.Status:"";
                    var level=health switch {"Offline"=>Severity.Error,"Quiet" or "Waiting" or "Invalid data" or "Polling"=>Severity.Warning,_=>Severity.Info};
                    Add(o.Network,[o.Network,ProtocolName(o.Protocol),display,statusText,c.Rate(now).ToString("0.#"),age,c.Rejected.ToString("N0")],
                        $"{endpoint}    ·    {c.Settings}\r\n{c.Controller}    ·    {health}    ·    {packets}{activity}\r\n{c.Advice(health)}",c,level);
                }
                message=$"{vesselName}    ·    {connections.Count(c=>c.Open&&!c.Finished)} active    ·    {connections.Count(c=>c.Finished)} offline    ·    {connections.Count(c=>c.Polling)} polling";
                break;
            case 10:
                message=DrawNetworkMap(term);break;
            case 11:
                var readings=SignalRows.GroupBy(s=>s.Id).ToDictionary(g=>g.Key,g=>g.Last());
                foreach(string key in pins)
                {
                    if(readings.TryGetValue(key,out var v))
                        Add(v.Id,[v.Network,v.System.ToString(),SourceName(v),v.Label,v.Display,ReadingState(v)],Evidence(v),v,
                            v.Stale?Severity.Warning:v.Alarm?Severity.Error:Severity.Info);
                    else Add(key,["—","—","—",key,"—","Missing"],"Waiting for this exact signal · "+key,key,Severity.Warning);
                }
                message=FreezeCaption+$"{pins.Count} of 32 pinned   ·   "+(tiles?"Select a tile to inspect the reading":"Click a sample to open its packet");break;
            case 12:
                foreach(var g in run.Signals.Where(v=>scope==null || v.Network==scope).GroupBy(EquipmentKey).OrderBy(g=>g.First().Network).ThenBy(g=>g.First().Source))
                {
                    var latest=g.MaxBy(v=>v.Utc)!;
                    int alerts=g.Count(v=>v.Alarm&&!v.Stale),stale=g.Count(v=>v.Stale);
                    string condition=alerts==1?"1 alert":alerts>0?$"{alerts} alerts":stale>0?$"{stale} stale":g.Any(v=>v.Tentative)?"Unverified":"Current";
                    Add(g.Key,[latest.Network,SourceName(latest),ProtocolName(latest.Protocol),g.Count().ToString(),condition,Stamp(latest.Utc)],
                        $"{latest.Source}   ·   {latest.EquipmentId}   ·   {latest.Network}\r\n{condition}   ·   Observed signals, grouped by source on this network.\r\n"+
                        string.Join("    ·    ",g.Select(v=>v.Label).Distinct().Take(8)),latest,alerts>0?Severity.Error:stale>0?Severity.Warning:Severity.Info);
                }
                message="Observed sources    ·    Select equipment to inspect its signals";break;
            case 13:
                foreach(var a in events.Reverse())
                    Add(a.Number.ToString(),[Stamp(a.Time),a.Operation,a.Source,a.Detail],$"{a.Time:u}    ·    {a.Source}\r\n{a.Operation}    ·    {a.Detail}",a);
                message=(bridge==null?"AI sharing off":AgentStatus())+"    ·    Local activity, latest 200 events";break;
            case 14:
                foreach(var entry in SearchResults(term))rows.Add(entry);
                message=category==ResultGroup.Setup?"Choose a device or protocol. Review the interface and save stopped.":
                    term.Length==0&&category==ResultGroup.All?"Search for a device, signal, fault or PGN. Press Enter to open.":
                    (rows.Count==250?"First 250 matches   ·   ":"")+"Press Enter to open   ·   Esc clears the search";break;
        }
        if(table.RowCount!=rows.Count)table.RowCount=rows.Count;
        if(rows.Count>0)
        {
            int row=id==null?0:Math.Max(0,rows.FindIndex(r=>r.Id==id));
            if(table.CurrentCell?.RowIndex!=row)table.CurrentCell=table[FirstColumn(),row];
            if(table.Visible && table.DisplayRectangle.Height>table.ColumnHeadersHeight &&
                top<rows.Count && table.FirstDisplayedScrollingRowIndex!=top)table.FirstDisplayedScrollingRowIndex=top;
        }
        table.Invalidate();rendering=false;ShowDetail();
        summary.Text=setupRoutes.Visible?"Choose an interface below, or find an input by device name. New inputs start stopped.":
            page==10?message:landing.Visible?"Monitor live data or start recording from the first packet.":
            page==1?SignalCount(message):
            (scope!=null?ScopeName()+"  ·  ":"")+$"{rows.Count:N0} shown    ·    {message}";
        ShowSummary(active);
        navigation[2].Text=navigation[2].AccessibleName=active>0?$"{pages[2]}  ·  {active}":pages[2];
        if(replay!=null && !seek.Capture)
        {
            double elapsed=(run.Now-replay.Start).TotalSeconds,duration=(replay.End-replay.Start).TotalSeconds;
            seek.Value=duration<=0?0:Math.Clamp((int)(elapsed/duration*seek.Maximum),0,seek.Maximum);
            position.Text=$"{elapsed:0.0} / {duration:0.0} s   ·   {run.Now:u}";
        }
        Footer();
    }
    void ShowDetail()
    {
        ShowPlot();
        UpdateActions();
        UpdateInspectionActions();
        bool welcome=page==0 && IdleSession && !Filtered;
        landing.Visible=welcome;
        navigation[0].Text=navigation[0].AccessibleName=IdleSession?"Start":pages[0];
        bool choosing=page==9&&connections.Count==0;
        viewMenu.Visible=!welcome&&!choosing;
        viewMenu.Text=viewMenu.AccessibleName=page==14?"Options ▾":"Filter ▾";
        if(choosing)search.PlaceholderText="Find a device or protocol";
        string help=choosing?"Search input setups by equipment or protocol":
            welcome||page==14?"Search tools, devices and readings  ·  Ctrl+K":"Filter this page  ·  Ctrl+F    /    Clear  ·  Esc";
        if(tips.GetToolTip(search)!=help)tips.SetToolTip(search,help);
        clearFilter.Visible=!welcome&&!choosing;
        search.AccessibleName=choosing?"Find a device or protocol":welcome||page==14?"Search tools and evidence":"Filter "+pages[page];
        if(page==0)search.PlaceholderText=welcome?"Device, tool, signal or PGN":"Filter networks";
        heading.Text=welcome?"Single bus":page==14&&category==ResultGroup.Setup?"Find input":pages[page];
        UpdateShellLayout();
        actions.Visible=!welcome && (rows.Count!=0 || page is 8 or 9 or 10 or 13 or 14 || scope!=null ||
            page==7 && heldPackets!=null || page==4 && !IdleSession);
        map.Visible=page==10;
        ShowTiles();
        table.Visible=!welcome && rows.Count!=0 && page!=10 && !(page==11&&tiles);
        setupRoutes.Visible=page==9&&connections.Count==0&&!Filtered;
        ShowEmpty(!welcome && rows.Count==0 && page!=10 && !setupRoutes.Visible);
        expandChart.Visible=plot.HasData;
        LayoutEvidence();
        state.Text=page==10?"How to read this map":welcome?(primary?"Workspace":"Current session"):Selected==null?"Getting started":
            page==2?"Finding evidence    ·    "+Selected.Cells[6]:page==14?"Search result":page==9?"Connection details":
            page==7?Selected.Cells[1]+"   ·   #"+Selected.Cells[2]:page is 1 or 11 && Selected.Model is MarineValue v?
                $"{v.Network} · {SourceName(v)} · {v.Label}   {v.Display} · #{v.Sequence}":"Selected evidence";
        var text=Selected?.Detail??Help;
        if(detail.Text!=text){detail.Text=text;detail.SelectionStart=0;}
    }
    void OpenSelected()
    {
        if(page==9 && Picked is {Open:false,Started:false})ConfigureInput(Picked);
        else if(page==7 && Selected?.Model is MarineWire {Packet.Gap:null})InspectBytes();
        else if(page==9 && Picked is {Started:true} && inLiveRun)ScopeInput(7);
        else if(page==12)OpenEquipment();
        else if(page==14 && Selected?.Model is InputChoice choice)SetupChoice(choice);
        else if(page==14 && Selected?.Model is HardwareChoice device)ConfigureInput(null,guided:true,family:device.Family);
        else if(page==14 && Selected?.Model is Shortcut shortcut)shortcut.Open();
        else if(page==14 && Selected?.Model is SearchHit hit)AgentNavigate(hit.Page,hit.Id);
        else if(page==8) EditCheck();
        else if(page==0 && !IdleSession)RelatedNetwork(1);
        else if(page is 1 or 2 or 6 or 11) FindPacket();
    }
    void FindPacket()=>ViewEvidence(PacketId(Selected?.Model));
}
