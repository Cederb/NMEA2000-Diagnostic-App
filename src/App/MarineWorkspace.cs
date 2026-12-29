using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    readonly ContextMenuStrip rowMenu=new();
    Button viewMenu=null!;
    void ConfigureWorkspace()
    {
        search.MaxLength=256;
        table.ContextMenuStrip=rowMenu;
        table.MouseDown+=(_,e)=>{
            if(e.Button!=MouseButtons.Right)return;
            var hit=table.HitTest(e.X,e.Y);
            if(hit.RowIndex>=0)table.CurrentCell=table[FirstColumn(),hit.RowIndex];
        };
        rowMenu.Opening+=(_,e)=>{
            while(rowMenu.Items.Count>0)rowMenu.Items[0].Dispose();
            e.Cancel=busy||Selected==null;
            if(e.Cancel)return;
            foreach(Button action in actions.Controls)
                if(action.Enabled&&action.Visible)rowMenu.Items.Add(action.Text,null,(_,_)=>action.PerformClick());
            rowMenu.Items.Add("Filter and columns…",null,(_,_)=>ViewMenu());
        };
        table.MouseUp+=(_,e)=>{
            if(e.Button==MouseButtons.Left && page!=10 && table.ColumnCount>0 && e.Y<=table.ColumnHeadersHeight)
                SaveColumnLayout();
        };
        tips.SetToolTip(viewMenu,"Save a filter or choose the columns shown on this page.");
        tips.SetToolTip(navigation[14],"Search across the workspace  ·  Ctrl+K");
        plot.SampleClicked+=key=>{if(!busy)ViewEvidence(key);};
    }
    int FirstColumn()=>table.Columns.Cast<DataGridViewColumn>().Where(c=>c.Visible).MinBy(c=>c.DisplayIndex)?.Index??0;
    int[] ColumnSizes()=>table.Columns.Cast<DataGridViewColumn>()
        .Select(c=>c.Visible?Math.Clamp((int)Math.Round(c.FillWeight*10),1,10000):0).ToArray();
    void ApplyColumns()
    {
        RestoreInspectionOrder();
        if(page==1){ApplySignalColumns();return;}
        if(page==10 || !columnLayout.TryGetValue(page,out var layout) || layout.Length!=table.ColumnCount)return;
        for(int i=0;i<layout.Length;i++)
            if(layout[i]>0){table.Columns[i].Visible=true;table.Columns[i].FillWeight=layout[i]/10f;}
        for(int i=0;i<layout.Length;i++)if(layout[i]==0)table.Columns[i].Visible=false;
    }
    void ViewMenu()
    {
        if(busy)return;
        if(page==0&&IdleSession){StartSearch();return;}
        var menu=new ContextMenuStrip();
        if(page is 1 or 2 or 7 or 12 && run.Inputs.Length>0)
        {
            var networks=new ToolStripMenuItem("Network");
            var all=new ToolStripMenuItem("All sources"){Checked=scope==null};
            all.Click+=(_,_)=>ClearScope();
            networks.DropDownItems.Add(all);
            foreach(string name in run.Inputs.Select(i=>i.Network).Order())
            {
                var choice=new ToolStripMenuItem(name.Replace("&","&&")){Checked=scope==name};
                choice.Click+=(_,_)=>{Remember();scope=name;Render();};
                networks.DropDownItems.Add(choice);
            }
            menu.Items.Add(networks);
        }
        string[] suggestions=page switch
        {
            1 or 11=>["Alert","Stale","Unverified"],
            2=>["Active","Error","Warning","Recovered","Interrupted"],
            7=>["Rejected","Boundary"],
            9=>["Offline","Quiet","Invalid data","Polling"],
            12=>["stale","alert","Unverified"],
            _=>[]
        };
        if(suggestions.Length>0)
        {
            var presets=new ToolStripMenuItem("Quick filters");
            foreach(string text in suggestions)presets.DropDownItems.Add(text,null,(_,_)=>{Remember();search.Text=text;});
            menu.Items.Add(presets);
        }
        var save=menu.Items.Add("Save this filter",null,(_,_)=>{savedFilters[page]=search.Text.Trim();Message("Filter saved for "+pages[page]);});
        save.Enabled=search.Text.Trim().Length>0;
        if(savedFilters.TryGetValue(page,out var term))
        {
            menu.Items.Add("Apply   "+term.Replace("&","&&"),null,(_,_)=>{scope=null;search.Text=term;Render();});
            menu.Items.Add("Forget saved filter",null,(_,_)=>savedFilters.Remove(page));
        }
        if(page!=10 && !(tiles&&page==11))
        {
            AddInspectionMenu(menu);
            menu.Items.Add(new ToolStripSeparator());
            int count=table.Columns.GetColumnCount(DataGridViewElementStates.Visible);
            foreach(var c in table.Columns.Cast<DataGridViewColumn>().OrderBy(c=>c.DisplayIndex))
            {
                var item=new ToolStripMenuItem(c.HeaderText){Checked=c.Visible,Enabled=!(page==1 && RequiredSignalColumn(c.Index))&&(!c.Visible||count>1)};
                item.Click+=(_,_)=>{
                    var layout=page==1?SignalLayout():ColumnSizes();
                    layout[c.Index]=c.Visible?0:Math.Clamp((int)(10*c.FillWeight),1,10000);
                    columnLayout[page]=layout;ApplyColumns();Render();
                };
                menu.Items.Add(item);
            }
            menu.Items.Add("Reset columns",null,(_,_)=>{
                var id=Selected?.Id;columnLayout.Remove(page);columnOrder.Remove(page);ShowPage(page,search.Text,scope,category);
                if(id!=null)FocusItem(id);
            });
        }
        menu.Closed+=(_,_)=>menu.Dispose();
        menu.Show(viewMenu,0,viewMenu.Height);
    }
    static string EquipmentKey(MarineValue v)=>v.Network+"|"+(string.IsNullOrEmpty(v.EquipmentId)?v.Source:v.EquipmentId);
    static string EquipmentScope(MarineValue v)=>"\0"+EquipmentKey(v);
    string SourceName(MarineValue v)=>equipmentNames.GetValueOrDefault(EquipmentKey(v),v.Source);
    string ScopeName()=>run.Signals.FirstOrDefault(v=>EquipmentScope(v)==scope) is {} v?v.Network+" · "+SourceName(v):scope?.TrimStart('\0')??"";
    void OpenEquipment()
    {
        if(Selected?.Model is not MarineValue v)return;
        Remember();ShowPage(1,"",EquipmentScope(v));
    }
    void RenameEquipment()
    {
        if(Selected?.Model is not MarineValue v)return;
        string key=EquipmentKey(v);
        using var e=new MarineEditor(style,"Label equipment",v.Network+" · "+v.Source+". This label follows the observed source identifier. Clear it to restore the reported name.","Apply");
        var name=e.Line("Local name",equipmentNames.GetValueOrDefault(key,""));
        name.MaxLength=100;
        if(!e.Edit(this,()=>{if(name.Text.Any(char.IsControl))throw new ArgumentException("Enter a single line.");}))return;
        if(name.Text.Trim() is {Length:>0} label)equipmentNames[key]=label;
        else equipmentNames.Remove(key);
        Render();
    }
    string? PinId=>Selected?.Model is MarineValue v?v.Id:page==11?Selected?.Model as string:null;
    void TogglePin()
    {
        if(PinId is not string key)return;
        if(!pins.Remove(key))
        {
            if(pins.Count==32){Message("Charts are full. Unpin a signal first.",true);return;}
            pins.Add(key);Message("Pinned to Charts.");
        }
        else Message("Removed from Charts.");
        Render();
    }
    void ShiftPin(int direction)
    {
        if(PinId is not string key)return;
        int i=pins.IndexOf(key),j=i+direction;
        if(i<0||j<0||j>=pins.Count)return;
        (pins[i],pins[j])=(pins[j],pins[i]);
        Render();FocusItem(key);
    }
    void UpdatePageActions()
    {
        if(page==9){UpdateConnections();return;}
        int pin=PinId is {} id?pins.IndexOf(id):-1;
        foreach(Button b in actions.Controls)
        {
            switch(b.Name)
            {
                case "fleetHold":
                    b.Enabled=heldPackets!=null||run.Traffic.Any();
                    b.Text=b.AccessibleName=heldPackets!=null?"Resume view":"Hold view";
                    break;
                case "fleetAll":case "fleetClear":b.Visible=search.TextLength!=0;break;
                case "fleetCatalog":b.Visible=category is ResultGroup.All or ResultGroup.Tools;break;
                case "fleetScope":b.Visible=scope!=null;break;
                case "fleetLayout":b.Text=b.AccessibleName=tiles?"Table":"Tiles";break;
                case "fleetPin":
                    b.Text=b.AccessibleName=pin>=0?"Unpin":"Pin signal";b.Enabled=PinId!=null;break;
                case "fleetUp": b.Enabled=pin>0;break;
                case "fleetDown": b.Enabled=pin>=0&&pin<pins.Count-1;break;
                case "fleetDetach": b.Enabled=Selected?.Model is MarineValue {Value:not null};break;
                case "fleetEquipmentValues":case "fleetRename":b.Enabled=Selected?.Model is MarineValue;break;
                case "fleetRevokeAccess":b.Enabled=bridge!=null;break;
                case "fleetGo":
                    b.Enabled=Selected?.Model is SearchHit or Shortcut || (Selected?.Model is InputChoice or HardwareChoice && connections.Count<16);
                    b.Text=b.AccessibleName=Selected?.Model is InputChoice or HardwareChoice?"Set up input…":"Open result";break;
            }
        }
    }

    sealed record SearchHit(int Page,string Id);
    IEnumerable<Item> SearchResults(string term)
    {
        var parts=term.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        if(category==ResultGroup.Setup)return SetupMatches(term).Concat(HardwareMatches(term));
        if(category==ResultGroup.Tools || category==ResultGroup.All&&term.Length==0)return Shortcuts(term);
        bool inSession=run.Inputs.Length>0;
        var destinations=SetupMatches(term).Concat(Shortcuts(term)).Concat(HardwareMatches(term));
        var results=category==ResultGroup.All&&!inSession?destinations.Concat(Candidates()):Candidates();
        return results.Where(x=>x.Model is not SearchHit || parts.All(w=>x.Detail.Contains(w,StringComparison.OrdinalIgnoreCase))).Take(250);
        IEnumerable<Item> Candidates()
        {
            Item Hit(int target,string key,string kind,string network,string title,string hint)=>
                new(target+"/"+key,[kind,network,title,hint],$"{kind}    ·    {network}    ·    {title}\r\n{hint}\r\n{key}",new SearchHit(target,key));
            if(category is ResultGroup.All or ResultGroup.Sources)
            {
                foreach(var input in connections)
                    yield return Hit(9,input.Options.Network,"Input",input.Options.Network,input.Driver,input.Channel+" · "+ProtocolName(input.Options.Protocol));
                foreach(var v in run.Signals.DistinctBy(EquipmentKey))
                    yield return Hit(12,EquipmentKey(v),"Equipment",v.Network,SourceName(v),v.Source+" · "+v.Protocol);
            }
            if(category is ResultGroup.All or ResultGroup.Signals)
            {
                foreach(var v in run.Signals.OrderByDescending(v=>v.Metric.Equals(term,StringComparison.OrdinalIgnoreCase)))
                    yield return Hit(1,v.Id,"Signal",v.Network,v.Label,SourceName(v)+" · "+v.Metric+" · "+v.Display+" · "+PgnAndSpn(v));
            }
            if(category is ResultGroup.All or ResultGroup.Faults)
            {
                foreach(var f in run.Diagnostics.History)
                    yield return Hit(2,f.Id+f.Started.Ticks,"Fault",f.Evidence.FirstOrDefault()?.Network??"—",f.Check,f.Cause+" · "+f.State);
                foreach(var entry in run.Findings)
                    yield return Hit(2,entry.Network+entry.Finding.Id,"Fault",entry.Network,entry.Finding.Code,entry.Finding.Reason);
            }
            if(category==ResultGroup.All&&inSession)
                foreach(var item in destinations)yield return item;
            if(category==ResultGroup.All)
                foreach(var (id,title,hint) in LibrarySearch())yield return Hit(15,id,"Recording","Library",title,hint);
            if(category is ResultGroup.All or ResultGroup.Packets)
            {
                foreach(var w in run.Traffic)
                {
                    var p=w.Packet;
                    yield return Hit(7,p.Network+"#"+p.Sequence,"Packet",p.Network,w.Detail,p.Protocol+" · #"+p.Sequence+" · "+Convert.ToHexString(p.Data));
                }
            }
        }
    }

    sealed record EventEntry(long Number,DateTime Time,string Source,string Operation,string Detail);
    readonly Queue<EventEntry> events=[];
    long eventNumber,renderedEvent;
    void Activity(string source,string operation,string detailText)
    {
        events.Enqueue(new(++eventNumber,DateTime.UtcNow,source,operation,detailText));
        if(events.Count>200)events.Dequeue();
    }
    bool benchActive;
    void UpdateActivity()
    {
        if(benchActive!=bench.Running)
        {
            benchActive=bench.Running;
            Activity("Test bench",benchActive?"Start":"Stop",bench.Physical?"Physical":"Virtual");
        }
        if(!busy)connect.Enabled=connections.Count<16&&!benchActive;
        singleBus.Enabled=!benchActive;
        if(CanRestart)restart.Enabled=record.Enabled=!busy&&!benchActive;
        current.Enabled=!busy&&!benchActive&&(primary||receivers.Count==0);
        open.Enabled=!busy&&!benchActive&&receivers.Count==0;
        if(!busy&&!closing&&page==13&&renderedEvent!=eventNumber){renderedEvent=eventNumber;Render();}
    }
    void StopActive()
    {
        if(bench.Running){bench.Stop();Footer();return;}
        StopGuardedPolling(connections.Select(c=>c.PollingWorker).OfType<MarineReceiver>().ToArray());
    }
    internal void ApplyMarineStyle(bool dark)
    {
        night=dark;style=ViewStyle.For(dark);
        void PaintChildren(Control parent)
        {
            foreach(Control c in parent.Controls)
            {
                if(c is Button b)style.StyleButton(b,b==connect||b==navigation[page]||b.Name=="fleetStartLive"||
                    b.Parent==actions&&actions.Controls.IndexOf(b)==0);
                else if(c is TextBox || c==blank || c==emptyPanel || c==rail || c==status.Parent || c==detail.Parent ||
                    c==map || c==transport){c.BackColor=style.Surface;c.ForeColor=style.Ink;}
                else if(c is Label)c.ForeColor=c.Parent?.Name=="fleetHeader"?white:c==summary||c.Name.StartsWith("fleetLandingSection")||groups.Contains(c)?style.Muted:style.Ink;
                if(c.HasChildren && c!=table && c!=map)PaintChildren(c);
            }
        }
        BackColor=style.Background;ForeColor=style.Ink;PaintChildren(this);
        foreach(var b in navigation)b.FlatAppearance.BorderSize=b==navigation[page]?1:0;
        state.ForeColor=style.Accent;sharing.BackColor=style.Tint;
        table.BackgroundColor=style.Surface;table.GridColor=style.Line;
        table.DefaultCellStyle=new DataGridViewCellStyle {BackColor=style.Surface,ForeColor=style.Ink,SelectionBackColor=style.Tint,
            SelectionForeColor=style.Ink,Padding=new(P(6),0,P(3),0)};
        table.AlternatingRowsDefaultCellStyle=new DataGridViewCellStyle {BackColor=style.Background,ForeColor=style.Ink};
        table.ColumnHeadersDefaultCellStyle=new DataGridViewCellStyle {Font=table.ColumnHeadersDefaultCellStyle.Font,
            ForeColor=style.Muted,BackColor=style.Surface,SelectionBackColor=style.Surface,SelectionForeColor=style.Muted,Padding=new(P(5),0,0,0)};
        style.StyleButton(startSearch,true);style.StyleButton(emptyAction,true);
        landing.BackColor=style.Background;StyleSingleBus();StyleHeader();ViewUi.StyleTools(transport,style);
        plot.Recolor(style);floatingPlot?.Recolor(style);mapSignature=null;
        Invalidate(true);
    }
}
