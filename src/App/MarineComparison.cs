using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    Form? comparisonWindow;
    Action? refreshComparison;
    void CloseComparison()=>comparisonWindow?.Close();
    void UpdateComparison()=>refreshComparison?.Invoke();
    void OpenComparison()
    {
        if(comparisonWindow!=null){comparisonWindow.Activate();return;}
        var window=comparisonWindow=new Form{Name="fleetComparison",Text="Compare pinned charts",Font=Font,BackColor=style.Background,
            ForeColor=style.Ink,ShowInTaskbar=ShowInTaskbar,StartPosition=FormStartPosition.CenterParent,
            ClientSize=new(P(940),P(510)),MinimumSize=new(P(640),P(340))};
        if(Location.X< -10000){window.StartPosition=FormStartPosition.Manual;window.Location=Location;}
        var board=new FlowLayoutPanel{Name="chartRows",Dock=DockStyle.Fill,AutoScroll=true,FlowDirection=FlowDirection.TopDown,WrapContents=false};
        var toolbar=ViewUi.Tools("chartTime");
        toolbar.Padding=new(P(8));
        var cursor=new TrackBar{Name="chartCursor",AccessibleName="Shared time cursor",Minimum=0,Maximum=1000,Value=1000,
            TickStyle=TickStyle.None,AutoSize=false,Height=P(31),Width=P(200),LargeChange=25};
        var instant=ViewUi.Caption("");
        var follow=ViewUi.Button("chartLatest","Follow latest",()=>{cursor.Value=cursor.Maximum;UpdateComparison();});
        toolbar.Controls.AddRange([follow,cursor,instant]);
        ViewUi.StyleTools(toolbar,style);
        window.Controls.Add(board);window.Controls.Add(toolbar);
        AttachInspectionHeader(window);
        DateTime? fixedCursor=null;
        DateTime left=default,right=default;
        void Reveal(string? key)
        {
            if(busy||closing||key==null)return;
            ViewEvidence(key);Activate();
        }
        void Align()
        {
            long span=(right-left).Ticks;
            DateTime current=fixedCursor??right;
            bool lost=current<left;
            if(lost||current>right)current=left;
            cursor.Value=span<=0?1000:(int)((current-left).Ticks*1000d/span);
            instant.Text=(lost?"Cursor expired · ":"")+$"{Stamp(current)} UTC · Sampled data · Independent scales";
            foreach(ComparisonPanel row in board.Controls)row.ShowCursor(left,right,current,run.Diagnostics.Rules.StaleSeconds);
        }
        cursor.Scroll+=(_,_)=>{fixedCursor=left.AddTicks((long)((right-left).Ticks*(cursor.Value/1000d)));Align();};
        follow.Click+=(_,_)=>{fixedCursor=null;Align();};
        void Fit()
        {
            foreach(Control item in board.Controls)
                item.Width=Math.Max(P(240),board.ClientSize.Width-SystemInformation.VerticalScrollBarWidth-P(14));
        }
        board.SizeChanged+=(_,_)=>Fit();
        refreshComparison=()=>{
            if(pins.Count==0){window.Close();return;}
            left=DateTime.MaxValue;right=DateTime.MinValue;
            board.SuspendLayout();
            try
            {
                while(board.Controls.Count>pins.Count)board.Controls[^1].Dispose();
                for(int i=0;i<pins.Count;i++)
                {
                    if(i==board.Controls.Count)
                    {
                        var panel=new ComparisonPanel(style,Reveal){Height=P(188),Margin=new(P(6),0,P(6),P(7))};
                        panel.MouseTime+=time=>{fixedCursor=time;Align();};
                        board.Controls.Add(panel);
                    }
                    var row=(ComparisonPanel)board.Controls[i];
                    var v=SignalRows.FirstOrDefault(x=>x.Id==pins[i]);
                    string name=v==null?pins[i]:$"{v.Network} · {SourceName(v)} · {v.Label}";
                    var samples=Values(pins[i]);
                    row.UpdateSeries(name,samples,v?.Unit??"",run.Diagnostics.Rules.StaleSeconds);
                    if(samples.Length>0)
                    {
                        if(samples[0].Time<left)left=samples[0].Time;
                        if(samples[^1].Time>right)right=samples[^1].Time;
                    }
                }
                Fit();
            }
            finally{board.ResumeLayout(true);}
            if(left>right)left=right=signalHold?.Time??run.Now;
            window.Text=FreezeCaption+"Compare pinned charts · "+pins.Count;
            Align();
        };
        window.FormClosed+=(_,_)=>{comparisonWindow=null;refreshComparison=null;};
        UpdateComparison();window.Show(this);
    }

    sealed class ComparisonPanel:Panel
    {
        readonly MarinePlot series;
        readonly Label caption=Line("seriesName");
        readonly Button open;
        MarinePlot.Sample[] samples=[];
        string? packet;
        string name="",unit="";
        internal event Action<DateTime>? MouseTime;
        public ComparisonPanel(ViewStyle style,Action<string?> reveal)
        {
            var top=new Panel{Dock=DockStyle.Top,Height=this.Px(35),BackColor=style.Surface};
            caption.Padding=new(this.Px(8),0,0,0);
            open=ViewUi.Button("seriesEvidence","Show packet",()=>reveal(packet));
            style.StyleButton(open);open.Dock=DockStyle.Right;
            top.Controls.Add(caption);top.Controls.Add(open);
            series=new(style){Dock=DockStyle.Fill};
            series.CursorMoved+=time=>MouseTime?.Invoke(time);
            series.SampleClicked+=key=>reveal(key);
            Controls.Add(series);Controls.Add(top);
        }
        internal void UpdateSeries(string source,MarinePlot.Sample[] points,string units,double gap)
        {
            name=source;unit=units;samples=points;
            series.UpdatePlot(samples,[],unit,gap,false);
        }
        internal void ShowCursor(DateTime from,DateTime to,DateTime at,double tolerance)
        {
            series.Align(from,to,at);
            string value="No sample at cursor";
            packet=null;
            // Do not interpolate a synthetic value through a missing interval.
            if(samples.Length>0)
            {
                var point=samples.MinBy(p=>Math.Abs((p.Time-at).Ticks));
                if(Math.Abs((point.Time-at).TotalSeconds)<tolerance)
                {
                    packet=point.Packet;
                    value=$"{point.Value:G7} {unit} · {Stamp(point.Time)} UTC";
                }
            }
            open.Enabled=packet!=null;
            caption.Text=caption.AccessibleName=$"{name}    ·    {value}";
        }
    }
}
