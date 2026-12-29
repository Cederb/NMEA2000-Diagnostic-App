using System;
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
        internal sealed partial class ProcedureWindow
        {
            async Task Execute(string message,Func<CancellationToken,Task> job)
            {
                if(active!=null||main.closing||main.busy)return;
                using var lifetime=active=CancellationTokenSource.CreateLinkedTokenSource(main.lifetime.Token);
                Buttons();Message(message);
                try{await job(lifetime.Token);}
                catch(OperationCanceledException){if(!IsDisposed)Message("Cancelled. No changes were made to the service report.");}
                catch(Exception e){if(!IsDisposed)Message(e.Message,true);}
                finally
                {
                    active=null;
                    if(!IsDisposed)Buttons();
                }
            }
            void ChooseSource()
            {
                using var pick=new OpenFileDialog{Title="Choose replay stimulus",Filter="Marine recording|*.marine"};
                if(pick.ShowDialog(this)!=DialogResult.OK)return;
                var path=pick.FileName;
                Work=Execute("Checking stimulus recording…",async token=>{
                    var loaded=await Task.Run(()=>FleetReplay.Open([path],false,token),token);
                    token.ThrowIfCancellationRequested();
                    external=loaded;
                    if(source.Items.Count>2)source.Items.RemoveAt(2);
                    source.SelectedIndex=source.Items.Add(Path.GetFileName(path));
                    tips.SetToolTip(source,path);
                    Message("Select Replay settings to choose the network and time window. Response checks still use the workspace.");
                });
            }
            async Task Prepare(CancellationToken token)
            {
                var selected=plan;
                bool generated=source.SelectedIndex==1;
                var input=selected.Replay==null||generated?null:(source.SelectedIndex==2?external:main.replay)?.Fork()
                    ??throw new ArgumentException("Choose a stimulus recording or the generated incident.");
                var result=await Task.Run(()=>{
                    var trace=Procedures.Prepare(selected,selected.Replay==null?null:generated?VesselFaultExample.Build(true):input!.Rows(),token);
                    var report=Procedures.Simulate(trace,token);
                    return (trace,report);
                },token);
                token.ThrowIfCancellationRequested();
                Trace=result.trace;Report=result.report;scope="Rehearsal only";
                Message("No output was opened. Media and independent responses require a separate observation. Review output opens the local controls for this exact rehearsal.");
            }
            async Task Observe(CancellationToken token)
            {
                var trace=Trace??throw new InvalidOperationException("Rehearse the current plan first.");
                var input=main.replay?.Fork();
                var start=input==null?DateTime.UtcNow:main.run.Now;
                var end=start.AddMilliseconds(trace.DurationMs);
                bool tracks=useMedia.Checked&&plan.Checks.Any(c=>c.Kind!="signal");
                var authorized=tracks?main.MediaSource:null;
                var buffer=input==null&&authorized!=null?new ProcedureMediaBuffer(authorized,start,trace.Plan.Checks):null;
                bool Allowed()=>authorized!=null&&ReferenceEquals(authorized,main.MediaSource)&&!main.closing;
                void Collect()
                {
                    if(buffer==null)return;
                    if(!Allowed())throw new UnauthorizedAccessException("Media access ended. Restart the observation.");
                    buffer.Collect();
                }
                var live=input==null?await editor.Listen(start,end,null,token,Collect,t=>Message(t)):null;
                var media=(IMediaSource?)buffer??authorized;
                var result=await Task.Run(()=>Procedures.Observe(trace,input?.Rows()??live!,start,input?.End??end,token,
                    media==null?null:(c,from,through)=>ProcedureMedia.Evaluate(media,c,from,through,token,Allowed)),token);
                token.ThrowIfCancellationRequested();
                if(authorized!=null&&!Allowed())throw new UnauthorizedAccessException("Media access ended. Restart the observation.");
                bool generated=trace.Plan.Replay!=null&&source.SelectedIndex==1;
                bool simulation=generated||main.mode.StartsWith("Simulation")||main.mode.Contains("Virtual bench")||
                    main.run.Inputs.Any(i=>i.Network.StartsWith("Virtual ",StringComparison.Ordinal)||i.Network==BenchTrace.Bridge);
                Report=result with {Simulated=simulation};
                scope=generated?(input==null?"Generated stimulus · live observation":"Generated stimulus · recorded observation"):
                    simulation?"Simulated observation":input==null?"Live observation":"Recorded observation";
                Message($"Observed from {start:yyyy-MM-dd HH:mm:ss.fff} UTC. Delays start at each check window. A response alone cannot confirm delivery of the stimulus.");
            }
            internal Task Run(bool generate)=>Execute(generate?"Preparing the stimulus and decoding virtual traffic…":"Watching existing inputs only. No output is started.",async token=>{
                if(generate)Trace=null;
                Report=null;added=false;RefreshRows();
                if(generate)await Prepare(token);else await Observe(token);
                RefreshRows();
            });
            void Stage()
            {
                if(Trace==null||active!=null)return;
                main.StageProcedure(this,Trace);
                Buttons();
                Message("Output review closed. Use a separately recorded response or live observation to verify the equipment.");
            }
            void Export()
            {
                if(Report==null)return;
                using var pick=new SaveFileDialog{Title="Save a private result file",FileName="Workshop.results.json",Filter="Workshop results|*.json"};
                if(pick.ShowDialog(this)!=DialogResult.OK)return;
                Procedures.Export(pick.FileName,Report);
                Message("Saved private results with expected readings, measured values and UTC evidence.");
            }
            void Attach()
            {
                if(Report==null||added)return;
                for(int i=0;i<Report.Results.Length;i++)
                {
                    var r=Report.Results[i];var c=r.Check;var v=r.Verdict;
                    string check=$"{scope} · {plan.Title} · {i+1} · {NameOf(c)}";
                    string read=$"{c.StartMs}–{c.EndMs} ms · {Target(c)} · {Actual(c,v)} · {v.Reason} · {v.Samples:N0} samples";
                    if(v.Sequence!=null)read+=$" · #{v.Sequence}";
                    main.RecordCheck(check,v.Outcome,read,v.ObservedUtc??Report.Start.AddMilliseconds(c.StartMs),Report.Simulated);
                }
                added=true;Buttons();Message($"Added {Report.Results.Length} results to this service report.");
            }
        }
    }
}
