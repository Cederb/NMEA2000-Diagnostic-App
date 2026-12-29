using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Nmea.Diagnostics;

public sealed record ServiceCheck(string Name,string Status="Pending",string Evidence="",DateTime? Inspected=null);
public sealed record ServiceJob(string Vessel,string Technician="",string Reference="",string Notes="")
{
    public static readonly string[] Checklist=[
        "Physical installation and connector inspection","Backbone power and termination check",
        "Interface, driver, firmware and silent configuration","Device inventory and instance assignments",
        "Navigation, depth and heading reference comparison","Propulsion and gateway reference comparison",
        "Electrical readings and current direction","AIS and legacy input verification",
        "Switch indications against the physical panel","Recording, recovery and handover"];
    public static readonly string[] Outcomes=["Pending","Pass","Fail","Not applicable"];
    public ServiceCheck[] Checks {get;init;}=Checklist.Select(n=>new ServiceCheck(n)).ToArray();
    public string Summary=>Checks.Any(c=>c.Status=="Fail")?"Failed checks":
        Checks.Any(c=>c.Status=="Pending")?"Pending verification":Checks.Any(c=>c.Status=="Pass")?"Operator checks complete":"No applicable tests";
    public void Validate()
    {
        if(string.IsNullOrWhiteSpace(Vessel) || Vessel.Length>160 || Technician==null || Technician.Length>160 ||
            Reference==null || Reference.Length>160 || Notes==null || Notes.Length>16384 || Checks==null ||
            Checks.Length!=Checklist.Length || Checks.Where((c,i)=>c==null || c.Name!=Checklist[i] || !Outcomes.Contains(c.Status)
            || c.Evidence==null || c.Evidence.Length>4096 || c.Status!="Pending" &&
            (string.IsNullOrWhiteSpace(c.Evidence) || c.Inspected?.Kind!=DateTimeKind.Utc)).Any())
            throw new InvalidDataException("A valid vessel, checklist and dated evidence for every completed check are required.");
    }
    public void Save(string path)
    {
        Validate();
        OutputFiles.Write(path,w=>w.Write(JsonSerializer.Serialize(this,new JsonSerializerOptions{WriteIndented=true})));
    }
    public static ServiceJob Load(string path)
    {
        if(new FileInfo(path).Length>1024*1024) throw new InvalidDataException("Job file too large.");
        var job=JsonSerializer.Deserialize<ServiceJob>(File.ReadAllText(path))??throw new InvalidDataException("No service job.");
        job.Validate();return job;
    }
}

public static class ServiceReport
{
    static string H(string? text)=>WebUtility.HtmlEncode(text??"");
    public static string Render(ServiceJob job,MarineRun run,string mode,bool privateCopy=false)
    {
        job.Validate();
        var html=new StringBuilder("""
        <!doctype html><html lang="en"><meta charset="utf-8"><title>Marine service report</title>
        <style>body{margin:4% auto;max-width:1080px;padding:0 3%;font:15px/1.48 'Segoe UI',sans-serif;color:#142f44}
        h1{border-top:6px solid #087c7e;padding-top:20px}h2{font-size:19px;color:#086c70;break-after:avoid}
        p{white-space:pre-wrap;overflow-wrap:anywhere}table{border-collapse:collapse;width:100%;font-size:13px}
        th,td{border-bottom:1px solid #dbe5ed;padding:7px;text-align:left;overflow-wrap:anywhere}tr{break-inside:avoid}
        th{background:#e5f4f3}small{color:#405b72}@media print{body{margin:0}table{font-size:10px}}</style>
        <body><small>MARINE DIAGNOSTICS &nbsp; / &nbsp; PREVIEW 42</small><h1>Commissioning and service</h1>
        """);
        void Row(params string[] cells)=>html.Append("<tr>"+string.Concat(cells.Select(s=>"<td>"+H(s)+"</td>"))+"</tr>");
        void Table(string title,params string[] columns)=>html.Append("<h2>"+H(title)+"</h2><table><thead><tr>"+
            string.Concat(columns.Select(c=>"<th>"+H(c)+"</th>"))+"</tr></thead><tbody>");
        void End()=>html.Append("</tbody></table>");
        html.Append($"<p>{DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC · {H(mode)} · {H(job.Summary)}</p>");
        if(privateCopy) html.Append($"<h2>{H(job.Vessel)}</h2><p>{H(job.Technician)} · {H(job.Reference)}\n{H(job.Notes)}</p>");
        else html.Append("<p>Redacted copy. Identifiers, notes, raw data and positions omitted.</p>");
        html.Append("<p>Operator checks are separate from automatic observations. Demo and replay results do not validate onboard hardware.</p>");
        Table("Operator checks","Item","Result","Checked UTC","Notes and reference");
        foreach(var c in job.Checks) Row(c.Name,c.Status,c.Inspected?.ToString("u")??"—",privateCopy?c.Evidence:"—");
        End();
        Table("Capture evidence","Input","Protocol","Packets","Rejected","Last UTC");
        int lane=0;
        foreach(var i in run.Inputs) Row(privateCopy?i.Network:$"Input {++lane}",i.Protocol,i.Count.ToString(),
            i.Rejected.ToString(),i.Last.ToString("u"));
        End();
        if(run.Start!=default) html.Append($"<p>Observation window {run.Start:u} – {run.Now:u}</p>");
        var rules=run.Diagnostics.Rules;
        html.Append($"<p>Rule settings · maximum age {rules.StaleSeconds} s · heading {rules.Heading}° · coolant {rules.Temperature} °C · "+
            $"depth {rules.Depth} m · tank step {rules.TankJump}% · position {rules.PositionMetres} m · cell spread {rules.CellSpread} mV</p>");
        if(rules.BankMinimum.HasValue || rules.BankMaximum.HasValue)
            html.Append($"<p>Bank voltage · minimum {rules.BankMinimum?.ToString()??"unset"} V · maximum {rules.BankMaximum?.ToString()??"unset"} V</p>");
        Table("Automatic findings","First UTC","Severity","Check","State","Confidence","Duration","Evidence and next check");
        foreach(var f in run.Diagnostics.History)
            Row(f.Started.ToString("u"),f.Severity.ToString(),f.Check,f.State,f.Confidence,$"{f.Duration.TotalSeconds:0.0} s",
                privateCopy?string.Join(" · ",f.Evidence.Select(e=>$"{e.Network} {e.Source} {e.Label} {e.Display} #{e.Sequence}"))+
                    " · "+f.Cause+" · "+f.Action:"—");
        foreach(var issue in run.Findings)
            Row(issue.Finding.FirstUtc.ToString("u"),issue.Finding.Severity.ToString(),issue.Finding.Code,issue.Finding.State.ToString(),"Network",
                (issue.Finding.LastUtc-issue.Finding.FirstUtc).ToString(),privateCopy?issue.Finding.Reason+" · "+issue.Finding.NextCheck:"—");
        End();
        Table("Gateway checks","Comparison","Status","Difference","Tolerance","Capture offset","Maximum offset","Pairs","Pearson r");
        var index=run.Signals.GroupBy(v=>v.Id).ToDictionary(g=>g.Key,g=>g.Last());
        int k=0;
        foreach(var pair in run.Diagnostics.Links)
        {
            var c=run.Diagnostics.Compare(pair,index);
            var a=index.GetValueOrDefault(pair.Original);var b=index.GetValueOrDefault(pair.Translated);
            static string Endpoint(MarineValue? value,string id)=>value==null?id:$"{value.Network} · {value.Source} · {value.Label}";
            string unit=a?.Unit??b?.Unit??"";
            Row(privateCopy?Endpoint(a,pair.Original)+" → "+Endpoint(b,pair.Translated):$"Pair {++k}",c.State,
                c.Difference is double d?$"{d:G5} {unit}":"—",$"±{pair.Tolerance} {unit}",
                c.SkewSeconds is double s?$"{s:0.###} s":"—",$"{pair.MaxSkewSeconds} s",c.Pairs.ToString(),c.Correlation?.ToString("0.###")??"—");
        }
        End();
        Table("Energy observations","Role","Source","Power W","Positive Wh","Negative Wh");
        foreach(var e in run.Flows) Row(e.Role,privateCopy?e.Source:"—",e.Watts?.ToString("0.##")??"—",$"{e.InWh:0.###}",$"{e.OutWh:0.###}");
        End();
        Table("Signal coverage","System","Signals","Stale","Unverified","Alert");
        foreach(var g in run.Signals.GroupBy(v=>v.System)) Row(g.Key.ToString(),g.Count().ToString(),g.Count(v=>v.Stale).ToString(),
            g.Count(v=>v.Tentative).ToString(),g.Count(v=>v.Alarm && !v.Stale).ToString());
        End();
        if(privateCopy)
        {
            Table("Current evidence","Source","Signal","Reading","State","Frame or message");
            foreach(var v in run.Signals)
                Row(v.Network+" · "+v.Source,v.Label,v.Display,(v.Stale?"Stale":v.Validity.ToString())+(v.Tentative?" · unverified":""),v.Sequence.ToString());
            End();
        }
        return html.Append("<p>Capture history and energy totals are sampled and bounded. Verify clock alignment, units and site thresholds before interpreting differences.</p></body></html>").ToString();
    }
}
