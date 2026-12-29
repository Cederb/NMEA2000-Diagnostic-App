using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class HistoryIndex
{
    internal sealed record Range(DateTime Start,DateTime End,long Count,double? Low,double? High,bool Limited);
    // Interior pages that fit a single bin can use the exact extrema. Only
    // boundary pages need decompression. No interpolation across silent bins.
    internal Range[] Ranges(HistoryStream stream,DateTime from,DateTime through,int bins,CancellationToken cancel)
    {
        if(bins<1||bins>2048||from>through||from.Kind!=DateTimeKind.Utc||through.Kind!=DateTimeKind.Utc||!Numeric(stream.Key))
            throw new ArgumentException("Select a numeric stream and valid UTC interval.");
        var rec=Find(stream.Recording);Check(rec,cancel);
        long width=(through.Ticks-from.Ticks)/bins+1;
        int Slot(long ticks)=>(int)((ticks-from.Ticks)/width);
        int size=Slot(through.Ticks)+1;
        var count=new long[size];var low=new double?[size];var high=new double?[size];var risk=new bool[size];
        bool Same(Channel c)=>c.Network==stream.Network&&c.Protocol==stream.Protocol&&c.Key==stream.Key&&c.Unit==stream.Unit;
        void Include(int i,int n,double min,double max)
        {
            count[i]+=n;
            low[i]=Math.Min(low[i]??min,min);high[i]=Math.Max(high[i]??max,max);
        }
        foreach(var page in rec.Pages)
        {
            cancel.ThrowIfCancellationRequested();
            var info=page.Info;
            if(info.End<from||info.Start>through)continue;
            if(info.Gaps+info.Rejected+info.Uncertain>0||info.Limited)
                Array.Fill(risk,true,Slot(Math.Max(info.Start.Ticks,from.Ticks)),Slot(Math.Min(info.End.Ticks,through.Ticks))-Slot(Math.Max(info.Start.Ticks,from.Ticks))+1);
            var stat=info.Stats.FirstOrDefault(s=>Same(s.Channel));
            if(stat==null||stat.First>through||stat.Last<from)continue;
            if(stat.First>=from&&stat.Last<=through&&Slot(stat.First.Ticks)==Slot(stat.Last.Ticks)&&stat.Minimum!=null&&stat.Maximum!=null)
            {
                Include(Slot(stat.First.Ticks),stat.Count,stat.Minimum.Value,stat.Maximum.Value);
                continue;
            }
            var batch=Read(page);
            foreach(var value in batch.Numbers)
            {
                if(!Same(info.Stats[value.Column].Channel))continue;
                var t=batch.Points[value.Row].Ticks;
                if(t>=from.Ticks&&t<=through.Ticks)Include(Slot(t),1,value.Value,value.Value);
            }
        }
        return Enumerable.Range(0,size).Select(i=>new Range(from.AddTicks(i*width),from.AddTicks(Math.Min((i+1)*width-1,
            through.Ticks-from.Ticks)),count[i],low[i],high[i],risk[i])).ToArray();
    }
}

internal sealed partial class MarineCentre
{
    internal sealed partial class HistoryWindow
    {
        void OpenTrend()
        {
            if(Index is not {} index||active!=null)return;
            HistoryQuery filter;
            try{filter=Filters() with{Above=null,Below=null,Recurring=false,Interruptions=false};}
            catch(Exception e){status.Text=e.Message;return;}
            var sources=index.Streams.Where(s=>s.Key==filter.Key&&s.Unit==filter.Unit&&
                (filter.Network==null||filter.Network==s.Network)).ToArray();
            if(sources.Length==0){status.Text="Choose an input reporting this metric in the selected unit.";return;}
            var preferred=Hit;
            var names=index.Recordings.ToDictionary(r=>r.Id,r=>Path.GetFileName(r.Path));
            var style=owner.style;
            using var form=new Form{Text="Signal trend   ·   "+filter.Key,StartPosition=FormStartPosition.CenterParent,
                Font=Font,BackColor=style.Background,ForeColor=style.Ink,MinimumSize=new(owner.P(560),owner.P(360)),
                ClientSize=new(Math.Min(Width,owner.P(945)),Math.Min(Height,owner.P(515)))};
            var layout=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new(owner.P(14)),RowCount=4,ColumnCount=1};
            layout.ColumnStyles.Add(new(SizeType.Percent,100));
            foreach(int height in new[]{0,46,-1,50})layout.RowStyles.Add(height==0?new(SizeType.AutoSize):
                height<0?new(SizeType.Percent,100):new(SizeType.Absolute,owner.P(height)));
            var actions=ViewUi.Tools("trendTools");
            var list=ViewUi.Choice("trendSource",owner.P(345));
            list.AccessibleName="Recording and network";
            list.Items.AddRange(sources.Select(s=>$"{s.Network} · {names[s.Recording]}").ToArray());
            list.SelectedIndex=Math.Max(0,Array.FindIndex(sources,s=>s.Recording==preferred?.Recording&&s.Network==preferred?.Network));
            var resolution=ViewUi.Choice("trendResolution",owner.P(110),"60 bins","180 bins","360 bins");
            resolution.SelectedIndex=1;resolution.AccessibleName="Maximum time bins";
            var plot=new Panel{Dock=DockStyle.Fill,BackColor=style.Surface,Cursor=Cursors.Cross,AccessibleName="Vertical range of observed readings"};
            var note=Line("trendNote");var header=Line("trendSummary");
            HistoryIndex.Range[] values=[];
            var zoom=new Stack<(DateTime Start,DateTime End)>();
            HistoryQuery? inspect=null;
            CancellationTokenSource? reading=null;
            int selected=-1;
            Button back=null!,go=null!;
            back=ViewUi.Button("trendBack","Zoom out",()=>{if(zoom.TryPop(out _))Draw();});
            go=ViewUi.Button("trendSearch","List interval",()=>{
                if(values.Length==0)return;
                inspect=filter with{From=values[0].Start,Through=values[^1].End,Recording=sources[list.SelectedIndex].Recording,
                    Network=sources[list.SelectedIndex].Network};
                form.Close();
            });
            actions.Controls.AddRange([list,resolution,back,go]);ViewUi.StyleTools(actions,style);
            layout.Controls.Add(actions,0,0);layout.Controls.Add(header,0,1);layout.Controls.Add(plot,0,2);layout.Controls.Add(note,0,3);
            form.Controls.Add(layout);
            async void Draw()
            {
                reading?.Cancel();using var cts=new CancellationTokenSource();reading=cts;
                var stream=sources[list.SelectedIndex];int bins=new[]{60,180,360}[resolution.SelectedIndex];
                var start=zoom.Count>0?zoom.Peek().Start:filter.From??stream.First;
                var end=zoom.Count>0?zoom.Peek().End:filter.Through??stream.Last;
                back.Enabled=zoom.Count>0;go.Enabled=false;values=[];plot.Invalidate();
                header.Text="Computing ranges…";note.Text="";
                try
                {
                    var set=await Task.Run(()=>index.Ranges(stream,start,end,bins,cts.Token));
                    if(cts.IsCancellationRequested||form.IsDisposed)return;
                    values=set;
                    var total=set.Sum(r=>r.Count);
                    header.Text=$"{start:yyyy-MM-dd HH:mm:ss.fff} – {end:yyyy-MM-dd HH:mm:ss.fff} UTC   ·   {total:N0} readings   ·   {values.Min(r=>r.Low):G6} to {values.Max(r=>r.High):G6} {stream.Unit}";
                    note.Text="Hover for extrema. Click a time bin to zoom. Empty bins have no observations. Shading flags limited coverage.";
                    go.Enabled=total>0;plot.Invalidate();
                }
                catch(OperationCanceledException){}
                catch(Exception e){if(!form.IsDisposed&&!cts.IsCancellationRequested)header.Text=e.Message;}
                finally{if(reading==cts)reading=null;}
            }
            plot.Paint+=(_,e)=>{
                if(values.Length==0||!values.Any(v=>v.Count>0))return;
                double min=values.Min(v=>v.Low)!.Value,max=values.Max(v=>v.High)!.Value;
                int h=Math.Max(4,plot.Height-20);
                int Y(double v)=>max==min?h/2:10+(int)(h*((max-v)/(max-min)));
                float w=plot.Width/(float)values.Length;
                using var ink=new SolidBrush(style.Accent);using var warning=new SolidBrush(Color.FromArgb(65,Color.DarkOrange));
                for(int i=0;i<values.Length;i++)
                {
                    var r=values[i];
                    if(r.Limited)e.Graphics.FillRectangle(warning,i*w,0,w,plot.Height);
                    if(r.Low!=null&&r.High!=null)e.Graphics.FillRectangle(ink,i*w,Y(r.High.Value),Math.Max(1,w-1),Math.Max(3,Y(r.Low.Value)-Y(r.High.Value)));
                }
            };
            plot.MouseMove+=(_,e)=>{
                if(values.Length==0)return;
                selected=Math.Clamp(e.X*values.Length/Math.Max(1,plot.Width),0,values.Length-1);
                var b=values[selected];
                note.Text=$"{b.Start:MM-dd HH:mm:ss.fff} – {b.End:MM-dd HH:mm:ss.fff} UTC · {b.Count:N0} readings"+
                    (b.Low.HasValue?$" · {b.Low:G7} to {b.High:G7} {filter.Unit}":"")+(b.Limited?" · Check coverage":"")+" · Click to zoom";
            };
            plot.MouseClick+=(_,e)=>{
                if(selected<0||selected>=values.Length||values.Length==1)return;
                zoom.Push((values[selected].Start,values[selected].End));selected=-1;Draw();
            };
            list.SelectedIndexChanged+=(_,_)=>{zoom.Clear();Draw();};
            resolution.SelectedIndexChanged+=(_,_)=>Draw();
            form.Shown+=(_,_)=>Draw();form.FormClosing+=(_,_)=>reading?.Cancel();
            form.ShowDialog(this);
            if(inspect!=null)Search(inspect);
        }
    }
}
