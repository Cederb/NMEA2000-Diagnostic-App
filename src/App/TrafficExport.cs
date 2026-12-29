using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MainForm
{
    Task ExportRange() => ExportInterval(null);

    async Task ExportIncident(DateTime utc)
    {
        if (timeline!=null) { await ExportInterval(utc); return; }
        var live=capture?.Latest;
        var source=live?.SessionId==archiveSession?archive??lastArchive:null;
        var writer=live?.Recording;
        var rows=live?.Analysis.RawFrames;
        string retained=rows is {Count:>0} ? $"The raw table retains {rows.Count:N0} frames from {views.Stamp(rows[^1].Utc)}." :
            "No raw frames remain in the current view.";
        string detail=source==null?"There is no linked archive for this session.":
            $"Archive · {source.Saved:N0} frames written. "+(source.Error!=null?"The archive is partial. ":"")+
            "Inspect index.jsonl for missing intervals and open the relevant CSV once the writer has closed.";
        if (!string.IsNullOrEmpty(writer?.Path)) detail+=$"\r\nCSV · {writer.State} · {writer.Path}";
        if (source!=null) detail+="\r\nArchive · "+source.DirectoryPath;
        using var dialog=EvidenceDialog("Traffic around a live finding",560,295);
        var body=new TextBox { ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,Dock=DockStyle.Fill,
            BackColor=style.Surface,ForeColor=style.Ink,Text=
            $"Finding at {views.Stamp(utc)}\r\n{retained}\r\n\r\n{detail}\r\n\r\n"+
            "A new archive cannot recover earlier traffic. Replay a saved CSV to check the available interval before exporting. "+
            "Raw files may contain identities and locations." };
        var actions=new FlowLayoutPanel { Dock=DockStyle.Bottom,AutoSize=true,Padding=new Padding(0,this.Px(7),0,0) };
        if (source!=null)
        {
            var link=new Button { Text="Open archive folder",AutoSize=true };
            link.Click+=(_,_) =>
            {
                try
                {
                    if (!Directory.Exists(source.DirectoryPath)) throw new IOException("Archive folder unavailable.");
                    Process.Start(new ProcessStartInfo(source.DirectoryPath) { UseShellExecute=true })?.Dispose();
                }
                catch(Exception ex) { MessageBox.Show(dialog,ex.Message,"Archive folder"); }
            };
            actions.Controls.Add(link);
        }
        var close=new Button { Text="Close",AutoSize=true,DialogResult=DialogResult.Cancel };
        actions.Controls.Add(close);
        ViewUi.StyleTools(actions,style);
        dialog.CancelButton=close;
        dialog.Controls.AddRange([body,actions]);
        dialog.ShowDialog(this);
    }

    async Task ExportInterval(DateTime? incident)
    {
        if (timeline==null) return;
        var info=timeline.Info;
        if (info.Count==0) throw new InvalidOperationException("The recording contains no frames to export.");
        bool around=incident.HasValue;
        double center=incident.HasValue?(incident.Value-info.StartUtc).TotalSeconds:0;
        if (around && (center<0 || center>info.Seconds))
            throw new InvalidOperationException("The finding lies outside this recording.");
        int P(int n)=>this.Px(n);
        using var dialog=EvidenceDialog(around?"Save traffic around a finding":"Save a traffic interval",486,250);
        dialog.FormBorderStyle=FormBorderStyle.FixedDialog;
        dialog.MaximizeBox=false;
        Label Caption(string text,int x,int y,int width,int height) => new() { Text=text,Left=P(x),Top=P(y),
            Width=P(width),Height=P(height),UseMnemonic=false };
        NumericUpDown Seconds(string label,int x,double value) => new() { AccessibleName=label,Left=P(x),Top=P(72),Width=P(190),
            DecimalPlaces=around?3:7,Maximum=around?316224000m:(decimal)info.Seconds,Value=(decimal)value };
        string left=around?"Seconds before":"Start (elapsed seconds)";
        string right=around?"Seconds after":"End (elapsed seconds)";
        var first=Seconds(left,16,around?15:playback?.Seconds??0);
        var last=Seconds(right,230,around?15:info.Seconds);
        var go=new Button { Text="Review coverage…",Left=P(267),Top=P(181),Width=P(155),Height=P(31),DialogResult=DialogResult.OK };
        var cancelButton=new Button { Text="Cancel",Left=P(162),Top=P(181),Width=P(95),Height=P(31),DialogResult=DialogResult.Cancel };
        dialog.Controls.AddRange([
            Caption(around?$"Finding at {views.Stamp(incident!.Value)}":"Select a window in the open recording.",16,12,435,28),
            Caption(left,16,48,207,23),first,Caption(right,230,48,210,23),last,
            Caption($"Recording spans {info.FirstTicks/(double)TimeSpan.TicksPerSecond:N3}–{info.Seconds:N3} s. Boundaries may split messages. "+
            "Raw CSV contains unredacted traffic and may reveal locations and device identities.",16,108,430,67),
            go,cancelButton]);
        dialog.AcceptButton=go;
        dialog.CancelButton=cancelButton;
        style.StyleButton(go,true);
        style.StyleButton(cancelButton);
        first.BackColor=last.BackColor=style.Surface;
        first.ForeColor=last.ForeColor=style.Ink;
        while (dialog.ShowDialog(this)==DialogResult.OK)
        {
            double from=around?center-(double)first.Value:(double)first.Value;
            double to=around?center+(double)last.Value:(double)last.Value;
            if (from>to) { MessageBox.Show(this,"Choose a start before the end.","Traffic interval"); continue; }
            TrafficWindow? requested=null;
            await Work("Checking coverage",async token=>
            {
                requested=await Task.Run(()=>TrafficWindow.Inspect(info,from,to,token));
                token.ThrowIfCancellationRequested();
            });
            if (requested is not {} w || closing) return;
            var summary=$"Requested · {from:N3}–{to:N3} s\r\n"+
                (w.Clipped?"Cut off at the recording boundary. Some context is unavailable.\r\n":"")+
                (w.Frames==0?"No frames available.":$"Available traffic · {w.First:N3}–{w.Last:N3} s · {w.Frames:N0} frames · {w.Sources:N0} sources")+
                $"\r\n{w.Archive.Note}\r\n"+(w.Damaged?"A damaged row overlaps this interval.":"No skipped CSV rows detected in this interval.")+
                "\r\n\r\nThe cut may split messages or omit address claims. Raw CSV may disclose identities and locations.";
            if (!w.CanSave)
            {
                MessageBox.Show(this,summary,"Cannot export this interval",MessageBoxButtons.OK,MessageBoxIcon.Warning);
                continue;
            }
            if (MessageBox.Show(this,summary+"\r\n\r\nChoose a file for these frames?","Review traffic coverage",
                MessageBoxButtons.OKCancel,w.Clipped?MessageBoxIcon.Warning:MessageBoxIcon.Information)!=DialogResult.OK) continue;
            using var save=new SaveFileDialog { Filter="Traffic log|*.csv",FileName=around?"incident.csv":"interval.csv" };
            if (save.ShowDialog(this)!=DialogResult.OK) return;
            string path=save.FileName;
            ProtectBaseline(path);
            await Work("Exporting interval",async token=>
            {
                int n=await Task.Run(()=>LogTools.ExportRange(path,info,w.Start,w.End,token));
                Message($"Exported {n:N0} frames · {w.First:N3}–{w.Last:N3} s · {path}");
            });
            return;
        }
    }
}
