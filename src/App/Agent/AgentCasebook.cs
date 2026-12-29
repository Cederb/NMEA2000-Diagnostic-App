using System;
using System.Linq;
using System.Net;
using System.Text;

namespace Nmea.Diagnostics;

internal sealed partial class AgentSession
{
    AgentReply ReviewAction(AgentCall call)
    {
        bool preview=call.Name=="marine_report_prepare";
        string? action=call.Get("action");
        string? id=call.Get("investigation");
        var review=casebook.FirstOrDefault(c=>c.Id==id&&c.Client==call.Instance);
        if(preview)
        {
            if(review==null)return Missing();
            return Paged(call,review.Items.Select(x=>new{finding=DescribeClue(x.Row),assessment=x.State,x.Row.Item.Alternative,
                x.Row.Item.Next,firstEvidence=x.Row.Item.Evidence.Take(3).Select(e=>new{network=Network(e.Network),e.Sequence,e.Utc})}),
                new{investigation=review.Id,review.Submitted,observations=review.Items.Count,source=Source,
                    measurements=review.Measurements.Where(StillGranted).Select(m=>new{measurementId=m.Id,m.Kind,m.Sequence,m.Utc,m.Summary}),
                    withheld=review.Measurements.Count(m=>!StillGranted(m)),
                    note="Draft only. Assessments are interpretations. The redacted export omits identities, measurements and packet times."});
        }
        if(action=="link")
        {
            if(review==null)return Missing();
            if(review.Submitted)return AgentReply.Error("submitted","Start another case to add evidence.");
            if(call.Get("assessment")!=null||call.Get("incident")!=null||call.Get("scanId")!=null)
                return InvalidStudy("Use only investigation and measurementId to link a measurement.");
            var measurement=measurements.FirstOrDefault(m=>m.Client==call.Instance&&m.Id==call.Get("measurementId"));
            if(measurement==null)return Missing();
            if(!StillGranted(measurement))return Denied();
            bool duplicate=review.Measurements.Contains(measurement);
            if(!duplicate&&review.Measurements.Count>=8)return AgentReply.Error("case_limit","Up to eight measurements per investigation.");
            if(!duplicate)review.Measurements.Add(measurement);
            return Result(new{investigation=review.Id,measurementId=measurement.Id,count=review.Measurements.Count,duplicate});
        }
        if(call.Get("measurementId")!=null)return InvalidStudy("Use the link action for measurements.");
        if(action=="submit")
        {
            if(review==null)return Missing();
            if(call.Get("assessment")!=null||call.Get("incident")!=null||call.Get("scanId")!=null)
                return InvalidStudy("Use only the case reference when submitting a prepared review.");
            if(review.Submitted)return Result(new{investigation=review.Id,submitted=true,duplicate=true});
            if(IsCurrent?.Invoke()==false)return WrongRun();
            if(review.Measurements.Any(m=>!StillGranted(m)))return Denied();
            bool simulation=Source.Contains("simulation",StringComparison.OrdinalIgnoreCase)||Source.Contains("virtual",StringComparison.OrdinalIgnoreCase);
            foreach(var entry in review.Items)
            {
                var f=entry.Row.Item;
                var first=f.Evidence.FirstOrDefault();
                SharedCheck?.Invoke(new WorkshopCheck("MCP investigation · "+f.Title,"Pending",
                    $"Assessment {entry.State} · confidence {f.Confidence}. {Clip(f.Observation,400)} {f.Alternative} {f.Next}"+
                    (first==null?"":$" {first.Utc:u} · {first.Network} #{first.Sequence}"),first?.Utc??Run.Now,simulation));
            }
            foreach(var m in review.Measurements)
                SharedCheck?.Invoke(new WorkshopCheck("MCP measurement · "+m.Kind,"Pending",
                    $"{m.Utc:u} · sample #{m.Sequence} · {m.Summary}. Verify calibration and source.",m.Utc,simulation));
            review.Submitted=true;
            return Result(new{investigation=review.Id,submitted=true,duplicate=false,
                next=desktop?"Open Service report locally to review the submitted observations.":"Use marine_report with a configured report directory for a redacted export."});
        }
        if(FindScan(call) is not {} scan||FindClue(scan,call.Get("incident")) is not {} row)return Missing();
        if(action=="start")
        {
            if(id!=null)return InvalidStudy("Omit investigation when starting a new case.");
            if(casebook.Count>=8)return AgentReply.Error("case_limit","Review the existing cases. Up to eight cases can be created per run.");
            review=new(KeyFor("case"),call.Instance);casebook.Add(review);
        }
        if(review==null)return Missing();
        if(review.Submitted)return AgentReply.Error("submitted","This case was submitted. Start a new case for additional observations.");
        int index=review.Items.FindIndex(x=>x.Row.Id==row.Id);
        if(index<0&&review.Items.Count>=16)return AgentReply.Error("case_limit","Up to sixteen findings can be saved in one case.");
        var updated=new Assessment(row,call.Get("assessment")??"pending");
        if(index<0)review.Items.Add(updated);else review.Items[index]=updated;
        return Result(new{investigation=review.Id,observations=review.Items.Count,incident=row.Id,assessment=updated.State,submitted=false});
    }
    string AppendInvestigations(string html)
    {
        if(!casebook.Any(c=>c.Submitted))return html;
        var body=new StringBuilder("<h2>Reviewed investigations</h2><p>Assessments are interpretations. Confirm timing and causes independently.</p>");
        int number=0;
        foreach(var c in casebook.Where(c=>c.Submitted))
        {
            body.Append($"<h3>Case {++number}</h3><ul>");
            foreach(var item in c.Items)
            {
                var f=item.Row.Item;
                body.Append("<li><strong>").Append(WebUtility.HtmlEncode(f.Title)).Append("</strong> · ")
                    .Append(WebUtility.HtmlEncode(f.Confidence)).Append(" confidence · ")
                    .Append(WebUtility.HtmlEncode(item.State)).Append(" · ").Append(f.Evidence.Length)
                    .Append(" evidence references. ").Append(WebUtility.HtmlEncode(f.Alternative)).Append(' ')
                    .Append(WebUtility.HtmlEncode(f.Next)).Append("</li>");
            }
            body.Append("</ul>");
            if(c.Measurements.Count>0)body.Append("<p>").Append(c.Measurements.Count)
                .Append(" instrument or audio observations linked. Check calibration independently. Media and readings withheld.</p>");
        }
        int end=html.LastIndexOf("</body>",StringComparison.OrdinalIgnoreCase);
        return html.Insert(end<0?html.Length:end,body.ToString());
    }
}
