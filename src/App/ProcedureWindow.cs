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
    internal sealed partial class EquipmentTestWindow
    {
        void OpenProcedure()
        {
            if(owner.busy||owner.closing||active!=null)return;
            if(owner.playing)owner.TogglePlayback();
            using var window=new ProcedureWindow(this);
            window.ShowDialog(this);
        }

        internal sealed partial class ProcedureWindow:Form
        {
            readonly EquipmentTestWindow editor;
            readonly MarineCentre main;
            readonly ViewStyle style;
            readonly TextBox title=ViewUi.Entry("procedureTitle","Procedure name",240);
            readonly ComboBox source=ViewUi.Choice("procedureSource",208,"Loaded recording","Generated incident");
            readonly Label hint=Line("SourceHint"),summary=Line("Summary"),detail=Line("Detail"),status=Line("Status");
            readonly DataGridView table=new(){Name="procedureRows",ReadOnly=true,SelectionMode=DataGridViewSelectionMode.FullRowSelect,
                AccessibleName="Expected responses and results"};
            readonly ToolTip tips=new();
            readonly Button stage,rehearse,observe,cancel,export,attach;
            readonly FlowLayoutPanel files,replay,checks;
            readonly CheckBox useMedia=new(){Name="procedureMedia",Text="Check camera / mic",AutoSize=true,Margin=new(0,6,9,0)};
            ProcedurePlan plan;
            FleetReplay? external;
            CancellationTokenSource? active;
            bool updating,added;
            string scope="";
            internal ProcedureTrace? Trace {get;private set;}
            internal ProcedureReport? Report {get;private set;}
            internal Task Work {get;private set;}=Task.CompletedTask;
            int P(int n)=>this.Px(n);
            int Selected=>table.CurrentRow?.Index??-1;
            static Label Line(string name)=>new(){Name="procedure"+name,AutoEllipsis=true,UseMnemonic=false,
                Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft};
            internal ProcedureWindow(EquipmentTestWindow editor)
            {
                this.editor=editor;main=editor.owner;style=editor.style;
                plan=Procedures.From(editor.Plan(),"Equipment test");
                Text="Workshop procedure   ·   Marine diagnostics";Name="procedureWindow";
                StartPosition=FormStartPosition.CenterParent;AutoScaleMode=AutoScaleMode.Dpi;Font=editor.Font;
                BackColor=style.Background;ForeColor=style.Ink;
                var area=Screen.FromControl(editor).WorkingArea;
                ClientSize=new(Math.Min(P(1100),area.Width-45),Math.Min(P(672),area.Height-94));
                MinimumSize=new(Math.Min(P(864),area.Width-45),Math.Min(P(556),area.Height-56));
                var host=new Panel{AutoScroll=true,Dock=DockStyle.Fill};
                var body=new TableLayoutPanel{Dock=DockStyle.Fill,RowCount=10,ColumnCount=1,Padding=new(P(14)),MinimumSize=new(P(798),P(547))};
                host.Controls.Add(body);Controls.Add(host);
                body.ColumnStyles.Add(new(SizeType.Percent,100));
                foreach(int n in new[]{0,0,31,0,0,34,-1,65,0,48})
                    body.RowStyles.Add(n<0?new(SizeType.Percent,100):n==0?new(SizeType.AutoSize):new(SizeType.Absolute,P(n)));
                FlowLayoutPanel Bar(int i,params Control[] widgets)
                {
                    var row=ViewUi.Tools("procedureBar"+i);
                    row.Controls.AddRange(widgets);ViewUi.StyleTools(row,style);body.Controls.Add(row,0,i);return row;
                }
                Button B(string id,string label,Action action)=>ViewUi.Button("procedure"+id,label,()=>Guard(action));
                title.MaxLength=96;title.Width=P(231);source.Width=P(215);source.DropDownWidth=P(485);source.AccessibleName="Replay stimulus recording";
                files=Bar(0,ViewUi.Caption("Procedure"),title,B("Open","Open…",OpenPlan),B("Save","Save as…",SavePlan),
                    B("Sequence","Use current steps",()=>SetPlan(Procedures.From(editor.Plan(),"Equipment test"))),
                    B("Example","Panel example",Example),B("Json","Edit JSON…",EditJson));
                replay=Bar(1,ViewUi.Caption("Replay source"),source,B("File","Choose file…",ChooseSource),
                    B("Replay","Replay settings…",EditReplay));
                hint.ForeColor=style.Muted;body.Controls.Add(hint,0,2);
                checks=Bar(3,B("Signal","+ Signal",()=>EditCheck("signal")),B("Visual","+ Camera",()=>EditCheck("visual")),
                    B("Audio","+ Sound",()=>EditCheck("audio")),B("Edit","Edit check…",()=>EditCheck(null)),
                    B("Remove","Remove",RemoveCheck),ViewUi.Caption("Times in milliseconds from the start of the test."));
                rehearse=B("Rehearse","Rehearse",()=>Work=Run(true));
                observe=B("Observe",main.replay==null?"Observe live":"Check from cursor",()=>Work=Run(false));
                stage=B("Stage","Review output…",Stage);
                cancel=B("Cancel","Cancel",()=>active?.Cancel());
                Bar(4,rehearse,useMedia,observe,stage,cancel);
                style.StyleButton(rehearse,true);stage.ForeColor=stage.FlatAppearance.BorderColor=style.Warn;
                cancel.ForeColor=style.Error;summary.Font=new Font(Font,FontStyle.Bold);
                body.Controls.Add(summary,0,5);
                editor.Configure(table);body.Controls.Add(table,0,6);
                foreach(var (name,width) in new[]{("Check",148),("Window (ms)",117),("Expected",123),("Result",99),
                    ("Measured",102),("Delay (ms)",92),("Evidence",220)})
                {
                    var col=table.Columns[table.Columns.Add(name,name)];col.FillWeight=width;col.SortMode=DataGridViewColumnSortMode.NotSortable;
                }
                detail.BackColor=style.Surface;body.Controls.Add(detail,0,7);
                export=B("Export","Save results…",Export);
                attach=B("Attach","Add to report",Attach);
                var close=B("Close","Close",Close);CancelButton=close;
                var foot=Bar(8,export,attach,close);
                if(main.feed!=null)foot.Controls.Add(main.ModalMediaStop("procedureStopMedia"));
                body.Controls.Add(status,0,9);
                source.SelectedIndex=main.replay==null?1:0;
                table.CurrentCellChanged+=(_,_)=>ShowDetail();
                table.CellDoubleClick+=(_,e)=>{if(e.RowIndex>=0&&active==null)Guard(()=>EditCheck(null));};
                source.SelectedIndexChanged+=(_,_)=>{if(!updating)Reset();};
                title.TextChanged+=(_,_)=>{if(!updating){plan=plan with {Title=title.Text};Reset();}};
                useMedia.CheckedChanged+=(_,_)=>{if(!updating){Report=null;RefreshRows();}};
                FormClosing+=(_,_)=>active?.Cancel();
                SetPlan(plan);
            }
            void Guard(Action action)
            {
                try{action();}catch(Exception e){Message(e.Message,true);}
            }
            void Message(string text,bool issue=false)
            {
                status.Text=text;status.ForeColor=issue?style.Error:style.Muted;tips.SetToolTip(status,text);
            }
            internal void SetPlan(ProcedurePlan next,int selection=0)
            {
                Procedures.Validate(next);
                updating=true;plan=next;title.Text=next.Title;updating=false;
                Reset(selection);
            }
            void Example()
            {
                source.SelectedIndex=1;SetPlan(ProcedureMedia.Example());
                Message("Rehearse the generated incident. For camera and microphone checks, load the packaged Incident recording at its start and check from cursor.");
            }
            void Reset(int selection=0)
            {
                Trace=null;Report=null;added=false;scope="";
                hint.Text=plan.Replay is {} r?
                    $"{r.Network}   ·   {r.StartMs:N0}–{(long)r.StartMs+r.LengthMs:N0} ms   ·   {r.Speed:G}×   ·   {(r.Filter==""?"All messages":r.Filter)}   ·   Address {r.Address?.ToString()??"unchanged"}   ·   {r.Patches?.Length??0} byte edits":
                    $"Current sequence   ·   {plan.Sequence!.Steps.Length} steps   ·   {plan.Sequence.Steps.Sum(x=>x.Seconds)} s. Use Replay settings to replace the stimulus and keep these checks.";
                tips.SetToolTip(hint,hint.Text);
                Message("Rehearsal generates traffic in memory. Observations use existing inputs or the paused recording. Only Review output opens separate output controls.");
                RefreshRows(selection);
            }
            void Buttons()
            {
                bool idle=active==null;
                files.Enabled=replay.Enabled=checks.Enabled=table.Enabled=rehearse.Enabled=idle;
                cancel.Visible=!idle;
                observe.Enabled=idle&&Trace!=null&&(main.replay!=null||main.receivers.Count>0);
                useMedia.Enabled=idle&&plan.Checks.Any(c=>c.Kind!="signal")&&main.MediaSource!=null;
                stage.Enabled=idle&&Trace?.Tape.Length>0&&main.CanPrepareOutput;
                export.Enabled=idle&&Report!=null;
                attach.Enabled=export.Enabled&&!added;
            }
            static string Target(ProcedureCheck c)=>c.Kind switch{
                "audio"=>c.Rule+(c.FrequencyHz is {} f?$" · {f:G} Hz":""),
                "visual" when c.Region?.Kind=="lamp"=>c.Expected==1?"On":"Off",
                _=>c.Rule=="value"?$"{c.Expected:G6} ± {c.Tolerance:G6} {c.Unit}":c.Rule};
            static string NameOf(ProcedureCheck c)=>c.Kind switch{
                "visual"=>"Camera · "+c.Region!.Kind,"audio"=>"Microphone",_=>string.IsNullOrEmpty(c.Metric)?c.Signal:c.Metric};
            static string Actual(ProcedureCheck c,EquipmentVerdict? v)=>v?.Observed is {} number?
                $"{number:G6} {(c.Kind=="audio"?"Hz":c.Unit)}":"—";
            void RefreshRows(int selected=0)
            {
                updating=true;table.Rows.Clear();
                for(int i=0;i<plan.Checks.Length;i++)
                {
                    var c=plan.Checks[i];var v=Report?.Results[i].Verdict;
                    string delay=Report!=null&&v?.ObservedUtc is {} t?((t-Report.Start).TotalMilliseconds-c.StartMs).ToString("N0"):"—";
                    var row=table.Rows[table.Rows.Add(NameOf(c),$"{c.StartMs}–{c.EndMs}",Target(c),v?.Outcome??"Ready",Actual(c,v),delay,v?.Reason??c.Note)];
                    row.Cells[3].Style.ForeColor=row.Cells[3].Style.SelectionForeColor=v?.Outcome switch{
                        "Pass"=>style.Accent,"Fail"=>style.Error,"Inconclusive" or "Pending"=>style.Warn,_=>style.Muted};
                }
                table.CurrentCell=table[0,Math.Clamp(selected,0,table.RowCount-1)];updating=false;
                summary.ForeColor=Report?.Outcome switch{"Fail"=>style.Error,"Inconclusive"=>style.Warn,_=>style.Accent};
                summary.Text=Report==null?$"{plan.Checks.Length} checks   ·   {(Trace==null?"Rehearse first":"Ready to observe")}":
                    $"{scope}   ·   {Report.Outcome}   ·   {Report.Results.Count(r=>r.Verdict.Outcome=="Pass")} of {Report.Results.Length} passed   ·   {Trace!.Tape.Length:N0} frames   ·   {Trace.Skipped:N0} skipped";
                ShowDetail();Buttons();
            }
            void ShowDetail()
            {
                if(updating||Selected<0)return;
                int i=Selected;var c=plan.Checks[i];var v=Report?.Results[i].Verdict;
                string origin=c.Region is {} r?$"Region {r.X}, {r.Y} · {r.Width} × {r.Height}":c.Kind=="audio"?$"Peak ≥ {c.Threshold:P1}":$"{c.Network} {c.Signal}".Trim();
                string packet=v?.ObservedUtc is {} utc?$"   ·   {utc:HH:mm:ss.fff} UTC   ·   #{v.Sequence}":"";
                detail.Text=$"{NameOf(c)}   ·   {Target(c)}   {origin}{packet}\r\n{c.Note}   {v?.Reason}".Trim();
                tips.SetToolTip(detail,detail.Text);
            }
            protected override void Dispose(bool disposing)
            {
                if(disposing){active?.Cancel();tips.Dispose();}
                base.Dispose(disposing);
            }
        }
    }
}
