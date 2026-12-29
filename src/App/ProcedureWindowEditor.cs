using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    internal sealed partial class EquipmentTestWindow
    {
        internal sealed partial class ProcedureWindow
        {
            void OpenPlan()
            {
                using var pick=new OpenFileDialog{Title="Open workshop procedure",Filter="Workshop procedure|*.json"};
                if(pick.ShowDialog(this)!=DialogResult.OK)return;
                var loaded=Procedures.Load(pick.FileName);
                useMedia.Checked=false;SetPlan(loaded);
                if(loaded.Replay!=null)Message("Choose the matching replay source. The procedure contains no recording or output target.");
            }
            void SavePlan()
            {
                using var pick=new SaveFileDialog{Title="Save a new procedure",FileName="Workshop.procedure.json",Filter="Workshop procedure|*.json"};
                if(pick.ShowDialog(this)!=DialogResult.OK)return;
                Procedures.Save(pick.FileName,plan);Message("Procedure saved. Select the recording and authorize media and output separately on each run.");
            }
            void EditJson()
            {
                using var form=new MarineEditor(style,"Advanced procedure editor",
                    "Edit the sequence, replay or expected checks. Applying valid JSON clears the rehearsal. It does not activate outputs.","Apply");
                var json=form.Line("Procedure JSON",Procedures.Serialize(plan),true);
                json.Height=P(293);json.MaxLength=Procedures.MaximumJson;json.WordWrap=false;json.ScrollBars=ScrollBars.Both;
                form.Edit(this,()=>SetPlan(Procedures.Parse(json.Text)));
            }
            static int Whole(TextBox b)=>int.TryParse(b.Text,out int n)?n:throw new ArgumentException("Enter a whole number for "+b.Name);
            void EditReplay()
            {
                var old=plan.Replay??new ProcedureReplay(source.SelectedIndex==1?"Bridge":main.run.Inputs.FirstOrDefault()?.Network??"",
                    0,Math.Max(30000,plan.Checks.Max(c=>c.EndMs)));
                using var form=new MarineEditor(style,"Replay settings",
                    "Use a selected recording as the stimulus and keep existing checks. Time starts at the file’s first packet. CAN filters combine with spaces, for example pgn=127508 !src=20. Leave optional fields blank for unchanged traffic.","Use replay");
                var network=form.Line("Network label",old.Network);
                var from=form.Line("Start (ms)",old.StartMs.ToString());
                var length=form.Line("Length (ms)",old.LengthMs.ToString());
                var speed=form.Line("Speed (0.1–5×)",old.Speed.ToString());
                var filter=form.Line("CAN filters",old.Filter);filter.MaxLength=256;
                var address=form.Line("New CAN address (0–253)",old.Address?.ToString()??"");
                var patches=form.Line("CAN edits · one per line\r\nSequence offset hex\r\nExample 388 1 9803",string.Join(Environment.NewLine,
                    (old.Patches??[]).Select(p=>$"{p.Sequence} {p.Offset} {p.Hex}")),true);
                form.Edit(this,()=>{
                    var edits=patches.Lines.Where(s=>!string.IsNullOrWhiteSpace(s)).Select(line=>{
                        var parts=line.Split(' ',StringSplitOptions.RemoveEmptyEntries);
                        if(parts.Length!=3||!long.TryParse(parts[0],out long seq)||!int.TryParse(parts[1],out int offset))
                            throw new ArgumentException("Enter a sequence, zero-based byte offset and hexadecimal bytes on each line.");
                        return new ProcedurePatch(seq,offset,parts[2]);
                    }).ToArray();
                    var replay=new ProcedureReplay(network.Text.Trim(),Whole(from),Whole(length),filter.Text.Trim(),
                        string.IsNullOrWhiteSpace(address.Text)?null:Whole(address),MarineEditor.Number(speed),edits.Length>0?edits:null);
                    SetPlan(plan with {Sequence=null,Replay=replay});
                });
            }
            void RemoveCheck()
            {
                int i=Selected;
                if(i<0||plan.Checks.Length<2)throw new ArgumentException("Keep at least one check.");
                SetPlan(plan with {Checks=plan.Checks.Where((_,n)=>n!=i).ToArray()},i);
            }
            void EditCheck(string? kind)
            {
                int selected=Selected;
                if(kind==null&&selected<0)return;
                int index=kind==null?selected:plan.Checks.Length;
                if(index>=Procedures.MaximumChecks)throw new ArgumentException("Use up to 64 checks per procedure.");
                var previous=plan.Checks[Math.Max(0,selected)];
                var item=kind==null?previous:new ProcedureCheck(kind,previous.StartMs,Math.Min(previous.EndMs,previous.StartMs+1000),
                    kind=="audio"?"alarm":"value",0,0);
                using var form=new MarineEditor(style,"Expected response",
                    item.Kind switch{
                        "signal"=>"Use a decoded metric and unit or a signal identifier. A blank network permits any single matching source.",
                        "visual"=>"Use a calibration saved in Inspect instrument panel. For a lamp, expect 1 for on or 0 for off with zero tolerance.",
                        _=>"Use a peak from 0.001 to 1. Optional frequency matches within 25 Hz. Include a quiet block before and after each audible warning."
                    }+" Enter the start and exclusive end in milliseconds from the procedure start.","Apply check");
                var start=form.Line("Start (ms)",item.StartMs.ToString());
                var end=form.Line("End (ms)",item.EndMs.ToString());
                Func<ProcedureCheck> edited;
                if(item.Kind=="signal")
                {
                    var metrics=main.run.Signals.OrderBy(s=>s.Network).ThenBy(s=>s.Metric).ToArray();
                    var select=form.Choose("Fill from bus",new[]{"Enter a signal below"}.Concat(metrics.Select(s=>$"{s.Network} · {s.Source} · {s.Metric} {s.Unit}")));
                    var metric=form.Line("Metric",item.Metric);metric.MaxLength=256;
                    var unit=form.Line("Unit",item.Unit);
                    var network=form.Line("Network (optional)",item.Network);
                    var signal=form.Line("Signal ID (optional)",item.Signal);signal.MaxLength=1024;
                    select.SelectedIndexChanged+=(_,_)=>{
                        if(select.SelectedIndex<=0)return;
                        var s=metrics[select.SelectedIndex-1];metric.Text=s.Metric;unit.Text=s.Unit;network.Text=s.Network;signal.Text=s.Id;
                    };
                    string[] rules=["value","alarm","clear","silence","manual"];
                    var rule=form.Choose("Check",rules,Array.IndexOf(rules,item.Rule));
                    var target=form.Line("Expected value",item.Expected.ToString());var margin=form.Line("Tolerance",item.Tolerance.ToString());
                    edited=()=>item with {Metric=metric.Text.Trim(),Unit=unit.Text.Trim(),Network=network.Text.Trim(),Signal=signal.Text.Trim(),
                        Rule=rules[rule.SelectedIndex],Expected=MarineEditor.Number(target),Tolerance=MarineEditor.Number(margin)};
                }
                else if(item.Kind=="visual")
                {
                    var options=InstrumentRegion.Example;
                    var area=form.Choose("Calibration",new[]{item.Region==null?"Choose a calibration":"Keep "+item.Region.Kind,"Open calibration file…"}
                        .Concat(options.Select(r=>"Example panel · "+r.Kind)),item.Region==null?1:0);
                    var target=form.Line("Expected value",item.Expected.ToString());var margin=form.Line("Tolerance",item.Tolerance.ToString());
                    edited=()=>{
                        var region=area.SelectedIndex==0?item.Region:area.SelectedIndex>1?options[area.SelectedIndex-2]:null;
                        if(area.SelectedIndex==1)
                        {
                            using var file=new OpenFileDialog{Title="Choose a saved panel calibration",Filter="Instrument calibration|*.json"};
                            if(file.ShowDialog(form)!=DialogResult.OK)throw new ArgumentException("Choose a calibration file or a panel preset.");
                            region=PanelMeasurement.ReadProfile(file.FileName);
                        }
                        return item with {Region=region,Expected=MarineEditor.Number(target),Tolerance=MarineEditor.Number(margin)};
                    };
                }
                else
                {
                    var rule=form.Choose("Check",["Hear sound","Expect silence"],item.Rule=="silence"?1:0);
                    var threshold=form.Line("Minimum peak",item.Threshold.ToString());
                    var tone=form.Line("Frequency (Hz, optional)",item.FrequencyHz?.ToString()??"");
                    edited=()=>item with {Rule=rule.SelectedIndex==0?"alarm":"silence",FrequencyHz=MarineEditor.Optional(tone),Threshold=MarineEditor.Number(threshold)};
                }
                var note=form.Line("Note",item.Note);
                form.Edit(this,()=>{
                    var change=edited() with {StartMs=Whole(start),EndMs=Whole(end),Note=note.Text.Trim()};
                    var all=plan.Checks.ToList();
                    if(index==all.Count)all.Add(change);else all[index]=change;
                    SetPlan(plan with {Checks=all.ToArray()},index);
                });
            }
        }
    }
}
