using System;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    AgentBridge? bridge;
    readonly System.Collections.Generic.List<OutputClient> outputClients=[];
    OutputExchange? activeExchange;
    void RememberClient(OutputClient client)
    {
        if(outputClients.Contains(client))return;
        if(outputClients.Count==16)outputClients.RemoveAt(0);
        outputClients.Add(client);
    }
    AgentSession? shared;
    string grant="",lastAction="";
    long lastMediaRead;
    internal string? ShareAddress=>bridge?.Address;
    string AgentStatus()=>bridge==null?"":bridge.Running?$"AI · {grant} · {lastAction}":"AI link stopped";
    void StopSharing()
    {
        RevokeMedia();
        activeExchange?.Revoke("Sharing stopped");
        outputClients.Clear();
        bench.CanDelegate=false;
        shared?.Bench.Revoke();
        shared?.ClearHistoryJob();shared?.ResetProcedures();
        var old=bridge;
        bridge=null;shared=null;
        if(old!=null)Activity("Local MCP","Revoke","Sharing stopped");
        old?.Dispose();
    }
    void AgentSettings()
    {
        if(busy||closing)return;
        using var dialog=new AgentAccess(style,this);
        dialog.ShowDialog(this);
        Footer();
    }
    bool HasInput=>MediaMask!=0||primary||run.Inputs.Any(i=>i.Count>0)||benchWindow is {IsDisposed:false};
    internal void ShareRun(bool control,bool sensitive,bool camera=false,bool microphone=false,bool watchHealth=false)
    {
        if(!HasInput || busy || closing)throw new InvalidOperationException("Load a demo, recording or active session first.");
        StopSharing();
        var grantedWatch=watchHealth?background?.Current:null;
        var session=new AgentSession(new([],Private:sensitive),run,replay,control,Render){Bench=bench,
            SharedWatch=()=>grantedWatch!=null&&background?.Current==grantedWatch?grantedWatch.Snapshot():null,
            AuthorizedHistory=mode=="Replay · UTC"&&library.Entries.FirstOrDefault(e=>e.Key==openedRecord)?.Info.Path is string file
                &&file.EndsWith(".marine",StringComparison.OrdinalIgnoreCase)?[file]:[],
            OutputAudit=(row,edited)=>Activity("MCP output","Queued","Row "+row+(edited?" · changed payload":" · exact")),
            SharedMedia=SharedTracks,
            SharedMonitor=IncidentSummary,
            SharedEvents=()=>incident?.Events.ToArray()??[],
            SharedBaseline=()=>studyReference,
            SharedCheck=check=>RecordCheck(check.Test,check.Outcome,check.Evidence,check.Utc,check.Simulated),
            SharedRecording=()=>captureHealth,
            SharedConnections=()=>receivers.Select(c=>new SharedConnection(c.Options.Network,c.Options.Protocol,
                c.Health(DateTime.UtcNow,run.Diagnostics.Rules.StaleSeconds),c.Polling,c.Count,c.Rejected)).ToArray(),
            SharedAdapters=()=>receivers.Where(r=>r.Options.IsAdapter).Select(r=>
                new SharedCanInput(r.Options.Network,CanAdapters.Features(r.Options.Transport),
                    r.Options.Can?.Bus??new CanBus(250,true),r.Finished)).ToArray()};
        session.IsCurrent=()=>shared==session&&session.Run==run&&bridge!=null&&!closing;
        GrantMedia(camera,microphone);
        try {bridge=new((call,token)=>OnOwner(session,call,token));}
        catch{RevokeMedia();throw;}
        shared=session;
        grant=(control?"Control":"Read")+(sensitive?" · private":" · minimized");
        lastAction="Waiting";
        Activity("Local MCP","Share",grant+(grantMedia==null?"":" · "+(grantMedia.Live?"live ":"recorded ")+TrackNames((camera?1:0)|(microphone?2:0))));
        bench.CanDelegate=control;
        Footer();
    }

    [DllImport("user32.dll")]
    static extern bool IsWindowEnabled(IntPtr handle);

    Task<AgentReply> OnOwner(AgentSession session,AgentCall call,CancellationToken cancel)
    {
        var completion=new TaskCompletionSource<AgentReply>(TaskCreationOptions.RunContinuationsAsynchronously);
        BeginInvoke(new Action(async()=>
        {
            if(cancel.IsCancellationRequested||closing||shared!=session||bridge==null||session.Run!=run)
            {completion.TrySetResult(AgentReply.Unavailable());return;}
            if(call.Name=="marine_status"&&session.CanControl&&call.Client is {} peer&&
                AgentTools.Find("marine_status",true)!.Accept(call.Arguments))RememberClient(peer);
            if(call.Name is "bench_stop" or "marine_output_stop")
            {
                try {var reply=session.Execute(call,cancel);Activity("Local MCP",reply.Failed?"Denied":"Request",call.Name);completion.TrySetResult(reply);}
                catch(Exception){completion.TrySetResult(AgentReply.Unavailable());}
                return;
            }
            bool mediaTool=AgentSession.IsMediaTool(call.Name);
            bool exchangeTool=call.Name.StartsWith("marine_output_",StringComparison.Ordinal);
            bool ownerOfGrant=session.Exchange!=null&&session.Exchange.Client==call.Client;
            bool duringReview=call.Name=="marine_status"||exchangeTool||mediaTool||
                ownerOfGrant&&AgentTools.Find(call.Name,true) is {Changes:false}&&!call.Name.StartsWith("bench_",StringComparison.Ordinal);
            if(busy || rendering || (!Enabled || !IsWindowEnabled(Handle) || activeExchange!=null)&&!duringReview)
            {
                completion.TrySetResult(AgentReply.Error("busy","The operator is editing or replay is rebuilding. Retry marine_status."));
                return;
            }
            try
            {
                if(following&&!primary)
                {
                    var current=host();
                    if(last==null || current.Session!=last.Session || current.Generation!=last.Generation ||
                        current.Profile!=last.Profile || current.Utc<last.Utc)
                    {StopSharing();Footer();completion.TrySetResult(AgentReply.Unavailable());return;}
                }
                session.Playing=playing;
                session.PlaybackRate=playbackRates[playbackRate.SelectedIndex];
                session.Page=originalPages[page];
                session.Source=mode;
                var result=mediaTool?await session.ExecuteMediaAsync(call,cancel):
                    call.Name is "marine_test_evaluate" or "marine_test_log"?await session.CheckResponses(call,cancel,true):
                    AgentSession.IsProcedureTool(call.Name)?await session.Procedure(call,cancel,true):
                    AgentSession.IsStudyTool(call.Name)?await session.Investigate(call,cancel,true):
                    session.Execute(call,cancel,c=>Drive(session,c));
                if(cancel.IsCancellationRequested||closing||shared!=session||bridge==null||session.Run!=run)
                {completion.TrySetResult(AgentReply.Unavailable());return;}
                if(mediaTool)
                {
                    if(Environment.TickCount64-lastMediaRead<5000&&lastMediaRead!=0)
                    {completion.TrySetResult(result);return;}
                    lastMediaRead=Environment.TickCount64;
                }
                Activity("Local MCP",result.Failed?"Failed":"Request",call.Name);
                if(!result.Failed)
                {
                    lastAction=call.Name[(call.Name.IndexOf('_')+1)..]+" "+DateTime.Now.ToString("HH:mm:ss");
                    Footer();
                }
                completion.TrySetResult(result);
            }
            catch(Exception){completion.TrySetResult(AgentReply.Error("desktop_changed","The workspace changed. Check marine_status."));}
        }));
        return completion.Task;
    }

    AgentReply Drive(AgentSession session,AgentCall c)
    {
        if(c.Name=="marine_show")
        {
            string[] targets=["networks","signals","faults","gateways","energy","history","switching","traffic","","connections","topology","dashboard","equipment","activity","search"];
            int target=Array.IndexOf(targets,c.Get("page"));
            if(target<0 || target==8)return AgentSession.Missing();
            string? id=null;
            if(c.Get("signal") is string signal)
            {
                if(target!=1 || session.FindSignal(signal) is not {} v)return AgentSession.Missing();
                id=v.Id;
            }
            if(c.Get("equipment") is string equipment)
            {
                if(session.FindEquipment(equipment) is not {} v)return AgentSession.Missing();
                id=EquipmentKey(v);
            }
            if(c.Get("finding") is string finding && (id=session.FindingKey(finding))==null)return AgentSession.Missing();
            if(c.Get("translated") is string translated)
            {
                if(session.FindSignal(translated) is not {} v || !session.HasVisiblePair(v))return AgentSession.Missing();
                id=v.Id;
            }
            if(c.Get("network")!=null || c.Arguments.TryGetProperty("sequence",out _))
            {
                if(target!=7 || c.Get("network")==null || !c.Arguments.TryGetProperty("sequence",out _) || !session.Private)
                    return AgentSession.Denied();
                var item=session.FindPacket(c);
                if(item==null)return AgentSession.Gone();
                id=item.Packet.Network+"#"+item.Packet.Sequence;
            }
            AgentNavigate(target,id);
            return session.Result(new{page=targets[target],selected=id!=null});
        }
        if(replay==null)return AgentSession.BadTime();
        if(c.Name=="marine_playback")
        {
            bool playNow=c.Get("action")=="play";
            if(playNow && replay.AtEnd)return AgentReply.Error("at_end","Seek earlier before playing.");
            if(c.Get("speed") is string speed)
                playbackRate.SelectedIndex=Array.IndexOf(playbackRates,double.Parse(speed,System.Globalization.CultureInfo.InvariantCulture));
            if(playing!=playNow)TogglePlayback();
            return session.Result(new{playing,speed=playbackRates[playbackRate.SelectedIndex]});
        }
        double seconds=c.Number("seconds");
        if(!session.InRange(seconds))return AgentSession.BadTime();
        var token=bridge!.Lifetime;
        var copy=replay.Fork();
        var next=run.ForReplay();
        var targetUtc=AgentSession.AtSeconds(copy.Start,seconds);
        Execute(async()=>
        {
            Message("AI requested a replay seek…");
            await Task.Run(()=>copy.Advance(next,targetUtc,token:token),token);
            token.ThrowIfCancellationRequested();
            if(shared!=session || closing || !Enabled || !IsWindowEnabled(Handle))throw new OperationCanceledException();
            ForgetSnapshot();run=next;replay=copy;session.Rebind(run,copy);
            Message("AI paused replay at "+Stamp(targetUtc)+" UTC");
        });
        return session.Result(new{queued=true,seconds,next="Retry marine_status until ready and verify elapsedSeconds."});
    }

    internal sealed class AgentAccess : Form
    {
        readonly MarineCentre owner;
        readonly string executable;
        readonly CheckBox control=new(){Name="allowControl",AutoSize=true,Text="Allow control and virtual tests · physical output requires a separate grant"};
        readonly CheckBox sensitive=new(){Name="allowPrivate",AutoSize=true,Text="Include private data, positions and raw packets"};
        readonly CheckBox camera=new(){Name="allowCamera",AutoSize=true};
        readonly CheckBox microphone=new(){Name="allowMicrophone",AutoSize=true};
        readonly CheckBox health=new(){Name="allowWatchHealth",AutoSize=true,Text="Share watch health"};
        readonly TextBox config=new(){Name="agentConfig",ReadOnly=true,Multiline=true,WordWrap=true,Dock=DockStyle.Fill,
            ScrollBars=ScrollBars.Vertical,AccessibleName="MCP client configuration",BorderStyle=BorderStyle.FixedSingle};
        readonly Label state=new(){AutoSize=true,UseMnemonic=false,Name="agentState"};
        readonly Button toggle;
        readonly ComboBox format=new(){Name="agentFormat",DropDownStyle=ComboBoxStyle.DropDownList};
        int P(int n)=>this.Px(n);
        internal AgentAccess(ViewStyle style,MarineCentre owner,string? executable=null)
        {
            this.owner=owner;
            this.executable=executable??Environment.ProcessPath??Application.ExecutablePath;
            Name="agentAccess";Text="AI access  ·  Marine diagnostics";StartPosition=FormStartPosition.CenterParent;
            AutoScaleMode=AutoScaleMode.Dpi;Font=new Font("Segoe UI",9.5f);
            BackColor=style.Background;ForeColor=style.Ink;MinimizeBox=false;MaximizeBox=false;
            var bounds=Screen.FromControl(owner).WorkingArea;
            ClientSize=new(Math.Min(P(680),bounds.Width-40),Math.Min(P(600),bounds.Height-84));
            MinimumSize=new(P(520),Math.Min(P(460),bounds.Height-50));
            var body=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new(P(20)),ColumnCount=1,RowCount=9};
            body.ColumnStyles.Add(new(SizeType.Percent,100));
            for(int i=0;i<9;i++)body.RowStyles.Add(i==7?new(SizeType.Percent,100):new(SizeType.AutoSize));
            var title=new Label{Text="Share this run with an AI agent",AutoSize=true,Font=new Font(Font.FontFamily,15,FontStyle.Bold)};
            var note=new Label{AutoSize=true,ForeColor=style.Muted,Margin=new(P(3),P(8),0,P(10)),MaximumSize=new(P(620),0),
                Text="All clients with this key can read measurements, alarms, timestamps and any selected media. They may send these to a remote model. Share only with trusted clients. Review physical output separately in Tools → Active output."};
            var tracks=ViewUi.Tools("agentMedia");
            string scope=owner.feed!=null?"live":"recorded";
            camera.Text="Share "+scope+" camera";
            microphone.Text="Share "+scope+" microphone";
            camera.Checked=owner.SharedTracks()?.Video==true;
            microphone.Checked=owner.SharedTracks()?.Audio==true;
            health.Visible=owner.background?.Current!=null;
            health.Checked=owner.shared?.SharedWatch?.Invoke()!=null;
            camera.Visible=microphone.Visible=owner.MediaMask!=0;
            tracks.Controls.AddRange([camera,microphone,health]);tracks.Visible=owner.MediaMask!=0||owner.background?.Current!=null;
            var actions=ViewUi.Tools("agentConnect");
            toggle=ViewUi.Button("agentToggle","Start sharing",Toggle);
            style.StyleButton(toggle,true);actions.Controls.Add(toggle);
            state.ForeColor=style.Accent;state.Margin=new(P(3),P(7),0,P(7));
            format.Items.AddRange(["Codex · TOML","MCP client · JSON"]);format.SelectedIndex=0;
            format.Width=P(170);format.SelectedIndexChanged+=(_,_)=>RefreshConfig();
            actions.Controls.Add(format);
            var buttons=ViewUi.Tools("agentActions");
            var copy=ViewUi.Button("copyAgentConfig","Copy configuration",()=>
            {
                try {Clipboard.SetText(config.Text);state.Text="Copied. Reload the server in your MCP client.";}
                catch(Exception){state.Text="Copy unavailable. Select the text and press Ctrl+C.";config.Focus();config.SelectAll();}
            });
            var prompt=ViewUi.Button("copyAgentPrompt","Copy starter prompt",()=>
            {
                try
                {
                    Clipboard.SetText(AgentPrompt.Starter(owner.ShareAddress!=null).Text);
                    state.Text="Starter prompt copied. Paste it into your connected AI client.";
                }
                catch(Exception){state.Text="Copy unavailable. Start with marine_status and marine_triage.";}
            });
            var done=ViewUi.Button("agentDone","Close",()=>DialogResult=DialogResult.Cancel);
            buttons.Controls.AddRange([copy,prompt,done]);ViewUi.StyleTools(buttons,style);style.StyleButton(copy,true);
            config.BackColor=style.Surface;config.ForeColor=style.Ink;
            foreach(var item in new Control[]{title,note,control,sensitive,tracks,actions,state,config,buttons})body.Controls.Add(item);
            Controls.Add(body);CancelButton=done;
            body.SizeChanged+=(_,_)=>note.MaximumSize=state.MaximumSize=new(Math.Max(P(240),body.ClientSize.Width-P(55)),0);
            control.Checked=owner.shared?.CanControl==true;sensitive.Checked=owner.shared?.Private==true;
            RefreshConfig();
        }
        void Toggle()
        {
            try
            {
                if(owner.bridge!=null){owner.StopSharing();control.Checked=sensitive.Checked=camera.Checked=microphone.Checked=health.Checked=false;}
                else owner.ShareRun(control.Checked,sensitive.Checked,camera.Checked,microphone.Checked,health.Checked);
                owner.Footer();RefreshConfig();
            }
            catch(Exception){state.Text="Could not share. Check the selected sources and retry.";}
        }
        void RefreshConfig()
        {
            string? address=owner.ShareAddress;
            bool live=address!=null;
            toggle.Text=live?"Stop sharing":"Start sharing";
            toggle.Enabled=live||owner.HasInput;
            sensitive.Enabled=control.Enabled=!live && owner.HasInput;
            health.Enabled=!live&&owner.background?.Current!=null;
            camera.Enabled=!live&&(owner.MediaMask&1)!=0;
            microphone.Enabled=!live&&(owner.MediaMask&2)!=0;
            string command=executable;
            string[] args=live?["--mcp","--attach",address!]:["--mcp"];
            string name=live?"marine_desktop":"marine_offline";
            state.Text=live?"Temporary access · "+owner.grant+". Keep the key private. Copy the configuration, close this dialog and reload the client. Changing source ends access.":
                (owner.HasInput?"Start sharing to let an agent inspect this window. ":"Open a demo or recording to share a run. ")+
                "For a separate offline session, copy the configuration below.";
            config.Text=format.SelectedIndex==0?$"[mcp_servers.{name}]\r\ncommand = {JsonSerializer.Serialize(command)}\r\nargs = {JsonSerializer.Serialize(args)}":
                JsonSerializer.Serialize(new{mcpServers=new System.Collections.Generic.Dictionary<string,object>{{name,new{command,args}}}},
                    new JsonSerializerOptions{WriteIndented=true}).ReplaceLineEndings("\r\n");
        }
    }
}
