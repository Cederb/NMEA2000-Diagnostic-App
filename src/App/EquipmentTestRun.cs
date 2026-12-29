using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    internal sealed partial class EquipmentTestWindow
    {
        sealed record Response(MarineValue Signal)
        {
            public override string ToString()=>$"{Signal.Network}  ·  {Signal.Source}  ·  {Signal.Label}  {Signal.Unit}  ·  {Signal.Metric}";
        }
        void RefreshResponses()
        {
            if(owner.busy||owner.closing)return;
            string? id=(response.SelectedItem as Response)?.Signal.Id;
            response.Items.Clear();response.Items.Add("Match each stimulus");
            response.SelectedIndex=0;
            foreach(var s in owner.run.Signals.OrderBy(v=>v.Network).ThenBy(v=>v.Source).ThenBy(v=>v.Label))
            {
                int i=response.Items.Add(new Response(s));
                if(s.Id==id)response.SelectedIndex=i;
            }
        }
        async Task<MarinePacket[]> Listen(DateTime start,DateTime through,MarineValue? selected,CancellationToken cancel,
            Action? collect=null,Action<string>? progress=null)
        {
            var feeds=owner.receivers.Where(r=>selected==null||r.Options.Network==selected.Network)
                .Select(r=>(Input:r,r.Generation,r.Lost)).ToArray();
            if(feeds.Length==0)throw new InvalidOperationException("Choose a connected response signal.");
            var last=new Dictionary<string,long>();
            foreach(var m in owner.run.Traffic)last.TryAdd(m.Packet.Network,m.Packet.Sequence);
            var packets=new List<MarinePacket>();
            while(true)
            {
                cancel.ThrowIfCancellationRequested();
                collect?.Invoke();
                if(owner.replay!=null||feeds.Any(f=>!f.Input.Open||f.Input.Finished||f.Input.Generation!=f.Generation||f.Input.Lost!=f.Lost))
                    throw new InvalidOperationException("A receiver changed or lost data. Restart the check once the input is steady.");
                foreach(var m in owner.run.Traffic.Reverse())
                {
                    var p=m.Packet;
                    if(selected!=null&&p.Network!=selected.Network)continue;
                    if(last.TryGetValue(p.Network,out var seq))
                    {
                        if(p.Sequence<=seq)continue;
                        if(p.Sequence!=seq+1)throw new InvalidOperationException("Live evidence skipped packets. Check a saved recording instead.");
                    }
                    last[p.Network]=p.Sequence;
                    if(p.Utc<start||p.Utc>=through)continue;
                    if(packets.Count>=EquipmentTest.Limit)throw new InvalidOperationException("Too many live packets. Choose one response signal or shorten the test.");
                    packets.Add(p);
                }
                if(owner.run.Now>=through.AddMilliseconds(200))break;
                if(DateTime.UtcNow>through.AddSeconds(3))throw new InvalidOperationException("The live receiver clock stopped advancing.");
                string text=$"Observing   ·   {Math.Max(0,(through-DateTime.UtcNow).TotalSeconds):0.0} s remaining   ·   {packets.Count:N0} packets";
                if(progress==null)summary.Text=text;else progress(text);
                await Task.Delay(150,cancel);
            }
            return packets.OrderBy(p=>p.Utc).ToArray();
        }
        async Task RunTest(bool generate)
        {
            if(active!=null||owner.closing)return;
            using var job=CancellationTokenSource.CreateLinkedTokenSource(owner.lifetime.Token);
            try
            {
                if(owner.busy)throw new InvalidOperationException("Wait for the current operation to finish.");
                var plan=Plan();
                if(!generate&&owner.playing)owner.TogglePlayback();
                var input=generate?null:owner.replay?.Fork();
                var selected=generate?null:(response.SelectedItem as Response)?.Signal;
                bool demo=owner.mode.StartsWith("Simulation")||owner.mode.Contains("Virtual bench")||
                    input!=null&&owner.run.Inputs.Any(i=>i.Network.StartsWith("Virtual ",StringComparison.Ordinal)
                        ||i.Network==BenchTrace.Bridge);
                ResetResults();active=job;Buttons();
                var cancel=job.Token;
                var isolated=owner.run.ForReplay();
                DateTime start=generate?BenchTrace.Epoch:input!=null?owner.run.Now:DateTime.UtcNow;
                DateTime through=start.AddSeconds(plan.Steps.Sum(x=>x.Seconds));
                simulated=generate||demo;
                scope=generate?"Simulation":demo?"Simulated replay":input!=null?"Recording":"Live input";
                summary.Text=scope+"   ·   Checking responses…";
                Tell(generate?"Decoding virtual frames. No output device is opened.":
                    input!=null?$"Reading packets from {start:HH:mm:ss.fff} UTC. The cursor stays in place.":
                    "Watching existing inputs only. Supply the stimulus independently. Recording and output controls are unchanged.");
                var rows=generate||input!=null?null:await Listen(start,through,selected,cancel);
                var result=await Task.Run(()=>{
                    var virtualTape=generate?EquipmentTest.Simulate(plan,cancel):Array.Empty<MarinePacket>();
                    var checks=EquipmentTest.Observe(plan,isolated,generate?virtualTape:input?.Rows()??rows!,
                        start,input?.End??through,selected,generate,cancel);
                    return (virtualTape,checks);
                },cancel);
                cancel.ThrowIfCancellationRequested();
                tape=result.virtualTape;evidence=result.checks;fromReplay=input!=null;
                Display();
            }
            catch(OperationCanceledException){if(!IsDisposed){ResetResults();Tell("Test cancelled. No results were added to the report.");}}
            catch(Exception e)
            {
                if(!IsDisposed){summary.Text="Check the sequence";Tell(e.GetBaseException().Message,true);}
            }
            finally{active=null;if(!IsDisposed)Buttons();}
        }
        void SelectResult()
        {
            if(updating||IsDisposed)return;
            Buttons();
            if(results.CurrentRow is not {Index:var i}||i<0||i>=evidence.Length)return;
            var row=evidence[i];
            Tell($"{row.Start:HH:mm:ss.fff} UTC   ·   {row.Evidence()}"+
                (row.Step.Note==""?"":"   ·   "+row.Step.Note),row.Verdict.Outcome=="Fail");
        }
        void Display(int selection=0)
        {
            updating=true;
            results.Rows.Clear();
            for(int i=0;i<evidence.Length;i++)
            {
                var e=evidence[i];var v=e.Verdict;
                int n=results.Rows.Add(i+1,e.Step.Stimulus,v.Outcome,
                    v.Observed.HasValue?(e.Unit=="flags"&&v.Observed is 1 or 0?v.Observed==1?"Active":"Clear":$"{v.Observed:G6} {e.Unit}"):"—",
                    v.ObservedUtc is DateTime t?(t-e.Start).TotalMilliseconds.ToString("N0"):"—",v.Reason);
                var row=results.Rows[n];row.Cells[5].ToolTipText=e.Evidence();
                row.Cells[2].Style.ForeColor=row.Cells[2].Style.SelectionForeColor=v.Outcome switch{
                    "Pass"=>style.Accent,"Fail"=>style.Error,_=>style.Warn};
            }
            int Count(string name)=>evidence.Count(r=>r.Verdict.Outcome==name);
            summary.Text=$"{scope}   ·   {Count("Pass")} passed   ·   {Count("Fail")} failed   ·   {Count("Inconclusive")} inconclusive   ·   {Count("Pending")} pending";
            results.CurrentCell=results[0,selection];updating=false;SelectResult();
        }
        void ViewOnTimeline()
        {
            if(!fromReplay||owner.replay is not {} replay||results.CurrentRow is not {Index:var i}||i<0||i>=evidence.Length)return;
            var row=evidence[i];
            var time=row.Verdict.ObservedUtc??row.Start;
            if(owner.busy||time<replay.Start||time>replay.End)
                throw new InvalidOperationException("The selected time is outside the available recording or the player is busy.");
            owner.SeekTo(time,()=>owner.BeginInvoke(new Action(()=>{
                if(!IsDisposed&&owner.replay==replay&&!owner.closing)owner.OpenTimeline();
            })));
        }
        void ConfirmReading()
        {
            if(results.CurrentRow is not {Index:var i}||i<0||i>=evidence.Length)return;
            var row=evidence[i];
            if(row.Step.Rule!="manual"||added)return;
            using var editor=new MarineEditor(style,"Visual observation",
                $"Step {i+1}   ·   {row.Step.Stimulus}   ·   {row.Start:HH:mm:ss.fff} UTC\n{row.Step.Note}\nUse only observations from the selected step and deadline.","Record observation");
            var outcome=editor.Choose("Observed",["Not verified","Matches expectation","Different from expectation"]);
            var note=editor.Line("What did you observe?");
            if(!editor.Edit(this,()=>{
                if(string.IsNullOrWhiteSpace(note.Text))throw new ArgumentException("Describe the observation or why it could not be verified.");
            }))return;
            evidence[i]=row with {Verdict=new(outcome.SelectedIndex switch{1=>"Pass",2=>"Fail",_=>"Inconclusive"},
                "Operator · "+note.Text.Trim(),null,null,null,0)};
            Display(i);
        }
        void AddToReport()
        {
            if(added||evidence.Length==0)return;
            for(int i=0;i<evidence.Length;i++)
            {
                var row=evidence[i];
                owner.RecordCheck($"{scope} · {i+1} · {row.Step.Stimulus}",row.Verdict.Outcome,
                    row.Evidence(),row.Verdict.ObservedUtc??row.Start,simulated);
            }
            added=true;Buttons();Tell($"Added {evidence.Length} results to this session's service report.");
        }
    }
}
