using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    HistoryWindow? historyWindow;
    internal void OpenHistory()
    {
        if(busy||closing)return;
        if(historyWindow==null||historyWindow.IsDisposed)
        {
            historyWindow=new(this);
            historyWindow.Show(this);
        }
        else{historyWindow.WindowState=FormWindowState.Normal;historyWindow.Activate();}
    }
    internal sealed partial class HistoryWindow:Form
    {
        readonly MarineCentre owner;
        readonly string cache;
        readonly Label summary=Line("historyCoverage"),status=Line("historyStatus");
        readonly ComboBox key=ViewUi.Choice("historyMetric",210),network=ViewUi.Choice("historyInput",145),
            comparison=ViewUi.Choice("historyPredicate",98,"Any value","Below","Above");
        readonly TextBox number=ViewUi.Entry("historyThreshold","Value",80);
        readonly ComboBox unit=ViewUi.Choice("historyUnit",80);
        readonly CheckBox recurring=new(){Name="historyRecurring",Text="First per episode",AutoSize=true,Anchor=AnchorStyles.Left};
        readonly CheckBox interruptions=new(){Name="historyPauses",Text="Resumed after silence",AutoSize=true,Anchor=AnchorStyles.Left};
        readonly NumericUpDown separation=new(){Name="historySeparation",Minimum=1,Maximum=3600000,Value=1000,Enabled=false,AccessibleName="Episode separation in milliseconds"};
        readonly DateTimePicker from=Picker("From"),through=Picker("Through");
        readonly Button search,next,previous,cancel,locate,choose,folder,current,patterns,trend;
        readonly DataGridView table=new(){Name="historyResults",AccessibleName="Search results in UTC",ReadOnly=true,
            RowHeadersVisible=false,AllowUserToAddRows=false,AllowUserToDeleteRows=false,MultiSelect=false,AllowUserToResizeRows=false,
            Dock=DockStyle.Fill,SelectionMode=DataGridViewSelectionMode.FullRowSelect,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill};
        internal HistoryIndex? Index {get;private set;}
        CancellationTokenSource? active;
        HistoryQuery? shown;
        bool more;
        const int PageSize=50;
        HistoryHit? Hit=>table.CurrentRow?.Tag as HistoryHit;
        string? SelectedPath=>owner.library.Entries.FirstOrDefault(e=>e.Key==owner.openedRecord)?.Info.Path;
        static Label Line(string name)=>new(){Name=name,Dock=DockStyle.Fill,AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft};
        static DateTimePicker Picker(string title)=>new(){Name="history"+title,AccessibleName=title+" UTC",Format=DateTimePickerFormat.Custom,
            CustomFormat="yyyy-MM-dd HH:mm:ss",ShowCheckBox=true,Checked=false};
        internal HistoryWindow(MarineCentre owner,string? cacheDirectory=null)
        {
            this.owner=owner;var style=owner.style;
            cache=cacheDirectory??Path.Combine(WatchStartup.LocalRoot,"History");
            Name="historyWindow";Text="Search recording history   ·   Marine diagnostics";
            Font=owner.Font;StartPosition=FormStartPosition.CenterParent;AutoScaleMode=AutoScaleMode.Dpi;
            BackColor=style.Background;ForeColor=style.Ink;
            var bounds=Screen.FromControl(owner).WorkingArea;
            ClientSize=new(Math.Min(owner.P(1150),bounds.Width-40),Math.Min(owner.P(686),bounds.Height-88));
            MinimumSize=new(Math.Min(owner.P(810),bounds.Width-30),Math.Min(owner.P(555),bounds.Height-55));
            var body=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new(owner.P(14)),RowCount=7,ColumnCount=1,AutoScroll=true};
            body.ColumnStyles.Add(new(SizeType.Percent,100));
            foreach(int height in new[]{0,42,0,0,-1,35,0})body.RowStyles.Add(height==0?new(SizeType.AutoSize):
                height<0?new(SizeType.Percent,100):new(SizeType.Absolute,owner.P(height)));
            Controls.Add(body);
            void Bar(int row,params Control[] widgets)
            {
                var bar=ViewUi.Tools("historyBar"+row);
                bar.Controls.AddRange(widgets);ViewUi.StyleTools(bar,style);body.Controls.Add(bar,0,row);
            }
            choose=ViewUi.Button("historyFiles","Choose recordings…",SelectFiles);
            folder=ViewUi.Button("historyFolder","Watch folder…",SelectFolder);
            current=ViewUi.Button("historyCurrent","Current recording",()=>{if(SelectedPath is string path)Begin([path]);});
            cancel=ViewUi.Button("historyCancel","Cancel",()=>active?.Cancel());
            patterns=ViewUi.Button("historyPatterns","Recurring faults && conditions…",OpenPatterns);
            trend=ViewUi.Button("historyTrend","Signal trend…",OpenTrend);
            Bar(0,choose,folder,current,cancel,patterns);
            summary.Text="Choose one or more .marine files or a background watch folder. Private search indexes stay on this PC.";
            body.Controls.Add(summary,0,1);
            key.AccessibleName="Signal, message or event";network.AccessibleName="Network";comparison.AccessibleName="Value filter";
            key.Width=owner.P(228);network.Width=owner.P(154);comparison.Width=owner.P(105);number.Width=owner.P(86);
            separation.Width=owner.P(95);from.Width=through.Width=owner.P(200);
            search=ViewUi.Button("historySearch","Search",()=>Search(null));
            unit.AccessibleName="Unit";unit.Width=owner.P(85);
            Bar(2,network,key,unit,comparison,number,search);
            Bar(3,ViewUi.Caption("UTC"),from,ViewUi.Caption("to"),through,recurring,interruptions,separation,ViewUi.Caption("ms"));
            foreach(var pair in new[]{("UTC",190),("Network",110),("Signal or packet",170),("Value",105),("Sequence",85),("Recording",190)})
                table.Columns.Add(new DataGridViewTextBoxColumn{HeaderText=pair.Item1,FillWeight=pair.Item2,SortMode=DataGridViewColumnSortMode.NotSortable});
            table.RowTemplate.Height=owner.P(26);table.ColumnHeadersHeight=owner.P(32);table.BackgroundColor=style.Surface;
            table.GridColor=style.Line;table.DefaultCellStyle.BackColor=style.Surface;table.DefaultCellStyle.ForeColor=style.Ink;
            table.DefaultCellStyle.SelectionBackColor=style.Tint;table.DefaultCellStyle.SelectionForeColor=style.Accent;
            body.Controls.Add(table,0,4);body.Controls.Add(status,0,5);
            previous=ViewUi.Button("historyPrevious","Previous",()=>Page(-1));
            next=ViewUi.Button("historyNext","Next",()=>Page(1));
            locate=ViewUi.Button("historyLocate","Open at packet",Locate);
            Bar(6,previous,next,locate,trend);
            style.StyleButton(search,true);style.StyleButton(choose,true);
            table.SelectionChanged+=(_,_)=>RefreshActions();
            table.CellDoubleClick+=(_,e)=>{if(e.RowIndex>=0&&locate.Enabled)Locate();};
            comparison.SelectedIndexChanged+=(_,_)=>RefreshActions();
            recurring.CheckedChanged+=(_,_)=>{if(recurring.Checked)interruptions.Checked=false;RefreshActions();};
            interruptions.CheckedChanged+=(_,_)=>{if(interruptions.Checked)recurring.Checked=false;RefreshActions();};
            key.SelectedIndexChanged+=(_,_)=>{
                unit.Items.Clear();
                if(Index!=null)unit.Items.AddRange(Index.Streams.Where(s=>s.Key==key.Text).Select(s=>s.Unit).Distinct().ToArray());
                if(unit.Items.Count>0)unit.SelectedIndex=0;
                RefreshActions();
            };
            Activated+=(_,_)=>RefreshActions();
            status.Text="Episode search returns the first matching point after a break or an out-of-range value.";
            RefreshActions();
        }
        void RefreshActions()
        {
            bool idle=active==null;
            bool signal=key.SelectedItem is string k&&(k.StartsWith("metric:")||k.StartsWith("alarm:"));
            comparison.Enabled=signal&&idle&&!interruptions.Checked;
            unit.Visible=signal;
            number.Enabled=signal&&comparison.SelectedIndex>0&&idle;
            separation.Enabled=(recurring.Checked||interruptions.Checked)&&idle;
            choose.Enabled=folder.Enabled=idle;
            current.Enabled=idle&&SelectedPath?.EndsWith(".marine",StringComparison.OrdinalIgnoreCase)==true;
            cancel.Enabled=!idle;
            search.Enabled=patterns.Enabled=idle&&Index!=null;
            trend.Enabled=idle&&Index!=null&&signal;
            previous.Enabled=idle&&shown?.Offset>0;next.Enabled=idle&&more;
            locate.Enabled=idle&&Hit!=null;
        }
        void SelectFiles()
        {
            using var dialog=new OpenFileDialog{Title="Choose completed recordings",Filter="Marine recordings|*.marine",Multiselect=true};
            if(dialog.ShowDialog(this)==DialogResult.OK)Begin(dialog.FileNames);
        }
        void SelectFolder()
        {
            using var dialog=new FolderBrowserDialog{Description="Select a LongWatch folder with completed segments",UseDescriptionForTitle=true,
                SelectedPath=owner.background?.Current?.DirectoryPath??""};
            if(dialog.ShowDialog(this)==DialogResult.OK)Begin([],dialog.SelectedPath);
        }
        internal async void Begin(string[] paths,string? watch=null)
        {
            if(active!=null)return;
            using var source=new CancellationTokenSource();active=source;
            status.Text="Checking completed recordings…";RefreshActions();
            var progress=new Progress<HistoryProgress>(p=>{
                if(!IsDisposed&&active==source)status.Text=$"{p.Phase} · recording {p.Recording} of {p.Recordings} · {p.Rows:N0} rows processed";
            });
            bool loaded=false;
            try
            {
                var result=await Task.Run(()=>HistoryIndex.Build(watch==null?paths:LongWatch.ListSegments(watch).Select(s=>s.Path).ToArray(),
                    cache,source.Token,progress));
                if(IsDisposed||source.IsCancellationRequested)return;
                Index=result;shown=null;more=false;table.Rows.Clear();
                network.Items.Clear();key.Items.Clear();
                network.Items.Add("All networks");key.Items.Add("All packets");
                network.Items.AddRange(result.Streams.Select(s=>s.Network).Distinct().Order().ToArray());
                key.Items.AddRange(result.Streams.Select(s=>s.Key).Distinct().Order().ToArray());
                network.SelectedIndex=key.SelectedIndex=comparison.SelectedIndex=0;
                Set(from,result.Recordings.Min(r=>r.Start));Set(through,result.Recordings.Max(r=>r.End));
                summary.Text=$"{result.Recordings.Length:N0} files · {result.Rows:N0} rows · {result.Gaps:N0} gaps · {result.Uncertain:N0} uncertain times · {result.Rejected:N0} rejected"+
                    (result.Limited?" · Limited coverage":"")+(watch!=null?" · Completed segments only":"");
                loaded=true;
            }
            catch(OperationCanceledException){if(!IsDisposed)status.Text="Indexing canceled. Select the same files to resume.";}
            catch(Exception e){if(!IsDisposed)status.Text=e.Message;}
            finally{active=null;if(!IsDisposed)RefreshActions();}
            if(loaded)Search(null);
            static void Set(DateTimePicker picker,DateTime utc)
            {
                if(utc>=picker.MinDate&&utc<=picker.MaxDate)picker.Value=DateTime.SpecifyKind(utc,DateTimeKind.Unspecified);
                picker.Checked=false;
            }
        }
        void Page(int delta)
        {
            if(shown!=null)Search(shown with{Offset=checked(shown.Offset+PageSize*delta)});
        }
        HistoryQuery Filters()
        {
            double? below=null,above=null;
            if(number.Enabled)
            {
                if(!double.TryParse(number.Text,NumberStyles.Float,CultureInfo.CurrentCulture,out double n)&&
                   !double.TryParse(number.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out n)||!double.IsFinite(n))
                    throw new ArgumentException("Enter a numeric threshold in the signal's displayed units.");
                if(comparison.SelectedIndex==1)below=n;else above=n;
            }
            static DateTime Utc(DateTimePicker p)=>new(p.Value.Ticks/TimeSpan.TicksPerSecond*TimeSpan.TicksPerSecond,DateTimeKind.Utc);
            return new(Network:network.SelectedIndex>0?network.Text:null,Key:key.SelectedIndex>0?key.Text:null,
                From:from.Checked?Utc(from):null,Through:through.Checked?Utc(through).AddTicks(TimeSpan.TicksPerSecond-1):null,
                Below:below,Above:above,Recurring:recurring.Checked,QuietMs:(int)separation.Value,Limit:PageSize,Interruptions:interruptions.Checked,
                Unit:unit.SelectedItem as string);
        }
        async void Search(HistoryQuery? query)
        {
            if(active!=null||Index is not {} index)return;
            using var source=new CancellationTokenSource();
            try
            {
                query??=Filters();
                active=source;RefreshActions();status.Text="Searching indexed recordings…";
                var page=await Task.Run(()=>index.Search(query,source.Token));
                if(IsDisposed||source.IsCancellationRequested)return;
                table.Rows.Clear();shown=query;more=page.HasMore;
                var names=index.Recordings.ToDictionary(r=>r.Id,r=>Path.GetFileName(r.Path));
                foreach(var h in page.Items)
                    table.Rows[table.Rows.Add(h.Utc.ToString("yyyy-MM-dd HH:mm:ss.fff")+(h.Uncertain?" ?":""),h.Network,
                        h.Key,h.Value is double value?$"{value:G7} {h.Unit}":"",h.Sequence,names[h.Recording])].Tag=h;
                status.Text=page.Total==0?"No matches. Check coverage and filters.":$"{query.Offset+1:N0}–{query.Offset+page.Items.Length:N0} of {page.Total:N0} "+
                    (query.Recurring?"episode starts":"matches")+" · ? indicates uncertain timing";
                if(table.Rows.Count>0)table.CurrentCell=table.Rows[0].Cells[0];
            }
            catch(OperationCanceledException){if(!IsDisposed)status.Text="Search canceled.";}
            catch(Exception e){if(!IsDisposed)status.Text=e.Message;}
            finally{active=null;if(!IsDisposed)RefreshActions();}
        }
        void OpenPatterns()
        {
            if(Index is not {} index||active!=null)return;
            HistoryHit? selected=null;
            using var dialog=new RecurringWindow(index,owner.style,hit=>selected=hit);
            dialog.ShowDialog(this);
            if(selected!=null)LocateHit(selected);
        }
        void Locate(){if(Hit is {} hit)LocateHit(hit);}
        async void LocateHit(HistoryHit hit)
        {
            if(Index is not {} index||active!=null)return;
            using var source=new CancellationTokenSource();active=source;RefreshActions();
            try
            {
                await Task.Run(()=>index.Resolve(hit,source.Token));
                if(IsDisposed||source.IsCancellationRequested)return;
                if(owner.busy||owner.closing||owner.receivers.Count!=0||owner.bench.Running||owner.finalizing)
                    throw new InvalidOperationException("Finish the current operation and stop foreground inputs before replay.");
                if(!owner.PreserveJob())return;
                owner.OpenRecordingPaths([index.Recordings.Single(r=>r.Id==hit.Recording).Path],cursor:hit.Utc);
                Close();
            }
            catch(OperationCanceledException){}
            catch(Exception e){if(!IsDisposed)status.Text=e.Message;}
            finally{active=null;if(!IsDisposed)RefreshActions();}
        }
        protected override void Dispose(bool disposing){if(disposing)active?.Cancel();base.Dispose(disposing);}
    }
}
