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
    bool CanPrepareOutput=>!busy&&!closing&&!bench.Running&&!connections.Any(x=>x.Polling)&&!stoppingRequests;
    void OpenOutput(bool scenario=false)
    {
        if(!CanPrepareOutput)throw new InvalidOperationException("Finish active polling or simulation before preparing output.");
        playing=false;Buttons();
        using var form=new OutputStudio(this,scenario);
        form.ShowDialog(scenario&&benchWindow!=null?benchWindow:this);
        Buttons();Render();
    }
    internal void StageProcedure(Form dialog,ProcedureTrace trace)
    {
        if(!CanPrepareOutput)throw new InvalidOperationException("Finish active polling or simulation before preparing output.");
        if(trace.Tape.Length==0)throw new InvalidOperationException("The selected procedure contains no output messages.");
        playing=false;Buttons();
        using var form=new OutputStudio(this,false,trace);
        form.ShowDialog(dialog);
        Buttons();Render();
    }
    void CheckOutput(InputOptions target)
    {
        if(!CanPrepareOutput)throw new InvalidOperationException("The session changed. Stop active operations before output.");
        OutputRegistry.Validate(target);
        if(background?.Conflicts(target)==true)throw new InvalidOperationException("Stop the background watch before using its channel for output.");
        var conflict=receivers.FirstOrDefault(c=>c.Options.Conflicts(target));
        if(conflict!=null)throw new InvalidOperationException("Disconnect "+conflict.Options.Network+" before using its channel for output. Use a separate input for observation.");
    }
    internal sealed class OutputStudio : Form
    {
        readonly MarineCentre owner;
        readonly ViewStyle style;
        readonly ComboBox targets=ViewUi.Choice("outputTarget",340);
        readonly ComboBox source=ViewUi.Choice("outputSource",252);
        readonly TextBox filter=ViewUi.Entry("outputFilter","pgn=127488  !src=82",210);
        readonly TextBox address=ViewUi.Entry("outputAddress","Keep",61);
        readonly TextBox editor=new(){Name="outputMessages",AccessibleName="Messages, one per line",Dock=DockStyle.Fill,Multiline=true,
            ScrollBars=ScrollBars.Both,WordWrap=false,MaxLength=500000,Font=new Font("Consolas",10)};
        readonly NumericUpDown interval=Number("Interval in ms",1,120000,1000),repeat=Number("Repeats",1,1000,1),
            start=Number("Start time in seconds",0,1000000000,0),length=Number("Duration in seconds",1,120,30);
        readonly ComboBox speed=ViewUi.Choice("outputSpeed",77,"0.25×","0.5×","1×","2×","5×");
        readonly Label summary=ViewUi.Caption(""),hint=ViewUi.Caption(""),state=ViewUi.Caption(""),instructions=ViewUi.Caption("");
        readonly Panel editPanel=new(){Dock=DockStyle.Fill,Margin=Padding.Empty};
        readonly Panel previewPanel=new(){Dock=DockStyle.Fill,Margin=Padding.Empty,Visible=false};
        readonly TextBox confirmation=ViewUi.Entry("outputConfirm","Retype destination",265);
        readonly CheckBox isolated=new(){Name="outputIsolated",Text="Isolated test setup · Target and messages checked",AutoSize=true,Anchor=AnchorStyles.Left};
        readonly Button prepare,arm,send,abort,back,copy,exit,delegateOutput;
        readonly DataGridView grid=new(){Name="outputPreview",AccessibleName="Exact message schedule",Dock=DockStyle.Fill,
            AllowUserToAddRows=false,AllowUserToDeleteRows=false,RowHeadersVisible=false,ReadOnly=true,VirtualMode=true,
            SelectionMode=DataGridViewSelectionMode.FullRowSelect,BorderStyle=BorderStyle.None,EnableHeadersVisualStyles=false};
        readonly System.Windows.Forms.Timer pulse=new(){Interval=100};
        readonly CancellationTokenSource life=new();
        OutputPlan? reviewed;
        OutputApproval? approval;
        OutputExecution? execution;
        bool loading,closeWhenStopped;
        sealed record TargetItem(InputOptions Options)
        {
            public override string ToString()=>Options.Network+" · "+OutputPlan.DescribeTarget(Options);
        }
        sealed record SourceItem(string Label,string Network="",FleetReplay? Replay=null,MarinePacket[]? Tape=null,bool Virtual=false,
            ProcedureTrace? Procedure=null)
        {
            public override string ToString()=>Label;
            internal bool Manual=>Replay==null&&Tape==null&&Procedure==null;
        }
        InputOptions? Target=>(targets.SelectedItem as TargetItem)?.Options;
        SourceItem Source=>(SourceItem)source.SelectedItem!;
        static NumericUpDown Number(string name,int lo,int hi,int value)=>new(){AccessibleName=name,Minimum=lo,Maximum=hi,Value=value,Width=75,Margin=new(0,4,10,2)};
        int P(int n)=>this.Px(n);
        internal OutputStudio(MarineCentre owner,bool scenario,ProcedureTrace? procedure=null)
        {
            this.owner=owner;style=owner.style;
            Name="outputStudio";Text="Active output · isolated bench";StartPosition=FormStartPosition.CenterParent;
            ShowInTaskbar=false;MaximizeBox=true;MinimizeBox=false;AutoScaleMode=AutoScaleMode.Dpi;Font=owner.Font;
            var area=Screen.FromControl(owner).WorkingArea;
            ClientSize=new(Math.Min(owner.P(990),area.Width-45),Math.Min(owner.P(660),area.Height-90));
            MinimumSize=new(Math.Min(owner.P(825),area.Width-35),Math.Min(owner.P(525),area.Height-55));
            BackColor=style.Background;ForeColor=style.Ink;
            Button B(string key,string label,Action action)
            {
                var b=ViewUi.Button("output"+key,label,()=>{try{action();}catch(Exception e){ShowState(e.Message,true);}});
                style.StyleButton(b);b.UseMnemonic=false;return b;
            }
            FlowLayoutPanel Row(params Control[] controls)
            {
                var f=ViewUi.Tools("");f.Controls.AddRange(controls);
                foreach(var c in controls)
                {
                    if(c is ComboBox or TextBox or NumericUpDown){c.BackColor=style.Surface;c.ForeColor=style.Ink;}
                    if(c is Label)c.ForeColor=style.Ink;
                }
                return f;
            }
            var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Padding=new(P(14))};
            root.ColumnStyles.Add(new(SizeType.Percent,100));
            root.RowStyles.Add(new(SizeType.AutoSize));root.RowStyles.Add(new(SizeType.Percent,100));root.RowStyles.Add(new(SizeType.AutoSize));
            var top=new TableLayoutPanel{ColumnCount=2,RowCount=1,Dock=DockStyle.Top,AutoSize=true,Margin=Padding.Empty,Padding=new(0,0,0,P(7))};
            top.ColumnStyles.Add(new(SizeType.Percent,100));top.ColumnStyles.Add(new(SizeType.AutoSize));
            top.RowStyles.Add(new(SizeType.AutoSize));
            state.Name="outputStatus";state.Font=new Font(Font.FontFamily,11,FontStyle.Bold);
            abort=B("Stop","Stop output",Stop);abort.ForeColor=abort.FlatAppearance.BorderColor=style.Error;abort.Visible=false;
            top.Controls.Add(state,0,0);top.Controls.Add(abort,1,0);root.Controls.Add(top,0,0);
            var content=new Panel{Dock=DockStyle.Fill,Margin=Padding.Empty};
            content.Controls.AddRange([editPanel,previewPanel]);root.Controls.Add(content,0,1);
            var destination=Row(ViewUi.Caption("Destination"),targets,B("New","New target…",()=>Choose(false)),B("Edit","Edit target…",()=>Choose(true)));
            var sources=Row(ViewUi.Caption("Messages"),source,B("File","From recording…",FromFile),ViewUi.Caption("Start (s)"),start,ViewUi.Caption("Length (s)"),length);
            var settings=Row(ViewUi.Caption("Interval (ms)"),interval,ViewUi.Caption("Runs"),repeat,ViewUi.Caption("Replay speed"),speed);
            var selection=Row(ViewUi.Caption("CAN filters"),filter,ViewUi.Caption("Override source"),address);
            sources.Name="outputSources";speed.SelectedIndex=2;
            editor.BackColor=style.Surface;editor.ForeColor=style.Ink;
            hint.AutoSize=instructions.AutoSize=summary.AutoSize=false;
            foreach(var l in new[]{hint,instructions,summary})
            {
                l.Dock=DockStyle.Top;l.Height=P(54);l.AutoEllipsis=true;l.UseMnemonic=false;l.ForeColor=style.Muted;
            }
            editPanel.Controls.AddRange([editor,instructions,selection,settings,sources,hint,destination]);
            grid.BackgroundColor=style.Surface;grid.GridColor=style.Line;grid.RowTemplate.Height=P(30);grid.ColumnHeadersHeight=P(32);
            grid.DefaultCellStyle=new(){BackColor=style.Surface,ForeColor=style.Ink,SelectionBackColor=style.Tint,SelectionForeColor=style.Ink};
            grid.ColumnHeadersDefaultCellStyle=new(){BackColor=style.Background,ForeColor=style.Muted};
            foreach(var col in new[]{"At (ms)","Network","Source row","Message · transmitted payload"})
                grid.Columns.Add(new DataGridViewTextBoxColumn{HeaderText=col,Width=P(col=="Network"?145:103),SortMode=DataGridViewColumnSortMode.NotSortable});
            grid.Columns[3].AutoSizeMode=DataGridViewAutoSizeColumnMode.Fill;
            grid.CellValueNeeded+=(_,e)=>{
                if(reviewed==null||e.RowIndex<0||e.RowIndex>=reviewed.Steps.Count)return;
                var step=reviewed.Steps[e.RowIndex];var p=step.Packet;
                e.Value=e.ColumnIndex switch{0=>step.AtMs,1=>p.Network,2=>p.Sequence,
                    _=>DisplayMessage(reviewed.Target,p)};
            };
            var confirm=Row(ViewUi.Caption("Retype destination"),confirmation,isolated);confirm.Dock=DockStyle.Bottom;
            var risk=ViewUi.Caption("Physical output · Messages may operate equipment. Stop prevents new submissions. Queued frames may still leave the device.");
            risk.Dock=DockStyle.Bottom;risk.AutoSize=false;risk.Height=P(42);risk.ForeColor=style.Warn;
            summary.Font=new Font(Font,FontStyle.Bold);summary.ForeColor=style.Ink;
            previewPanel.Controls.AddRange([grid,summary,risk,confirm]);
            var buttons=Row(prepare=B("Review","Review output",Review),back=B("Back","Edit plan",Edit),
                copy=B("Copy","Edit messages",EditMessages),arm=B("Arm","Arm for 30 s",Arm),
                send=B("Start","Start output",StartOutput),delegateOutput=B("Mcp","MCP session…",DelegateOutput),exit=B("Close","Close",Close));
            var stopMedia=owner.ModalMediaStop("outputStopMedia");buttons.Controls.Add(stopMedia);
            pulse.Tick+=(_,_)=>stopMedia.Visible=owner.feed!=null;
            style.StyleButton(prepare,true);arm.ForeColor=send.ForeColor=style.Warn;
            root.Controls.Add(buttons,0,2);Controls.Add(root);
            Resize+=(_,_)=>state.MaximumSize=new(Math.Max(P(240),ClientSize.Width-P(180)),0);
            state.MaximumSize=new(ClientSize.Width-P(180),0);
            foreach(var c in owner.connections.Where(c=>!c.Open))targets.Items.Add(new TargetItem(c.Options));
            source.Items.Add(new SourceItem("Manual messages"));
            if(owner.bench.Trace is {} trace&&!owner.bench.Physical)
                foreach(var g in trace.Tape.Where(p=>p.CanId!=null).GroupBy(p=>p.Network))
                    source.Items.Add(new SourceItem("Test bench · "+g.Key,g.Key,Tape:g.ToArray(),Virtual:true));
            if(owner.replay!=null)
                foreach(var feed in owner.run.Inputs)source.Items.Add(new SourceItem("Replay · "+feed.Network,feed.Network,owner.replay));
            else
                foreach(var g in owner.run.Traffic.Select(w=>w.Packet).GroupBy(p=>p.Network))
                    source.Items.Add(new SourceItem("Retained · "+g.Key,g.Key,Tape:g.OrderBy(p=>p.Sequence).ToArray()));
            source.SelectedIndex=procedure!=null?source.Items.Add(new SourceItem("Procedure · "+procedure.Plan.Title,Procedure:procedure)):
                scenario&&source.Items.Count>1?1:0;
            targets.SelectedIndexChanged+=(_,_)=>Describe();
            source.SelectedIndexChanged+=(_,_)=>Describe();
            confirmation.TextChanged+=(_,_)=>Disarm();isolated.CheckedChanged+=(_,_)=>Disarm();
            pulse.Tick+=(_,_)=>{
                if(execution is {} running && !running.StopRequested)
                {
                    running.Pulse();
                    ShowState($"TRANSMITTING · {reviewed!.Endpoint} · {running.Submitted:N0} of {reviewed.Steps.Count:N0} submitted",false,true);
                }
                else if(approval!=null&&!approval.Valid){Disarm();ShowState("Approval expired. Review and arm again.",true);}
            };
            FormClosing+=(_,e)=>{
                if(execution!=null){e.Cancel=true;closeWhenStopped=true;Stop();}
                else life.Cancel();
            };
            Edit();pulse.Start();
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing&&!IsDisposed){pulse.Dispose();life.Cancel();life.Dispose();execution?.Stop();}
            base.Dispose(disposing);
        }
        protected override bool ProcessCmdKey(ref System.Windows.Forms.Message msg,Keys key)
        {
            if(key==Keys.Escape){if(execution!=null)Stop();else if(previewPanel.Visible)Edit();else Close();return true;}
            return base.ProcessCmdKey(ref msg,key);
        }
        static string DisplayMessage(InputOptions target,MarinePacket packet)
        {
            if(target.IsAdapter)return OutputPlan.Text(packet);
            byte[] bytes=StreamOutput.Encode(target,packet);
            return target.Protocol is "nmea0183" or "ydraw"?
                System.Text.Encoding.ASCII.GetString(bytes).TrimEnd('\r','\n')+"  [CR LF]":Convert.ToHexString(bytes);
        }
        void ShowState(string text,bool failure=false,bool active=false)
        {
            state.Text=state.AccessibleName=text;state.ForeColor=failure?style.Error:active?style.Warn:style.Ink;
        }
        void Choose(bool edit)
        {
            var next=MarineEditor.Input(this,style,owner.connections.Count+1,previous:edit?Target:null,
                stage:true,check:owner.CheckOutput,outputSetup:true);
            if(next==null)return;
            targets.SelectedIndex=targets.Items.Add(new TargetItem(next));
        }
        void Describe()
        {
            var target=Target;
            bool can=target!=null&&OutputRegistry.CanFrames(target);
            bool reads=target?.Protocol=="modbus";
            bool staged=Source.Procedure!=null;
            start.Enabled=length.Enabled=speed.Enabled=!staged&&!Source.Manual&&!reads;
            address.Enabled=filter.Enabled=can&&!staged;
            repeat.Enabled=interval.Enabled=!staged;
            editor.Enabled=Source.Manual&&!reads;
            source.Enabled=!reads||staged;
            prepare.Enabled=target!=null&&!loading&&!(staged&&reads);
            var remote=target?.SocketAddress();
            hint.Text=target==null?"Select a stopped configuration or create an output target. The output channel must be free.":
                $"{new LiveConnection(target).Settings} · {OutputRegistry.Destination(target)}\r\n"+
                (remote.HasValue?"This is the remote destination, including for UDP. Check the address, port and channel.":"Setup does not open the channel. Monitoring on other channels can continue.");
            instructions.Text=Source.Procedure is {} procedure?(reads?"Select a non-Modbus target to review this procedure.":
                $"Procedure {procedure.Id[..12]} · {procedure.Tape.Length:N0} messages · {procedure.Skipped:N0} excluded. Check target pacing in review. Editing creates a separate manual plan."):
                reads?"Uses the exact configured Modbus read blocks. One request at a time with a matching response required.":
                !Source.Manual?"Preserve message timing within the selected window. Interval sets the delay between runs. "+
                    (can?"Use id=HEX, pgn=DEC or src=DEC, prefix ! to exclude. Source override changes the last ID byte.":"Review the framing of the selected stream."):
                can?"One hex ID and payload per line, e.g. x:18FF0042 01 02. Use s: or x: for classic, fs: or fx: for FD, bs: or bx: for BRS. Optional @milliseconds prefix. Interval separates untimed lines and runs.":
                target?.Protocol=="nmea0183"?"One NMEA sentence per line. A missing checksum is calculated. Optional @milliseconds prefix.":
                "Hexadecimal bytes per message, one line per message. Optional @milliseconds prefix. Check framing, addressing and termination.";
            if(target?.Protocol=="ydraw"&&Source.Manual)instructions.Text="One 29-bit classic CAN ID and 1–8 data bytes per line, e.g. x:18FF0042 01 02. Optional @milliseconds prefix. Check that the gateway accepts RAW input.";
            if(Source.Virtual&&Source.Network==BenchTrace.Bus&&can&&filter.TextLength==0)filter.Text="!src=82";
        }

        async void FromFile()
        {
            using var picker=new OpenFileDialog{Filter="Recordings|*.marine;*.marine.index.json;*.csv;*.nmea;*.txt;*.log"};
            if(picker.ShowDialog(this)!=DialogResult.OK)return;
            var path=picker.FileName;var token=life.Token;
            try
            {
                Busy(true);ShowState("Validating recording…");
                var items=await Task.Run(()=>{
                    var replay=FleetReplay.Open([path],false,token);
                    var names=MarineArchive.Inspect(path).Networks;
                    return names.Select(n=>new SourceItem(Path.GetFileName(path)+" · "+n,n,replay)).ToArray();
                },token);
                if(token.IsCancellationRequested)return;
                source.Items.AddRange(items);if(items.Length>0)source.SelectedItem=items[0];
                ShowState("Recording loaded · Choose one network and a time window");
            }
            catch(Exception e){if(!token.IsCancellationRequested)ShowState(e.Message,true);}
            finally{if(!token.IsCancellationRequested){Busy(false);Describe();}}
        }
        void Busy(bool value)
        {
            loading=value;editPanel.Enabled=prepare.Enabled=!value;
        }
        static IEnumerable<MarinePacket> Segment(SourceItem source,int seconds,int duration,CancellationToken cancel)
        {
            DateTime? first=null;
            foreach(var p in source.Replay?.Rows()??source.Tape??[])
            {
                cancel.ThrowIfCancellationRequested();
                if(p.Network!=source.Network)continue;
                first??=p.Utc;
                var offset=(p.Utc-first.Value).TotalSeconds;
                if(offset>=seconds+duration)yield break;
                if(offset>=seconds)yield return p;
            }
        }
        async void Review()
        {
            if(Target is not {} target||loading||execution!=null)return;
            var token=life.Token;
            try
            {
                owner.CheckOutput(target);
                var input=Source;
                int delay=(int)interval.Value,times=(int)repeat.Value,from=(int)start.Value,duration=(int)length.Value;
                string lines=editor.Text,match=filter.Enabled?filter.Text:"";
                int? sa=address.Enabled&&address.TextLength>0?int.Parse(address.Text,CultureInfo.InvariantCulture):null;
                double ratio=speed.Enabled?new[]{.25,.5,1d,2d,5d}[speed.SelectedIndex]:1;
                Busy(true);ShowState("Validating messages and timing…");
                var plan=await Task.Run(()=>{
                    if(input.Procedure is {} staged)return Procedures.BuildOutput(staged,target,token);
                    IEnumerable<MarinePacket> packets=target.Protocol=="modbus"?StreamOutput.ModbusReads(target):
                        input.Manual?OutputPlan.Manual(target,lines,delay):Segment(input,from,duration,token);
                    return OutputPlan.Build(target,packets,times,delay,match,sa,ratio,token);
                },token);
                if(token.IsCancellationRequested)return;
                reviewed=plan;grid.RowCount=plan.Steps.Count;grid.Invalidate();
                summary.Text=plan.Summary;
                ShowState(input.Procedure is {} procedure?
                    "Review procedure "+procedure.Id[..12]+" · Nothing sent"+(plan.Stretched>0?" · Pacing changed":""):
                    "Review physical output · Nothing sent");
                editPanel.Visible=prepare.Visible=false;
                previewPanel.Visible=back.Visible=arm.Visible=send.Visible=true;
                delegateOutput.Visible=true;
                copy.Visible=target.Protocol!="modbus"&&plan.Steps.Count<=2000;
                confirmation.Clear();isolated.Checked=false;Disarm();confirmation.Focus();
            }
            catch(Exception e){if(!token.IsCancellationRequested)ShowState(e.GetBaseException().Message,true);}
            finally{if(!token.IsCancellationRequested)Busy(false);}
        }
        void Disarm()
        {
            if(approval!=null&&execution==null)ShowState("Approval cleared · Check the destination and arm again");
            approval=null;send.Enabled=false;
            arm.Enabled=reviewed!=null&&execution==null&&isolated.Checked&&confirmation.Text.Trim().Equals(reviewed.Endpoint,StringComparison.OrdinalIgnoreCase);
        }
        void Edit()
        {
            if(execution!=null)return;
            Disarm();reviewed=null;grid.RowCount=0;
            delegateOutput.Visible=back.Visible=copy.Visible=arm.Visible=send.Visible=previewPanel.Visible=false;
            confirmation.Enabled=isolated.Enabled=true;
            prepare.Visible=editPanel.Visible=true;
            Describe();ShowState("Prepare output · No hardware transmission");
        }
        void EditMessages()
        {
            if(reviewed==null)return;
            string Encode(OutputStep s)
            {
                string text=reviewed.Target.Protocol=="nmea0183"?System.Text.Encoding.ASCII.GetString(s.Packet.Data).TrimEnd('\r','\n'):OutputPlan.Text(s.Packet);
                return "@"+s.AtMs+" "+text;
            }
            string lines=string.Join(Environment.NewLine,reviewed.Steps.Select(Encode));
            if(lines.Length>editor.MaxLength)throw new InvalidOperationException("Use a smaller selection to edit messages.");
            Edit();source.SelectedIndex=0;repeat.Value=1;filter.Clear();address.Clear();editor.Text=lines;
        }
        void DelegateOutput()
        {
            if(reviewed==null||execution!=null)return;
            Disarm();
            if(reviewed.Steps.Count>64)throw new InvalidOperationException("For an MCP session review 1–64 rows. Shorten the selection or reduce the run count.");
            if(!arm.Enabled)throw new InvalidOperationException("Retype the destination and check the isolated setup before opening an MCP session.");
            if(owner.shared is not {CanControl:true})
            {
                using var settings=new AgentAccess(style,owner);
                settings.ShowDialog(this);
                if(owner.shared is not {CanControl:true})throw new InvalidOperationException("Enable control in AI sharing and connect a desktop MCP client.");
            }
            owner.CheckOutput(reviewed.Target);
            using var dialog=new ExchangeDialog(owner,reviewed,confirmation.Text);
            dialog.ShowDialog(this);
            confirmation.Clear();isolated.Checked=false;Disarm();
            ShowState(dialog.Outcome);
        }
        void Arm()
        {
            if(reviewed==null||execution!=null)return;
            owner.CheckOutput(reviewed.Target);
            approval=new OutputApproval(reviewed,confirmation.Text,isolated.Checked);
            ShowState("ARMED · "+reviewed.Endpoint+" · Start within 30 seconds or edit to disarm",false,true);
            arm.Enabled=false;send.Enabled=true;
        }
        void Stop()
        {
            execution?.Stop();ShowState("Stopping output · Waiting for the driver to close",false,true);
        }
        async void StartOutput()
        {
            if(reviewed==null||approval==null||execution!=null)return;
            var plan=reviewed;var approvalOnce=approval;
            try
            {
                owner.CheckOutput(plan.Target);
                if(!approvalOnce.Valid)throw new InvalidOperationException("Approval expired. Arm again.");
                owner.StopSharing();owner.Footer();
                execution=new OutputExecution();
                Disarm();
                confirmation.Enabled=isolated.Enabled=false;
                delegateOutput.Visible=send.Visible=back.Visible=copy.Visible=arm.Visible=exit.Visible=false;
                abort.Visible=true;abort.Focus();
                ShowState("Opening approved output · "+plan.Endpoint,false,true);
                owner.Activity(plan.Target.Network,"Output started",plan.Summary);
                var done=await execution.Start(approvalOnce);
                if(IsDisposed)return;
                string result=done.Fault!=null?"Output fault · "+done.Fault:done.Stopped?"Output stopped":"Run finished";
                result+=$" · {done.Submitted:N0} of {done.Requested:N0} submitted. Delivery unverified.";
                ShowState(result,done.Fault!=null);owner.Activity(plan.Target.Network,"Output ended",result);
                owner.Message(result,done.Fault!=null);
            }
            catch(Exception e){if(!IsDisposed)ShowState(e.GetBaseException().Message,true);}
            finally
            {
                execution?.Dispose();execution=null;
                if(!IsDisposed)
                {
                    abort.Visible=false;back.Visible=exit.Visible=true;
                    confirmation.Clear();isolated.Checked=false;Disarm();
                    if(closeWhenStopped)Close();
                }
            }
        }
    }
}
