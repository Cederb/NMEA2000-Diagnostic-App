using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Node=Nmea.Diagnostics.VesselTopology.Device;
using Edge=Nmea.Diagnostics.VesselTopology.Link;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    VesselTopologyWindow? topologyWindow;
    void CloseVesselTopology(){topologyWindow?.Close();topologyWindow=null;}
    internal void OpenVesselTopology()
    {
        if(busy||closing)return;
        if(topologyWindow==null||topologyWindow.IsDisposed)
        {
            topologyWindow=new(this);AttachInspectionHeader(topologyWindow);
            topologyWindow.Show(this);
        }
        else {topologyWindow.WindowState=FormWindowState.Normal;topologyWindow.Activate();}
    }

    internal sealed class VesselTopologyWindow : Form
    {
        readonly MarineCentre owner;
        readonly ViewStyle style;
        readonly ComboBox scope=ViewUi.Choice("topologyScope",162),filter=ViewUi.Choice("topologyFilter",155,
            "All sources","Address changes","Gateway links","Manual links");
        readonly ComboBox show=ViewUi.Choice("topologyShow",142,"All evidence","Address history","Connections","Signals");
        readonly TextBox search=ViewUi.Entry("topologySearch","Find a source, model or signal",170);
        readonly Label summary=Line("topologySummary"),identity=Line("topologyIdentity"),status=Line("topologyStatus");
        readonly DataGridView list=Grid("topologySources","Equipment sources"),history=Grid("topologyHistory","Evidence and activity");
        readonly Button analyze,cancel,locate,follow,save,load,edit;
        readonly VesselDiagram diagram;
        readonly System.Windows.Forms.Timer pulse=new(){Interval=250};
        CancellationTokenSource? work;
        VesselTopology? snapshot;
        TopologyNotes notes=TopologyNotes.Empty;
        Dictionary<string,Node> nodes=[];
        Dictionary<string,TopologyNotes.Label> labels=[];
        Edge[] edges=[];
        bool updating;
        Node? Current=>list.CurrentRow?.Tag as Node;
        sealed record Entry(string Type,string Text,StudyEvidence? Point,string? Peer=null);
        Entry? Selection=>history.CurrentRow?.Tag as Entry;
        static DataGridView Grid(string name,string title)=>new(){Name=name,AccessibleName=title,ReadOnly=true,
            Dock=DockStyle.Fill,RowHeadersVisible=false,AllowUserToAddRows=false,AllowUserToDeleteRows=false,
            AllowUserToResizeRows=false,BorderStyle=BorderStyle.None,SelectionMode=DataGridViewSelectionMode.FullRowSelect,
            MultiSelect=false,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill};
        internal VesselTopologyWindow(MarineCentre owner)
        {
            this.owner=owner;style=owner.style;
            Name="vesselTopology";Text="Vessel topology   ·   Marine diagnostics";Font=owner.Font;
            StartPosition=FormStartPosition.CenterParent;AutoScaleMode=AutoScaleMode.Dpi;BackColor=style.Background;ForeColor=style.Ink;
            var bounds=Screen.FromControl(owner).WorkingArea;
            ClientSize=new(Math.Min(owner.P(1140),bounds.Width-40),Math.Min(owner.P(736),bounds.Height-84));
            MinimumSize=new(Math.Min(owner.P(890),bounds.Width-28),Math.Min(owner.P(590),bounds.Height-46));
            var body=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new(owner.P(15)),RowCount=8,ColumnCount=1};
            body.ColumnStyles.Add(new(SizeType.Percent,100));
            foreach(int h in new[]{0,32,-55,36,0,-45,31,0})
                body.RowStyles.Add(h==0?new(SizeType.AutoSize):h<0?new(SizeType.Percent,-h):new(SizeType.Absolute,owner.P(h)));
            int row=0;
            void Add(Control control)=>body.Controls.Add(control,0,row++);
            var top=ViewUi.Tools("topologyTools");
            scope.Width=owner.P(162);filter.Width=owner.P(155);show.Width=owner.P(142);search.Width=owner.P(170);
            if(owner.replay==null)scope.Items.Add("Recent live packets");
            else scope.Items.AddRange(["Whole recording","± 10 s at cursor","± 60 s at cursor","± 5 min at cursor"]);
            scope.SelectedIndex=owner.replay?.Count>StudySlice.MaxPackets?1:0;
            scope.AccessibleName="Time range for next scan";filter.AccessibleName="Filter sources";show.AccessibleName="Filter evidence";
            analyze=ViewUi.Button("topologyAnalyze","Analyze",Analyze);
            cancel=ViewUi.Button("topologyCancel","Cancel",()=>work?.Cancel());
            top.Controls.AddRange([ViewUi.Caption("Scan"),scope,analyze,cancel,ViewUi.Caption("Find"),search,filter]);
            ViewUi.StyleTools(top,style);style.StyleButton(analyze,true);Add(top);
            Add(summary);
            void Format(DataGridView grid,params (string Name,int Width)[] columns)
            {
                foreach(var c in columns)grid.Columns.Add(new DataGridViewTextBoxColumn{HeaderText=c.Name,FillWeight=c.Width,
                    SortMode=DataGridViewColumnSortMode.NotSortable});
                grid.BackgroundColor=style.Surface;grid.GridColor=style.Line;grid.RowTemplate.Height=owner.P(29);
                grid.ColumnHeadersHeight=owner.P(31);grid.DefaultCellStyle.BackColor=style.Surface;
                grid.DefaultCellStyle.ForeColor=style.Ink;grid.DefaultCellStyle.SelectionBackColor=style.Tint;
                grid.DefaultCellStyle.SelectionForeColor=style.Accent;grid.AlternatingRowsDefaultCellStyle.BackColor=style.Background;
            }
            Format(list,("Input",86),("Source",78),("Equipment",163),("Fields",55));
            Format(history,("UTC",100),("Input",90),("Packet",63),("Evidence",102),("Observation",505));
            diagram=new(style,Go){Name="topologyDiagram",Dock=DockStyle.Fill};
            var upper=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1};
            upper.ColumnStyles.Add(new(SizeType.Percent,42));upper.ColumnStyles.Add(new(SizeType.Percent,58));
            upper.RowStyles.Add(new(SizeType.Percent,100));
            upper.Controls.Add(list,0,0);upper.Controls.Add(diagram,1,0);Add(upper);
            identity.ForeColor=style.Muted;identity.AutoEllipsis=true;Add(identity);
            var actions=ViewUi.Tools("topologyActions");
            locate=ViewUi.Button("topologyLocate","Locate on timeline",Locate);
            follow=ViewUi.Button("topologyFollow","Follow link",()=>Go(Selection?.Peer));
            actions.Controls.AddRange([show,locate,follow]);ViewUi.StyleTools(actions,style);
            Add(actions);Add(history);Add(status);
            var bottom=ViewUi.Tools("topologyNotes");
            edit=ViewUi.Button("topologyEdit","Edit equipment…",Edit);
            save=ViewUi.Button("topologySave","Save notes as…",SaveNotes);
            load=ViewUi.Button("topologyLoad","Open notes…",OpenNotes);
            bottom.Controls.AddRange([edit,save,load,ViewUi.Button("topologyClose","Close",Close)]);
            ViewUi.StyleTools(bottom,style);Add(bottom);Controls.Add(body);
            Shown+=(_,_)=>{pulse.Start();Analyze();};
            pulse.Tick+=(_,_)=>diagram.UpdateCursor(owner.replay==null?snapshot?.End??default:owner.run.Now);
            list.CurrentCellChanged+=(_,_)=>{if(!updating)Inspect();};
            history.CurrentCellChanged+=(_,_)=>{if(!updating)Buttons();};
            history.CellDoubleClick+=(_,e)=>{if(e.RowIndex>=0){if(locate.Enabled)Locate();else if(follow.Enabled)Go(Selection?.Peer);}};
            search.TextChanged+=(_,_)=>{if(!updating)RefreshList();};
            filter.SelectedIndexChanged+=(_,_)=>{if(!updating)RefreshList();};
            show.SelectedIndexChanged+=(_,_)=>{if(!updating)Inspect();};
            FormClosing+=(_,_)=>work?.Cancel();
            Buttons();
        }
        void Message(string value,bool warning=false)
        {
            status.Text=value;status.ForeColor=warning?style.Warn:style.Muted;
        }
        void Buttons()
        {
            bool idle=work==null;
            analyze.Enabled=scope.Enabled=idle;
            cancel.Visible=!idle;
            filter.Enabled=search.Enabled=show.Enabled=load.Enabled=idle&&snapshot!=null;
            edit.Enabled=idle&&Current!=null;
            save.Enabled=idle&&(notes.Labels.Length>0||notes.Relations.Length>0);
            locate.Enabled=idle&&owner.replay is {} rec&&Selection?.Point is {} point&&point.Utc>=rec.Start&&point.Utc<=rec.End;
            follow.Enabled=idle&&Selection?.Peer!=null;
        }
        async void Analyze()
        {
            if(work!=null||owner.closing||owner.busy)return;
            var source=StudySource.Capture(owner.run,owner.replay);
            int seconds=scope.SelectedIndex switch{1=>10,2=>60,3=>300,_=>0};
            var token=(work=new()).Token;
            Buttons();Message("Checking address claims, signal sources and matching gateway traffic…");
            try
            {
                var computed=await Task.Run(()=>VesselTopology.Build(source.Scan(token,
                    seconds==0?null:source.Cursor.AddSeconds(-seconds),seconds==0?null:source.Cursor.AddSeconds(seconds)),token),token);
                if(IsDisposed||token.IsCancellationRequested)return;
                snapshot=computed;nodes=computed.Devices.ToDictionary(d=>d.Id);RefreshList();
                Message(computed.Partial
                    ?"Limited coverage · Gaps, rejected packets or scan limits. Try a shorter range (100,000 packets, 300,000 readings, 48 MiB)."
                    :"Observed traffic can show an addressed destination. Confirm consumers, wiring and power feeds separately.",computed.Partial);
            }
            catch(Exception e)
            {
                if(!IsDisposed)Message(e is OperationCanceledException?"Scan cancelled. Prior results kept.":e.GetBaseException().Message,true);
            }
            finally{work.Dispose();work=null;if(!IsDisposed)Buttons();}
        }
        string NameOf(Node node)
        {
            var name=labels.GetValueOrDefault(node.Id)?.Name;
            return !string.IsNullOrEmpty(name)?name:node.Model!=""?node.Model:node.Protocol;
        }
        void RefreshList(string? selected=null)
        {
            if(snapshot==null)return;
            selected??=Current?.Id;
            labels=notes.Labels.ToDictionary(l=>l.DeviceId);
            edges=[..snapshot.Links,..notes.Resolve(snapshot)];
            var changed=snapshot.Changes.Select(x=>x.DeviceId).ToHashSet();
            var linked=edges.Where(e=>filter.SelectedIndex==2?e.Kind=="Gateway":e.Evidence=="Manual")
                .SelectMany(e=>new[]{e.From,e.To}).ToHashSet();
            string term=search.Text.Trim();
            updating=true;
            list.Rows.Clear();
            int select=-1;
            foreach(var d in snapshot.Devices)
            {
                if(filter.SelectedIndex==1&&!changed.Contains(d.Id)||filter.SelectedIndex>=2&&!linked.Contains(d.Id))continue;
                var label=labels.GetValueOrDefault(d.Id);
                if(term!=""&&!string.Join(" ",d.Network,d.Source,d.Identity,d.Model,d.Firmware,d.Serial,d.Protocol,
                    label?.Name,label?.Location,label?.Supply,string.Join(" ",d.Signals)).Contains(term,StringComparison.OrdinalIgnoreCase))continue;
                int row=list.Rows.Add(d.Network,d.Source,NameOf(d),d.Signals.Length);
                list.Rows[row].Tag=d;
                if(d.Id==selected)select=row;
            }
            if(select<0&&list.RowCount!=0)
            {
                select=list.Rows.Cast<DataGridViewRow>().FirstOrDefault(r=>r.Tag is Node d&&
                    edges.Any(e=>e.Kind=="Gateway"&&(e.From==d.Id||e.To==d.Id)))?.Index??0;
            }
            if(select>=0)list.CurrentCell=list.Rows[select].Cells[0];
            updating=false;
            string Count(int count,string unit)=>count+" "+unit+(count==1?"":"s");
            summary.Text=$"{list.RowCount} of {Count(nodes.Count,"source")}   ·   {Count(edges.Length,"link")}   ·   {Count(snapshot.Changes.Length,"address event")}   ·   "+
                $"{snapshot.Start:HH:mm:ss} – {snapshot.End:HH:mm:ss} UTC"+(snapshot.Partial?"   ·   Limited coverage":"")+
                (snapshot.ClockUncertain?"   ·   Check timing":"");
            summary.ForeColor=snapshot.Partial||snapshot.ClockUncertain?style.Warn:style.Ink;
            Inspect();
        }
        void Inspect()
        {
            updating=true;
            history.Rows.Clear();
            identity.Text="";
            if(Current is not {} device||snapshot==null)
            {
                diagram.Set(null,"",[],default);
                updating=false;Buttons();return;
            }
            var name=labels.GetValueOrDefault(device.Id);
            var related=edges.Where(e=>e.From==device.Id||e.To==device.Id).OrderByDescending(e=>e.Kind=="Gateway").ToArray();
            var neighbors=related.Select(e=>{
                bool outgoing=e.From==device.Id;
                var node=nodes[outgoing?e.To:e.From];
                return new VesselDiagram.Neighbor(node,NameOf(node),e,outgoing);
            }).ToArray();
            diagram.Set(device,NameOf(device),neighbors,owner.replay==null?snapshot.End:owner.run.Now);
            string Known(string s)=>s.Length==0?"—":s;
            identity.Text=$"NAME   {Known(device.Identity)}      Firmware   {Known(device.Firmware)}      Serial   {Known(device.Serial)}"+
                (name==null?"":$"      Manual · {name.Location}   {name.Supply}");
            var entries=new List<Entry>();
            if(show.SelectedIndex is 0 or 1)
            {
                foreach(var change in snapshot.Changes.Where(x=>x.DeviceId==device.Id))
                    foreach(var p in change.Points.Reverse())
                        entries.Add(new(change.Kind.StartsWith("Possible ",StringComparison.Ordinal)?"Candidate":"Observed",
                            change.Kind+" · "+change.Detail,p));
                entries.Add(new("Observed","First packet in scan",device.First));
                entries.Add(new("Observed","Last packet in scan",device.Last));
            }
            if(show.SelectedIndex is 0 or 2)
                foreach(var n in neighbors)
                {
                    var e=n.Edge;
                    string path=(n.Outgoing?"To ":"From ")+n.Name+" ("+n.Peer.Network+" · "+n.Peer.Source+")";
                    string detail=e.Kind switch
                    {
                        "Gateway"=>$"{e.Metric} · {e.Count} paired changes · {e.OffsetMs:+0.#;-0.#;0} ms",
                        "Power"=>"Power supply","Consumer"=>"Uses "+e.Metric,
                        _=>$"{e.Kind} · {e.Metric} · {e.Count} messages"
                    };
                    if(e.Points.Length==0)entries.Add(new(e.Evidence,path+" · "+detail,null,n.Peer.Id));
                    foreach(var p in e.Points)entries.Add(new(e.Evidence,path+" · "+detail,p,n.Peer.Id));
                }
            if(show.SelectedIndex is 0 or 3)
                foreach(var p in device.SignalPoints)entries.Add(new("Observed","Publishes "+p.Detail,p));
            foreach(var entry in entries.Take(4096))
            {
                var p=entry.Point;
                int row=history.Rows.Add(p?.Utc.ToString("HH:mm:ss.fff")??"—",p?.Network??"—",p?.Sequence.ToString()??"—",entry.Type,entry.Text);
                history.Rows[row].Tag=entry;
                history.Rows[row].Cells[3].Style.ForeColor=entry.Type=="Candidate"?style.Warn:style.Accent;
            }
            updating=false;Buttons();
        }
        void Go(string? id)
        {
            if(work!=null||id==null||!nodes.ContainsKey(id))return;
            updating=true;search.Clear();filter.SelectedIndex=0;show.SelectedIndex=0;updating=false;
            RefreshList(id);
        }
        void Locate()
        {
            if(!locate.Enabled||owner.busy||owner.closing||owner.replay==null||Selection?.Point is not {} p)return;
            owner.playing=false;
            owner.SeekTo(p.Utc,()=>owner.BeginInvoke(new Action(()=>{if(!IsDisposed&&!owner.closing)owner.OpenTimeline();})));
        }
        void Edit()
        {
            if(Current is not {} device||snapshot==null)return;
            using var editor=new VesselTopologyEditor(device,snapshot,notes,style,Font);
            if(editor.ShowDialog(this)!=DialogResult.OK)return;
            notes=editor.Result;RefreshList(device.Id);Message("Manual observations updated for this scan. Save notes as a new file to keep them.");
        }
        void SaveNotes()
        {
            using var choose=new SaveFileDialog{Title="Save private equipment notes",Filter="Equipment map|*.vessel-map.json",
                FileName="Equipment.vessel-map.json",OverwritePrompt=false};
            if(choose.ShowDialog(this)!=DialogResult.OK)return;
            try{notes.Save(choose.FileName);Message("Private notes saved. Keep the matching recording separately.");}
            catch(Exception e){Message(e.GetBaseException().Message,true);}
        }
        void OpenNotes()
        {
            using var choose=new OpenFileDialog{Title="Open private equipment notes",Filter="Equipment map|*.vessel-map.json|JSON|*.json"};
            if(choose.ShowDialog(this)!=DialogResult.OK)return;
            try
            {
                notes=TopologyNotes.Load(choose.FileName);RefreshList();
                int unresolved=notes.Labels.Count(l=>!nodes.ContainsKey(l.DeviceId))+notes.Relations.Length-notes.Resolve(snapshot!).Length;
                Message($"Opened manual notes · {unresolved} unmatched. Verify addresses and vessel identity.",unresolved>0);
            }
            catch(Exception e){Message(e.GetBaseException().Message,true);}
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing){work?.Cancel();pulse.Dispose();}
            base.Dispose(disposing);
        }
    }
}
