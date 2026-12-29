using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    internal sealed class ExchangeDialog : Form
    {
        readonly MarineCentre owner;
        readonly OutputPlan plan;
        readonly AgentSession session;
        readonly string destination;
        readonly ComboBox clients=ViewUi.Choice("mcpClients",270);
        readonly NumericUpDown minutes=Number("Minutes",1,30,5), count=Number("SendLimit",1,1000,30),
            interval=Number("Spacing",10,60000,250);
        readonly CheckBox changes=new(){Name="mcpChanges",AutoSize=true};
        readonly CheckBox agree=new(){Name="mcpConsent",AutoSize=true,
            Text="Allow repeated sends without another prompt on this isolated bench"};
        readonly Label header=ViewUi.Caption("Review MCP output access");
        readonly Label help=ViewUi.Caption("");
        readonly Label progress=ViewUi.Caption("");
        readonly ListBox activity=new(){Name="mcpLog",Dock=DockStyle.Fill,HorizontalScrollbar=true,IntegralHeight=false};
        readonly Button begin,revoke,done,disconnect;
        readonly Panel settings;
        readonly System.Windows.Forms.Timer timer=new(){Interval=100};
        OutputExchange? grant;
        Process? process;
        string? receipt,prior;
        int logged;
        long observed;
        bool closingAtEnd,finished;
        internal string Outcome {get;private set;}="MCP review closed · No output granted";
        static NumericUpDown Number(string name,int min,int max,int value)=>new()
        {Name="mcp"+name,AccessibleName=name,Minimum=min,Maximum=max,Value=value,Width=82,Margin=new(0,5,12,2)};
        int P(int n)=>this.Px(n);
        internal ExchangeDialog(MarineCentre owner,OutputPlan plan,string destination)
        {
            this.owner=owner;this.plan=plan;this.destination=destination;
            session=owner.shared??throw new InvalidOperationException("Enable desktop control first.");
            Name="exchangeDialog";Text="MCP output · Isolated bench";
            ShowInTaskbar=false;StartPosition=FormStartPosition.CenterParent;AutoScaleMode=AutoScaleMode.Dpi;
            Font=owner.Font;
            var style=owner.style;
            BackColor=style.Background;ForeColor=style.Ink;
            var area=Screen.FromControl(owner).WorkingArea;
            ClientSize=new(Math.Min(P(855),area.Width-45),Math.Min(P(610),area.Height-90));
            MinimumSize=new(Math.Min(P(755),area.Width-45),Math.Min(P(516),area.Height-70));
            Button B(string key,string label,Action action)
            {
                var b=ViewUi.Button("mcp"+key,label,()=>{try{action();}catch(Exception e){help.Text=e.Message;}});
                style.StyleButton(b);return b;
            }
            FlowLayoutPanel Row(params Control[] controls)
            {
                var row=ViewUi.Tools("");
                row.Controls.AddRange(controls);
                foreach(var c in controls)
                {
                    if(c is Label)c.ForeColor=style.Ink;
                    if(c is ComboBox or NumericUpDown){c.BackColor=style.Surface;c.ForeColor=style.Ink;}
                }
                return row;
            }
            var root=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new(P(15)),ColumnCount=1,RowCount=7};
            root.ColumnStyles.Add(new(SizeType.Percent,100));
            for(int i=0;i<7;i++)root.RowStyles.Add(i==5?new(SizeType.Percent,100):new(SizeType.AutoSize));
            header.Name="mcpHeading";header.Font=new Font(Font.FontFamily,12,FontStyle.Bold);
            header.ForeColor=style.Warn;
            revoke=B("Revoke","Stop MCP output",()=>Stop("Stopped locally"));
            revoke.ForeColor=revoke.FlatAppearance.BorderColor=style.Error;revoke.Visible=false;
            disconnect=B("Disconnect","Stop sharing",()=>{owner.StopSharing();Stop("Sharing stopped");});
            disconnect.Visible=false;
            var top=Row(header,revoke,disconnect,owner.ModalMediaStop("mcpStopMedia"));
            var target=ViewUi.Caption(OutputPlan.DescribeTarget(plan.Target)+" · "+plan.Target.Protocol+
                $" · {plan.Steps.Count} reviewed "+(plan.Steps.Count==1?"message":"messages"));
            target.UseMnemonic=false;target.ForeColor=style.Ink;target.Font=new Font(Font,FontStyle.Bold);
            help.ForeColor=style.Muted;help.Name="mcpHelp";help.UseMnemonic=false;
            progress.Name="mcpProgress";progress.ForeColor=style.Ink;progress.UseMnemonic=false;
            changes.Text=plan.Target.Protocol switch
            {
                "modbus"=>"Only the configured read requests may be sent",
                "nmea0183"=>"Allow different sentence values with the same talker and sentence type",
                _ when OutputRegistry.CanFrames(plan.Target)=>"Allow payload changes with the same CAN ID, frame format and length",
                _=>"Allow replacement frames of the same wire length · may include commands and other addresses"
            };
            changes.Enabled=plan.Target.Protocol!="modbus"&&plan.Steps.Any(s=>s.Packet.RemoteDlc==null);
            clients.AccessibleName="MCP client from marine_status";
            clients.SelectedIndexChanged+=(_,_)=>{agree.Checked=false;UpdateState();};
            settings=new Panel{AutoSize=true,Dock=DockStyle.Top,Margin=Padding.Empty};
            settings.Controls.AddRange([Row(changes),Row(ViewUi.Caption("Minutes"),minutes,ViewUi.Caption("Max sends"),count,
                ViewUi.Caption("Min gap (ms)"),interval),Row(ViewUi.Caption("MCP client"),clients)]);
            begin=B("Begin","Grant MCP output",Start);
            begin.ForeColor=style.Warn;begin.Enabled=false;
            done=B("Close","Close",Close);
            var actions=Row(agree,begin,done);
            activity.BackColor=style.Surface;activity.ForeColor=style.Ink;activity.AccessibleName="Local output and reply log";
            int index=0;
            foreach(Control c in new Control[]{top,target,help,settings,progress,activity,actions})root.Controls.Add(c,0,index++);
            Controls.Add(root);
            void SizeLabels()
            {
                int width=Math.Max(P(240),ClientSize.Width-P(55));
                foreach(var c in new Control[]{help,target,progress,agree,changes})c.MaximumSize=new(width,0);
            }
            Resize+=(_,_)=>SizeLabels();SizeLabels();
            foreach(var value in new[]{count,minutes,interval})value.ValueChanged+=(_,_)=>{agree.Checked=false;UpdateState();};
            agree.CheckedChanged+=(_,_)=>UpdateState();
            changes.CheckedChanged+=(_,_)=>{agree.Checked=false;UpdateState();};
            timer.Tick+=(_,_)=>UpdateState();
            FormClosing+=(_,e)=>{
                if(grant!=null&&!grant.Completion.IsCompleted){closingAtEnd=true;e.Cancel=true;Stop("Review window closed");}
            };
            for(int i=0;i<plan.Steps.Count;i++)
            {
                var p=plan.Steps[i].Packet;
                string message=OutputRegistry.CanFrames(plan.Target)?OutputPlan.Text(p):
                    plan.Target.Protocol=="nmea0183"?System.Text.Encoding.ASCII.GetString(p.Data).TrimEnd('\r','\n'):
                    Convert.ToHexString(StreamOutput.Encode(plan.Target,p));
                activity.Items.Add($"Row {i+1}     {message}");
            }
            UpdateState();timer.Start();
        }
        void Log(string text)
        {
            if(activity.Items.Count>=250)activity.Items.RemoveAt(0);
            activity.Items.Add($"{DateTime.Now:HH:mm:ss.fff}   {text}");
            activity.TopIndex=Math.Max(0,activity.Items.Count-1);
        }
        void Start()
        {
            if(grant!=null||!agree.Checked||clients.SelectedItem is not OutputClient client||
                owner.shared!=session||!session.CanControl||owner.bridge is not {Running:true} bridge||
                owner.activeExchange!=null||!owner.outputClients.Contains(client))
                throw new InvalidOperationException("Select a connected controlling client and confirm the grant.");
            owner.CheckOutput(plan.Target);
            var limits=new OutputLimits((int)minutes.Value*60,(int)count.Value,(int)interval.Value,changes.Checked);
            var peer=Process.GetProcessById(client.Pid);
            try
            {
                if(peer.HasExited)throw new InvalidOperationException("Client exited. Connect again.");
                var token=bridge.Lifetime;
                grant=new OutputExchange(new(plan,destination,true),client,limits,()=>!token.IsCancellationRequested&&bridge.Running&&!peer.HasExited);
                process=peer;
            }
            catch{peer.Dispose();throw;}
            owner.activeExchange=session.Exchange=grant;
            owner.Activity(plan.Target.Network,"MCP output granted",$"{client.Code} · {plan.Endpoint} · {limits.Count} sends · {limits.Seconds} s · {limits.MinimumMs} ms · changes {limits.AllowChanges}");
            agree.Visible=settings.Visible=begin.Visible=done.Visible=false;
            revoke.Visible=disconnect.Visible=true;revoke.Focus();
            help.Text=$"Client {client.Code} · {limits.Count} sends · {limits.MinimumMs} ms minimum · "+
                (limits.AllowChanges?"Value changes allowed":"Exact messages only")+". Stop cancels future sends. Queued bytes may still leave the device.";
            Log("Grant started · "+client.Code);
            UpdateState();
        }
        void Stop(string cause)
        {
            grant?.Revoke(cause);
            revoke.Enabled=false;
            header.Text="Stopping output…";
        }
        void UpdateState()
        {
            if(grant==null)
            {
                foreach(var c in owner.outputClients)
                    if(!clients.Items.Contains(c))clients.Items.Add(c);
                help.Text="Match the client code in marine_status. "+
                    "The client can choose any listed row in any order, ignoring the original schedule. "+
                    (session.Private?"The client can read raw messages and replies.":"Message IDs and lengths are shared. Raw bytes and private readings stay hidden.")+
                    " Granting opens the channel immediately. Messages may operate equipment.";
                progress.Text=clients.Items.Count==0?"Waiting for marine_status from a connected desktop client.":
                    $"Limit · {minutes.Value} min · {count.Value} messages · {interval.Value} ms minimum · "+
                    (changes.Checked?"Payload changes allowed":"Exact rows only");
                begin.Enabled=clients.SelectedItem!=null&&agree.Checked&&session==owner.shared;
                return;
            }
            if(finished)return;
            grant.Pulse();
            try{grant.Inbox.Pump();}
            catch(Exception){grant.Revoke("Reply decoding failed");}
            var state=grant.State;
            string title=grant.Active?"MCP OUTPUT · "+state.Replace('_',' ').ToUpperInvariant():"Stopping output…";
            if(prior!=title){header.Text=header.AccessibleName=title;prior=title;}
            progress.Text=$"{(int)Math.Ceiling(grant.RemainingMs/1000d)} s left · {grant.Submitted} submitted · {grant.Remaining} available · {grant.Inbox.Decoded} received";
            foreach(var entry in grant.LogSince(logged))
            {
                logged++;
                Log(entry);
            }
            if(grant.ReceiptFor() is {} r)
            {
                var value=$"Row {r.Row} · {r.State} · {r.RequestId}";
                if(value!=receipt){Log(value);receipt=value;}
            }
            if(grant.Inbox.Decoded>observed)
            {
                observed=grant.Inbox.Decoded;
                var latest=grant.Inbox.Observed.Traffic.FirstOrDefault();
                if(latest!=null)Log($"RX {observed} · {latest.Detail}");
            }
            if(!grant.Completion.IsCompleted)return;
            finished=true;
            Outcome=$"{grant.EndReason} · {grant.Submitted} submitted · Delivery unverified";
            owner.Activity(plan.Target.Network,"MCP output ended",Outcome);
            header.Text=header.AccessibleName=grant.EndReason?.StartsWith("Driver fault")==true?"MCP output fault":"MCP output stopped";
            help.Text=Outcome;
            revoke.Visible=disconnect.Visible=false;done.Visible=true;done.Focus();
            if(closingAtEnd)Close();
        }
        protected override bool ProcessCmdKey(ref System.Windows.Forms.Message msg,Keys key)
        {
            if(key!=Keys.Escape)return base.ProcessCmdKey(ref msg,key);
            if(grant!=null&&!finished)Stop("Stopped locally");else Close();
            return true;
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing&&!IsDisposed)
            {
                timer.Dispose();grant?.Revoke("Review closed");
                if(session.Exchange==grant)session.Exchange=null;
                if(owner.activeExchange==grant)owner.activeExchange=null;
                process?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
