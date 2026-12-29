using System;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class WatchWindow
{
    static string Duration(TimeSpan span)=>span<TimeSpan.Zero?"0 s":
        span.TotalDays>=1?$"{(int)span.TotalDays} d {span.Hours} h":
        span.TotalHours>=1?$"{span.Hours} h {span.Minutes} min":
        span.TotalMinutes>=1?$"{span.Minutes} min {span.Seconds} s":$"{span.Seconds} s";
    internal void RefreshDashboard()
    {
        if(IsDisposed||Disposing)return;
        var state=host.Snapshot();
        bool newlyStarted=state!=null&&(snapshot==null||snapshot.StartedUtc!=state.StartedUtc);
        running=state?.Running==true;snapshot=state;
        if(newlyStarted&&(running||state!.Error!=null))
        {
            pages.SelectedTab=live;
            if(running)Notice("Monitoring stays active when this window closes. Use Stop recording to finish the current file.");
        }
        if(state==null)
        {
            heading.Text="Unattended monitoring   ·   Ready";
            heading.ForeColor=style.Ink;
        }
        else Render(state);
        automation.Text=host.Status();tips.SetToolTip(automation,automation.Text);
        setup.Enabled=!working&&!running;
        start.Visible=!running;start.Enabled=!working&&!running;
        stop.Visible=running;stop.Enabled=!working&&running;
        hide.Enabled=running&&!working;repair.Enabled=!working&&!running;disable.Enabled=!working;
        if(state?.Error!=null&&pages.SelectedTab==live)Notice(state.Error,true);
        else if(running&&notice.Text=="")Notice("Closing this window keeps monitoring active. Select Stop recording to finish the current file.");
    }
    void Render(WatchSnapshot s)
    {
        string elapsed=Duration((s.StoppedUtc??DateTime.UtcNow)-s.StartedUtc);
        heading.Text=$"{s.State}   ·   {s.Inputs.Length} {(s.Inputs.Length==1?"input":"inputs")}   ·   {elapsed}   ·   Started {s.StartedUtc:MMM d, HH:mm:ss} UTC";
        heading.ForeColor=s.Error!=null?style.Error:s.Inputs.Any(x=>x.Quiet||x.RetryUtc!=null||x.State=="Offline")?style.Warn:
            s.Running?style.Accent:style.Ink;
        int retries=s.Inputs.Sum(x=>x.Retries);
        saved.Text=$"{s.Saved:N0} saved   ·   {s.Packets:N0} received   ·   {s.Bytes/1048576d:N2} MiB   ·   {s.Segments:N0} {(s.Segments==1?"file":"files")}   ·   {s.Expired:N0} expired";
        info.Text=$"{s.Gaps:N0} {(s.Gaps==1?"gap":"gaps")}   ·   {s.Dropped:N0} dropped   ·   {s.Inputs.Count(x=>x.Quiet)} quiet   ·   {retries} {(retries==1?"retry":"retries")}   ·   "+
            (s.Awake?"Keeping computer awake":"Windows sleep policy");
        info.ForeColor=s.Dropped!=0||s.Gaps!=0?style.Warn:style.Ink;
        string time=s.Remaining is {} duration?"About "+Duration(duration)+" remaining at this rate":"Time remaining unavailable";
        estimate.Text=(s.FreeBytes is long bytes?$"{bytes/1073741824d:N2} GiB free":"Disk estimate unavailable")+
            "   ·   "+(s.Running?time:$"Stopped {s.StoppedUtc:MMM d, HH:mm:ss} UTC");
        target.Text=s.Folder;tips.SetToolTip(target,s.Folder);
        if(table.RowCount!=s.Inputs.Length)table.RowCount=s.Inputs.Length;
        for(int i=0;i<s.Inputs.Length;i++)
        {
            var input=s.Inputs[i];
            var row=table.Rows[i];
            string[] values=[input.Network,input.Protocol,input.State,input.Packets.ToString("N0"),input.Gaps.ToString("N0"),
                input.Dropped.ToString("N0"),input.Retries.ToString("N0"),input.LastUtc?.ToString("HH:mm:ss")??"—",input.RetryUtc?.ToString("HH:mm:ss")??"—"];
            for(int j=0;j<values.Length;j++)if(!Equals(row.Cells[j].Value,values[j]))row.Cells[j].Value=values[j];
            row.Cells[2].Style.ForeColor=input.Quiet||input.RetryUtc.HasValue?style.Warn:input.State=="Offline"?style.Error:style.Ink;
        }
        string text=s.Intervals.Length==0?"No reported interruptions.":string.Join("\r\n",
            s.Intervals.Reverse().Take(100).Select(x=>$"{x.StartUtc:MMM d HH:mm:ss} – {x.EndUtc?.ToString("MMM d HH:mm:ss")??"ongoing"}   ·   {x.Network}   ·   {x.Reason}"));
        if(intervals.Text!=text)intervals.Text=text;
    }
}
