using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MainForm
{
    // One immutable snapshot per dialog. The capture worker keeps running.
    private Form Inspection(string title, string name, out DataGridView table, out Label note, out FlowLayoutPanel commands)
        =>Inspection(this,style,title,name,out table,out note,out commands);

    static Form Inspection(Form owner,ViewStyle style,string title,string name,out DataGridView table,out Label note,out FlowLayoutPanel commands)
    {
        var font=owner.Font;
        var area=owner.ClientSize;
        var dialog=new Form
        {
            Text=title, Name=name, StartPosition=FormStartPosition.CenterParent, Font=font,
            MinimumSize=new Size(650,430), BackColor=style.Background, ForeColor=style.Ink,
            ClientSize=new Size(Math.Min(area.Width-60,owner.Px(800)),Math.Min(area.Height-45,owner.Px(490))),
            Padding=new Padding(12)
        };
        table=new DataGridView
        {
            Name=name+"Table", Dock=DockStyle.Fill, ReadOnly=true, VirtualMode=true,
            RowHeadersVisible=false, ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.AutoSize,
            AllowUserToAddRows=false, AllowUserToDeleteRows=false, AllowUserToResizeRows=false, MultiSelect=false,
            SelectionMode=DataGridViewSelectionMode.FullRowSelect, BackgroundColor=style.Surface,
            GridColor=style.Line, BorderStyle=BorderStyle.None, EnableHeadersVisualStyles=false,
            ColumnHeadersDefaultCellStyle=new DataGridViewCellStyle { BackColor=style.Tint,ForeColor=style.Ink },
            DefaultCellStyle=new DataGridViewCellStyle
            {
                BackColor=style.Surface, ForeColor=style.Ink, SelectionBackColor=style.Tint,
                SelectionForeColor=style.Ink, Padding=new Padding(4,0,2,0)
            }
        };
        table.RowTemplate.Height=font.Height+owner.Px(7);
        note=new Label { Dock=DockStyle.Top,TextAlign=ContentAlignment.MiddleLeft,Height=font.Height*3,UseMnemonic=false };
        commands=ViewUi.Tools(name+"Actions");
        commands.Dock=DockStyle.Bottom;
        commands.Padding=new Padding(0,8,0,0);
        var close=ViewUi.Button(name+"Close","Close",dialog.Close);
        commands.Controls.Add(close);
        dialog.CancelButton=close;
        dialog.Controls.AddRange([table,note,commands]);
        return dialog;
    }

    private void Columns(DataGridView table,params (string Name,int Width)[] columns)=>Columns(this,table,columns);
    static void Columns(Form owner,DataGridView table,params (string Name,int Width)[] columns)
    {
        foreach(var (name,width) in columns)
            table.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name=name, HeaderText=name, SortMode=DataGridViewColumnSortMode.NotSortable,
                MinimumWidth=owner.Px(Math.Abs(width)),Width=owner.Px(Math.Abs(width)),
                AutoSizeMode=width<0 ? DataGridViewAutoSizeColumnMode.Fill : DataGridViewAutoSizeColumnMode.None
            });
    }

    internal Form CoverageDialog(AnalysisSnapshot data)
    {
        var dialog=Inspection("Decoder coverage · Session snapshot","coverage",out var grid,out var note,out var actions);
        Columns(grid,("PGN",78),("Description",-145),("Support",104),("Source",69),("Current device",-100),("Frames",76),("Decoded",83),("Limited",76));
        var device=data.Devices.Where(d=>d.Address!=null).GroupBy(d=>d.Address!.Value).ToDictionary(g=>g.Key,g=>{
            var d=g.Last();
            return ViewUi.TextOr(views.LabelFor(d.NameHex),ViewUi.TextOr(d.Model,ViewUi.TextOr(d.NameHex)));
        });
        var rows=data.Pgns.SelectMany(p=>p.Sources.Select((address,i)=>(
            p.Pgn,p.Description,Support:p.Support ?? PgnCatalog.Coverage(p.Pgn),Address:address,
            Device:device.GetValueOrDefault(address,"Unknown"),Count:p.SourceFrames.ElementAtOrDefault(i),
            Decoded:p.DecodedMessages.ElementAtOrDefault(i),Limited:p.LimitedMessages.ElementAtOrDefault(i))))
            .OrderByDescending(x=>x.Count).ThenBy(x=>x.Pgn).ThenBy(x=>x.Address).ToArray();
        var missing=rows.Where(x=>x.Support!="Transport" && (x.Decoded==0 || x.Limited>0)).ToArray();
        var visible=missing.Length>0?missing:rows;
        var filter=new CheckBox { Text="Only partial or undecoded PGNs", AutoSize=true, Checked=missing.Length>0, Margin=new Padding(12,6,0,0) };
        var show=ViewUi.Button("openCoverageFrames","Inspect retained frames",()=>dialog.DialogResult=DialogResult.OK);
        var catalogButton=ViewUi.Button("openCatalog","PGN catalog…",()=>{
            using var browser=CatalogDialog(grid.CurrentCell is {} c ? visible[c.RowIndex].Pgn.ToString() : "");
            browser.ShowDialog(dialog);
        });
        actions.Controls.AddRange([show,filter,catalogButton]);
        ViewUi.StyleTools(actions,style);
        grid.CellValueNeeded+=(_,e)=>{
            if((uint)e.RowIndex>=(uint)visible.Length) return;
            var row=visible[e.RowIndex];
            e.Value=e.ColumnIndex switch
            {
                0=>row.Pgn,1=>ViewUi.TextOr(row.Description,"Unlabelled"),2=>row.Support,
                3=>row.Address,4=>row.Device,5=>row.Count.ToString("N0"),6=>row.Decoded.ToString("N0"),_=>row.Limited.ToString("N0")
            };
        };
        void RefreshResults()
        {
            grid.RowCount=0;
            visible=filter.Checked?missing:rows;
            grid.RowCount=visible.Length;
            show.Enabled=visible.Length>0;
            note.Text=$"{missing.Select(x=>x.Pgn).Distinct().Count()} PGNs to review · {data.CatalogVersion ?? PgnCatalog.Version} · Counts follow addresses.\r\n" +
                "Decoded counts interpreted messages. Limited counts partial or raw messages and can overlap Decoded.";
        }
        filter.CheckedChanged+=(_,_)=>RefreshResults();
        dialog.FormClosing+=(_,_)=>{
            if(dialog.DialogResult!=DialogResult.OK || grid.CurrentCell is not {} cell) return;
            var row=visible[cell.RowIndex];
            views.Evidence(null,row.Address,row.Pgn);
        };
        RefreshResults();
        return dialog;
    }

    private void ShowCoverage()
    {
        using var dialog=CoverageDialog(Snapshot);
        dialog.ShowDialog(this);
    }

    private async Task FindRecordedFrame(long sequence)
    {
        if(timeline==null || playback==null) return;
        var info=timeline.Info;
        var session=playback.SessionId;
        await Work($"Finding frame #{sequence}",async token=>{
            var rows=await Task.Run(()=>TrafficLog.Read(info.Path,session,token)
                .Select(r=>r.Frame).OfType<Frame>()
                .SkipWhile(f=>f.Sequence<sequence-10).TakeWhile(f=>f.Sequence<=sequence+10)
                .ToArray(),token);
            token.ThrowIfCancellationRequested();
            using var dialog=FrameContext(rows,sequence,info.WarningCount);
            dialog.ShowDialog(this);
            Message($"Inspected frame #{sequence} in CSV · Replay paused");
        });
    }

    internal Form FrameContext(Frame[] rows,long sequence,int warnings)
    {
        int selected=Array.FindIndex(rows,f=>f.Sequence==sequence);
        if(selected<0) throw new InvalidOperationException($"Frame #{sequence} is unavailable. Reopen the recording to check its contents.");
        var dialog=Inspection($"Recorded frame #{sequence} · Nearby traffic","frameContext",out var grid,out var note,out var actions);
        note.Text=$"Frame #{sequence} · {views.Stamp(rows[selected].Utc)} · {PgnCatalog.Name(rows[selected].Header?.Pgn??0)}\r\n" +
            $"Showing nearby recorded frames in arrival order. Replay position unchanged. {warnings:N0} import warnings.";
        Columns(grid,("Frame",72),(views.TimeLabel,106),("CAN ID",106),("PGN",84),("From",66),("To",72),("Payload (hex)",-176));
        grid.CellValueNeeded+=(_,e)=>{
            if((uint)e.RowIndex>=(uint)rows.Length) return;
            var frame=rows[e.RowIndex];
            e.Value=e.ColumnIndex switch
            {
                0=>frame.Sequence,1=>views.Clock(frame.Utc),2=>$"0x{frame.CanId:X8}",3=>frame.Header?.Pgn,
                4=>frame.Header?.Source,5=>ViewUi.Destination(frame.Header),
                _=>frame.Remote?"Remote request":BitConverter.ToString(frame.Data.ToArray()).Replace('-',' ')
            };
        };
        grid.RowCount=rows.Length;
        dialog.Shown+=(_,_)=>grid.CurrentCell=grid[0,selected];
        ViewUi.StyleTools(actions,style);
        return dialog;
    }

    private async Task InspectSamples(Measurement m)
    {
        if(timeline==null || playback==null) return;
        var info=timeline.Info;
        var options=(sessionProfile??profile).Options();
        long cursor=playback.Ticks;
        await Work("Rebuilding recorded samples",async token=>{
            var interval=await Task.Run(()=>RecordedInterval.Read(info,options,m.Key,m.Field.Key,cursor,token),token);
            token.ThrowIfCancellationRequested();
            using var dialog=SampleDialog(interval,m);
            dialog.ShowDialog(this);
            Message($"Recorded samples · {interval.Samples.Count:N0} shown · Replay paused");
        });
    }

    internal Form SampleDialog(RecordedInterval span,Measurement m)
    {
        var dialog=Inspection($"Recorded samples · {m.Field.Key} · PGN {m.Key.Pgn} · Source {m.Key.Source} {m.Key.Reference}",
            "recorded",out var grid,out var note,out var actions);
        var rows=span.Samples;
        double Seconds(long ticks) => ticks/(double)TimeSpan.TicksPerSecond;
        var unit=DisplayUnit.For(m.Field.Unit,views.PlotNautical);
        Columns(grid,("Frame",76),("Elapsed s",106),(views.TimeLabel,110),("Value",-122),("Validity",120),("Raw field",-100));
        var plot=new Panel { Name="recordedPlot",Dock=DockStyle.Top,Height=dialog.ClientSize.Height/3,
            BackColor=style.Surface, AccessibleName="Recorded values, listed in the table below" };
        dialog.Controls.Add(plot);
        dialog.Controls.SetChildIndex(plot,1);
        var valid=rows.Where(r=>r.Field.Value.HasValue).Select(r=>unit.Transform(r.Field.Value!.Value)).ToArray();
        plot.Visible=valid.Length>0;
        double low=valid.DefaultIfEmpty().Min(),high=valid.DefaultIfEmpty().Max();
        var sampleDetail=new Label { AutoSize=true,Margin=new Padding(8,6,0,0),MaximumSize=new Size(dialog.ClientSize.Width-this.Px(112),0) };
        actions.Controls.Add(sampleDetail);
        ViewUi.StyleTools(actions,style);
        note.Text=$"Recorded messages   ·   {Seconds(span.Start):N3} – {Seconds(span.End):N3} s   ·   {rows.Count:N0} samples   ·   {span.Gaps:N0} capture gaps\r\n" +
            (span.Omitted>0?$"Showing the earliest {rows.Count:N0} samples. {span.Omitted:N0} omitted." :
             rows.Count==0?"No readings for this source binding in the selected interval.":
             "Select a point or row to inspect it. Breaks indicate a gap, update timeout or invalid reading.");
        grid.CellValueNeeded+=(_,e)=>{
            if((uint)e.RowIndex>=(uint)rows.Count) return;
            var r=rows[e.RowIndex];
            e.Value=e.ColumnIndex switch
            {
                0=>r.Sequence,1=>Seconds(r.Ticks).ToString("F6"),2=>views.Clock(r.Utc),
                3=>r.Field.Meaning ?? unit.Format(r.Field.Value),4=>r.Field.Validity.ToString(),
                _=>r.Field.IsText ? "Text" : $"0x{r.Field.Raw:X}"
            };
        };
        grid.CurrentCellChanged+=(_,_)=>{
            if(grid.CurrentCell is not {} cell) return;
            var r=rows[cell.RowIndex];
            sampleDetail.Text=$"#{r.Sequence}  ·  {views.Stamp(r.Utc)}  ·  {r.Field.Meaning ?? unit.Format(r.Field.Value)}  ·  {r.Field.Validity}";
            plot.Invalidate();
        };
        int left=this.Px(78);
        int X(long ticks) => left+(int)((ticks-span.Start)/(double)Math.Max(1L,span.End-span.Start)*Math.Max(1,plot.Width-left-12));
        int Y(double value) => (int)(plot.Height-18-(high==low ? .5 : (value-low)/(high-low))*(plot.Height-36));
        plot.Resize+=(_,_)=>plot.Invalidate();
        plot.Paint+=(_,e)=>{
            if(valid.Length==0) return;
            var g=e.Graphics;
            using var line=new Pen(style.Accent,2);
            using var point=new SolidBrush(style.Accent);
            using var cursor=new Pen(style.Warn,2);
            using var axis=new Pen(style.Line);
            foreach(double value in new[]{low,high}.Distinct())
            {
                int y=Y(value);
                g.DrawLine(axis,left,y,plot.Width-12,y);
                TextRenderer.DrawText(g,value.ToString("G5"),Font,new Rectangle(0,y-Font.Height/2,left-4,Font.Height),
                    style.Muted,TextFormatFlags.Right|TextFormatFlags.VerticalCenter);
            }
            Point? previous=null;
            foreach(var r in rows)
            {
                if(r.Field.Value is not double value) { previous=null; continue; }
                var p=new Point(X(r.Ticks),Y(unit.Transform(value)));
                if(!r.BreakBefore && previous.HasValue) g.DrawLine(line,previous.Value,p);
                g.FillEllipse(point,p.X-2,p.Y-2,4,4);
                previous=p;
            }
            if(grid.CurrentCell is {} cell)
            {
                int x=X(rows[cell.RowIndex].Ticks);
                g.DrawLine(cursor,x,6,x,plot.Height-6);
            }
        };
        plot.MouseClick+=(_,e)=>{
            if(rows.Count==0) return;
            int index=Enumerable.Range(0,rows.Count).MinBy(i=>Math.Abs(X(rows[i].Ticks)-e.X));
            grid.CurrentCell=grid[0,index];
            grid.Focus();
        };
        grid.RowCount=rows.Count;
        return dialog;
    }
}
