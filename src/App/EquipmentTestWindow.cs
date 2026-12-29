using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    EquipmentTestWindow? equipmentTest;
    internal void OpenEquipmentTest()
    {
        if(busy||closing)return;
        if(equipmentTest is {IsDisposed:false}){equipmentTest.Activate();return;}
        if(playing)TogglePlayback();
        equipmentTest=new(this);
        if(!ShowInTaskbar)
        {
            equipmentTest.StartPosition=FormStartPosition.Manual;
            equipmentTest.Location=Location;equipmentTest.ShowInTaskbar=false;
        }
        equipmentTest.Show(this);
    }

    void CloseEquipmentTest()
    {
        equipmentTest?.Close();equipmentTest=null;
    }

    internal sealed partial class EquipmentTestWindow : Form
    {
        readonly MarineCentre owner;
        readonly ViewStyle style;
        readonly DataGridView steps=new(){Name="equipmentSteps",AccessibleName="Test sequence"},
            results=new(){Name="equipmentResults",AccessibleName="Test results",ReadOnly=true};
        readonly ComboBox template=ViewUi.Choice("equipmentTemplate",166,EquipmentTest.Presets);
        readonly ComboBox response=ViewUi.Choice("equipmentResponse",265,"Match each stimulus");
        readonly Label summary=ViewUi.Caption(""),notice=ViewUi.Caption("");
        readonly Button simulate,observe,stop,manual,attach,export,jump;
        readonly FlowLayoutPanel files,edit,actions;
        readonly ToolTip tips=new();
        EquipmentResult[] evidence=[];
        MarinePacket[] tape=[];
        bool simulated,added,updating,fromReplay;
        string scope="";
        CancellationTokenSource? active;
        int P(int n)=>this.Px(n);
        internal EquipmentTestWindow(MarineCentre owner)
        {
            this.owner=owner;style=owner.style;
            Text="Equipment tests   ·   Marine diagnostics";Name="equipmentTestWindow";
            Font=owner.Font;AutoScaleMode=AutoScaleMode.Dpi;BackColor=style.Background;ForeColor=style.Ink;
            StartPosition=FormStartPosition.CenterParent;
            var bounds=Screen.FromControl(owner).WorkingArea;
            ClientSize=new(Math.Min(P(1120),bounds.Width-56),Math.Min(P(730),bounds.Height-94));
            MinimumSize=new(Math.Min(P(850),bounds.Width-40),Math.Min(P(565),bounds.Height-70));
            var body=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=8,Padding=new(P(14))};
            body.ColumnStyles.Add(new(SizeType.Percent,100));
            for(int i=0;i<8;i++)body.RowStyles.Add(i switch {
                2=>new(SizeType.Percent,53),5=>new(SizeType.Percent,47),7=>new(SizeType.Absolute,P(46)),_=>new(SizeType.AutoSize)});
            FlowLayoutPanel Row(int n,params Control[] widgets)
            {
                var bar=ViewUi.Tools("equipmentRow"+n);
                bar.Controls.AddRange(widgets);ViewUi.StyleTools(bar,style);body.Controls.Add(bar,0,n);return bar;
            }
            Button Btn(string id,string label,Action click,string hint)
            {
                var button=ViewUi.Button("equipment"+id,label,()=>Try(click));
                tips.SetToolTip(button,hint);return button;
            }
            var title=ViewUi.Caption("Equipment tests");
            title.Font=new Font(Font.FontFamily,13,FontStyle.Bold);title.ForeColor=style.Accent;
            template.Width=P(184);template.SelectedIndex=0;
            files=Row(0,title,template,Btn("Use","Use preset",()=>LoadPlan(EquipmentTest.Preset(template.SelectedIndex)),"Replace the steps with this example"),
                Btn("Open","Open…",LoadPlan,"Open a saved test sequence"),Btn("Save","Save as…",SavePlan,"Save the current sequence to a new JSON file"),
                Btn("Procedure","Workshop procedure…",OpenProcedure,"Rehearse this sequence or filtered replay, compare responses and stage reviewed output"));
            edit=Row(1,Btn("Add","+ Step",()=>Insert(false),"Add an 800 rpm test"),
                Btn("Copy","Duplicate",()=>Insert(true),"Duplicate the selected step"),
                Btn("Remove","Remove",()=>{if(steps.RowCount>1&&steps.CurrentRow is {} row){steps.Rows.Remove(row);ResetResults();}},"Remove the selected step"),
                Btn("Up","Move up",()=>MoveStep(-1),"Move the selected step earlier"),
                Btn("Down","Move down",()=>MoveStep(1),"Move the selected step later"),
                ViewUi.Caption("Blank End holds the value. Warnings use 1 or 0."));
            Configure(steps);Configure(results);
            void Col(DataGridView grid,string label,int width,string hint,params string[] items)
            {
                DataGridViewColumn column=items.Length==0?new DataGridViewTextBoxColumn{MaxInputLength=160}:
                    new DataGridViewComboBoxColumn{DataSource=items,DisplayStyle=DataGridViewComboBoxDisplayStyle.DropDownButton,
                        FlatStyle=FlatStyle.Flat,DropDownWidth=P(155)};
                column.Name=column.HeaderText=label;column.MinimumWidth=P(width);column.FillWeight=width;
                column.SortMode=DataGridViewColumnSortMode.NotSortable;column.ToolTipText=hint;
                grid.Columns.Add(column);
            }
            Col(steps,"Stimulus",145,"Only Run simulation generates messages. A passive check never sends data.",EquipmentTest.Inputs.Select(x=>x.Name).ToArray());
            Col(steps,"Time (s)",68,"How long to stay on this step");
            Col(steps,"Start",59,"Starting value. Leave empty for a silent step.");
            Col(steps,"End",59,"Optional ramp target. Heading and wind angle take the shorter arc.");
            Col(steps,"Check",85,"Reach a value, detect an alarm or clear status, expect silence or check manually.",EquipmentTest.Rules);
            Col(steps,"Expected",80,"Response target in the observed signal's units");
            Col(steps,"±",55,"Absolute tolerance for value checks");
            Col(steps,"By (ms)",76,"Time from the beginning of this step to the response deadline");
            Col(steps,"Operator note",124,"Describe the expected indication or action");
            foreach(var pair in new (string Name,int Width)[]{("Step",48),("Stimulus",130),("Result",106),("Measured",104),("Delay (ms)",92),("Evidence",280)})
                Col(results,pair.Name,pair.Width,"Select a row for supporting evidence");
            results.SelectionMode=DataGridViewSelectionMode.FullRowSelect;
            body.Controls.Add(steps,0,2);body.Controls.Add(results,0,5);
            steps.CellValueChanged+=(_,_)=>{if(!updating)ResetResults();};
            steps.CurrentCellDirtyStateChanged+=(_,_)=>{if(steps.CurrentCell is DataGridViewComboBoxCell&&steps.IsCurrentCellDirty)steps.CommitEdit(DataGridViewDataErrorContexts.Commit);};
            steps.DataError+=(_,e)=>{e.ThrowException=false;Tell("Check the entered step.",true);};
            simulate=Btn("Simulate","Run simulation",()=>_=RunTest(true),"Generate virtual bench traffic and check its decoded values. No hardware output.");
            response.Width=P(238);response.AccessibleName="Response signal for passive checks";response.DropDownWidth=P(540);
            response.DropDown+=(_,_)=>RefreshResponses();
            observe=Btn("Observe",owner.replay!=null?"Check from cursor":"Observe live",()=>_=RunTest(false),
                "Check existing traffic from the paused cursor or from now. The operator supplies stimuli separately.");
            stop=Btn("Stop","Cancel",()=>active?.Cancel(),"Cancel this test. Recording continues.");
            actions=Row(3,simulate,ViewUi.Caption("Passive response"),response,observe,stop);
            style.StyleButton(simulate,true);stop.ForeColor=style.Error;stop.FlatAppearance.BorderColor=style.Error;
            summary.Name="equipmentSummary";summary.Font=new Font(Font,FontStyle.Bold);summary.ForeColor=style.Accent;
            Row(4,summary);
            manual=Btn("Manual","Observe manually…",ConfirmReading,"Record a visual inspection result for the selected manual step");
            attach=Btn("Attach","Add to report",AddToReport,"Include these results in the current service report");
            export=Btn("Export","Save virtual trace…",SaveTrace,"Save generated frames as a new recording for timeline inspection or separately reviewed output");
            jump=Btn("Timeline","View on timeline",ViewOnTimeline,"Seek to the response packet or the beginning of a step without a captured response");
            Row(6,jump,manual,attach,export);
            results.CurrentCellChanged+=(_,_)=>SelectResult();
            notice.Name="equipmentNotice";notice.Dock=DockStyle.Fill;notice.AutoSize=false;
            notice.AutoEllipsis=true;notice.UseMnemonic=false;notice.TextAlign=ContentAlignment.TopLeft;
            body.Controls.Add(notice,0,7);Controls.Add(body);
            RefreshResponses();LoadPlan(EquipmentTest.Preset(0));
            FormClosing+=(_,_)=>active?.Cancel();
        }
        void Configure(DataGridView g)
        {
            g.Dock=DockStyle.Fill;g.BackgroundColor=style.Surface;g.GridColor=style.Line;g.BorderStyle=BorderStyle.None;
            g.RowHeadersVisible=g.AllowUserToAddRows=g.AllowUserToDeleteRows=g.AllowUserToResizeRows=g.MultiSelect=false;
            g.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill;g.EnableHeadersVisualStyles=false;
            g.RowTemplate.Height=P(27);g.ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.DisableResizing;g.ColumnHeadersHeight=P(31);
            g.ColumnHeadersDefaultCellStyle=new(){BackColor=style.Tint,ForeColor=style.Ink};
            g.DefaultCellStyle=new(){BackColor=style.Surface,ForeColor=style.Ink,SelectionBackColor=style.Tint,SelectionForeColor=style.Ink};
            g.AlternatingRowsDefaultCellStyle.BackColor=style.Background;
            g.Margin=new(0,0,0,P(7));
        }
        void Tell(string text,bool error=false)
        {
            notice.ForeColor=error?style.Error:style.Ink;
            notice.Text=notice.AccessibleName=text;tips.SetToolTip(notice,text);
        }
        void Try(Action action)
        {
            try{action();}catch(Exception e){Tell(e.GetBaseException().Message,true);}
        }
        void Buttons()
        {
            bool idle=active==null;
            files.Enabled=edit.Enabled=steps.Enabled=simulate.Enabled=idle;
            observe.Enabled=response.Enabled=idle&&(owner.replay!=null||owner.receivers.Count>0);
            stop.Visible=stop.Enabled=!idle;
            jump.Visible=jump.Enabled=idle&&fromReplay&&owner.replay!=null&&evidence.Length>0;
            attach.Enabled=idle&&!added&&evidence.Length>0;
            export.Enabled=idle&&tape.Length>0;
            manual.Enabled=idle&&!added&&results.CurrentRow is {Index:var i}&&i<evidence.Length&&evidence[i].Step.Rule=="manual";
        }
        void ResetResults()
        {
            evidence=[];tape=[];added=fromReplay=false;results.Rows.Clear();Buttons();
            summary.Text="Results   ·   Run a simulation or check existing packets";
            Tell("Simulation checks encoded traffic only. A passive check uses the loaded recording or connected inputs. Neither action transmits to hardware.");
        }
        static object[] Cells(EquipmentStep step)=>[step.Stimulus,step.Seconds,step.From?.ToString()??"",step.To?.ToString()??"",
            step.Rule,step.Expected,step.Tolerance,step.DeadlineMs,step.Note];
        void LoadPlan(EquipmentPlan plan)
        {
            EquipmentTest.Validate(plan);
            updating=true;
            try
            {
                steps.Rows.Clear();
                foreach(var s in plan.Steps)steps.Rows.Add(Cells(s));
            }
            finally{updating=false;}
            ResetResults();
        }
        void Insert(bool copy)
        {
            if(steps.RowCount>=24)throw new ArgumentException("A test supports 24 steps.");
            int i=steps.CurrentRow?.Index??steps.RowCount-1;
            var values=copy?steps.Rows[i].Cells.Cast<DataGridViewCell>().Select(c=>c.Value??(object)"").ToArray():Cells(EquipmentTest.Preset(0).Steps[1]);
            steps.Rows.Insert(i+1,values);steps.CurrentCell=steps[0,i+1];ResetResults();
        }
        void MoveStep(int by)
        {
            int i=steps.CurrentRow?.Index??-1,j=i+by;
            if(i<0||j<0||j>=steps.RowCount)return;
            var row=steps.Rows[i];steps.Rows.RemoveAt(i);steps.Rows.Insert(j,row);steps.CurrentCell=steps[0,j];ResetResults();
        }
        EquipmentPlan Plan()
        {
            if(!steps.EndEdit())throw new ArgumentException("Finish editing this step.");
            EquipmentStep Step(DataGridViewRow row)
            {
                string Cell(int i)=>row.Cells[i].Value?.ToString()?.Trim()??"";
                ArgumentException Bad(int i)=>new($"Step {row.Index+1} · Enter a number under {steps.Columns[i].HeaderText}.");
                double Number(int i)=>(double.TryParse(Cell(i),NumberStyles.Float,CultureInfo.CurrentCulture,out var n)||
                    double.TryParse(Cell(i),NumberStyles.Float,CultureInfo.InvariantCulture,out n))&&double.IsFinite(n)?n:throw Bad(i);
                int Whole(int i)=>int.TryParse(Cell(i),out int n)?n:throw Bad(i);
                return new(Cell(0),Whole(1),Cell(2)==""?null:Number(2),Cell(3)==""?null:Number(3),Cell(4),Number(5),Number(6),Whole(7),Cell(8));
            }
            var plan=new EquipmentPlan(1,steps.Rows.Cast<DataGridViewRow>().Select(Step).ToArray());
            EquipmentTest.Validate(plan);return plan;
        }
        void SavePlan()
        {
            var plan=Plan();
            using var dialog=new SaveFileDialog{Title="Save a new sequence",Filter="Test definitions|*.json",FileName="Equipment-test.json",OverwritePrompt=false};
            if(dialog.ShowDialog(this)!=DialogResult.OK)return;
            EquipmentTest.Save(dialog.FileName,plan);Tell("Saved the test steps without readings or device settings.");
        }
        void LoadPlan()
        {
            using var dialog=new OpenFileDialog{Title="Open an equipment test",Filter="Test definitions|*.json"};
            if(dialog.ShowDialog(this)==DialogResult.OK)LoadPlan(EquipmentTest.Load(dialog.FileName));
        }
        void SaveTrace()
        {
            using var dialog=new SaveFileDialog{Title="Save virtual packets",Filter="Marine recording|*.marine",FileName="Virtual-equipment.marine",OverwritePrompt=false};
            if(dialog.ShowDialog(this)!=DialogResult.OK)return;
            var info=MarineArchive.ExportRows(tape,dialog.FileName,default);
            Tell($"Saved {info.Packets:N0} virtual packets. Open the file to inspect the timeline. Silent intervals before the first or after the last packet are omitted.");
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing&&!IsDisposed){active?.Cancel();tips.Dispose();}
            base.Dispose(disposing);
        }
    }
}
