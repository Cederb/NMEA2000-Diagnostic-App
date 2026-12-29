using System;
using System.Drawing;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MainForm
{
    internal Form ReportPreview(out Func<(string Html,bool Private)> selection)
    {
        var live=capture?.Latest;
        var input=timeline!=null?"Replay":demoInput?"Demo":"Live session";
        var settings=(sessionProfile??profile) with { UseUtc=views.UseUtc };
        var snapshot=playback?.Analysis??live?.Analysis??AnalysisSnapshot.Empty;
        var instant=playback?.Utc??live?.Utc??DateTime.UtcNow;
        var source=timeline==null && live?.SessionId==archiveSession?archive??lastArchive:null;
        ReportCoverage evidence=timeline?.Info is {} info?
            new(info.Count,info.FirstTicks/(double)TimeSpan.TicksPerSecond,info.Seconds,playback?.Seconds,
                info.WarningCount,replayIndex?.Gaps,ArchiveUncertain:replayArchive?.Blocked==true):
            new(DriverErrors:live?.DriverErrors??0,DecodeErrors:live?.DecodeErrors??0,NoiseBytes:live?.NoiseBytes??0,
                Writer:live?.Recording??RecordingStatus.Idle,ArchiveSaved:source?.Saved,
                ArchiveFailed:source?.Error!=null || (live?.SessionId==archiveSession && archiveFailure!=null),
                ArchiveFinished:source?.Finished==true,CaptureFault:live?.LastFault!=null);
        var preview=EvidenceDialog("Report privacy · review before saving",885,580);
        return BuildReportPreview(preview,style,full=>DiagnosticReport.Render(snapshot,input,settings,instant,full,
            comparison:differences,coverage:evidence),out selection);
    }

    internal static Form BuildReportPreview(Form preview,ViewStyle style,Func<bool,string> render,
        out Func<(string Html,bool Private)> selection)
    {
        var actions=new FlowLayoutPanel { Dock=DockStyle.Bottom,AutoSize=true,Padding=new Padding(0,preview.Px(8),0,0) };
        var abort=new Button { Text="Cancel", AutoSize=true,DialogResult=DialogResult.Cancel };
        var saveHtml=new Button { Text="Save redacted HTML…", AutoSize=true,DialogResult=DialogResult.OK };
        actions.Controls.AddRange([saveHtml,abort]);
        preview.CancelButton=abort;
        var modes=new FlowLayoutPanel { Dock=DockStyle.Top,AutoSize=true,TabIndex=0 };
        var redacted=new RadioButton { Name="redactedReport",Text="Redacted report",Checked=true,AutoSize=true };
        var identifiable=new RadioButton { Name="privateReport",Text="Private report",AutoSize=true };
        modes.Controls.AddRange([redacted,identifiable]);
        var disclosure=new Label { Name="reportCategories",Dock=DockStyle.Top,AutoSize=false,Height=preview.Px(76) };
        var review=new TextBox { Name="reportPreview",AccessibleName="Report preview",ReadOnly=true,Multiline=true,TabIndex=1,
            ScrollBars=ScrollBars.Both,WordWrap=false,Dock=DockStyle.Fill,BackColor=style.Surface,ForeColor=style.Ink };
        preview.Controls.AddRange([review,disclosure,modes,actions]);
        actions.TabIndex=2;
        preview.ActiveControl=redacted;
        ViewUi.StyleTools(actions,style);
        string html="";
        void RefreshPreview()
        {
            bool full=identifiable.Checked;
            disclosure.ForeColor=full?style.Warn:style.Ink;
            disclosure.Text=(full?
                "Includes device and vessel identifiers, diagnostic text, measurements, possible locations and comparison details.":
                "Omits identities, locations, free text, measurements and comparison details. Keeps timestamps, session counts, rates and source labels.")+
                "\r\nCSV and archive files remain unredacted and can reveal identities and locations.";
            html=render(full);
            review.Text=DiagnosticReport.Preview(html);
            review.Select(0,0);
            saveHtml.Text=full?"Save private HTML…":"Save redacted HTML…";
        }
        identifiable.CheckedChanged+=(_,_)=>RefreshPreview();
        RefreshPreview();
        selection=()=>(html,identifiable.Checked);
        return preview;
    }

    void SaveReport()
    {
        if (busy) return;
        try
        {
            using var preview=ReportPreview(out var selection);
            if (preview.ShowDialog(this)!=DialogResult.OK) return;
            var (html,full)=selection();
            using var save=new SaveFileDialog { Filter="Printable report|*.html",
                FileName=full?"Network-report-private.html":"Network-report-redacted.html" };
            if (save.ShowDialog(this)!=DialogResult.OK) return;
            ProtectBaseline(save.FileName);
            OutputFiles.Write(save.FileName,w=>w.Write(html),timeline?.Info.Path??"",capture?.Latest.Recording.Path??"");
            Message("Report saved · "+save.FileName);
        }
        catch (Exception ex) { Message(ex.Message,true); }
    }
}
