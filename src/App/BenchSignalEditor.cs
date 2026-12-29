using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class BenchForm
{
    readonly DataGridView signals=new(){Name="benchFields"};
    readonly ComboBox presets=ViewUi.Choice("Instrument preset",180,BenchChannels.Presets);
    readonly FlowLayoutPanel signalBar=ViewUi.Tools("signalBar");
    readonly TabPage instruments=new("Signals");
    void BuildEditor()
    {
        tabs.TabPages.Add(instruments);
        instruments.BackColor=style.Surface;
        SetupGrid(signals);
        signals.Columns.Clear();
        signals.AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.None;
        void Column(string name,int size,string hint,params string[] choice)
        {
            DataGridViewColumn column=choice.Length==0?new DataGridViewTextBoxColumn():
                new DataGridViewComboBoxColumn{DataSource=choice};
            column.Name=name;column.HeaderText=name;column.ToolTipText=hint;column.Width=P(size);
            column.SortMode=DataGridViewColumnSortMode.NotSortable;
            signals.Columns.Add(column);
        }
        Column("Signal",170,"A unique label. Use a preset to populate a new group.");
        signals.Columns[0].Frozen=true;
        Column("From",74,"Starting value. Leave To blank for a fixed reading.");
        Column("To",74,"Optional endpoint for the waveform.");
        Column("Unit",58,"Measurement unit after scaling.");
        Column("Wave",92,"Recorded keeps matched report timing and uses the original field.","ramp","step","sine","bearing","recorded");
        Column("Cycle ms",80,"Zero uses the entire test. A nonzero cycle repeats.");
        Column("Bus",83,"NMEA 2000, J1939 or raw 11 / 29 bit CAN.","n2k","j1939","can11","can29");
        Column("PGN / ID",95,"PGN for n2k or j1939. Raw ID for CAN. Decimal or 0x-prefixed hex.");
        Column("Every ms",83,"Period, 20–60,000 ms. Shared by fields of one message.");
        Column("SA",51,"PGN source. Leave 201 for raw CAN.");
        Column("Bit",52,"First bit from zero. Big endian counts from the high bit.");
        Column("Width",64,"1–32 bits.");
        Column("Scale",122,"Resolution in engineering units. Zero is invalid.");
        Column("Offset",78,"Displayed value = raw × scale + offset.");
        Column("Sign",80,"Signed uses two's complement.","unsigned","signed");
        Column("Order",78,"Little endian counts from the low bit.","little","big");
        Column("Bytes",64,"1–8 or up to 223 for a virtual NMEA fast packet.");
        Column("Priority",71,"PGN priority 0–7. Keep 2 for raw CAN.");
        Column("DA",51,"PGN destination. Use 255 for global.");
        Column("±",62,"Acceptance tolerance in the signal's units for a manual reading.");
        signals.CellValueChanged+=(_,_)=>Changed();
        signals.CellBeginEdit+=(_,_)=>Changed();
        signals.CurrentCellDirtyStateChanged+=(_,_)=>{if(signals.CurrentCell is DataGridViewComboBoxCell&&signals.IsCurrentCellDirty)
            signals.CommitEdit(DataGridViewDataErrorContexts.Commit);};
        presets.Width=P(184);
        signalBar.Dock=DockStyle.Bottom;signalBar.Padding=new(P(5));
        Button ActionButton(string id,string title,Action handler)=>ViewUi.Button("bench"+id,title,()=>Try(handler));
        signalBar.Controls.AddRange([presets,
            ActionButton("UsePreset","Use preset",()=>LoadSignals(presets.SelectedIndex)),
            ActionButton("Append","Add to test",()=>{foreach(var field in BenchChannels.Preset(presets.SelectedIndex))AddField(field);Changed();}),
            ActionButton("AddField","+ Field",()=>{AddField(BenchChannels.Preset(7)[0] with{Name="Channel "+(signals.RowCount+1),Id=256+signals.RowCount});Changed();}),
            ActionButton("RemoveField","Remove",()=>{if(signals.CurrentRow!=null)signals.Rows.Remove(signals.CurrentRow);Changed();}),
            ActionButton("ClearFields","Clear signals",()=>{signals.Rows.Clear();Changed();})]);
        ViewUi.StyleTools(signalBar,style);
        instruments.Controls.Add(signals);instruments.Controls.Add(signalBar);
        tabs.SelectedIndexChanged+=(_,_)=>{
            graph.Invalidate();
            if(tabs.SelectedTab==instruments && !workspace.Running)
                Tell("Use preset starts a signal-only test. Add to test keeps existing channels and engines. Scroll right for field layout and scaling.");
        };
    }
    void LoadSignals(int index)
    {
        Fill(new([new(15)],"signals",Channels:BenchChannels.Preset(index)));
        tabs.SelectedTab=instruments;Prepare();
    }
    void AddField(BenchChannel c)
    {
        if(signals.RowCount>=32)throw new ArgumentException("Limit reached. Use up to 32 signal fields.");
        signals.Rows.Add(c.Name,c.From,c.To.ToString()!,c.Unit,c.Wave,c.CycleMs,c.Format,c.Id,c.PeriodMs,c.Source,
            c.Bit,c.Width,c.Scale,c.Offset,c.Signed?"signed":"unsigned",c.BigEndian?"big":"little",c.Length,c.Priority,c.Destination,c.Tolerance);
    }
    BenchChannel ReadField(DataGridViewRow row)
    {
        string TextAt(int i)=>row.Cells[i].Value?.ToString()?.Trim()??"";
        double D(int i)=>double.TryParse(TextAt(i).Replace(',','.'),NumberStyles.Float,CultureInfo.InvariantCulture,out double v)?
            v:throw new ArgumentException($"Signal {row.Index+1} · check {signals.Columns[i].HeaderText}.");
        int I(int i)
        {
            string text=TextAt(i);
            return text.StartsWith("0x",StringComparison.OrdinalIgnoreCase)?Convert.ToInt32(text,16):int.Parse(text,CultureInfo.InvariantCulture);
        }
        return new(TextAt(0),TextAt(6),I(7),I(10),I(11),D(1),TextAt(2)==""?null:D(2),TextAt(3),D(12),D(13),
            TextAt(14)=="signed",TextAt(15)=="big",I(8),I(16),TextAt(4),I(5),I(9),I(17),I(18),D(19));
    }
    void DrawSignals(Graphics g,BenchPlan plan,int width,int height)
    {
        var channels=plan.Spec.Channels!;
        int left=P(120),right=width-P(138);
        int half=height/2;
        using var baseline=new Pen(style.Line);
        int lane=0;
        var series=channels.OrderByDescending(c=>c.To.HasValue||c.Wave=="recorded").ToArray();
        foreach(var c in series.Take(1).Concat(series.Skip(1).OrderByDescending(c=>c.Id!=series[0].Id &&
            (c.To!=series[0].To||c.From!=series[0].From)).Take(1)))
        {
            double from=c.From,to=c.To??from,lo=Math.Min(from,to),hi=Math.Max(from,to);
            bool bearing=c.Wave=="bearing";
            if(bearing)
            {
                to=from+Math.IEEERemainder(to-from,360);
                lo=Math.Min(from,to);hi=Math.Max(from,to);
            }
            double diff=Math.Max(1e-8,hi-lo);
            int top=half*lane+P(8),bottom=half*(lane+1)-P(8);
            using var pen=new Pen(lane==0?style.Accent:style.Warn,P(2));
            TextRenderer.DrawText(g,c.Name,Font,new Rectangle(P(6),top,left-P(10),bottom-top),pen.Color,
                TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine);
            string endpoint=c.Wave=="recorded"?"Recorded":c.To==null?$"{from:0.##} {c.Unit}":$"{from:0.##} → {c.To:0.##} {c.Unit}";
            TextRenderer.DrawText(g,endpoint,Font,new Rectangle(right+P(5),top,width-right-P(6),bottom-top),style.Ink,
                TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine);
            g.DrawLine(baseline,left,bottom,right,bottom);
            Point? previous=null;
            if(c.Wave=="recorded")
            {
                var recorded=plan.Recorded[channels.First(f=>f.Key==c.Key).Name];
                var values=recorded.Select(s=>c.Read(s.Bytes)).ToArray();
                double minimum=values.Min(),range=Math.Max(1e-8,values.Max()-minimum);
                for(int i=0;i<values.Length;i++)
                {
                    int x=left+(right-left)*recorded[i].Ms/plan.DurationMs;
                    int y=bottom-(int)((bottom-top)*(values[i]-minimum)/range);
                    if(previous is Point prev)g.DrawLine(pen,prev,new Point(x,y));
                    previous=new Point(x,y);
                }
                lane++;continue;
            }
            int start=0;
            foreach(var s in plan.Spec.Steps)
            {
                int end=start+s.Seconds*1000;
                if(s.Gap||s.Unavailable){previous=null;start=end;continue;}
                for(int at=start;at<end;at+=Math.Max(1,plan.DurationMs/750))
                {
                    int x=left+(right-left)*at/plan.DurationMs;
                    double v=c.Value(at,plan.DurationMs);
                    if(bearing)v=from+Math.IEEERemainder(v-from,360);
                    int y=c.To==null?(top+bottom)/2:bottom-(int)((bottom-top)*(v-lo)/diff);
                    if(previous is Point last && (!bearing || Math.Abs(last.Y-y)<(bottom-top)*.5))
                        g.DrawLine(pen,last,new Point(x,y));
                    previous=new Point(x,y);
                }
                start=end;
            }
            lane++;
        }
    }
}
