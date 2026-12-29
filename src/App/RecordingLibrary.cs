using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed record RecordingNote(DateTime Utc,string Text);
internal sealed record RecordingEntry(string Key,string Vessel,string Identity,MarineArchiveInfo Info,DateTime? ResumeUtc,RecordingNote[] Notes)
{
    internal string Title=>Path.GetFileName(Info.Path);
    internal string Description=>$"{Vessel} · {Info.Start.ToLocalTime():g} · {Info.End-Info.Start:g} · {Info.Quality} · {Info.Gaps:N0} gaps";
    internal bool SameFile(string path)=>string.Equals(Info.Path,path,StringComparison.OrdinalIgnoreCase);
}

// Per-user sidecar. No recording directories are crawled on startup, and removing
// local history never removes an input file. A legacy file needs a content identity
// to restore a bookmark after a move.
internal sealed class RecordingLibrary(string? index)
{
    sealed record Store(int Version,RecordingEntry[] Entries);
    const int Capacity=200;
    readonly List<RecordingEntry> entries=[];
    internal IReadOnlyList<RecordingEntry> Entries=>entries;
    internal string? Error {get;private set;}
    internal static RecordingLibrary Create(bool persist)=>Load(!persist?null:Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"NMEA2000Diagnostics","recordings.v1.json"));
    internal static RecordingLibrary Load(string? path)
    {
        var result=new RecordingLibrary(path);
        if(path==null||!File.Exists(path))return result;
        try
        {
            using var input=File.OpenRead(path);
            if(input.Length>8*1024*1024)throw new IOException("Library index too large.");
            var saved=JsonSerializer.Deserialize<Store>(input);
            if(saved is not {Version:1,Entries.Length:<=Capacity})throw new InvalidDataException("Unsupported library version.");
            foreach(var e in saved.Entries)
            {
                if(e?.Info?.Path==null||!Path.IsPathFullyQualified(e.Info.Path)||e.Notes==null||e.Notes.Length>512||
                    e.Notes.Any(n=>n?.Text==null)||e.Info.Networks==null||e.Info.Protocols==null||
                    e.Key==null||e.Identity==null||!Guid.TryParse(e.Key,out _))throw new InvalidDataException("Invalid library item.");
                result.entries.Add(e);
            }
        }
        catch(Exception ex){result.entries.Clear();result.Error="History unavailable · "+ex.Message;}
        return result;
    }
    void Save()
    {
        if(index==null||Error!=null)return;
        var temp=index+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(index)!);
            using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.Write))
            {
                JsonSerializer.Serialize(output,new Store(1,entries.ToArray()));
                if(output.Length>8*1024*1024)throw new IOException("History limit reached.");
                output.Flush(true);
            }
            File.Move(temp,index,true);
        }
        catch(Exception ex){Error="Changes kept in memory only · "+ex.Message;}
        finally{try{if(File.Exists(temp))File.Delete(temp);}catch(IOException){}}
    }
    internal static (MarineArchiveInfo Info,string Identity) Read(string file)
    {
        var meta=MarineArchive.Inspect(file);
        if(meta.RunId!=Guid.Empty)return (meta,meta.RunId.ToString("N"));
        using var stream=File.OpenRead(meta.Path);
        return (meta,Convert.ToHexString(SHA256.HashData(stream)));
    }
    internal RecordingEntry Remember(MarineArchiveInfo info,string identity,string vessel,string? replacing=null,bool save=true)
    {
        var previous=entries.FirstOrDefault(e=>replacing==null?e.SameFile(info.Path):e.Key==replacing);
        if(replacing!=null&&(previous==null||identity==""||identity!=previous.Identity))
            throw new InvalidDataException("This is a different recording. Locate the original or add this as a separate recording.");
        if(previous?.Identity!=identity)previous=null;
        var item=new RecordingEntry(previous?.Key??Guid.NewGuid().ToString("N"),previous?.Vessel??vessel,identity,info,
            previous?.ResumeUtc,previous?.Notes??[]);
        entries.RemoveAll(e=>e.SameFile(info.Path)||e.Key==item.Key);
        entries.Insert(0,item);
        if(entries.Count>Capacity)entries.RemoveAt(Capacity);
        if(save)Save();return item;
    }
    internal void Update(string key,DateTime? cursor=null,RecordingNote? note=null)
    {
        int i=entries.FindIndex(e=>e.Key==key);
        if(i<0)return;
        var e=entries[i];
        if(note!=null&&(e.Notes.Length>=512||note.Text.Length>512||note.Utc<e.Info.Start||note.Utc>e.Info.End))
            throw new InvalidDataException("Bookmark outside the recording or notes limit reached.");
        entries[i]=e with {ResumeUtc=cursor??e.ResumeUtc,Notes=note==null?e.Notes:[..e.Notes,note]};
        Save();
    }
    internal void Commit()=>Save();
    internal void Remove(string? key){entries.RemoveAll(e=>key==null||e.Key==key);Save();}
    internal static string Summary(MarineArchiveInfo m)=>
        $"Recording summary\r\nDuration   {m.End-m.Start:g}\r\nPackets   {m.Packets:N0}\r\nParts   {m.Parts}\r\n"+
        $"Recorded gaps   {m.Gaps}\r\nQuality   {m.Quality}\r\nInput count   {m.Networks.Length}\r\n"+
        "Private filenames, times, identifiers, notes and raw payloads are omitted.";
}

internal sealed partial class MarineCentre
{
    RecordingLibrary library=new(null);
    RecordingBrowser? browser;
    string? openedRecord;
    string RecentRecordingLabel=>library.Entries.FirstOrDefault() is {} e?e.Title+" · "+e.Info.Quality:"";
    IEnumerable<(string Id,string Title,string Hint)> LibrarySearch()=>library.Entries.Select(e=>
        (e.Key,e.Title,e.Description+" · "+string.Join(", ",e.Info.Protocols.Concat(e.Info.Networks))));
    void OpenRecentRecording(){if(library.Entries.FirstOrDefault() is {} e)ReviewRecording(e,e.ResumeUtc);}
    void OpenLibrary()=>OpenLibrary(openedRecord);
    void OpenLibrary(string? id)
    {
        if(browser==null||browser.IsDisposed)
        {
            browser=new RecordingBrowser(this,library);
            AttachInspectionHeader(browser);
            browser.Show(this);
        }
        browser.Reload(id);
        browser.Activate();
    }
    void CloseLibrary(){browser?.Dispose();browser=null;}
    void SaveReplayPosition()
    {
        if(openedRecord!=null&&replay!=null&&run.Now>=replay.Start&&run.Now<=replay.End)
            library.Update(openedRecord,run.Now);
    }
    void RecordFinished(string path,string outcome,long packets,long bytes,long gaps,int parts,TimeSpan elapsed)
    {
        MarineArchiveInfo info;
        try{info=MarineArchive.Inspect(path);}
        catch(Exception)
        {
            var end=DateTime.UtcNow;
            info=new(path,Guid.Empty,end-elapsed,end,bytes,packets,gaps,parts,connections.Where(c=>c.Started).Select(c=>c.Options.Network).ToArray(),
                connections.Where(c=>c.Started).Select(c=>c.Options.Protocol).Distinct().ToArray(),outcome,false);
        }
        if(recordingFault!="")info=info with {Packets=packets,Bytes=bytes,Gaps=gaps,Parts=parts,Quality="Incomplete",Complete=false};
        var entry=library.Remember(info,info.RunId.ToString("N"),vesselName);
        if(browser is {IsDisposed:false})browser.Reload(entry.Key);
        refreshRecent?.Invoke();
    }
    void ReviewRecording(RecordingEntry entry,DateTime? cursor)
    {
        if(busy||closing)return;
        if(!File.Exists(entry.Info.Path)){OpenLibrary(entry.Key);Message("Recording missing · Locate the file or recover the set.",true);return;}
        if(bench.Running){Message("Stop the test bench before replay.",true);return;}
        if(receivers.Count>0&&MessageBox.Show(this,"Opening this recording will disconnect all live inputs, stop polling and finalize any open file. Continue?",
            "Finish and open",MessageBoxButtons.OKCancel,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
        OpenRecordingPaths([entry.Info.Path],false,false,cursor,entry);
    }
    internal void OpenRecordingPaths(string[] paths,bool align=false,bool benchAfter=false,DateTime? cursor=null,RecordingEntry? expected=null,bool investigate=false)
    {
        Execute(async()=>{
            Message("Loading recordings…");
            var loaded=await Task.Run(()=>{
                var next=FleetReplay.Open(paths,align,lifetime.Token);
                var metadata=paths.Select(RecordingLibrary.Read).ToArray();
                if(expected!=null&&expected.Identity!=metadata[0].Identity)
                    throw new InvalidDataException("This file has changed. Open it separately to start a new review.");
                return (next,metadata);
            });
            if(closing)return;
            if(receivers.Count!=0)
            {
                await StopInputs();
                if(recordingFault!=""){Message("Review the incomplete file before replacing this session.",true);return;}
            }
            Reset();
            mode=align?"Replay · aligned starts":"Replay · UTC";
            if(paths.Any(p=>Path.GetExtension(p).ToLowerInvariant() is ".txt" or ".nmea" or ".log"))mode+=" · estimated text timing";
            var found=loaded.metadata.Select(m=>library.Remember(m.Info,m.Identity,vesselName)).ToArray();
            openedRecord=found.Length==1?found[0].Key:null;
            replay=loaded.next;
            if(!align&&found.Length==1)await LoadRecordedMedia(found[0].Info);
            await Task.Run(()=>loaded.next.Advance(run,cursor??loaded.next.Start,token:lifetime.Token));
            if(closing)return;
            browser?.Hide();refreshRecent?.Invoke();
            Message($"{loaded.next.Count:N0} records · press Play or seek to a position.");Navigate(0);
            if(benchAfter)BeginInvoke(new Action(OpenBench));
            else if(investigate)BeginInvoke(new Action(()=>{if(!closing&&replay==loaded.next&&!busy)OpenStudy();}));
            else if(expected!=null&&cursor==null)BeginInvoke(new Action(()=>{if(!closing&&replay==loaded.next&&!busy&&!playing)TogglePlayback();}));
        });
    }

    sealed class RecordingBrowser : Form
    {
        readonly MarineCentre owner;
        readonly RecordingLibrary data;
        readonly TextBox filter=ViewUi.Entry("librarySearch","Find recordings by vessel, network, protocol or quality",400);
        readonly DataGridView list=new(){Name="libraryItems",Dock=DockStyle.Fill,ReadOnly=true,MultiSelect=false,RowHeadersVisible=false,
            AllowUserToAddRows=false,AllowUserToDeleteRows=false,BorderStyle=BorderStyle.None,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,
            SelectionMode=DataGridViewSelectionMode.FullRowSelect,AccessibleName="Recording history",EnableHeadersVisualStyles=false};
        readonly ListBox timeline=new(){Name="libraryTimeline",Dock=DockStyle.Fill,HorizontalScrollbar=true,AccessibleName="Timeline · select an event to seek",IntegralHeight=false};
        readonly TextBox details=new(){Multiline=true,ReadOnly=true,Dock=DockStyle.Fill,BorderStyle=BorderStyle.None,ScrollBars=ScrollBars.Vertical,AccessibleName="Recording details"};
        readonly Label result=Line("libraryResult");
        readonly FlowLayoutPanel controls=ViewUi.Tools("libraryTools");
        readonly CancellationTokenSource lifetime=new();
        CancellationTokenSource? scan;
        RecordingEntry? Current=>list.CurrentRow?.Tag as RecordingEntry;
        bool loading,working;
        Button resume=null!,mark=null!,recover=null!,locate=null!;
        internal RecordingBrowser(MarineCentre owner,RecordingLibrary data)
        {
            this.owner=owner;this.data=data;
            var s=owner.style;
            Name="fleetRecordingLibrary";Text="Recordings · local history";Font=owner.Font;StartPosition=FormStartPosition.CenterParent;
            AutoScaleMode=AutoScaleMode.Dpi;BackColor=s.Background;ForeColor=s.Ink;
            var area=Screen.FromControl(owner).WorkingArea;
            ClientSize=new(Math.Min(owner.P(990),area.Width-45),Math.Min(owner.P(650),area.Height-90));
            MinimumSize=new(Math.Min(owner.P(760),area.Width-25),Math.Min(owner.P(505),area.Height-40));
            var root=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=6,Padding=new(owner.P(14))};
            root.ColumnStyles.Add(new(SizeType.Percent,100));
            foreach(int h in new[]{0,-55,0,-45,0,34})root.RowStyles.Add(h==0?new(SizeType.AutoSize):h<0?new(SizeType.Percent,-h):new(SizeType.Absolute,owner.P(h)));
            var first=ViewUi.Tools("libraryTop");
            Button ActionButton(FlowLayoutPanel row,string name,string text,Action go)
            {
                var b=ViewUi.Button("library"+name,text,()=>{try{if(!working)go();}catch(Exception e){Report(e.Message,true);}});
                s.StyleButton(b);row.Controls.Add(b);b.Margin=new(0,0,owner.P(6),owner.P(4));return b;
            }
            first.Controls.Add(filter);filter.AccessibleName="Find recordings";
            ActionButton(first,"Open","Open recording…",()=>{if(owner.receivers.Count!=0){Report("Disconnect before opening a file or select a recent recording to finish and open.",true);return;}owner.OpenFiles();});
            ActionButton(first,"FolderAdd","Add folder…",AddFolder);
            ActionButton(first,"Clear","Clear history",()=>Forget(true));
            root.Controls.Add(first,0,0);
            list.BackgroundColor=list.GridColor=s.Surface;
            list.DefaultCellStyle=new(){BackColor=s.Surface,ForeColor=s.Ink,SelectionBackColor=s.Tint,SelectionForeColor=s.Ink,Padding=new(4)};
            list.ColumnHeadersDefaultCellStyle=new(){BackColor=s.Background,ForeColor=s.Ink};
            list.ColumnHeadersHeight=owner.P(34);list.RowTemplate.Height=owner.P(32);
            foreach(var (name,weight) in new[]{("Recording",25),("Vessel",15),("Start · local",19),("Duration",12),("Packets",11),("Quality",18)})
                list.Columns.Add(new DataGridViewTextBoxColumn{HeaderText=name,FillWeight=weight,SortMode=DataGridViewColumnSortMode.NotSortable});
            root.Controls.Add(list,0,1);
            var play=ActionButton(controls,"Play","Play",()=>Open(null));
            s.StyleButton(play,true);
            resume=ActionButton(controls,"Resume","Resume",()=>Open(Current?.ResumeUtc));
            ActionButton(controls,"Seek","Go to event",()=>{if(timeline.SelectedItem is EventItem e)Open(e.Utc);});
            mark=ActionButton(controls,"Bookmark","Add bookmark…",Bookmark);
            ActionButton(controls,"Compare","Compare…",Compare);
            ActionButton(controls,"Export","Export summary…",Export);
            root.Controls.Add(controls,0,2);
            var panes=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=2};
            panes.ColumnStyles.Add(new(SizeType.Percent,46));panes.ColumnStyles.Add(new(SizeType.Percent,54));
            panes.RowStyles.Add(new(SizeType.AutoSize));panes.RowStyles.Add(new(SizeType.Percent,100));
            panes.Controls.Add(ViewUi.Caption("Details"),0,0);panes.Controls.Add(ViewUi.Caption("Timeline · interruptions, faults and bookmarks"),1,0);
            panes.Controls.Add(details,0,1);panes.Controls.Add(timeline,1,1);
            foreach(var box in new Control[]{filter,details,timeline}){box.BackColor=s.Surface;box.ForeColor=s.Ink;}
            root.Controls.Add(panes,0,3);
            var more=ViewUi.Tools("libraryActions");
            recover=ActionButton(more,"Recover","Recover a copy…",Recover);
            locate=ActionButton(more,"Locate","Locate…",Locate);
            ActionButton(more,"Raw","Private copy…",ExportRaw);
            ActionButton(more,"Folder","Show in folder",()=>{
                if(Current is not {} e)return;
                var directory=Path.GetDirectoryName(e.Info.Path);
                if(directory==null||!Directory.Exists(directory))throw new IOException("Folder is unavailable.");
                Process.Start(new ProcessStartInfo(directory){UseShellExecute=true});
            });
            ActionButton(more,"Remove","Remove from history",()=>Forget(false));
            root.Controls.Add(more,0,4);root.Controls.Add(result,0,5);Controls.Add(root);
            filter.TextChanged+=(_,_)=>Reload();
            list.SelectionChanged+=(_,_)=>{if(!loading)Selection();};
            list.CellDoubleClick+=(_,e)=>{if(e.RowIndex>=0)Open(null);};
            timeline.DoubleClick+=(_,_)=>{if(timeline.SelectedItem is EventItem e)Open(e.Utc);};
            FormClosed+=(_,_)=>{owner.browser=null;};
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing&&!IsDisposed){lifetime.Cancel();scan?.Cancel();scan?.Dispose();lifetime.Dispose();}
            base.Dispose(disposing);
        }
        internal void Reload(string? id=null)
        {
            if(IsDisposed)return;
            loading=true;
            if(id!=null&&filter.TextLength>0){filter.Clear();loading=true;}
            list.Rows.Clear();
            int focus=0;
            foreach(var e in data.Entries)
            {
                var m=e.Info;
                if(!(e.Title+" "+e.Description+" "+string.Join(" ",m.Networks.Concat(m.Protocols))).Contains(filter.Text.Trim(),StringComparison.OrdinalIgnoreCase))continue;
                int index=list.Rows.Add(e.Title,e.Vessel,m.Start.ToLocalTime().ToString("g"),(m.End-m.Start).ToString((m.End-m.Start).Days>0?@"d\.hh\:mm\:ss":@"hh\:mm\:ss"),m.Packets.ToString("N0"),m.Quality+(m.MediaMask!=0?" · media":""));
                list.Rows[index].Tag=e;
                if(e.Key==id||e.SameFile(id??""))focus=index;
            }
            if(list.Rows.Count>0)list.CurrentCell=list[0,focus];
            loading=false;Selection();
        }
        void Report(string message,bool error=false)
        {
            result.Text=data.Error??message;result.ForeColor=error||data.Error!=null?owner.style.Error:owner.style.Muted;
        }
        sealed record EventItem(DateTime Utc,string Label)
        {
            public override string ToString()=>Utc.ToLocalTime().ToString("G")+"   "+Label;
        }
        async void Selection()
        {
            scan?.Cancel();scan?.Dispose();scan=null;
            timeline.Items.Clear();details.Clear();
            controls.Enabled=Current!=null;
            resume.Enabled=mark.Enabled=recover.Enabled=locate.Enabled=false;
            if(Current is not {} entry){Report("Open a recording to add it to this private history.");return;}
            var m=entry.Info;
            bool available=File.Exists(m.Path);
            locate.Enabled=true;
            recover.Enabled=m.Path.EndsWith(".marine",StringComparison.OrdinalIgnoreCase);
            mark.Enabled=available;
            resume.Enabled=entry.ResumeUtc!=null&&available;
            details.Text=$"{entry.Description}\r\n{m.Bytes/1048576d:0.##} MiB · {m.Parts} part(s) · {m.Packets:N0} packets\r\n"+
                string.Join(", ",m.Networks)+"\r\n"+string.Join(", ",m.Protocols)+"\r\n"+m.Path;
            if(!available){Report("File missing · Locate the original or recover the remaining parts.",true);return;}
            scan=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            var token=scan.Token;
            var items=entry.Notes.Select(n=>new EventItem(n.Utc,"Bookmark · "+n.Text)).ToList();
            items.Add(new(m.Start,"Start"));
            if(entry.ResumeUtc is {} utc)items.Add(new(utc,"Last viewed"));
            if(owner.openedRecord==entry.Key&&!owner.busy)
                items.AddRange(owner.run.Diagnostics.History.Select(f=>new EventItem(f.Started,"Finding · "+f.Check)));
            Report("Checking recording and indexing events…");
            try
            {
                var events=await Task.Run(()=>MarineArchive.Events(m.Path,token).Select(x=>new EventItem(x.Utc,x.Network+" · "+x.Detail)).ToArray(),token);
                if(token.IsCancellationRequested)return;
                items.AddRange(events);
                Report(events.Length==4096?"First 4,096 recorded events shown.":"Double-click an event to review it. Raw recording files may contain location and identity data.");
            }
            catch(Exception e){if(token.IsCancellationRequested)return;Report("Review failed · "+e.Message,true);}
            timeline.Items.AddRange(items.OrderBy(x=>x.Utc).Cast<object>().ToArray());
            if(timeline.Items.Count>0)timeline.SelectedIndex=0;
        }
        void Open(DateTime? time)
        {
            if(Current is not {} e||working||owner.busy)return;
            if(owner.openedRecord==e.Key&&owner.replay!=null){Hide();owner.SeekTo(time??owner.replay.Start,time==null?()=>owner.BeginInvoke(new Action(()=>{if(!owner.busy&&!owner.closing&&!owner.playing)owner.TogglePlayback();})):null);return;}
            owner.ReviewRecording(e,time);
        }
        void Bookmark()
        {
            if(Current is not {} e||owner.busy)return;
            DateTime stamp=e.Key==owner.openedRecord?owner.run.Now:(timeline.SelectedItem as EventItem)?.Utc??e.Info.Start;
            using var editor=new MarineEditor(owner.style,"Add bookmark",$"{stamp:u} · Stored in local history. The recording stays unchanged.","Add bookmark");
            var text=editor.Line("Note");text.MaxLength=512;
            if(!editor.Edit(this,()=>{if(string.IsNullOrWhiteSpace(text.Text))throw new ArgumentException("Enter a note.");}))return;
            data.Update(e.Key,note:new(stamp,text.Text.Trim()));Reload(e.Key);
        }
        void Forget(bool all)
        {
            if(!all&&Current==null)return;
            if(MessageBox.Show(this,"Remove "+(all?"all local history":"this entry")+" including its local bookmarks? Recording files are unchanged.",
                "Remove history",MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
            data.Remove(all?null:Current!.Key);Reload();owner.refreshRecent?.Invoke();
        }
        void ExportRaw()
        {
            if(Current is not {} e)return;
            if(MessageBox.Show(this,"This exports all raw messages from the selected recording. They may include locations, vessel identity and equipment details. Keep all parts and the index private. Continue?",
                "Private recording copy",MessageBoxButtons.OKCancel,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
            using var save=new SaveFileDialog{FileName=Path.GetFileNameWithoutExtension(e.Title)+"-copy.marine",Filter="Marine recording|*.marine"};
            if(save.ShowDialog(this)!=DialogResult.OK)return;
            string target=save.FileName;
            RunOperation("Writing private copy…",async token=>{
                var m=await Task.Run(()=>MarineArchive.Export(e.Info.Path,target,token),token);
                if(token.IsCancellationRequested)return;
                Reload(data.Remember(m,m.RunId.ToString("N"),e.Vessel).Key);owner.refreshRecent?.Invoke();
            });
        }
        void Export()
        {
            if(Current is not {} e)return;
            var text=RecordingLibrary.Summary(e.Info);
            if(MessageBox.Show(this,text+"\n\nSave this redacted summary?","Export preview",MessageBoxButtons.OKCancel)!=DialogResult.OK)return;
            using var save=new SaveFileDialog{FileName="Recording-summary.txt",Filter="Text|*.txt"};
            if(save.ShowDialog(this)!=DialogResult.OK)return;
            using var output=new StreamWriter(new FileStream(save.FileName,FileMode.CreateNew,FileAccess.Write));
            output.Write(text);Report("Summary exported.");
        }
        async void RunOperation(string progress,Func<CancellationToken,Task> action)
        {
            if(working)return;
            working=true;Report(progress);var token=lifetime.Token;
            try{await action(token);}
            catch(Exception e){if(!token.IsCancellationRequested)Report(e.GetBaseException().Message,true);}
            finally{working=false;}
        }
        void AddFolder()
        {
            using var picker=new FolderBrowserDialog{Description="Index recordings directly in this folder",UseDescriptionForTitle=true};
            if(picker.ShowDialog(this)!=DialogResult.OK)return;
            string folder=picker.SelectedPath,active=owner.writer==null?"":owner.recordingPath;
            RunOperation("Reading recording headers…",async token=>{
                var matches=await Task.Run(()=>{
                    var found=new List<(MarineArchiveInfo Info,string Identity)>();
                    int skipped=0;
                    foreach(var path in Directory.EnumerateFiles(folder,"*",SearchOption.TopDirectoryOnly))
                    {
                        token.ThrowIfCancellationRequested();
                        if(Path.GetExtension(path).ToLowerInvariant() is not (".marine" or ".nmea" or ".csv" or ".txt" or ".log")||
                            path.Equals(active,StringComparison.OrdinalIgnoreCase)||
                            System.Text.RegularExpressions.Regex.IsMatch(path,@"\.part[0-9]{5}\.marine$",System.Text.RegularExpressions.RegexOptions.IgnoreCase))continue;
                        try{found.Add(RecordingLibrary.Read(path));}
                        catch(Exception ex) when(ex is IOException or ArgumentException or InvalidOperationException or UnauthorizedAccessException or InvalidDataException or JsonException){skipped++;}
                        if(found.Count>=200)break;
                    }
                    return (found,skipped);
                },token);
                if(token.IsCancellationRequested)return;
                foreach(var m in matches.found.OrderBy(x=>x.Info.Start))
                    data.Remember(m.Info,m.Identity,owner.vesselName,save:false);
                data.Commit();Reload();owner.refreshRecent?.Invoke();
                Report($"Found {matches.found.Count} recording(s), skipped {matches.skipped} unreadable. Up to 200 per folder.");
            });
        }
        void Locate()
        {
            if(Current is not {} e)return;
            using var open=new OpenFileDialog{FileName=e.Title};
            if(open.ShowDialog(this)!=DialogResult.OK)return;
            string path=open.FileName;
            RunOperation("Checking recording identity…",async token=>{
                var m=await Task.Run(()=>RecordingLibrary.Read(path),token);
                if(token.IsCancellationRequested)return;
                Reload(data.Remember(m.Info,m.Identity,e.Vessel,e.Key).Key);owner.refreshRecent?.Invoke();
            });
        }
        void Recover()
        {
            if(Current is not {} e)return;
            using var save=new SaveFileDialog{FileName=Path.GetFileNameWithoutExtension(e.Title)+"-recovered.marine",Filter="Recovery copy|*.marine"};
            if(save.ShowDialog(this)!=DialogResult.OK)return;
            string target=save.FileName;
            RunOperation("Recovering valid ranges into a new recording…",async token=>{
                var m=await Task.Run(()=>MarineArchive.Recover(e.Info.Path,target,token),token);
                if(token.IsCancellationRequested)return;
                Reload(data.Remember(m,m.RunId.ToString("N"),e.Vessel).Key);owner.refreshRecent?.Invoke();
            });
        }
        void Compare()
        {
            if(Current is not {} e)return;
            var choices=data.Entries.Where(x=>x.Key!=e.Key).ToArray();
            if(choices.Length==0){Report("Open another recording first.");return;}
            var pick=new ContextMenuStrip();
            foreach(var other in choices)
                pick.Items.Add(other.Title.Replace("&","&&")+" · "+other.Info.Start.ToLocalTime().ToString("g"),null,(_,_)=>{
                    var answer=MessageBox.Show(this,"Align starts for this comparison? Choose No for overlapping UTC clocks. Only matching source keys and units are compared. Verify instrument identities independently.",
                        "Compare recordings",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question);
                    if(answer==DialogResult.Cancel)return;
                    RunOperation("Reading both recordings…",async token=>{
                        var report=await Task.Run(()=>CompareRecordings(e,other,answer==DialogResult.Yes,token),token);
                        if(token.IsCancellationRequested)return;
                        details.Text=report;Report("Comparison at the end of the common interval. Select another recording to reset.");
                    });
                });
            pick.Closed+=(_,_)=>pick.Dispose();
            pick.Show(controls,0,controls.Height);
        }
    }
    internal static string CompareRecordings(RecordingEntry a,RecordingEntry b,bool align,CancellationToken cancel)
    {
        var left=FleetReplay.Open([a.Info.Path],false,cancel);
        var right=FleetReplay.Open([b.Info.Path],false,cancel);
        var offset=align?right.Start-left.Start:TimeSpan.Zero;
        var until=left.End<right.End-offset?left.End:right.End-offset;
        if(until<left.Start||until+offset<right.Start)throw new IOException("No overlapping UTC time. Try aligning starts.");
        var one=new MarineRun();var two=new MarineRun();
        left.Advance(one,until,token:cancel);right.Advance(two,until+offset,token:cancel);
        var result=new StringBuilder($"{a.Title} → {b.Title}\r\n{(align?"Aligned starts":"UTC")} · offset {offset:g}\r\n{until:u} → {until+offset:u}\r\n");
        var pairs=from x in one.Signals where x.Value.HasValue
                  join y in two.Signals on new{x.Id,x.Unit,x.Protocol} equals new{y.Id,y.Unit,y.Protocol}
                  where y.Value.HasValue select (x,y);
        int matched=0;
        foreach(var (x,y) in pairs.Take(500))
        {
            matched++;
            result.Append($"{x.Network} · {x.Source} · {x.Metric}   {x.Value:0.###} → {y.Value:0.###} {x.Unit}   Δ {y.Value-x.Value:+0.###;-0.###;0}"+
                (x.Stale||y.Stale?" · stale":"")+"\r\n");
        }
        if(matched==0)result.Append("No numeric readings with matching source, protocol and unit.");
        if(matched==500)result.Append("Showing the first 500 matches.");
        return result.ToString();
    }
}
