using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;

namespace Nmea.Diagnostics;

internal enum WorkshopSource { Workspace, Simulation, Replay }
internal sealed record WorkshopEquipment(string Network,string Source,string Model,string Firmware,string Identity);
internal sealed record WorkshopIssue(DateTime First,Severity Severity,string Name,string State,string Detail);
internal sealed record WorkshopTrace(string Label,string Unit,MarinePlot.Sample[] Points,double MaxGap)
{
    public override string ToString()=>Label;
}
internal sealed record WorkshopSnapshot(WorkshopSource Source,DateTime Created,DateTime Cursor,ServiceJob Job,
    FeedStatus[] Inputs,WorkshopEquipment[] Equipment,WorkshopIssue[] Issues,WorkshopCheck[] Checks,WorkshopTrace[] Traces,
    int Signals,int Stale,int Alerts,int Unverified,int IssueCount,bool EquipmentLimited);
internal sealed record WorkshopDraft(string Vessel,string Technician,string Reference,string Observations,string Recommendations,string Annotation)
{
    internal static WorkshopDraft From(ServiceJob job)=>new(job.Vessel,job.Technician,job.Reference,job.Notes,"","");
}
internal sealed record WorkshopFigure(byte[] Jpeg,int Width,int Height);
internal sealed record WorkshopBlock(string Label,string Detail="",WorkshopFigure? Figure=null,bool Heading=false);
internal sealed record WorkshopDocument(bool Private,DateTime Created,string Source,WorkshopBlock[] Blocks)
{
    internal string Scope=>Private?"Private":"Redacted";
}

// One bounded projection serves the editor, HTML and PDF. No renderer gets
// a raw data source or private draft when the operator chooses redaction.
internal static class WorkshopReport
{
    static string Clean(string? text,int max=512)
    {
        if(string.IsNullOrWhiteSpace(text))return "";
        string s=text.Trim();
        if(s.Length>max)s=s[..(char.IsHighSurrogate(s[max-1])?max-1:max)]+"…";
        return new string(s.Where(c=>!char.IsControl(c)||c is '\r' or '\n' or '\t').ToArray());
    }
    static string Outcome(string? text)=>text switch {
        "Pass" or "Fail" or "Pending" or "Inconclusive" or "Not applicable"=>text,_=>"Unclassified"};
    static string Protocol(string protocol)=>protocol switch {
        "nmea2000"=>"NMEA 2000","ydraw"=>"NMEA 2000 gateway","j1939"=>"J1939",
        "nmea0183"=>"NMEA 0183","vedirect"=>"VE.Direct","modbus"=>"Modbus","raw"=>"Raw CAN",_=>"Other protocol"};
    static string H(string? text)=>WebUtility.HtmlEncode(text??"");
    static string Stamp(DateTime utc)=>utc==default?"Time unavailable":utc.ToString("yyyy-MM-dd HH:mm:ss.fff 'UTC'",CultureInfo.InvariantCulture);
    static string Join(params string?[] values)=>string.Join("  ·  ",values.Where(v=>!string.IsNullOrWhiteSpace(v)));
    static string Origin(WorkshopCheck row)=>row.Simulated?"Simulated":"Observation";
    static string CheckName(int n)=>"Test "+n.ToString("00",CultureInfo.InvariantCulture);

    // Keep the existing commissioning report and append only generated
    // references, controlled outcomes and the simulation flag. No user text.
    internal static string AppendChecks(string serviceHtml,IEnumerable<WorkshopCheck> checks)
    {
        var rows=checks.TakeLast(256).ToArray();
        if(rows.Length==0)return serviceHtml;
        var body=new StringBuilder("<h2>Sequence results</h2><p>Simulations cannot verify installed equipment. Observations require independent review.</p>")
            .Append("<table><thead><tr><th>Test</th><th>Source</th><th>Outcome</th></tr></thead><tbody>");
        for(int i=0;i<rows.Length;i++)body.Append($"<tr><td>{CheckName(i+1)}</td><td>{Origin(rows[i])}</td><td>{Outcome(rows[i].Outcome)}</td></tr>");
        int end=serviceHtml.LastIndexOf("</body>",StringComparison.OrdinalIgnoreCase);
        return serviceHtml.Insert(end<0?serviceHtml.Length:end,body.Append("</tbody></table>").ToString());
    }

    internal static WorkshopSnapshot Capture(MarineRun run,ServiceJob job,WorkshopSource source,IEnumerable<WorkshopCheck> checks,
        Func<MarineValue,string>? displayName=null)
    {
        const int maxRows=128;
        var devices=new List<WorkshopEquipment>();
        foreach(var input in run.Inputs)
        {
            if(devices.Count>maxRows)break;
            var seen=new HashSet<int>();
            if(run.SnapshotFor(input.Network) is {} inventory)
            {
                foreach(var d in inventory.Devices)
                {
                    if(d.Address is int a)seen.Add(a);
                    devices.Add(new(input.Network,d.Address is int addr?"Address "+addr:"Unaddressed",
                        Join(d.Manufacturer,d.Model,d.Function),d.Firmware,Join(d.Serial,d.NameHex)));
                    if(devices.Count>maxRows)break;
                }
                foreach(var engine in inventory.Can?.Engines??[])
                {
                    if(devices.Count>maxRows)break;
                    seen.Add(engine.Address);
                    devices.Add(new(input.Network,"Address "+engine.Address,Join(engine.Make,engine.Model,engine.Manufacturer),
                        engine.Software??"",Join(engine.Serial,engine.NameHex)));
                }
            }
            foreach(var v in run.Signals.Where(v=>v.Network==input.Network).DistinctBy(v=>(v.EquipmentId,v.Source)))
            {
                if(devices.Count>maxRows)break;
                if(v.Address is int addr&&seen.Contains(addr))continue;
                devices.Add(new(input.Network,displayName?.Invoke(v)??v.Source,v.System.ToString(),"",v.EquipmentId));
            }
        }
        var issues=run.Diagnostics.History.Select(f=>new WorkshopIssue(f.Started,f.Severity,f.Check,f.State,Join(f.Cause,f.Action)))
            .Concat(run.Findings.Select(i=>new WorkshopIssue(i.Finding.FirstUtc,i.Finding.Severity,i.Finding.Code,
                i.Finding.State.ToString(),Join(i.Network,i.Finding.Reason,i.Finding.NextCheck))))
            .OrderByDescending(i=>i.Severity).ThenByDescending(i=>i.First).ToArray();
        var traces=new List<WorkshopTrace>();
        foreach(var v in run.Signals.Where(v=>!v.Tentative&&v.Value.HasValue).DistinctBy(v=>v.Id).Take(512))
        {
            var points=run.Diagnostics.Samples(v.Id).Where(p=>p.Validity==FieldValidity.Valid&&!p.Stale&&!p.Tentative&&
                p.Value is double n&&double.IsFinite(n)&&Math.Abs(n)<1e20)
                .TakeLast(512).Select(p=>new MarinePlot.Sample(p.Utc,p.Value!.Value,Wrapped:p.Unit=="°")).ToArray();
            if(points.Length<2||points[0].Time>=points[^1].Time)continue;
            traces.Add(new(Clean(Join(v.Network,displayName?.Invoke(v)??v.Source,v.Label),180),Clean(v.Unit,25),
                points,run.Diagnostics.Rules.StaleSeconds));
            if(traces.Count==96)break;
        }
        return new(source,DateTime.UtcNow,run.Now,job with {Checks=job.Checks.ToArray()},run.Inputs.ToArray(),
            devices.Take(maxRows).ToArray(),issues.Take(maxRows).ToArray(),checks.TakeLast(256).ToArray(),traces.ToArray(),
            run.Signals.Length,run.Signals.Count(v=>v.Stale),run.Signals.Count(v=>v.Alarm&&!v.Stale),
            run.Signals.Count(v=>v.Tentative),issues.Length,devices.Count>maxRows);
    }

    internal static WorkshopDocument Compose(WorkshopSnapshot snapshot,WorkshopDraft draft,bool privateCopy=false,
        IEnumerable<int>? selected=null,MediaSample? still=null)
    {
        var s=snapshot;
        string source=s.Source switch {WorkshopSource.Simulation=>"Simulation",WorkshopSource.Replay=>"Recording review",_=>"Workspace snapshot"};
        List<WorkshopBlock> blocks=[];
        void Section(string title)=>blocks.Add(new(title,Heading:true));
        void Row(string key,string? value)=>blocks.Add(new(Clean(key,160),Clean(value,16384)));
        void Note(string? text){if(!string.IsNullOrWhiteSpace(text))Row("",text);}
        if(privateCopy)
        {
            Row("Vessel",draft.Vessel);Row("Technician",draft.Technician);
            Row("Job reference",draft.Reference);Row("Source time",Stamp(s.Cursor));
        }
        else Note("Redacted copy. Identifiers, readings, event times, free text, plots and camera images are withheld.");
        if(s.Source==WorkshopSource.Simulation)Note("Simulation only. These results cannot establish physical equipment performance.");
        if(s.Source==WorkshopSource.Replay)Note("The recording may contain simulations. Verify its origin before drawing conclusions.");
        static string Count(long n,string label)=>n+" "+label+(n==1?"":"s");
        Row("Snapshot",Join(Count(s.Inputs.Length,"input"),Count(s.Signals,"signal"),Count(s.Alerts,"alert"),$"{s.Stale} stale",$"{s.Unverified} unverified"));
        Row("Inspection",s.Job.Summary);
        if(privateCopy&&!string.IsNullOrWhiteSpace(draft.Observations)){Section("Technician observations");Note(draft.Observations);}
        Section("Findings and recommendations");
        if(s.IssueCount==0)Note("No automatic findings in the retained history. Manual checks may still be necessary.");
        if(privateCopy)
        {
            if(s.IssueCount>s.Issues.Length)Note($"Showing {s.Issues.Length} of {s.IssueCount} findings, highest severity first.");
            foreach(var f in s.Issues)Row(Join(f.Severity.ToString(),f.Name),Join(f.State,Stamp(f.First),Clean(f.Detail,420)));
            if(!string.IsNullOrWhiteSpace(draft.Recommendations))Row("Technician follow-up",draft.Recommendations);
        }
        else if(s.IssueCount>0)
        {
            Row("Automatic findings",$"{s.IssueCount} total. Review the private copy for suspected causes and next checks.");
        }
        if(s.Stale>0||s.Inputs.Any(i=>i.Rejected>0))Note("Check source continuity and rejected traffic before relying on delayed or missing readings.");
        if(s.Checks.Any(c=>c.Outcome is "Fail" or "Inconclusive")||s.Job.Checks.Any(c=>c.Status=="Fail"))
            Note("Review failed and inconclusive checks against an independent instrument. Repeat after any repair.");
        if(s.Job.Checks.Any(c=>c.Status=="Pending"))Note("Complete the outstanding manual checks before handover.");
        Section("Network and equipment inventory");
        if(s.Inputs.Length==0)Note("No inputs were observed.");
        int number=0;
        foreach(var input in s.Inputs)
        {
            number++;
            string label=privateCopy?input.Network:"Input "+number;
            string protocol=privateCopy?input.Protocol:Protocol(input.Protocol);
            Row(label,Join(protocol,Count(input.Count,"packet"),input.Rejected+" rejected",privateCopy?Stamp(input.Last):null));
        }
        if(privateCopy)
        {
            if(s.EquipmentLimited)Note("Showing the first 128 equipment entries.");
            foreach(var d in s.Equipment)
                Row(Join(d.Network,d.Source),Join(d.Model,string.IsNullOrWhiteSpace(d.Firmware)?"Firmware unknown":"Firmware "+d.Firmware,d.Identity));
        }
        else Row("Equipment",$"{(s.EquipmentLimited?"At least ":"")}{s.Equipment.Length} observed {(s.Equipment.Length==1?"entry":"entries")}. Identification and firmware omitted.");
        Section("Sequence results");
        Note("Results cover the retained test list. A simulated pass cannot verify the installation. Observations require independent review.");
        if(s.Checks.Length==0)Note("No retained test results.");
        int test=0;
        foreach(var check in s.Checks)
        {
            test++;
            Row(privateCopy?check.Test:CheckName(test),Join(Outcome(check.Outcome),Origin(check),
                privateCopy?Stamp(check.Utc):null,privateCopy?Clean(check.Evidence,384):null));
        }
        Section("Operator checklist");
        foreach(var item in s.Job.Checks.Select((c,i)=>(c,i)))
            Row(item.i<ServiceJob.Checklist.Length?ServiceJob.Checklist[item.i]:"Manual inspection",
                Join(Outcome(item.c.Status),privateCopy&&item.c.Inspected is DateTime time?Stamp(time):null,
                    privateCopy?Clean(item.c.Evidence,4096):null));
        if(privateCopy)
        {
            var plots=(selected??[]).Where(i=>i>=0&&i<s.Traces.Length).Distinct().Take(3).ToArray();
            if(plots.Length>0||still!=null||!string.IsNullOrWhiteSpace(draft.Annotation))
            {
                Section("Evidence");
                if(!string.IsNullOrWhiteSpace(draft.Annotation))Row("Annotation",draft.Annotation);
            }
            foreach(int i in plots)
            {
                var trace=s.Traces[i];
                blocks.Add(new(trace.Label,Join(trace.Unit,$"{trace.Points.Length} retained samples",
                    $"{Stamp(trace.Points[0].Time)} to {Stamp(trace.Points[^1].Time)}"),Chart(trace)));
            }
            if(still!=null)
            {
                if(still.Kind!=MediaKind.Video||still.Utc>s.Cursor||s.Cursor-still.Utc>=TimeSpan.FromMilliseconds(250))
                    throw new InvalidDataException("A fresh frame at the paused cursor is required.");
                using var bitmap=MediaReview.Decode(still);
                blocks.Add(new("Recorded camera",Join(Stamp(still.Utc),$"{(s.Cursor-still.Utc).TotalMilliseconds:F0} ms before cursor",
                    "Host timestamp estimate"),ImageData(bitmap)));
            }
        }
        Note("This snapshot uses bounded histories and estimated host timestamps. Check source clocks and units against the service procedure.");
        return new(privateCopy,s.Created,source,blocks.ToArray());
    }

    static WorkshopFigure ImageData(Bitmap picture)
    {
        using var buffer=new MemoryStream();
        picture.Save(buffer,ImageFormat.Jpeg);
        return new(buffer.ToArray(),picture.Width,picture.Height);
    }

    static WorkshopFigure Chart(WorkshopTrace trace)
    {
        var p=trace.Points;
        double lo=p.Min(x=>x.Value),hi=p.Max(x=>x.Value);
        if(lo==hi){var pad=Math.Max(0.1,Math.Abs(lo)*0.05);lo-=pad;hi+=pad;}
        var duration=(p[^1].Time-p[0].Time).TotalSeconds;
        using var bitmap=new Bitmap(1320,364);
        using var g=Graphics.FromImage(bitmap);
        g.SmoothingMode=SmoothingMode.AntiAlias;g.Clear(Color.White);
        using var ink=new SolidBrush(Color.FromArgb(21,51,77));
        using var label=new Font("Segoe UI",24,FontStyle.Regular,GraphicsUnit.Pixel);
        using var grid=new Pen(Color.FromArgb(217,229,235),2);
        using var line=new Pen(Color.FromArgb(0,115,117),4);
        for(int n=0;n<3;n++)
        {
            int y=26+130*n;
            g.DrawLine(grid,180,y,1290,y);
            g.DrawString((hi-(hi-lo)*n/2).ToString("G5"),label,ink,8,y-15);
        }
        PointF Locate(MarinePlot.Sample s)=>new(180+1110*(float)((s.Time-p[0].Time).TotalSeconds/duration),
            26+260*(float)((hi-s.Value)/(hi-lo)));
        for(int i=1;i<p.Length;i++)
            if(MarinePlot.Connects(p[i-1],p[i],trace.MaxGap))g.DrawLine(line,Locate(p[i-1]),Locate(p[i]));
        foreach(var sample in p)
        {
            var point=Locate(sample);g.FillEllipse(ink,point.X-3,point.Y-3,6,6);
        }
        g.DrawString("0 s",label,ink,175,310);
        g.DrawString("Elapsed time",label,ink,625,310);
        string end=$"{duration:G5} s";
        g.DrawString(end,label,ink,1298-g.MeasureString(end,label).Width,310);
        return ImageData(bitmap);
    }

    internal static string Html(WorkshopDocument document)
    {
        var b=new StringBuilder("""
        <!doctype html><html lang="en"><head><meta charset="utf-8">
        <meta name="viewport" content="width=device-width, initial-scale=1">
        <meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src data:; style-src 'unsafe-inline'">
        <title>Marine service report</title><style>
        body{max-width:860px;margin:3rem auto;padding:0 4%;font:15px/1.48 'Segoe UI',sans-serif;color:#17364e;overflow-wrap:anywhere}
        header{border-top:5px solid #087c7e;padding:.9em 0;letter-spacing:.04em}
        h1{font-size:30px;margin:.2em 0} h2{color:#086a6e;font-size:19px;border-bottom:1px solid #bcced9;padding-bottom:.3em;break-after:avoid}
        p,dd{white-space:pre-wrap} dl{display:grid;grid-template-columns:30% auto;gap:14px;border-bottom:1px solid #e1eaef;padding:8px 0;margin:0;break-inside:avoid}
        dt{font-weight:600}dd,figure{margin:0}figure{padding-top:12px;break-inside:avoid}img{width:100%;height:auto}figcaption{margin-bottom:10px}
        @media print{body{margin:0;font-size:10pt} h1{font-size:20pt}}
        @media(max-width:520px){dl{display:block}}
        </style></head><body>
        """);
        b.Append($"<header>MARINE DIAGNOSTICS / {H(document.Scope)}<h1>Service report</h1>{H(document.Source)} · {H(Stamp(document.Created))}</header>");
        foreach(var block in document.Blocks)
        {
            string key=H(block.Label),value=H(block.Detail);
            if(block.Heading)b.Append($"<h2>{key}</h2>");
            else if(block.Figure is {} fig)
                b.Append($"<figure><figcaption><strong>{key}</strong><br>{value}</figcaption><img alt=\"{key}\" src=\"data:image/jpeg;base64,{Convert.ToBase64String(fig.Jpeg)}\"></figure>");
            else if(key=="")b.Append($"<p>{value}</p>");
            else b.Append($"<dl><dt>{key}</dt><dd>{value}</dd></dl>");
        }
        return b.Append("</body></html>").ToString();
    }
}
