using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using static Nmea.Diagnostics.MarineEditor;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    void RefreshRules()
    {
        if(run.Now!=default)run.Diagnostics.Update(run.Now,run.Signals);
        Render();
    }
    void EditRules()
    {
        var r=run.Diagnostics.Rules;
        using var e=new MarineEditor(style,"Diagnostic rules","Tolerances apply to this workspace. They indicate possible anomalies. Leave the voltage band blank unless appropriate for every bank on this run.","Apply");
        var heading=e.Line("Heading difference · °",r.Heading.ToString());
        var temp=e.Line("Coolant difference · °C",r.Temperature.ToString());
        var depth=e.Line("Depth difference · m",r.Depth.ToString());
        var level=e.Line("Tank step · %",r.TankJump.ToString());
        var pos=e.Line("Position separation · m",r.PositionMetres.ToString());
        var cells=e.Line("Cell spread · mV",r.CellSpread.ToString());
        var stale=e.Line("Maximum age · s",r.StaleSeconds.ToString());
        var low=e.Line("Minimum bank V",r.BankMinimum?.ToString()??"");
        var high=e.Line("Maximum bank V",r.BankMaximum?.ToString()??"");
        if(e.Edit(this,()=>run.Diagnostics.Rules=new(Number(heading),Number(temp),Number(depth),Number(level),Number(pos),
            Number(cells),Number(stale),Optional(low),Optional(high))))
        {
            if(!following && run.Now!=default) run.Publish(run.Now);
            else {last=null;Poll();}
            Render();
        }
    }
    void Pair()
    {
        var selected=Selected?.Model as MarineValue;
        var choices=run.Signals.Where(v=>v.Value.HasValue && !v.Tentative && v.Validity==FieldValidity.Valid)
            .GroupBy(MarineDiagnostics.ComparisonKey).Where(g=>g.Key.Reference!="Unknown" && g.Count()>1)
            .SelectMany(g=>g).OrderBy(v=>v.Metric).ToArray();
        if(choices.Length==0){Message("Two compatible numeric readings are needed. Add another input or open a recording.",true);return;}
        if(selected!=null && !choices.Any(v=>v.Id==selected.Id))
        {
            Message("This signal has no compatible partner. Choose two verified readings with the same reference and units.",true);return;
        }
        using var e=new MarineEditor(style,"Compare signals","Select an original and equivalent translated signal. A capture clock offset does not establish physical transit time. Pearson r uses paired samples.","Link pair");
        string Display(MarineValue v)=>$"{v.Network} · {v.Source} · {v.Label} · {v.Display} · {v.Metric}";
        var src=e.Choose("Original",choices.Select(Display),Array.FindIndex(choices,v=>v.Id==selected?.Id));
        var dst=e.Choose("Translated",[]);
        var limit=e.Line("Absolute tolerance","1");
        var delay=e.Line("Maximum offset · s","2");
        MarineValue[] matches=[];
        void RefreshChoices()
        {
            var a=choices[src.SelectedIndex];
            matches=choices.Where(b=>MarineDiagnostics.Compatible(a,b))
                .OrderBy(v=>v.Network==a.Network).ToArray();
            dst.Items.Clear();dst.Items.AddRange(matches.Select(Display).Cast<object>().ToArray());
            if(matches.Length>0)dst.SelectedIndex=0;
        }
        src.SelectedIndexChanged+=(_,_)=>RefreshChoices();
        RefreshChoices();
        if(e.Edit(this,()=>{
            if(dst.SelectedIndex<0)throw new ArgumentException("Select a compatible source.");
            run.Diagnostics.Link(new(choices[src.SelectedIndex].Id,matches[dst.SelectedIndex].Id,Number(limit),Number(delay)));
        })) {RefreshRules();AgentNavigate(3,matches[dst.SelectedIndex].Id);}
    }
    void EnergySettings()
    {
        using var e=new MarineEditor(style,"Battery calculation","Settings apply across this run. For mixed capacities or current conventions leave capacity empty and use profile direction. Changing the calculation clears previous energy totals.","Apply");
        var capacity=e.Line("Capacity per bank · Ah",run.CapacityAh?.ToString()??"");
        var sign=e.Choose("Current direction",["Use profile when known","Positive charges","Positive discharges"],run.ChargeSign<0?2:run.ChargeSign);
        if(e.Edit(this,()=>{
            var ah=Optional(capacity);if(ah is <=0 or >1000000) throw new ArgumentException("Enter a positive capacity up to 1,000,000 Ah.");
            run.CapacityAh=ah;run.ChargeSign=sign.SelectedIndex==2?-1:sign.SelectedIndex;
        }))
        {
            run.Energy.Clear();
            if(replay!=null) MoveTo(seek.Value/(double)seek.Maximum);
            else {if(following){last=null;Poll();}else if(run.Now!=default)run.Publish(run.Now);Render();}
        }
    }
    void LabelCircuit()
    {
        if(Selected?.Model is not MarineValue v)return;
        using var e=new MarineEditor(style,"Circuit label",v.Network+" · "+v.Source+" · "+v.Label+"   /   Kept only in this run.","Apply");
        var name=e.Line("Circuit name",circuits.GetValueOrDefault(v.Id,""));
        if(!e.Edit(this,()=>{}))return;
        if(name.Text.Trim()=="") circuits.Remove(v.Id);else circuits[v.Id]=name.Text.Trim();
        Render();
    }

    bool dirty;
    void EditJob()
    {
        using var e=new MarineEditor(style,"Commissioning job","Job details and evidence are private. Save a job file to resume work later. Loading a new recording preserves the open job.","Apply");
        var vessel=e.Line("Vessel",job.Vessel);var technician=e.Line("Technician",job.Technician);
        var reference=e.Line("Job reference",job.Reference);var notes=e.Line("Service notes",job.Notes,true);
        if(e.Edit(this,()=>{
            var next=job with {Vessel=vessel.Text.Trim(),Technician=technician.Text,Reference=reference.Text,Notes=notes.Text};
            next.Validate();job=next;
        })){dirty=true;Render();Message("Unsaved commissioning changes");}
    }
    void EditCheck()
    {
        if(Selected?.Model is not ServiceCheck check)return;
        using var e=new MarineEditor(style,check.Name,"Manual field inspection only. Record the device, test method, independent reference, observed result and any follow-up. A demo cannot verify hardware.","Set outcome");
        var result=e.Choose("Outcome",ServiceJob.Outcomes,Array.IndexOf(ServiceJob.Outcomes,check.Status));
        var evidence=e.Line("Inspection evidence",check.Evidence,true);
        if(e.Edit(this,()=>{
            var revised=check with {Status=result.Text,Evidence=evidence.Text.Trim(),Inspected=result.SelectedIndex==0?null:DateTime.UtcNow};
            var next=job with {Checks=job.Checks.Select(c=>c.Name==check.Name?revised:c).ToArray()};
            next.Validate();job=next;
        })){dirty=true;Message("Unsaved inspection");Render();}
    }
    bool PreserveJob()
    {
        if(!dirty)return true;
        var choice=MessageBox.Show(this,"Save your commissioning changes?","Unsaved job",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question);
        if(choice==DialogResult.Yes)
        {
            try {SaveJob();return !dirty;}
            catch(Exception e){Message(e.Message,true);return false;}
        }
        return choice==DialogResult.No;
    }
    void LoadJob()
    {
        if(!PreserveJob())return;
        using var picker=new OpenFileDialog{Filter="Commissioning job|*.service.json;*.json"};
        if(picker.ShowDialog(this)!=DialogResult.OK)return;
        job=ServiceJob.Load(picker.FileName);dirty=false;Render();Message("Loaded "+picker.FileName);
    }
    void SaveJob()
    {
        using var picker=new SaveFileDialog {Filter="Private commissioning job|*.service.json",FileName="Inspection.service.json"};
        if(picker.ShowDialog(this)!=DialogResult.OK)return;
        if(!picker.FileName.EndsWith(".json",StringComparison.OrdinalIgnoreCase))throw new IOException("Choose a JSON job file.");
        job.Save(picker.FileName);dirty=false;Message("Saved "+picker.FileName);
    }
    void ExportReport()
    {
        using var review=new MarineEditor(style,"Service report","","Choose file…");
        var privacy=review.Choose("Report contents",["Redacted · suitable for review","Private · full details"]);
        review.Line("Vessel",job.Vessel).ReadOnly=true;
        review.Line("Source",mode).ReadOnly=true;
        review.Line("Inspection",job.Summary+" · "+job.Checks.Count(x=>x.Status=="Pending")+" pending").ReadOnly=true;
        void Describe()=>review.Explain(privacy.SelectedIndex==0?
            "Redacted reports omit identifiers, notes, raw data, positions and individual readings. Timing, rule settings, comparisons and meter totals remain. Check that the open job belongs to this run.":
            "Private reports include names, location, identifiers, service notes, inspection evidence and individual readings. Save only to a trusted location. Check that the open job belongs to this run.",
            privacy.SelectedIndex==0?"Choose file…":"Choose private file…",privacy.SelectedIndex==1);
        privacy.SelectedIndexChanged+=(_,_)=>Describe();
        Describe();
        if(!review.Edit(this,()=>{}))return;
        bool privateCopy=privacy.SelectedIndex==1;
        using var picker=new SaveFileDialog {Filter="HTML report|*.html",
            FileName="Marine-service-"+(privateCopy?"private-":"redacted-")+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".html"};
        if(picker.ShowDialog(this)!=DialogResult.OK)return;
        if(!picker.FileName.EndsWith(".html",StringComparison.OrdinalIgnoreCase))throw new IOException("Choose an HTML report file.");
        string html=ServiceReport.Render(job,run,mode,privateCopy);
        OutputFiles.Write(picker.FileName,w=>w.Write(html));
        Message("Saved printable report · "+picker.FileName);
    }
}
