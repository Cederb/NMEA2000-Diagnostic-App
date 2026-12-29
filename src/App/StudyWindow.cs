using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    StudyWindow? studyWindow;
    VesselBaseline? studyReference;
    void CloseStudy()
    {
        studyWindow?.Close();
        studyWindow=null;studyReference=null;
    }
    internal void OpenStudy()
    {
        if(busy||closing)return;
        if(studyWindow==null||studyWindow.IsDisposed)
        {
            studyWindow=new(this);
            AttachInspectionHeader(studyWindow);
            studyWindow.Show(this);
        }
        else {studyWindow.WindowState=FormWindowState.Normal;studyWindow.Activate();}
    }

    internal sealed class StudyWindow : Form
    {
        readonly MarineCentre owner;
        readonly ViewStyle style;
        readonly Label summary=Line("studySummary"),reference=Line("studyReference"),status=Line("studyStatus");
        readonly ComboBox scope=ViewUi.Choice("studyScope",200),filter=ViewUi.Choice("studyFilter",170,"All findings","Possible faults","Baseline changes");
        readonly TextBox details=new(){Name="studyDetails",Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,
            Dock=DockStyle.Fill,BorderStyle=BorderStyle.None,AccessibleName="Observation, alternatives and next check"};
        readonly DataGridView list=new(){Name="studyFindings",AccessibleName="Findings",ReadOnly=true,Dock=DockStyle.Fill,RowHeadersVisible=false,
            AllowUserToAddRows=false,AllowUserToDeleteRows=false,MultiSelect=false,BorderStyle=BorderStyle.None,
            AllowUserToResizeRows=false,SelectionMode=DataGridViewSelectionMode.FullRowSelect,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill};
        readonly ListBox evidence=new(){Name="studyEvidence",AccessibleName="Packet evidence",HorizontalScrollbar=true,IntegralHeight=false,Dock=DockStyle.Fill};
        readonly Button analyze,load,save,remove,seek,cancel;
        StudySlice? slice;
        StudyFinding[] faults=[],changes=[];
        CancellationTokenSource? work;
        bool updating;
        StudyFinding? Selection=>list.CurrentRow?.Tag as StudyFinding;
        sealed record PointRef(StudyEvidence Point)
        {
            public override string ToString()=>$"{Point.Utc:HH:mm:ss.fff}   {Point.Network}   #{Point.Sequence}   {Point.Detail}";
        }
        internal StudyWindow(MarineCentre owner)
        {
            this.owner=owner;style=owner.style;
            Name="studyWindow";Text="Investigate faults   ·   Marine diagnostics";Font=owner.Font;
            StartPosition=FormStartPosition.CenterParent;AutoScaleMode=AutoScaleMode.Dpi;BackColor=style.Background;ForeColor=style.Ink;
            var bounds=Screen.FromControl(owner).WorkingArea;
            ClientSize=new(Math.Min(owner.P(1050),bounds.Width-40),Math.Min(owner.P(698),bounds.Height-88));
            MinimumSize=new(Math.Min(owner.P(820),bounds.Width-30),Math.Min(owner.P(555),bounds.Height-55));
            var body=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new(owner.P(16)),RowCount=8,ColumnCount=1};
            body.ColumnStyles.Add(new(SizeType.Percent,100));
            foreach(int h in new[]{0,36,0,33,-48,32,-52,0})
                body.RowStyles.Add(h==0?new(SizeType.AutoSize):h<0?new(SizeType.Percent,-h):new(SizeType.Absolute,owner.P(h)));
            int row=0;
            void Add(Control control)=>body.Controls.Add(control,0,row++);
            var actions=ViewUi.Tools("studyTools");
            if(owner.replay==null)scope.Items.Add("Recent live packets");
            else scope.Items.AddRange(["Whole recording","± 10 s at cursor","± 60 s at cursor","± 5 min at cursor"]);
            scope.Width=owner.P(181);scope.SelectedIndex=owner.replay?.Count>StudySlice.MaxPackets?1:0;
            scope.AccessibleName="Time range for next scan";filter.Width=owner.P(165);filter.AccessibleName="Filter analyzed findings";
            analyze=ViewUi.Button("studyAnalyze","Analyze",Analyze);
            cancel=ViewUi.Button("studyCancel","Cancel",()=>work?.Cancel());
            actions.Controls.AddRange([ViewUi.Caption("Next scan"),scope,analyze,cancel,ViewUi.Caption("Show"),filter]);
            ViewUi.StyleTools(actions,style);style.StyleButton(analyze,true);Add(actions);
            summary.Font=new Font(Font,FontStyle.Bold);Add(summary);
            var baseline=ViewUi.Tools("studyBaseline");
            load=ViewUi.Button("studyLoad","Compare to baseline…",LoadReference);
            remove=ViewUi.Button("studyClear","Clear baseline",()=>{owner.studyReference=null;changes=[];filter.SelectedIndex=0;ShowResults();});
            save=ViewUi.Button("studySave","Save scan as baseline…",SaveReference);
            baseline.Controls.AddRange([load,remove,save]);
            ViewUi.StyleTools(baseline,style);Add(baseline);
            reference.ForeColor=style.Muted;Add(reference);
            foreach(var pair in new[]{("First UTC",104),("Input",91),("Finding",305),("Confidence",93),("Evidence",68)})
                list.Columns.Add(new DataGridViewTextBoxColumn{HeaderText=pair.Item1,FillWeight=pair.Item2,SortMode=DataGridViewColumnSortMode.NotSortable});
            list.BackgroundColor=style.Surface;list.GridColor=style.Line;list.RowTemplate.Height=owner.P(28);list.ColumnHeadersHeight=owner.P(31);
            list.DefaultCellStyle.BackColor=style.Surface;list.DefaultCellStyle.ForeColor=style.Ink;
            list.DefaultCellStyle.SelectionBackColor=style.Tint;list.DefaultCellStyle.SelectionForeColor=style.Accent;
            list.AlternatingRowsDefaultCellStyle.BackColor=style.Background;
            list.SelectionChanged+=(_,_)=>{if(!updating)Inspect();};
            Add(list);Add(status);
            var lower=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=2};
            lower.ColumnStyles.Add(new(SizeType.Percent,54));lower.ColumnStyles.Add(new(SizeType.Percent,46));
            lower.RowStyles.Add(new(SizeType.Absolute,owner.P(30)));lower.RowStyles.Add(new(SizeType.Percent,100));
            lower.Controls.Add(ViewUi.Caption("What to check"),0,0);lower.Controls.Add(ViewUi.Caption("Packet evidence   ·   UTC"),1,0);
            details.BackColor=evidence.BackColor=style.Surface;details.ForeColor=evidence.ForeColor=style.Ink;
            var pad=new Panel{Dock=DockStyle.Fill,Padding=new(owner.P(9)),BackColor=style.Surface};
            pad.Controls.Add(details);lower.Controls.Add(pad,0,1);lower.Controls.Add(evidence,1,1);Add(lower);
            var bottom=ViewUi.Tools("studyActions");
            seek=ViewUi.Button("studyGo","Locate on timeline",Locate);
            bottom.Controls.AddRange([seek,ViewUi.Button("studyClose","Close",Close)]);
            ViewUi.StyleTools(bottom,style);Add(bottom);Controls.Add(body);
            filter.SelectedIndexChanged+=(_,_)=>ShowResults();
            evidence.SelectedIndexChanged+=(_,_)=>Buttons();
            evidence.DoubleClick+=(_,_)=>Locate();
            Shown+=(_,_)=>Analyze();
            FormClosing+=(_,_)=>work?.Cancel();
            Buttons();
        }
        void Buttons()
        {
            bool idle=work==null;
            analyze.Enabled=scope.Enabled=filter.Enabled=idle;
            cancel.Visible=!idle;
            load.Enabled=save.Enabled=idle&&slice!=null;
            remove.Enabled=idle&&owner.studyReference!=null;
            seek.Enabled=idle&&owner.replay!=null&&evidence.SelectedItem is PointRef e&&e.Point.Utc>=owner.replay.Start&&e.Point.Utc<=owner.replay.End;
        }
        void State(string text,bool warn=false){status.Text=text;status.ForeColor=warn?style.Warn:style.Muted;}
        async void Analyze()
        {
            if(work!=null||owner.closing||owner.busy)return;
            int range=scope.SelectedIndex;
            int seconds=range switch {1=>10,2=>60,3=>300,_=>0};
            var source=StudySource.Capture(owner.run,owner.replay);
            var baseline=owner.studyReference;
            var token=(work=new()).Token;
            Buttons();State("Decoding packets and checking timing…");
            try
            {
                var computed=await Task.Run(()=>{
                    var data=source.Scan(token,seconds>0?source.Cursor.AddSeconds(-seconds):null,seconds>0?source.Cursor.AddSeconds(seconds):null);
                    var items=FaultCorrelation.Analyze(data,token);
                    var comparison=baseline?.Compare(data,token)??[];
                    return (data,items,comparison);
                },token);
                if(IsDisposed||token.IsCancellationRequested)return;
                slice=computed.data;faults=computed.items;changes=computed.comparison;
                ShowResults();
            }
            catch(Exception e){if(!IsDisposed)State(e is OperationCanceledException?"Scan cancelled. Prior results kept.":e.GetBaseException().Message,true);}
            finally{work.Dispose();work=null;if(!IsDisposed)Buttons();}
        }
        internal async Task Compare(VesselBaseline baseline)
        {
            if(work!=null||slice==null)return;
            var current=slice;
            var token=(work=new()).Token;Buttons();State("Comparing the current scan with the selected baseline…");
            try
            {
                var found=await Task.Run(()=>baseline.Compare(current,token),token);
                if(IsDisposed||token.IsCancellationRequested)return;
                owner.studyReference=baseline;changes=found;
                filter.SelectedIndex=2;ShowResults();
            }
            finally{work.Dispose();work=null;if(!IsDisposed)Buttons();}
        }
        async void LoadReference()
        {
            using var picker=new OpenFileDialog{Title="Choose a vessel baseline",Filter="Vessel baseline|*.baseline.json|JSON|*.json"};
            if(picker.ShowDialog(this)!=DialogResult.OK)return;
            try{await Compare(VesselBaseline.Load(picker.FileName));}
            catch(Exception e){if(!IsDisposed)State(e.GetBaseException().Message,true);}
        }
        async void SaveReference()
        {
            if(work!=null||slice==null)return;
            if(MessageBox.Show(this,"Save this scan as a private reference? It can include equipment identifiers, network names and readings. Verify the vessel was operating normally and review coverage first.",
                "Save vessel baseline",MessageBoxButtons.OKCancel,MessageBoxIcon.Information,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
            using var picker=new SaveFileDialog{Title="Choose a new private file",Filter="Vessel baseline|*.baseline.json",FileName="Vessel.baseline.json",OverwritePrompt=false};
            if(picker.ShowDialog(this)!=DialogResult.OK)return;
            string path=picker.FileName;var current=slice;
            var token=(work=new()).Token;Buttons();State("Preparing the reference…");
            try
            {
                var reference=await Task.Run(()=>VesselBaseline.Create(current,token),token);
                token.ThrowIfCancellationRequested();
                reference.Save(path);
                if(!IsDisposed)State("Private baseline saved. Use Compare to baseline to select it in another run.");
            }
            catch(Exception e){if(!IsDisposed)State(e.GetBaseException().Message,true);}
            finally{work.Dispose();work=null;if(!IsDisposed)Buttons();}
        }
        void ShowResults()
        {
            updating=true;
            list.Rows.Clear();
            if(slice!=null)
            {
                summary.Text=$"{(slice.Live?"Recent":"Replay")}   ·   {slice.Start:yyyy-MM-dd HH:mm:ss} – {slice.End:HH:mm:ss} UTC   ·   {slice.Frames.Length:N0} packets   ·   {faults.Length} possible faults   ·   {changes.Length} changes";
                reference.Text=owner.studyReference?.Summary??"Choose a known healthy baseline to see changes. You can save the current scan as a private reference.";
                var data=filter.SelectedIndex switch {1=>faults,2=>changes,_=>faults.Concat(changes).ToArray()};
                foreach(var f in data)
                {
                    var first=f.Evidence.FirstOrDefault();
                    string title=f.Title;
                    if(f.Kind is "supply_disturbance" or "voltage_drop")
                        title+=first?.Detail.Contains("alternator",StringComparison.OrdinalIgnoreCase)==true?" · alternator":
                            first?.Detail.Contains("battery",StringComparison.OrdinalIgnoreCase)==true?" · battery":"";
                    if(f.Kind=="baseline_range")title+=" · "+f.Observation.Split('·')[0].Trim();
                    int index=list.Rows.Add(first?.Utc.ToString("HH:mm:ss.fff")??"—",first?.Network??"—",title,f.Confidence,f.Evidence.Length);
                    list.Rows[index].Cells[2].ToolTipText=f.Observation;
                    list.Rows[index].Tag=f;
                }
                if(list.Rows.Count>0)list.CurrentCell=list.Rows[0].Cells[0];
                bool incomplete=slice.Gaps+slice.Rejected+slice.Uncertain>0||slice.Truncated;
                State((slice.Truncated?"Partial scan · narrow the interval.   ":"")+$"{slice.Gaps} gaps   ·   {slice.Rejected} rejected   ·   {slice.Uncertain} uncertain timestamps   ·   Timing alone cannot establish cause.",incomplete);
            }
            updating=false;Inspect();Buttons();
        }
        void Inspect()
        {
            evidence.Items.Clear();
            if(Selection is not {} item)
            {
                details.Text=filter.SelectedIndex==2&&owner.studyReference==null?"Choose Compare to baseline first.":"No findings in this view. Verify capture coverage before drawing conclusions.";
                return;
            }
            details.Text=$"{item.Observation}\r\n\r\nOther explanations\r\n{item.Alternative}\r\n\r\nNext check\r\n{item.Next}";
            foreach(var e in item.Evidence)evidence.Items.Add(new PointRef(e));
            if(evidence.Items.Count>0)evidence.SelectedIndex=0;
        }
        void Locate()
        {
            if(!seek.Enabled||owner.busy||owner.closing||owner.replay==null||evidence.SelectedItem is not PointRef selected)return;
            owner.playing=false;
            owner.SeekTo(selected.Point.Utc,()=>owner.BeginInvoke(new Action(()=>{
                if(!owner.closing&&!IsDisposed)owner.OpenTimeline();
            })));
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing)work?.Cancel();
            base.Dispose(disposing);
        }
    }
}
