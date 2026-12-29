using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    internal sealed class IncidentMonitorWindow : Form
    {
        sealed record Choice(LiveConnection Input)
        {
            public override string ToString()=>Input.Options.Network+" · "+Input.Channel;
        }
        sealed record Metric(string Name,string Unit)
        {
            public override string ToString()=>Name+"   "+Unit;
        }

        readonly MarineCentre owner;
        readonly ViewStyle style;
        readonly System.Windows.Forms.Timer pulse=new(){Interval=500};
        readonly Label header=Line("watchHeader"),notice=Line("watchNotice");
        readonly CheckedListBox input=new(){Name="watchInput",AccessibleName="Inputs to capture",CheckOnClick=true,IntegralHeight=false,HorizontalScrollbar=true};
        readonly CheckBox video=Check("watchVideo","Camera",false),audio=Check("watchAudio","Microphone",false),
            prune=Check("watchPrune","Keep newest",false);
        readonly NumericUpDown keep=Number("watchKeep",1,512,50);
        readonly Label ruleLabel=Line("watchRuleSummary");
        FlightRule? advanced;
        WeakReference<IMediaSource>? selectedMedia;
        bool SamePreview=>selectedMedia!=null&&selectedMedia.TryGetTarget(out var source)&&ReferenceEquals(owner.MediaSource,source);
        bool loading,wasArmed;
        readonly ComboBox metric=ViewUi.Choice("watchMetric",243),
            sign=ViewUi.Choice("watchSign",86,"Below","Above");
        readonly CheckBox disconnect=Check("watchInterruptions","Input interrupted",true),
            quiet=Check("watchSilence","No messages",true),lost=Check("watchSource","Source disappears",true),
            threshold=Check("watchThreshold","Signal threshold",false),
            retry=Check("watchRetry","Reconnect on failure · 3 attempts after 2, 5 and 15 seconds",false);
        readonly NumericUpDown pre=Number("watchPre",1,300,30),post=Number("watchPost",1,300,15),
            cooldown=Number("watchCooldown",1,3600,60),timeout=Number("watchTimeout",1,3600,10),
            budget=Number("watchBudget",8,8192,256),limit=Number("watchLimit",-1000000,1000000,11.8m);
        readonly TextBox path=ViewUi.Entry("watchFolder","Choose a private local folder",380);
        readonly TextBox summary=new(){Name="watchSummary",ReadOnly=true,Multiline=true,Dock=DockStyle.Fill,BorderStyle=BorderStyle.None,
            ScrollBars=ScrollBars.Vertical,AccessibleName="Session summary"};
        readonly Button arm,stop,trigger,proposal;
        readonly TableLayoutPanel settings;
        string? note;
        LiveConnection[] SelectedInputs=>input.CheckedItems.Cast<Choice>().Select(c=>c.Input).ToArray();
        int P(int n)=>this.Px(n);
        static NumericUpDown Number(string name,int lo,int hi,decimal value)=>new()
        {Name=name,AccessibleName=name,Minimum=lo,Maximum=hi,Value=value,Width=72,Margin=new(0,3,10,3)};
        static CheckBox Check(string name,string text,bool yes)=>new()
        {Name=name,Text=text,Checked=yes,AutoSize=true,Margin=new(0,5,14,4)};
        internal IncidentMonitorWindow(MarineCentre owner)
        {
            this.owner=owner;style=owner.style;
            Name="incidentMonitor";Text="Incident monitor   ·   Marine diagnostics";
            Font=owner.Font;AutoScaleMode=AutoScaleMode.Dpi;BackColor=style.Background;ForeColor=style.Ink;
            StartPosition=FormStartPosition.CenterParent;
            var bounds=Screen.FromControl(owner).WorkingArea;
            ClientSize=new(Math.Min(P(952),bounds.Width-40),Math.Min(P(728),bounds.Height-90));
            MinimumSize=new(Math.Min(P(790),bounds.Width-35),Math.Min(P(565),bounds.Height-55));
            var body=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new(P(16)),ColumnCount=1,RowCount=5};
            body.ColumnStyles.Add(new(SizeType.Percent,100));
            body.RowStyles.Add(new(SizeType.Absolute,P(38)));body.RowStyles.Add(new(SizeType.Percent,80));
            body.RowStyles.Add(new(SizeType.Percent,20));body.RowStyles.Add(new(SizeType.Absolute,P(40)));body.RowStyles.Add(new(SizeType.AutoSize));
            header.Font=new Font(Font.FontFamily,12,FontStyle.Bold);
            body.Controls.Add(header,0,0);
            var scroll=new Panel{AutoScroll=true,Dock=DockStyle.Fill,Margin=Padding.Empty};
            settings=new TableLayoutPanel{Dock=DockStyle.Top,AutoSize=true,ColumnCount=2,Margin=Padding.Empty};
            settings.ColumnStyles.Add(new(SizeType.Absolute,P(151)));settings.ColumnStyles.Add(new(SizeType.Percent,100));
            scroll.Controls.Add(settings);body.Controls.Add(scroll,0,1);
            void Row(string caption,params Control[] choices)
            {
                int row=settings.RowCount++;
                settings.RowStyles.Add(new(SizeType.AutoSize));
                var label=ViewUi.Caption(caption);label.ForeColor=style.Muted;
                var bar=ViewUi.Tools("watchRow"+row);
                bar.Controls.AddRange(choices);
                foreach(var c in choices)
                {
                    c.ForeColor=style.Ink;
                    if(c is ComboBox or NumericUpDown or TextBox)c.BackColor=style.Surface;
                    if(c is NumericUpDown)c.Width=P(c==limit?106:73);
                    if(c is Button b)style.StyleButton(b);
                }
                bar.Padding=new(0,0,0,P(6));
                settings.Controls.Add(label,0,row);settings.Controls.Add(bar,1,row);
            }
            path.Width=P(361);input.Width=P(342);metric.Width=P(218);sign.Width=P(76);
            limit.DecimalPlaces=3;limit.Increment=.1m;
            input.Height=P(62);input.BackColor=style.Surface;
            Row("Live inputs",input,ViewUi.Button("watchAll","Select all",()=>{
                loading=true;
                for(int n=0;n<input.Items.Count;n++)input.SetItemChecked(n,true);
                loading=false;FindMetrics();RefreshState();
            }),ViewUi.Button("watchRefresh","Refresh",FindInputs));
            Row("Save events to",path,ViewUi.Button("watchBrowse","Choose folder…",Browse));
            Row("Capture when",disconnect,quiet,lost);
            Row("Quiet time",timeout,ViewUi.Caption("seconds without input or a previously seen source"));
            Row("Signal",threshold,metric,sign,limit);
            ruleLabel.Size=new(P(420),P(30));ruleLabel.Dock=DockStyle.None;ruleLabel.AutoEllipsis=true;
            ruleLabel.Text="No advanced rule";
            proposal=ViewUi.Button("watchProposal","Review AI proposal…",()=>Edit(owner.shared?.ProposedRule));
            Row("Advanced trigger",ViewUi.Button("watchRules","Edit rule…",EditRule),proposal,ruleLabel);
            Row("Event window",pre,ViewUi.Caption("s before"),post,ViewUi.Caption("s after"),cooldown,ViewUi.Caption("s cooldown"));
            Row("Session budget",budget,ViewUi.Caption("MiB maximum   ·   Leave 512 MiB free"));
            keep.Enabled=false;prune.CheckedChanged+=(_,_)=>keep.Enabled=prune.Checked;
            Row("Retention",prune,keep,ViewUi.Caption("events and delete older captures from this session only"));
            Row("Include media",video,audio,ViewUi.Caption("Active preview required   ·   Only samples after arming"));
            Row("Receive only",retry);
            input.ItemCheck+=(_,_)=>{if(!loading&&IsHandleCreated)BeginInvoke(new Action(()=>{if(!IsDisposed){FindMetrics();RefreshState();}}));};
            metric.SelectedIndexChanged+=(_,_)=>{
                if(metric.SelectedItem is not Metric m)return;
                sign.SelectedIndex=m.Name is "engine.coolantTemp" or "battery.temperature"?1:0;
                limit.Value=m.Name switch {"engine.coolantTemp"=>95m,"battery.temperature"=>45m,"battery.voltage"=>11.8m,_=>0m};
            };
            threshold.CheckedChanged+=(_,_)=>SetRules();
            quiet.CheckedChanged+=(_,_)=>SetRules();lost.CheckedChanged+=(_,_)=>SetRules();
            summary.BackColor=style.Surface;summary.ForeColor=style.Ink;
            var panel=new Panel{Dock=DockStyle.Fill,BackColor=style.Surface,Padding=new(P(10)),Margin=Padding.Empty};
            panel.Controls.Add(summary);
            body.Controls.Add(panel,0,2);body.Controls.Add(notice,0,3);
            var buttons=ViewUi.Tools("watchActions");
            arm=ViewUi.Button("watchArm","Arm monitor",Arm);
            stop=ViewUi.Button("watchStop","Stop monitor",Disarm);
            trigger=ViewUi.Button("watchTrigger","Capture now",()=>{
                if(owner.incident is {Armed:true} current)
                    note=current.Trigger(DateTime.UtcNow)?"Collecting the event window.":"Event suppressed. Check cooldown and storage.";
                RefreshState();
            });
            buttons.Controls.AddRange([arm,stop,trigger,ViewUi.Button("watchReview","Review or recover…",()=>owner.ReviewFlights(owner.incident?.Folder)),ViewUi.Button("watchClose","Close",Close)]);
            ViewUi.StyleTools(buttons,style);style.StyleButton(arm,true);stop.ForeColor=stop.FlatAppearance.BorderColor=style.Error;
            body.Controls.Add(buttons,0,4);Controls.Add(body);
            Shown+=(_,_)=>{FindInputs();RefreshState();pulse.Start();};
            pulse.Tick+=(_,_)=>RefreshState();
            FormClosing+=(_,_)=>{pulse.Stop();_=owner.StopIncidentMonitorAsync();};
            RefreshState();
        }

        internal void EditRule()=>Edit(advanced);
        void Edit(FlightRule? candidate)
        {
            if(owner.busy||owner.closing||owner.incident?.Armed==true)return;
            using var editor=new FlightRuleEditor(candidate,owner.run.Signals,owner.run.Traffic.Reverse().Select(w=>w.Packet).ToArray());
            if(editor.ShowDialog(this)!=DialogResult.OK)return;
            SetAdvanced(editor.Rule);
        }
        internal void SetAdvanced(FlightRule? rule)
        {
            advanced=rule;
            ruleLabel.Text=rule?.Summary??"No advanced rule";
        }
        void SetRules()
        {
            metric.Enabled=sign.Enabled=limit.Enabled=threshold.Checked;
            timeout.Enabled=quiet.Checked||lost.Checked;
        }
        void FindInputs()
        {
            if(owner.busy||owner.closing||owner.incident?.Armed==true)return;
            var current=SelectedInputs;
            loading=true;
            input.Items.Clear();
            foreach(var c in owner.Connections.Where(x=>x.Open&&!x.Finished))input.Items.Add(new Choice(c),current.Contains(c));
            if(current.Length==0&&input.Items.Count>0)input.SetItemChecked(0,true);
            loading=false;
            FindMetrics();RefreshState();
        }
        void FindMetrics()
        {
            var selected=SelectedInputs;
            retry.Checked=false;retry.Enabled=selected.Length>0&&selected.All(i=>IncidentMonitor.CanRetry(i.Options));
            var previous=metric.SelectedItem;var previousLimit=limit.Value;var previousSign=sign.SelectedIndex;
            metric.Items.Clear();
            var examples=new Metric[]{new("battery.voltage","V"),new("engine.coolantTemp","°C"),new("battery.temperature","°C")};
            metric.Items.AddRange(examples);
            if(!owner.busy&&selected.Length>0)
                metric.Items.AddRange(owner.run.Signals.Where(v=>selected.Any(i=>v.Network==i.Options.Network)&&v.Value.HasValue&&!v.Tentative)
                    .Select(v=>new Metric(v.Metric,v.Unit)).Except(examples).OrderBy(x=>x.Name).Take(512).ToArray());
            if(previous!=null&&metric.Items.Contains(previous)){metric.SelectedItem=previous;sign.SelectedIndex=previousSign;limit.Value=previousLimit;}
            else metric.SelectedIndex=0;
            SetRules();
        }
        void Browse()
        {
            using var picker=new FolderBrowserDialog{Description="Choose a private folder for event recordings and summary",UseDescriptionForTitle=true};
            if(picker.ShowDialog(this)==DialogResult.OK)path.Text=picker.SelectedPath;
        }
        void Arm()
        {
            try
            {
                var channels=SelectedInputs;
                if(channels.Length==0)throw new IOException("Choose at least one running input.");
                int mask=(video.Checked?1:0)|(audio.Checked?2:0);
                if(advanced?.NeedsVideo==true&&!video.Checked||advanced?.NeedsAudio==true&&!audio.Checked)
                    throw new IOException("This trigger needs media. Start preview and select the required track here.");
                if(path.TextLength==0)Browse();
                if(path.TextLength==0)return;
                var m=(Metric)metric.SelectedItem!;
                var rule=threshold.Checked?new IncidentRule(m.Name,m.Unit,sign.SelectedIndex==0,(double)limit.Value):null;
                var policy=new IncidentSettings((int)pre.Value,(int)post.Value,(int)cooldown.Value,(int)timeout.Value,
                    (int)budget.Value,disconnect.Checked,quiet.Checked,lost.Checked,retry.Checked,rule,Rule:advanced,MediaMask:mask,KeepEvents:prune.Checked?(int)keep.Value:0);
                if(mask!=0&&!SamePreview)throw new IOException("Media changed. Select the preview tracks again.");
                owner.ArmIncidentMonitor(channels,policy,path.Text.Trim());note=null;wasArmed=true;
            }
            catch(Exception e){note=e.GetBaseException().Message;}
            RefreshState();
        }
        async void Disarm()
        {
            note=null;
            await owner.StopIncidentMonitorAsync();
            if(!IsDisposed)RefreshState();
        }
        void RefreshState()
        {
            if(IsDisposed||owner.closing)return;
            var current=owner.incident;
            var s=current?.Snapshot();
            bool armed=s?.Armed==true,finishing=!owner.monitorClosing.IsCompleted;
            settings.Enabled=!armed&&!finishing&&!owner.busy;
            proposal.Visible=!armed&&owner.shared?.ProposedRule!=null;
            var selected=SelectedInputs;
            if(!armed&&wasArmed){video.Checked=audio.Checked=prune.Checked=false;wasArmed=false;}
            if(!armed)
            {
                if(!SamePreview)
                {
                    video.Checked=audio.Checked=false;
                    selectedMedia=owner.MediaSource is {} source?new(source):null;
                }
                video.Enabled=(owner.IncidentMediaMask&1)!=0;
                audio.Enabled=(owner.IncidentMediaMask&2)!=0;
                if(!video.Enabled)video.Checked=false;
                if(!audio.Enabled)audio.Checked=false;
            }
            arm.Visible=!armed;arm.Enabled=settings.Enabled&&selected.Length>0&&selected.All(c=>c.Open&&!c.Finished);
            stop.Visible=armed;trigger.Visible=armed;
            trigger.Enabled=armed&&s is {Collecting:false,Writing:false,StorageHalted:false};
            header.Text=finishing?"Saving session summary…":!armed?"Incident monitor   ·   Choose inputs and triggers":
                s!.StorageHalted?"Storage stopped   ·   Check folder or disk budget":s.Collecting?"Armed   ·   Collecting event":s.Writing?"Armed   ·   Saving event":$"Armed   ·   {s.Inputs} live input(s)   ·   {s.Captures} saved";
            header.ForeColor=s?.StorageHalted==true?style.Error:armed?style.Accent:style.Ink;
            string help=armed?"Closing this window stops monitoring and automatic retries. Your normal recording continues.":
                input.Items.Count==0?"Start a live input, then select Refresh. Threshold examples apply only to matching readings.":
                video.Checked||audio.Checked?"Private media will be recorded from arming. Earlier footage is excluded. Media buffer limit is 64 MiB.":
                "Events include private bus traffic. To include a camera or microphone, start preview and select its track.";
            notice.Text=armed?current?.Error??note??help:note??current?.SummaryError??current?.Error??help;
            notice.ForeColor=current?.Error!=null||current?.SummaryError!=null||note!=null?style.Error:style.Muted;
            string content="Any enabled trigger saves all checked inputs together. Use Capture now for a manual event.\r\n"+
                "Leave retention unchecked to keep all events. Recording stops at the session budget.";
            if(s!=null)
            {
                string last=s.LastTriggerUtc is {} utc?$"{s.LastTrigger} {utc:HH:mm:ss} UTC":"None";
                content=$"Started {s.StartedUtc:u}    ·    {s.Packets:N0} packets    ·    {s.Interruptions:N0} gaps    ·    {s.LostPackets:N0} dropped    ·    {s.Rejected:N0} rejected    ·    {s.ReconnectAttempts} retries\r\n"+
                    $"{s.Triggers:N0} triggers    ·    {s.Suppressed:N0} suppressed    ·    {s.Captures} saved    ·    {s.Expired} expired    ·    {s.Empty} empty    ·    {s.Partial} shortened    ·    {s.Bytes/1048576d:N2} MiB\r\n"+
                    $"{s.BufferedRows:N0} buffered    ·    {s.TrimmedRows:N0} trimmed for capacity    ·    Last trigger {last}\r\n"+
                    (s.TimeUncertain?"Timing uncertainty · inspect gaps and timestamps.\r\n":"")+current!.Folder+"\r\n"+string.Join("\r\n",current.Events.Reverse().Take(32).Select(e=>$"{e.TriggerUtc:u}   {e.Reason}   ·   {e.Result}   {e.File}"));
            }
            if(summary.Text!=content)summary.Text=content;
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing)pulse.Dispose();
            base.Dispose(disposing);
        }
    }
}
