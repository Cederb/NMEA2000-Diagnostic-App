using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed record FlightEntry(MarineArchiveInfo Info,DateTime Trigger,string Cause,bool Shortened)
{
    internal DateTime Cursor=>Trigger<Info.Start?Info.Start:Trigger>Info.End?Info.End:Trigger;
    internal static FlightEntry[] Scan(string folder,out int skipped)
    {
        skipped=0;
        var found=new List<FlightEntry>();
        var directory=new DirectoryInfo(folder);
        if(!directory.Exists||!Path.IsPathFullyQualified(folder)||directory.Root.FullName.StartsWith(@"\\",StringComparison.Ordinal)||
           new DriveInfo(directory.Root.FullName).DriveType is not (DriveType.Fixed or DriveType.Removable))
            throw new IOException("Choose a local watch folder.");
        for(var part=directory;part!=null;part=part.Parent)
            if((part.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("Choose a folder without redirects.");
        // The summary provides labels only. Never open a path taken from it.
        var notes=new Dictionary<string,(DateTime Utc,string Cause,bool Short)>(StringComparer.OrdinalIgnoreCase);
        var summary=new FileInfo(Path.Combine(folder,"summary.json"));
        if(summary.Exists&&summary.Length<=2097152&&!summary.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            try
            {
                using var doc=JsonDocument.Parse(File.ReadAllBytes(summary.FullName));
                if(doc.RootElement.TryGetProperty("Events",out var items))
                foreach(var item in items.EnumerateArray().Take(IncidentMonitor.MaxFiles))
                    if(item.TryGetProperty("File",out var file)&&file.GetString() is {} name&&
                       item.TryGetProperty("TriggerUtc",out var t)&&t.TryGetDateTime(out var utc)&&utc.Kind==DateTimeKind.Utc)
                    {
                        var reason=item.TryGetProperty("Reason",out var why)?why.GetString():null;
                        notes[name]=(utc,reason is {Length:>0 and <=96}&&!reason.Any(char.IsControl)?reason:"Event",
                            item.TryGetProperty("Shortened",out var shortened)&&shortened.ValueKind==JsonValueKind.True);
                    }
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
            {skipped++;}
        }
        foreach(var file in directory.EnumerateFiles("*.marine",SearchOption.TopDirectoryOnly)
            .Where(f=>!System.Text.RegularExpressions.Regex.IsMatch(f.Name,@"\.part[0-9]{5}\.marine$",System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            .Take(IncidentMonitor.MaxFiles+1))
        {
            try
            {
                if(file.Attributes.HasFlag(FileAttributes.ReparsePoint)||!File.Exists(file.FullName+MarineManifest.Suffix)||
                    File.GetAttributes(file.FullName+MarineManifest.Suffix).HasFlag(FileAttributes.ReparsePoint)){skipped++;continue;}
                var info=MarineArchive.Inspect(file.FullName);
                if(notes.TryGetValue(file.Name,out var note))
                    found.Add(new(info,note.Utc,note.Cause,note.Short));
                else
                {
                    var name=Path.GetFileNameWithoutExtension(file.Name);
                    bool stamp=DateTime.TryParseExact(name.Length>=19?name[^19..]:"","yyyyMMdd-HHmmss-fff",CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal|DateTimeStyles.AdjustToUniversal,out var stampUtc);
                    found.Add(new(info,stamp?stampUtc:info.Start,stamp?"Event":"Recording start",false));
                }
            }
            catch(Exception e) when(e is IOException or InvalidOperationException or ArgumentException or FormatException or UnauthorizedAccessException or JsonException or InvalidDataException)
            {skipped++;}
        }
        return found.OrderByDescending(e=>e.Trigger).Take(IncidentMonitor.MaxFiles).ToArray();
    }
}

internal sealed partial class MarineCentre
{
    internal void ReviewFlights(string? folder)
    {
        if(busy||closing)return;
        using var panel=new FlightReview(this,folder);
        if(panel.ShowDialog(monitorWindow is {Visible:true}?monitorWindow:this)!=DialogResult.OK||panel.Selected is not {} item)return;
        if(busy||closing||bench.Running||receivers.Count!=0||finalizing){Message("Stop live inputs and the test bench before opening an event.",true);return;}
        OpenRecordingPaths([item.Info.Path],cursor:item.Cursor,investigate:panel.Analyze);
    }
    internal sealed class FlightReview : Form
    {
        readonly MarineCentre owner;
        readonly Label folderLabel=Line("reviewLocation"),result=Line("reviewStatus"),details=Line("reviewDetails");
        readonly DataGridView table=new(){Name="flightList",AccessibleName="Recorded incidents",Dock=DockStyle.Fill,ReadOnly=true,
            RowHeadersVisible=false,AllowUserToResizeRows=false,AllowUserToAddRows=false,AllowUserToDeleteRows=false,
            MultiSelect=false,SelectionMode=DataGridViewSelectionMode.FullRowSelect,BorderStyle=BorderStyle.None,
            AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill};
        readonly Button open,choose,recover,refresh,analyze;
        internal bool Analyze {get;private set;}
        string? folder;
        bool loading;
        internal FlightEntry? Selected=>table.CurrentRow?.Tag as FlightEntry;
        internal FlightReview(MarineCentre owner,string? initial)
        {
            this.owner=owner;folder=initial;
            Name="flightReview";Text="Review incidents   ·   Marine diagnostics";Font=owner.Font;
            AutoScaleMode=AutoScaleMode.Dpi;StartPosition=FormStartPosition.CenterParent;
            var style=owner.style;
            BackColor=style.Background;ForeColor=style.Ink;
            var area=Screen.FromControl(owner).WorkingArea;
            ClientSize=new(Math.Min(owner.P(940),area.Width-45),Math.Min(owner.P(510),area.Height-90));
            MinimumSize=new(Math.Min(owner.P(745),area.Width-25),Math.Min(owner.P(390),area.Height-40));
            var body=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new(owner.P(16)),RowCount=6,ColumnCount=1};
            body.ColumnStyles.Add(new(SizeType.Percent,100));
            foreach(int h in new[]{0,36,-1,48,42,0})
                body.RowStyles.Add(h==0?new(SizeType.AutoSize):h<0?new(SizeType.Percent,100):new(SizeType.Absolute,owner.P(h)));
            var first=ViewUi.Tools("reviewTools");var last=ViewUi.Tools("reviewActions");
            choose=ViewUi.Button("reviewChoose","Choose watch folder…",Choose);
            refresh=ViewUi.Button("reviewRefresh","Refresh",()=>Reload(false));
            recover=ViewUi.Button("reviewRecover","Recover interrupted event…",Recover);
            first.Controls.AddRange([choose,refresh,recover]);
            ViewUi.StyleTools(first,style);
            open=ViewUi.Button("reviewOpen","Open at event",Open);
            analyze=ViewUi.Button("reviewAnalyze","Investigate event",()=>{Analyze=true;Open();});
            last.Controls.AddRange([open,analyze,ViewUi.Button("reviewClose","Close",Close)]);
            ViewUi.StyleTools(last,style);style.StyleButton(open,true);
            foreach(var pair in new[]{("Event UTC",160),("Trigger",154),("Inputs",56),("Packets",82),("Media",94),("Coverage",96)})
            {
                var column=new DataGridViewTextBoxColumn{HeaderText=pair.Item1,FillWeight=pair.Item2,SortMode=DataGridViewColumnSortMode.NotSortable};
                table.Columns.Add(column);
            }
            table.BackgroundColor=style.Surface;table.DefaultCellStyle.BackColor=style.Surface;table.DefaultCellStyle.ForeColor=style.Ink;
            table.RowTemplate.Height=owner.P(29);table.ColumnHeadersHeight=owner.P(32);
            table.SelectionChanged+=(_,_)=>UpdateInfo();table.CellDoubleClick+=(_,e)=>{if(e.RowIndex>=0)Open();};
            body.Controls.Add(first,0,0);body.Controls.Add(folderLabel,0,1);body.Controls.Add(table,0,2);
            body.Controls.Add(details,0,3);body.Controls.Add(result,0,4);body.Controls.Add(last,0,5);
            Controls.Add(body);
            Shown+=(_,_)=>Reload(false);
        }
        void Choose()
        {
            using var picker=new FolderBrowserDialog{Description="Choose a Watch folder with recorded events",UseDescriptionForTitle=true};
            if(picker.ShowDialog(this)!=DialogResult.OK)return;
            folder=picker.SelectedPath;Reload(false);
        }
        bool IsActive=>owner.incident?.Armed==true||!owner.monitorClosing.IsCompleted;
        void Recover()
        {
            if(loading||IsActive||folder==null)return;
            if(MessageBox.Show(this,"Try to restore interrupted evidence in this folder? Only use a watch that has stopped.",
                "Recover event",MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.OK)Reload(true);
        }
        async void Reload(bool restore)
        {
            if(loading)return;
            folderLabel.Text=folder??"Select a Watch folder to review recordings or recover interrupted evidence.";
            result.Text="";table.Rows.Clear();
            if(folder==null){UpdateInfo();return;}
            loading=true;UpdateInfo();
            string selected=folder;
            result.Text=restore?"Recovering event…":"Checking event indexes…";
            try
            {
                var read=await Task.Run(()=>{
                    var recovery=restore?FlightStorage.Recover(selected):"";
                    var events=FlightEntry.Scan(selected,out var skipped);
                    return (recovery,events,skipped);
                });
                if(IsDisposed)return;
                foreach(var item in read.events)
                {
                    var info=item.Info;
                    int index=table.Rows.Add(item.Trigger.ToString("yyyy-MM-dd HH:mm:ss.fff"),item.Cause,info.Networks.Length,info.Packets.ToString("N0"),
                        info.MediaMask==0?"—":TrackNames(info.MediaMask),!info.Complete?"Incomplete":item.Shortened?"Shortened":info.Gaps>0?"Gaps":"Indexed");
                    table.Rows[index].Tag=item;
                }
                if(table.Rows.Count>0)table.CurrentCell=table.Rows[0].Cells[0];
                result.Text=read.recovery.Length>0?read.recovery.Replace("\n","   ·   "):
                    $"{read.events.Length} recording(s)   ·   {read.skipped} unreadable items   ·   Opening verifies packet contents.";
            }
            catch(Exception ex){if(!IsDisposed)result.Text=ex.GetBaseException().Message;}
            finally{loading=false;if(!IsDisposed)UpdateInfo();}
        }
        void UpdateInfo()
        {
            choose.Enabled=!loading;refresh.Enabled=folder!=null&&!loading;recover.Enabled=refresh.Enabled&&!IsActive;
            bool available=owner.receivers.Count==0&&!owner.bench.Running&&!owner.finalizing&&!owner.busy;
            analyze.Enabled=open.Enabled=!loading&&available&&Selected?.Info.Complete==true;
            details.Text=!available?"Stop live inputs and the bench to open a recording. You can review the list while monitoring.":
                Selected is {} e?$"{Path.GetFileName(e.Info.Path)}   ·   {e.Info.Start:HH:mm:ss.fff} – {e.Info.End:HH:mm:ss.fff} UTC   ·   {e.Info.Gaps} gaps   ·   {string.Join(", ",e.Info.Protocols)}":"";
        }
        void Open()
        {
            if(open.Enabled&&Selected!=null)DialogResult=DialogResult.OK;
        }
    }
}
