using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    InstrumentWindow? panelReader;
    internal void CloseInstruments(){panelReader?.Close();panelReader=null;}
    internal void OpenInstruments()
    {
        if(closing)return;
        if(MediaSource==null)
        {
            MessageBox.Show(this,"Open an original recording with its media file or start a local preview in Camera & microphone… first.",
                "Inspect instrument panel",MessageBoxButtons.OK,MessageBoxIcon.Information);
            return;
        }
        if(panelReader==null||panelReader.IsDisposed||panelReader.Source!=MediaSource)
        {
            CloseInstruments();panelReader=new(this,MediaSource);panelReader.Show(this);
        }
        else{panelReader.WindowState=FormWindowState.Normal;panelReader.Activate();}
    }

    sealed class PanelImage:Control
    {
        Bitmap? frame;
        Point? start,current;
        internal Action<Rectangle>? Changed;
        internal Action<double>? Angle;
        internal string Message="Waiting for a frame…";
        [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
        internal Rectangle Selection{get;set;}
        internal Size Pixels=>frame?.Size??Size.Empty;
        internal void Replace(Bitmap? next)
        {
            frame?.Dispose();frame=next;Invalidate();
        }
        internal PanelImage()
        {
            Name="panelImage";AccessibleName="Camera frame. Drag over an instrument or use the pixel fields.";
            Dock=DockStyle.Fill;DoubleBuffered=true;ResizeRedraw=true;BackColor=Color.FromArgb(8,21,32);
            Cursor=Cursors.Cross;Margin=new(0,0,0,3);
        }
        Rectangle Fit()
        {
            if(frame==null)return Rectangle.Empty;
            double scale=Math.Min(Width/(double)frame.Width,Height/(double)frame.Height);
            int w=(int)(frame.Width*scale),h=(int)(frame.Height*scale);
            return new((Width-w)/2,(Height-h)/2,w,h);
        }
        Point Pixel(Point p)
        {
            var r=Fit();
            return new(Math.Clamp((p.X-r.Left)*Pixels.Width/Math.Max(1,r.Width),0,Pixels.Width),
                Math.Clamp((p.Y-r.Top)*Pixels.Height/Math.Max(1,r.Height),0,Pixels.Height));
        }
        static Rectangle Area(Point a,Point b)=>Rectangle.FromLTRB(Math.Min(a.X,b.X),Math.Min(a.Y,b.Y),Math.Max(a.X,b.X),Math.Max(a.Y,b.Y));
        protected override void OnMouseDown(MouseEventArgs e)
        {
            if(e.Button!=MouseButtons.Left||frame==null||!Fit().Contains(e.Location))return;
            var p=Pixel(e.Location);
            if(Angle!=null)
            {
                double x=p.X-Selection.Left-Selection.Width/2d,y=Selection.Top+Selection.Height/2d-p.Y;
                if(x*x+y*y>=9){var handler=Angle;Angle=null;handler(Math.Atan2(x,y)*180/Math.PI);}
                return;
            }
            Capture=true;start=current=p;Invalidate();
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            if(start==null||frame==null)return;
            current=Pixel(e.Location);Invalidate();
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            if(start is not {} a)return;
            start=null;Capture=false;
            if(frame!=null&&Area(a,Pixel(e.Location)) is {Width:>=8,Height:>=8} box)Changed?.Invoke(box);
            Invalidate();
        }
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);if(!Capture){start=null;Invalidate();}
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if(frame==null)
            {
                TextRenderer.DrawText(e.Graphics,Message,Font,ClientRectangle,Color.White,TextFormatFlags.HorizontalCenter|
                    TextFormatFlags.VerticalCenter|TextFormatFlags.WordBreak|TextFormatFlags.NoPrefix);return;
            }
            var fit=Fit();
            e.Graphics.DrawImage(frame,fit);
            var box=start is {} a&&current is {} b?Area(a,b):Selection;
            if(box.Width<1||box.Height<1)return;
            Rectangle r=new(fit.X+fit.Width*box.X/frame.Width,fit.Y+fit.Height*box.Y/frame.Height,
                fit.Width*box.Width/frame.Width,fit.Height*box.Height/frame.Height);
            using var shade=new Pen(Color.Black,4);
            using var mark=new Pen(Color.FromArgb(82,255,194),2){DashStyle=DashStyle.Dash};
            e.Graphics.DrawRectangle(shade,r);e.Graphics.DrawRectangle(mark,r);
            if(Angle!=null)
            {
                int x=r.X+r.Width/2,y=r.Y+r.Height/2;
                e.Graphics.DrawLine(Pens.White,x-10,y,x+10,y);e.Graphics.DrawLine(Pens.White,x,y-10,x,y+10);
            }
        }
        protected override void Dispose(bool disposing){if(disposing)frame?.Dispose();base.Dispose(disposing);}
    }

    sealed class InstrumentWindow:Form
    {
        readonly MarineCentre owner;
        readonly ViewStyle style;
        readonly bool live;
        readonly System.Windows.Forms.Timer pulse=new(){Interval=200};
        readonly CancellationTokenSource lifetime=new();
        CancellationTokenSource? active;
        internal IMediaSource Source{get;}
        readonly PanelImage image=new();
        readonly Label current=LabelFor("panelCurrent"),message=LabelFor("panelMessage"),result=LabelFor("panelSummary");
        readonly ComboBox kind=ViewUi.Choice("panelKind",248),signal=ViewUi.Choice("panelSignal",248);
        readonly TextBox x=Field("X","0"),y=Field("Y","0"),w=Field("Width","0"),h=Field("Height","0"),
            min=Field("Minimum","0"),max=Field("Maximum","100"),a=Field("AngleFrom","-135"),b=Field("AngleTo","135"),
            digits=Field("Digits","3"),decimals=Field("Decimals","1"),threshold=Field("Threshold","0.4"),frequency=Field("Frequency","0"),
            tolerance=Field("Tolerance","0.1");
        readonly CheckBox dark=new(){Name="panelDark",Text="Dark marks on a light face",AutoSize=true};
        readonly NumericUpDown lookback=new(){Name="panelSeconds",Minimum=1,Maximum=30,Value=5,Width=62,Margin=new(0,3,7,0)};
        readonly DataGridView table=new(){Name="panelResults",Dock=DockStyle.Fill,ReadOnly=true,RowHeadersVisible=false,
            AllowUserToAddRows=false,AllowUserToDeleteRows=false,MultiSelect=false,BorderStyle=BorderStyle.None,
            AllowUserToResizeRows=false,SelectionMode=DataGridViewSelectionMode.FullRowSelect,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill};
        readonly TableLayoutPanel fields=new(){Dock=DockStyle.Top,AutoSize=true,ColumnCount=2};
        readonly Dictionary<Control,(Control Caption,Control Bar)> groups=[];
        readonly Button open,save,example,scan,cancel,play;
        readonly List<string> modes=[];
        string Mode=>modes[kind.SelectedIndex];
        bool Audio=>Mode=="audio";
        bool loading,reading;
        bool Alive=>!IsDisposed&&!Disposing&&!owner.closing&&Source==owner.MediaSource;
        DateTime previous;
        int revision;
        static TextBox Field(string name,string value)=>new(){Name="panel"+name,AccessibleName=name,Text=value,Width=66,Margin=new(0,4,7,4)};
        static Label LabelFor(string name)=>new(){Name=name,Dock=DockStyle.Fill,UseMnemonic=false,TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true};
        int P(int n)=>owner.P(n);
        sealed record Signal(MarineValue Value)
        {
            public override string ToString()=>$"{Value.Network} · {Value.Metric} · {Value.Source} [{Value.Unit}]";
        }
        internal InstrumentWindow(MarineCentre owner,IMediaSource source)
        {
            this.owner=owner;Source=source;style=owner.style;live=owner.feed!=null;
            Name="panelWindow";Text="Inspect instrument panel   ·   Marine diagnostics";Font=owner.Font;
            AutoScaleMode=AutoScaleMode.Dpi;StartPosition=FormStartPosition.CenterParent;ShowInTaskbar=false;
            BackColor=style.Background;ForeColor=style.Ink;
            var screen=Screen.FromControl(owner).WorkingArea;
            ClientSize=new(Math.Min(P(1120),screen.Width-44),Math.Min(P(777),screen.Height-87));
            MinimumSize=new(Math.Min(P(880),screen.Width-48),Math.Min(P(574),screen.Height-55));
            var body=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new(P(16)),RowCount=7,ColumnCount=1};
            body.ColumnStyles.Add(new(SizeType.Percent,100));
            foreach(int height in new[]{0,-69,45,0,44,-31,0})
                body.RowStyles.Add(height==0?new(SizeType.AutoSize):height>0?new(SizeType.Absolute,P(height)):new(SizeType.Percent,-height));
            Button B(string id,string label,Action action,bool primary=false)
            {
                var button=ViewUi.Button("panel"+id,label,action);style.StyleButton(button,primary);return button;
            }
            var bar=ViewUi.Tools("panelTools");
            if((owner.MediaMask&1)!=0)
            {
                modes.AddRange(["dial","digits","ocr","lamp","brightness","display"]);
                kind.Items.AddRange(["Analog dial","Seven-segment display","Printed digits · OCR","Indicator lamp","Brightness","Screen activity"]);
            }
            if((owner.MediaMask&2)!=0||modes.Count==0){modes.Add("audio");kind.Items.Add("Alarm sound");}
            kind.SelectedIndex=0;kind.Width=P(202);
            bar.Controls.AddRange([ViewUi.Caption("Measure"),kind,
                example=B("Example","Use boat example",Example),open=B("Open","Open profile…",OpenProfile),save=B("Save","Save profile…",SaveProfile),
                B("Back","−100 ms",()=>Step(-100)),play=B("Play","Play",()=>{if(!owner.busy)owner.TogglePlayback();}),B("Next","+100 ms",()=>Step(100))]);
            if(live)foreach(Control c in bar.Controls)if(c.Name is "panelPlay" or "panelBack" or "panelNext")c.Visible=false;
            body.Controls.Add(bar,0,0);
            var upper=new TableLayoutPanel{Dock=DockStyle.Fill,RowCount=1,ColumnCount=2,Margin=Padding.Empty};
            upper.ColumnStyles.Add(new(SizeType.Percent,100));upper.ColumnStyles.Add(new(SizeType.Absolute,P(446)));
            upper.RowStyles.Add(new(SizeType.Percent,100));
            var view=new TableLayoutPanel{ColumnCount=1,RowCount=2,Dock=DockStyle.Fill,Margin=new(0,P(3),P(15),0)};
            view.ColumnStyles.Add(new(SizeType.Percent,100));view.RowStyles.Add(new(SizeType.Percent,100));view.RowStyles.Add(new(SizeType.Absolute,P(46)));
            current.Font=new Font(Font,FontStyle.Bold);current.ForeColor=style.Accent;
            view.Controls.Add(image,0,0);view.Controls.Add(current,0,1);upper.Controls.Add(view,0,0);
            var scroll=new Panel{AutoScroll=true,Dock=DockStyle.Fill};
            fields.ColumnStyles.Add(new(SizeType.Absolute,P(128)));fields.ColumnStyles.Add(new(SizeType.Percent,100));
            scroll.Controls.Add(fields);upper.Controls.Add(scroll,1,0);body.Controls.Add(upper,0,1);
            void Row(string caption,params Control[] choices)
            {
                int row=fields.RowCount++;fields.RowStyles.Add(new(SizeType.AutoSize));
                var label=ViewUi.Caption(caption);label.ForeColor=style.Muted;
                var group=ViewUi.Tools($"panelRow{row}");group.Padding=new(0,0,0,P(3));
                foreach(var c in choices)
                {
                    if(c is TextBox or ComboBox){c.BackColor=style.Surface;c.ForeColor=style.Ink;}
                    if(c is TextBox)c.Width=P(62);
                    group.Controls.Add(c);groups[c]=(label,group);
                }
                fields.Controls.Add(label,0,row);fields.Controls.Add(group,1,row);
            }
            Row("X, Y, width, height",x,y,w,h);
            Row("Scale values",min,ViewUi.Caption("to"),max);
            Row("Angles (°)",a,b);
            Row("Set from image",B("SetStart","Pick start",()=>Pick(a)),B("SetEnd","Pick end",()=>Pick(b)));
            Row("Digits",digits,ViewUi.Caption("Decimals"),decimals);
            Row("Contrast",dark);
            Row("Light threshold",threshold,ViewUi.Caption("0.01 to 1"));
            Row("Tone (Hz)",frequency,ViewUi.Caption("0 for any frequency"));
            signal.Width=P(268);signal.DropDownWidth=P(575);
            Row("Compare with",signal);
            signal.Items.Add("No bus comparison");
            RefreshSignals();
            signal.DropDown+=(_,_)=>RefreshSignals();
            signal.SelectedIndex=0;
            Row("Tolerance",tolerance,ViewUi.Caption("in the selected unit"));
            body.Controls.Add(message,0,2);
            var period=ViewUi.Tools("panelPeriod");
            lookback.Width=P(62);
            period.Controls.AddRange([ViewUi.Caption("Review last"),lookback,ViewUi.Caption("seconds up to the cursor"),
                scan=B("Scan","Analyze interval",Analyze,true),cancel=B("Cancel","Cancel",()=>active?.Cancel()),
                ViewUi.Caption("Double-click an observation to locate it in replay.")]);
            cancel.Visible=false;body.Controls.Add(period,0,3);body.Controls.Add(result,0,4);
            result.Text="Choose an interval to measure changes over time.";result.ForeColor=style.Muted;
            table.BackgroundColor=style.Surface;table.GridColor=style.Line;table.DefaultCellStyle.BackColor=style.Surface;
            table.DefaultCellStyle.ForeColor=style.Ink;table.RowTemplate.Height=P(24);
            foreach(var pair in new[]{("UTC",100),("Reading",120),("Confidence",110),("Bus reading",150),("Error",85),("Evidence",320)})
            {
                int col=table.Columns.Add(pair.Item1,pair.Item1);table.Columns[col].FillWeight=pair.Item2;
                table.Columns[col].SortMode=DataGridViewColumnSortMode.NotSortable;
            }
            table.CellDoubleClick+=(_,e)=>{if(e.RowIndex>=0&&table.Rows[e.RowIndex].Tag is DateTime t)Locate(t);};
            body.Controls.Add(table,0,5);
            var footer=ViewUi.Tools("panelFooter");
            var close=B("Close","Close",Close);CancelButton=close;
            footer.Controls.AddRange([close,ViewUi.Caption("Estimates depend on framing, calibration and sample spacing. Check against an independent instrument.")]);
            body.Controls.Add(footer,0,6);Controls.Add(body);
            foreach(var box in groups.Keys.OfType<TextBox>())box.TextChanged+=(_,_)=>Changed();
            dark.CheckedChanged+=(_,_)=>Changed();signal.SelectedIndexChanged+=(_,_)=>Changed();
            lookback.ValueChanged+=(_,_)=>Changed();
            kind.SelectedIndexChanged+=(_,_)=>{Configure();Changed();};
            image.Changed=box=>{
                loading=true;x.Text=box.X.ToString();y.Text=box.Y.ToString();w.Text=box.Width.ToString();h.Text=box.Height.ToString();loading=false;Changed();
            };
            Configure();
            pulse.Tick+=(_,_)=>RefreshView();Shown+=(_,_)=>{pulse.Start();RefreshView();};
            FormClosed+=(_,_)=>{if(owner.panelReader==this)owner.panelReader=null;};
        }
        void Locate(DateTime t)
        {
            if(!owner.busy&&owner.replay is {} r&&t>=r.Start&&t<=r.End)owner.SeekTo(t);
        }
        void Step(int ms)
        {
            if(!owner.busy&&owner.replay is {} r)
                Locate(new(Math.Clamp(owner.run.Now.Ticks+ms*TimeSpan.TicksPerMillisecond,r.Start.Ticks,r.End.Ticks),DateTimeKind.Utc));
        }
        void Configure()
        {
            void ShowGroup(Control c,bool visible){var g=groups[c];g.Caption.Visible=g.Bar.Visible=visible;}
            fields.SuspendLayout();
            bool dial=Mode=="dial",number=Mode is "digits" or "ocr",numeric=dial||number;
            ShowGroup(x,!Audio);ShowGroup(min,dial);ShowGroup(a,dial);ShowGroup(groups.Keys.Single(c=>c.Name=="panelSetStart"),dial);
            ShowGroup(digits,number);ShowGroup(dark,!Audio);
            ShowGroup(threshold,Mode is "lamp" or "display" or "audio");
            groups[threshold].Caption.Text=Audio?"Minimum peak":"Light threshold";
            ShowGroup(frequency,Audio);ShowGroup(signal,numeric);ShowGroup(tolerance,numeric);
            example.Enabled=Mode!="ocr";open.Enabled=save.Enabled=!Audio;
            lookback.Maximum=Audio?60:30;
            fields.ResumeLayout();
            Help();
        }
        void Help()
        {
            message.ForeColor=style.Muted;
            message.Text=Mode switch {
                "audio"=>"Set a peak from 0.01 to 1. Filter an alarm by dominant frequency or use zero for all sounds. No sound will play.",
                "dial"=>"Drag a square centered on the pivot. Enter the scale limits and pick their directions on the image. Angles increase clockwise from straight up.",
                "digits" or "ocr"=>"Drag a tight rectangle around one line of digits. Enter digit count and decimal places. Verify recognition and units before comparing.",
                "lamp"=>"Drag over the indicator. Set a brightness threshold from 0.01 to 1 and verify the result in both states.",
                "display"=>"Drag around the screen. Analyze several seconds for unchanged images, blank intervals and possible restarts.",
                _=>"Drag around the area to measure. Keep framing and exposure steady for comparison."};
        }
        void Changed()
        {
            if(loading)return;
            revision++;previous=default;image.Angle=null;active?.Cancel();
            table.Rows.Clear();result.Text="Select Analyze interval to update the measurement history.";
            current.Text="";Help();image.Invalidate();
        }
        void Pick(TextBox target)
        {
            if(image.Selection.Width<8||image.Pixels.IsEmpty){Error("Drag around a dial before picking its scale.");return;}
            message.ForeColor=style.Accent;message.Text="Click the mark for the "+(target==a?"start":"end")+" of the scale. The crosshair marks the pivot.";
            image.Angle=degrees=>{target.Text=Math.Round(degrees,2).ToString();Help();image.Invalidate();};
            image.Invalidate();
        }
        static int Whole(TextBox box)=>int.TryParse(box.Text,out int n)?n:throw new ArgumentException("Check "+box.AccessibleName+".");
        static double Real(TextBox box)
        {
            if((double.TryParse(box.Text,NumberStyles.Float,CultureInfo.CurrentCulture,out var n)||
                double.TryParse(box.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out n))&&double.IsFinite(n))return n;
            throw new ArgumentException("Check "+box.AccessibleName+".");
        }
        InstrumentRegion RegionForFrame()
        {
            bool dial=Mode=="dial",number=Mode is "digits" or "ocr";
            var region=new InstrumentRegion(Mode,Whole(x),Whole(y),Whole(w),Whole(h),dial?Real(min):0,dial?Real(max):100,
                dial?Real(a):-135,dial?Real(b):135,number?Whole(digits):3,number?Whole(decimals):1,dark.Checked,
                Mode is "lamp" or "display"?Real(threshold):.4);
            region.Validate();return region;
        }
        void LoadRegion(InstrumentRegion region)
        {
            region.Validate();
            int i=modes.IndexOf(region.Kind);
            if(i<0)throw new InvalidDataException("This calibration requires video.");
            loading=true;
            kind.SelectedIndex=i;x.Text=region.X.ToString();y.Text=region.Y.ToString();w.Text=region.Width.ToString();h.Text=region.Height.ToString();
            min.Text=region.Minimum.ToString("R");max.Text=region.Maximum.ToString("R");
            a.Text=region.AngleFrom.ToString("R");b.Text=region.AngleTo.ToString("R");digits.Text=region.Digits.ToString();
            decimals.Text=region.Decimals.ToString();dark.Checked=region.Dark;threshold.Text=region.Threshold.ToString("R");
            loading=false;Configure();Changed();
        }
        void RefreshSignals()
        {
            if(owner.busy||signal.Items.Count>=2049)return;
            var known=signal.Items.OfType<Signal>().Select(item=>item.Value.Id).ToHashSet();
            signal.Items.AddRange(owner.run.Signals.Where(v=>!v.Tentative&&v.Value.HasValue&&known.Add(v.Id))
                .OrderBy(v=>v.Metric).Take(2049-signal.Items.Count).Select(v=>new Signal(v)).ToArray());
        }
        void Example()
        {
            if(Audio){threshold.Text="0.1";frequency.Text="880";return;}
            if(InstrumentRegion.Example.FirstOrDefault(e=>e.Kind==Mode) is not {} region)return;
            LoadRegion(region);RefreshSignals();
            var candidates=signal.Items.OfType<Signal>().Where(v=>v.Value.Network=="Bridge"&&v.Value.Metric=="battery.voltage").Take(2).ToArray();
            if(Mode is "dial" or "digits"&&candidates.Length==1)signal.SelectedItem=candidates[0];
            message.Text="Example for the generated 640 × 360 boat panel. Verify the selected area and bus input.";
        }
        void OpenProfile()
        {
            using var file=new OpenFileDialog{Title="Open a local panel calibration",Filter="Panel calibration (*.json)|*.json"};
            if(file.ShowDialog(this)!=DialogResult.OK)return;
            try{LoadRegion(PanelMeasurement.ReadProfile(file.FileName));}
            catch(Exception e){Error(e.Message);}
        }
        void SaveProfile()
        {
            try
            {
                var region=RegionForFrame();
                using var file=new SaveFileDialog{Title="Save a new calibration",FileName="panel.json",Filter="Panel calibration (*.json)|*.json"};
                if(file.ShowDialog(this)!=DialogResult.OK)return;
                PanelMeasurement.SaveProfile(file.FileName,region);message.Text="Calibration saved. The file contains no media or bus data.";
            }
            catch(Exception e){Error(e.Message);}
        }
        void Error(string text){message.ForeColor=style.Error;message.Text=text;}
        DateTime CursorTime()=>live?DateTime.UtcNow:owner.run.Now;
        async void RefreshView()
        {
            if(!Alive){if(!IsDisposed)Close();return;}
            if(owner.busy||reading)return;
            play.Text=owner.playing?"Pause":"Play";
            var t=CursorTime();
            if(t==previous)return;
            int request=revision;
            previous=t;reading=true;
            Bitmap? bitmap=null;
            try
            {
                if(Audio)
                {
                    image.Selection=Rectangle.Empty;
                    image.Message="Microphone analysis"+Environment.NewLine+"Use Analyze interval to inspect alarm pulses.";
                    image.Replace(null);
                    current.Text=$"{t:HH:mm:ss.fff} UTC · {(live?"Live":"Replay")}";return;
                }
                bool calibrated=false;
                InstrumentRegion? box=null;
                if(w.Text!="0"&&h.Text!="0")
                {
                    try{box=RegionForFrame();calibrated=true;}
                    catch(Exception e){current.Text=e.Message;}
                }
                image.Selection=box==null?Rectangle.Empty:new(box.X,box.Y,box.Width,box.Height);
                var token=lifetime.Token;
                var target=live?t.AddMilliseconds(-(owner.feed?.VideoDelayMs??0)):t;
                var sample=await Task.Run(()=>MediaReview.Current(Source,MediaKind.Video,target,live),token);
                if(!Alive||request!=revision)return;
                if(sample==null)
                {
                    image.Message="No current frame at this time.";image.Replace(null);current.Text=$"{t:HH:mm:ss.fff} UTC · no video";return;
                }
                InstrumentReading? observation=null;
                bitmap=await Task.Run(()=>MediaReview.Decode(sample),token);
                if(!Alive||request!=revision)return;
                if(box!=null&&(box.X+box.Width>bitmap.Width||box.Y+box.Height>bitmap.Height))
                {
                    image.Selection=Rectangle.Empty;image.Replace(bitmap);bitmap=null;
                    current.Text="Calibration extends outside this image. Drag to select a new area.";return;
                }
                if(box!=null)observation=await Task.Run(()=>InstrumentReader.Read(sample,box),token);
                if(!Alive||request!=revision)return;
                image.Replace(bitmap);bitmap=null;
                if(observation!=null)
                {
                    current.ForeColor=observation.Reliable?style.Accent:style.Warn;
                    current.Text=$"{sample.Utc:HH:mm:ss.fff} UTC · {PanelMeasurement.Display(observation)} · {observation.Confidence:P0}"+
                        (observation.Reliable?"":" · Check reading")+Environment.NewLine+observation.Note;
                }
                else if(!calibrated&&(w.Text=="0"||h.Text=="0"))
                {
                    current.ForeColor=style.Accent;
                    current.Text=$"{sample.Utc:HH:mm:ss.fff} UTC · {image.Pixels.Width} × {image.Pixels.Height} · Drag over the instrument";
                }
            }
            catch(Exception e)
            {
                if(Alive&&request==revision){image.Replace(null);current.Text=e.Message;current.ForeColor=style.Error;}
            }
            finally{bitmap?.Dispose();reading=false;}
        }
        async void Analyze()
        {
            if(active!=null||owner.busy||!Alive)return;
            int request=revision;
            using var work=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            var token=work.Token;
            active=work;scan.Enabled=false;cancel.Visible=true;table.Rows.Clear();
            result.ForeColor=style.Muted;result.Text="Reviewing the selected interval…";
            try
            {
                if(!live&&owner.playing)owner.TogglePlayback();
                var through=CursorTime();
                if(live&&owner.feed is {} feed)through=through.AddMilliseconds(-(Audio?feed.AudioDelayMs:feed.VideoDelayMs));
                var from=through.AddSeconds(-(double)lookback.Value);
                if(owner.replay is {} recording&&from<recording.Start)from=recording.Start;
                if(through<=from)throw new ArgumentException("Advance the recording before measuring the preceding interval.");
                bool sound=Audio;
                PanelResult output;
                if(sound)
                {
                    double peak=Real(threshold),hz=Real(frequency);
                    if(peak is <.01 or >1||hz!=0&&hz is <30 or >7900)throw new ArgumentException("Use 0.01–1 peak and 30–7900 Hz or zero.");
                    output=await Task.Run(()=>PanelMeasurement.Audio(InstrumentReader.Sound(Source,from,through,peak,hz==0?null:hz,token)),token);
                }
                else
                {
                    var region=RegionForFrame();
                    var match=Mode is "dial" or "ocr" or "digits"?(signal.SelectedItem as Signal)?.Value:null;
                    if(match!=null)match=owner.run.Signals.FirstOrDefault(v=>v.Id==match.Id)??match;
                    double margin=match==null?0:Real(tolerance);
                    if(margin<0)throw new ArgumentException("Tolerance must be nonnegative.");
                    var data=match==null?null:StudySource.Capture(owner.run,owner.replay);
                    output=await Task.Run(()=>{
                        var samples=InstrumentReader.Scan(Source,region,from,through,token);
                        StudySlice? bus=null;
                        if(data!=null)try{bus=data.Scan(token,from.AddSeconds(-1),through);}catch(InvalidDataException){}
                        return PanelMeasurement.Compare(samples,region,bus,match,margin,token);
                    },token);
                }
                token.ThrowIfCancellationRequested();
                if(!Alive||request!=revision)return;
                result.Text=$"{from:HH:mm:ss.fff}–{through:HH:mm:ss.fff} UTC · {output.Summary}";
                result.ForeColor=style.Accent;
                table.Columns[1].HeaderText=sound?"Frequency":"Reading";table.Columns[2].HeaderText=sound?"Coverage":"Confidence";
                table.Columns[3].HeaderText=sound?"Duration":"Bus reading";table.Columns[4].HeaderText=sound?"Peak":"Error";
                foreach(var row in output.Rows)
                {
                    int i=table.Rows.Add(row.Utc.ToString("HH:mm:ss.fff"),row.Observed,row.Quality,row.Expected,row.Error,row.Note);
                    table.Rows[i].Tag=row.Utc;
                }
            }
            catch(OperationCanceledException){if(Alive&&request==revision)result.Text="Analysis canceled.";}
            catch(Exception e){if(Alive&&request==revision){result.ForeColor=style.Error;result.Text=e.Message;}}
            finally
            {
                active=null;
                if(Alive){scan.Enabled=true;cancel.Visible=false;}
            }
        }
        protected override void Dispose(bool disposing)
        {
            if(disposing&&!IsDisposed){pulse.Dispose();lifetime.Cancel();lifetime.Dispose();}
            base.Dispose(disposing);
        }
    }
}
