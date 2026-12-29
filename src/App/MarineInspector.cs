using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    // A held view owns only immutable reading records and their bounded chart samples.
    // Ingest, the writer and session-health controls continue to follow the live run.
    sealed record SignalSnapshot(DateTime Time,MarineValue[] Signals,Dictionary<string,MarineValue[]> Traces);
    SignalSnapshot? signalHold;
    Dictionary<string,MarineValue>? baseline;
    DateTime baselineTime;
    MarineValue[] SignalRows=>signalHold?.Signals??run.Signals;
    string FreezeCaption=>signalHold==null?"":$"Display frozen at {Stamp(signalHold.Time)} UTC · "+
        (receivers.Count>0?"capture continues":"signals paused")+"    ·    ";
    readonly Dictionary<string,(long Sequence,double? Value,long Changed)> priorValues=[];
    readonly Dictionary<string,MarineValue[]> signalTraces=[];
    readonly Dictionary<int,int[]> columnOrder=[];
    readonly Dictionary<string,int> rankedSignals=[];
    int rankColumn=-1;
    bool rankDescending;
    Font? payloadFont;
    bool inspectionPreferencesEnabled;

    void ConfigureInspection()
    {
        payloadFont=new Font("Cascadia Mono",9.5f);
        if(!payloadFont.Name.Equals("Cascadia Mono",StringComparison.OrdinalIgnoreCase))
        {
            payloadFont.Dispose();payloadFont=new Font("Consolas",9.5f);
        }
        ConfigureEvidenceDrawer();
        table.AllowUserToOrderColumns=true;
        table.CellPainting+=PaintTrend;
        table.CellFormatting+=(_,e)=>{
            if(page!=1 || e.RowIndex<0 || e.RowIndex>=rows.Count || e.ColumnIndex!=4 || e.CellStyle==null || signalHold!=null)return;
            if(priorValues.TryGetValue(rows[e.RowIndex].Id,out var mark)&&Environment.TickCount64-mark.Changed<750)
                e.CellStyle.BackColor=style.Tint;
        };
        table.ColumnHeaderMouseClick+=(_,e)=>{
            if(page!=1||busy||rendering||e.Button!=MouseButtons.Left||e.ColumnIndex<0)return;
            rankDescending=rankColumn==e.ColumnIndex&&!rankDescending;rankColumn=e.ColumnIndex;
            rankedSignals.Clear();
            Render();
        };
        table.SizeChanged+=(_,_)=>{
            if(page==1&&!rendering&&!busy&&table.ColumnCount==14)ApplySignalColumns();
        };
        FormClosed+=(_,_)=>SaveInspectionPreferences();
    }
    void ResetInspectionCursor()
    {
        inspectionGeneration++;
        signalHold=null;baseline=null;baselineTime=default;
        priorValues.Clear();signalTraces.Clear();rankedSignals.Clear();rankColumn=-1;
        CloseComparison();
    }
    void ResetInspection()
    {
        ResetInspectionCursor();CloseProtocolTools();
    }
    void DisposeInspection()
    {
        ResetInspection();
        payloadFont?.Dispose();payloadFont=null;
    }
    void RefreshInspection()
    {
        UpdateProtocolTools();
        signalTraces.Clear();
        if(page==1 && signalHold==null)
        {
            var ids=new HashSet<string>();
            foreach(var v in run.Signals)
            {
                ids.Add(v.Id);
                long changed=0;
                if(priorValues.TryGetValue(v.Id,out var prior))
                    changed=prior.Sequence!=v.Sequence&&v.Value!=prior.Value?Environment.TickCount64:prior.Changed;
                priorValues[v.Id]=(v.Sequence,v.Value,changed);
            }
            foreach(var key in priorValues.Keys.Where(k=>!ids.Contains(k)).ToArray())priorValues.Remove(key);
        }
        UpdateComparison();
    }
    MarineValue[] TraceFor(string id)
    {
        if(signalHold!=null)return signalHold.Traces.GetValueOrDefault(id)??[];
        if(!signalTraces.TryGetValue(id,out var trace))signalTraces[id]=trace=run.Diagnostics.Samples(id);
        return trace;
    }
    static bool NumericSignal(MarineValue v)=>!v.Stale&&!v.Tentative&&v.Validity==FieldValidity.Valid&&
        v.Value.HasValue&&double.IsFinite(v.Value.Value);
    void ToggleSignalFreeze()
    {
        if(busy)return;
        if(signalHold==null)
        {
            var signals=run.Signals;
            var traced=new Dictionary<string,MarineValue[]>();
            foreach(var v in signals)
                if(NumericSignal(v)&&run.Diagnostics.Samples(v.Id) is {Length:>0} trace)traced[v.Id]=trace;
            signalHold=new(run.Now,signals,traced);
        }
        else signalHold=null;
        Render();
    }
    void ToggleBaseline()
    {
        if(baseline==null)
        {
            baseline=SignalRows.Where(NumericSignal).DistinctBy(v=>v.Id).ToDictionary(v=>v.Id);
            if(baseline.Count==0){baseline=null;Message("No verified, current numeric readings for a baseline.");return;}
            baselineTime=signalHold?.Time??run.Now;
        }
        else {baseline=null;baselineTime=default;}
        if(page==1)ApplySignalColumns();
        Render();
    }
    double? Delta(MarineValue v)
    {
        if(baseline==null||!baseline.TryGetValue(v.Id,out var before)||!NumericSignal(v)||
            v.EquipmentId!=before.EquipmentId||v.Source!=before.Source||v.Protocol!=before.Protocol||
            v.Network!=before.Network||v.Utc<before.Utc||v.Sequence<before.Sequence||
            MarineDiagnostics.ComparisonKey(v)!=MarineDiagnostics.ComparisonKey(before))return null;
        return MarineDiagnostics.Difference(before,v);
    }
    static string PgnAndSpn(MarineValue v)=>v.Pgn.HasValue?
        "PGN "+v.Pgn+(v.Spn.HasValue?" · SPN "+v.Spn:""):v.Spn.HasValue?"SPN "+v.Spn:"—";
    static string GroupedHex(string raw)
    {
        if(string.IsNullOrEmpty(raw)||raw.Length%2!=0||!raw.All(Uri.IsHexDigit))return raw;
        var result=new StringBuilder(raw.Length*3/2);
        for(int i=0;i<raw.Length;i+=2)
        {
            if(i!=0)result.Append(' ');
            result.Append(raw,i,2);
        }
        return result.ToString();
    }
    static double? SampleRate(MarineValue[] trace)
    {
        if(trace.Length<2)return null;
        double span=(trace[^1].Utc-trace[0].Utc).TotalSeconds;
        return span>0?(trace.Length-1)/span:null;
    }
    string[] SignalCells(MarineValue v)
    {
        var trace=TraceFor(v.Id);
        string trend=trace.Length<2?"—":MarineDiagnostics.Difference(trace[0],trace[^1]) switch
            {>0=>"Rising",<0=>"Falling",_=>"Steady"};
        var delta=Delta(v);
        string unit=v.Text!=null?"":v.Unit;
        string number=v.Text??(v.Value.HasValue?v.Format(v.Value):"—");
        string source=SourceName(v);
        if(scope==null && run.Inputs.Length>1 && !table.Columns[0].Visible) source=v.Network+" · "+source;
        return [v.Network,v.System.ToString(),source,v.Label,number,ReadingState(v),unit,
            SampleRate(trace) is {} rate?$"{rate:0.##} Hz":"—",ViewUi.Age(v.AgeSeconds*1000),trend,
            v.Format(v.Minimum),v.Format(v.Maximum),delta.HasValue?(delta>0?"+":"")+v.Format(delta):"—",PgnAndSpn(v)];
    }
    string SignalEvidence(MarineValue v)
    {
        string range=(v.Minimum??v.Maximum)==null?"":$"\r\nDecoder range · {v.Format(v.Minimum)} – {v.Format(v.Maximum)} {v.Unit}";
        string change=Delta(v) is {} d?$"\r\nBaseline · {baseline![v.Id].Display} at {Stamp(baseline[v.Id].Utc)} UTC · change {(d>0?"+":"")}{v.Format(d)} {v.Unit}":"";
        string samples=TraceFor(v.Id) is {Length:>1} trace?$"\r\n{trace.Length} sampled readings · {Stamp(trace[0].Utc)} – {Stamp(trace[^1].Utc)} UTC":"";
        return Evidence(v)+range+change+samples;
    }
    string SignalCount(string info)
    {
        string prefix=scope!=null?ScopeName()+"  ·  ":"";
        if(SignalRows.Length==0)return prefix+"Decoded readings appear here. Use Traffic to inspect raw packets.";
        if(rows.Count==0)return prefix+$"0 of {SignalRows.Length:N0} shown · Clear filters to see all readings.";
        return prefix+(Filtered?$"{rows.Count:N0} of {SignalRows.Length:N0} shown":$"{rows.Count:N0} shown")+
            (info.Length==0?"":"    ·    "+info);
    }
    string SignalSummary()
    {
        string info=baseline==null?"":$"Change since {Stamp(baselineTime)} UTC    ·    ";
        if(rankColumn>=0)info+="Order held · click header to sort again    ·    ";
        int stale=rows.Count(r=>r.Model is MarineValue {Stale:true});
        int tentative=rows.Count(r=>r.Model is MarineValue {Tentative:true});
        string statuses=string.Join("    ·    ",new[]{stale>0?$"{stale} stale":"",tentative>0?$"{tentative} unverified":""}.Where(x=>x.Length!=0));
        return (FreezeCaption+info+statuses).TrimEnd(' ','·');
    }
    void SortSignals()
    {
        if(rankColumn<0)return;
        // A click sorts the displayed sample once. New observations cannot pull the
        // selected row from under a pointer. Newly seen signals follow the sorted set.
        if(rankedSignals.Count==0)
        {
            double? Number(MarineValue v)=>rankColumn switch
            {
                4=>v.Value,7=>SampleRate(TraceFor(v.Id)),8=>v.AgeSeconds,10=>v.Minimum,11=>v.Maximum,
                12=>Delta(v),13=>v.Pgn,_=>null
            };
            var ordered=rows.OrderBy(r=>Number((MarineValue)r.Model!)==null)
                .ThenBy(r=>Number((MarineValue)r.Model!)*(rankDescending?-1:1));
            ordered=rankDescending?ordered.ThenByDescending(r=>r.Cells[rankColumn],StringComparer.CurrentCultureIgnoreCase):
                ordered.ThenBy(r=>r.Cells[rankColumn],StringComparer.CurrentCultureIgnoreCase);
            foreach(var r in ordered)rankedSignals.TryAdd(r.Id,rankedSignals.Count);
        }
        rows.Sort((a,b)=>{
            int c=rankedSignals.GetValueOrDefault(a.Id,int.MaxValue).CompareTo(rankedSignals.GetValueOrDefault(b.Id,int.MaxValue));
            return c!=0?c:StringComparer.Ordinal.Compare(a.Id,b.Id);
        });
        foreach(DataGridViewColumn c in table.Columns)c.HeaderCell.SortGlyphDirection=c.Index!=rankColumn?
            SortOrder.None:rankDescending?SortOrder.Descending:SortOrder.Ascending;
    }
    void PaintTrend(object? sender,DataGridViewCellPaintingEventArgs e)
    {
        if(page!=1 || e.ColumnIndex!=9 || e.RowIndex<0 || e.RowIndex>=rows.Count || e.Graphics==null)return;
        var trace=TraceFor(rows[e.RowIndex].Id);
        if(trace.Length<2)return;
        var area=Rectangle.Inflate(e.CellBounds,-P(7),-P(7));
        if(area.Width<10||area.Height<5)return;
        int from=Math.Max(0,trace.Length-60);
        double lo=double.MaxValue,hi=double.MinValue;
        for(int i=from;i<trace.Length;i++){double n=trace[i].Value!.Value;lo=Math.Min(lo,n);hi=Math.Max(hi,n);}
        double span=(trace[^1].Utc-trace[from].Utc).TotalSeconds;
        if(!double.IsFinite(hi-lo)||span<=0)return;
        e.Paint(e.CellBounds,DataGridViewPaintParts.All&~DataGridViewPaintParts.ContentForeground);
        using var pen=new Pen(style.Accent,Math.Max(1f,P(2)));
        PointF Point(MarineValue sample)=>new(
            area.Left+(float)((sample.Utc-trace[from].Utc).TotalSeconds/span*area.Width),
            area.Bottom-(float)(hi==lo?.5:(sample.Value!.Value-lo)/(hi-lo))*area.Height);
        for(int i=from+1;i<trace.Length;i++)
            if((trace[i].Utc-trace[i-1].Utc).TotalSeconds<=run.Diagnostics.Rules.StaleSeconds&&
                (!AngularValue(trace[i])||Math.Abs(trace[i].Value!.Value-trace[i-1].Value!.Value)<=180))
                e.Graphics.DrawLine(pen,Point(trace[i-1]),Point(trace[i]));
            else
            {
                var previous=Point(trace[i-1]);var next=Point(trace[i]);
                e.Graphics.DrawEllipse(pen,previous.X-1,previous.Y-1,2,2);
                e.Graphics.DrawEllipse(pen,next.X-1,next.Y-1,2,2);
            }
        e.Handled=true;
    }

    static readonly int[] defaultSignalOrder=[3,4,6,2,0,7,8,9,12,5,10,11,13,1];
    static bool RequiredSignalColumn(int index)=>index is 0 or 2 or 3 or 4 or 5 or 6 or 8;
    static readonly int[] signalWidths=[106,110,165,166,100,95,60,78,78,85,76,76,85,116];
    void PrepareInspectionColumns()
    {
        if(page==7)table.Columns[5].DefaultCellStyle.Font=payloadFont;
        if(page!=1)return;
        foreach(DataGridViewColumn column in table.Columns)
        {
            column.SortMode=DataGridViewColumnSortMode.Programmatic;
            var index=column.Index;
            column.MinimumWidth=P(index switch {6=>46,7 or 8=>64,5=>73,4=>74,0=>78,2 or 3=>96,_=>58});
            if(index is 4 or 7 or 8 or 10 or 11 or 12)
            {
                column.DefaultCellStyle.Alignment=DataGridViewContentAlignment.MiddleRight;
                column.HeaderCell.Style.Alignment=DataGridViewContentAlignment.MiddleRight;
            }
        }
        table.Columns[7].ToolTipText="Observed update rate of sampled readings. Fast changes may occur between samples.";
        table.Columns[8].ToolTipText="Time since the source supplied this reading";
        table.Columns[9].ToolTipText="Up to 60 sampled readings. Each row uses its own range.";
        foreach(var c in new[]{10,11})table.Columns[c].ToolTipText="Decoder range since the source began reporting, excluding unavailable readings";
        table.Columns[12].ToolTipText="Signed change from a baseline with matching source, units and reference";
    }
    void RestoreInspectionOrder()
    {
        if(table.ColumnCount==0)return;
        var order=columnOrder.GetValueOrDefault(page);
        if(order==null||order.Length!=table.ColumnCount)
            order=page==1?defaultSignalOrder:null;
        if(order==null)return;
        for(int i=0;i<order.Length;i++)table.Columns[order[i]].DisplayIndex=i;
    }
    int[] SignalLayout()
    {
        int[] widths=signalWidths.Select(w=>w*10).ToArray();
        foreach(var i in new[]{1,10,11,12,13})widths[i]=0;
        if(columnLayout.TryGetValue(1,out var old) && old.Length is 6 or 14) Array.Copy(old,widths,old.Length);
        for(int i=0;i<widths.Length;i++)
            if(RequiredSignalColumn(i)&&widths[i]==0)widths[i]=signalWidths[i]*10;
        return widths;
    }
    bool applyingSignalColumns;
    void ApplySignalColumns()
    {
        if(applyingSignalColumns||table.ColumnCount!=signalWidths.Length||table.IsDisposed)return;
        applyingSignalColumns=true;
        try
        {
            var layout=SignalLayout();
            int available=table.ClientSize.Width-SystemInformation.VerticalScrollBarWidth;
            if(available<P(855))layout[9]=0;
            if(available<P(735))layout[7]=0;
            if(baseline!=null)layout[12]=Math.Max(layout[12],signalWidths[12]*10);
            table.SuspendLayout();
            for(int i=0;i<layout.Length;i++)
            {
                if(layout[i]>0)table.Columns[i].FillWeight=layout[i]/10f;
                table.Columns[i].Visible=layout[i]>0;
            }
        }
        finally {table.ResumeLayout(true);applyingSignalColumns=false;}
    }
    void SaveColumnLayout()
    {
        var widths=ColumnSizes();
        if(page==1)
        {
            var old=SignalLayout();
            foreach(int i in new[]{7,9})
                if(!table.Columns[i].Visible)widths[i]=old[i];
            if(baseline!=null)widths[12]=old[12];
        }
        columnLayout[page]=widths;
        columnOrder[page]=table.Columns.Cast<DataGridViewColumn>().OrderBy(c=>c.DisplayIndex).Select(c=>c.Index).ToArray();
    }
    void AddInspectionMenu(ContextMenuStrip menu)
    {
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Evidence drawer",null,(_,_)=>ToggleDetails()).Enabled=Selected!=null;
        var side=new ToolStripMenuItem("Dock evidence on the right when space permits"){Checked=dockRight};
        side.Click+=(_,_)=>{dockRight=!dockRight;EvidenceHidden=false;LayoutEvidence();};
        menu.Items.Add(side);
        menu.Items.Add("Reset layout for this view",null,(_,_)=>{
            columnOrder.Remove(page);columnLayout.Remove(page);rankColumn=-1;rankedSignals.Clear();
            if(page==1)baseline=null;
            var key=Selected?.Id;
            ShowPage(page,search.Text,scope,category);if(key!=null)FocusItem(key);
        });
    }
    void UpdateInspectionActions()
    {
        if(page is not (1 or 11))return;
        foreach(Button b in actions.Controls)
        {
            switch(b.Name)
            {
                case "fleetFreeze":
                    b.Text=b.AccessibleName=signalHold==null?"Freeze display":receivers.Count>0?"Return to live":"Resume display";
                    tips.SetToolTip(b,"Freeze or resume the displayed signals. Input and recording continue.");
                    break;
                case "fleetBaseline":
                    b.Text=b.AccessibleName=baseline==null?"Set baseline":"Clear baseline";
                    tips.SetToolTip(b,"Compare verified numeric readings at this time with later readings from the same source.");
                    break;
                case "fleetCompare":b.Visible=body.ClientSize.Width>=P(940)&&signalHold==null;break;
                case "fleetDetach":b.Text=b.AccessibleName=signalHold==null?"Live chart":"Frozen chart";break;
                case "fleetSync":b.Enabled=pins.Count>0;break;
            }
        }
    }
    void SignalMenu()
    {
        var menu=new ContextMenuStrip();
        if(Selected?.Model is MarineValue v)
        {
            if(v.Frames.Count>1)
            {
                var frames=new ToolStripMenuItem("Supporting packets");
                foreach(var seq in v.Frames.Distinct())
                    frames.DropDownItems.Add($"{v.Network.Replace("&","&&")} · #{seq}",null,(_,_)=>ViewEvidence(v.Network+"#"+seq));
                menu.Items.Add(frames);
            }
            if(v.Pgn is {} pgn&&v.Protocol is "nmea2000" or "ydraw")
                menu.Items.Add("PGN fields…",null,(_,_)=>BrowseCatalog(pgn.ToString()));
            menu.Items.Add("Protocol tools…",null,(_,_)=>OpenProtocolTools(v.Network));
        }
        if(signalHold==null)menu.Items.Add("Compare signals…",null,(_,_)=>Pair());
        menu.Items.Add("Compare pinned charts",null,(_,_)=>OpenComparison()).Enabled=pins.Count>0;
        menu.Items.Add("Rules…",null,(_,_)=>EditRules());
        if(rankColumn>=0)menu.Items.Add("Reset sort",null,(_,_)=>{
            rankedSignals.Clear();rankColumn=-1;
            foreach(DataGridViewColumn c in table.Columns)c.HeaderCell.SortGlyphDirection=SortOrder.None;
            Render();
        });
        var button=actions.Controls["fleetSignalMore"]!;
        menu.Closed+=(_,_)=>menu.Dispose();menu.Show(button,0,button.Height);
    }

    sealed record InspectionPreferences(int Version,Dictionary<int,int[]> Columns,Dictionary<int,int[]> Order,
        Dictionary<int,string> Filters,bool Right,bool Hidden,int Width,int Height,bool TrafficHidden=false);
    static string InspectionPath=>Path.Combine(Path.GetDirectoryName(VesselProfile.DefaultPath)!,"inspection-v1.json");
    void LoadInspectionPreferences()
    {
        if(!inspectionPreferencesEnabled||!File.Exists(InspectionPath))return;
        try
        {
            if(new FileInfo(InspectionPath).Length>128*1024)return;
            var saved=JsonSerializer.Deserialize<InspectionPreferences>(File.ReadAllText(InspectionPath));
            if(saved is not {Version:1,Columns:not null,Order:not null,Filters:not null})return;
            foreach(var (key,widths) in saved.Columns)
                if(key>=0&&key<pages.Length&&widths is {Length:>0 and <=16}&&widths.Any(w=>w>0)&&widths.All(w=>w is >=0 and <=10000))
                    columnLayout[key]=widths;
            foreach(var (key,order) in saved.Order)
                if(key>=0&&key<pages.Length&&order is {Length:>0 and <=16}&&order.Order().SequenceEqual(Enumerable.Range(0,order.Length)))
                    columnOrder[key]=order;
            foreach(var (key,filter) in saved.Filters)
                if(key>=0&&key<pages.Length&&filter is {Length:>0 and <=256}&&!filter.Any(char.IsControl))savedFilters[key]=filter;
            dockRight=saved.Right;detailsHidden=saved.Hidden;trafficDetailsHidden=saved.TrafficHidden;
            drawerWidth=Math.Clamp(saved.Width,190,800);drawerHeight=Math.Clamp(saved.Height,74,500);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException)
        {Message("Unable to load the previous inspection layout. Using defaults.");}
    }
    void SaveInspectionPreferences()
    {
        if(!inspectionPreferencesEnabled)return;
        try
        {
            var next=new InspectionPreferences(1,columnLayout,columnOrder,savedFilters,dockRight,detailsHidden,drawerWidth,drawerHeight,trafficDetailsHidden);
            Directory.CreateDirectory(Path.GetDirectoryName(InspectionPath)!);
            var temp=InspectionPath+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {File.WriteAllText(temp,JsonSerializer.Serialize(next));File.Move(temp,InspectionPath,true);}
            finally {if(File.Exists(temp))File.Delete(temp);}
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException)
        {System.Diagnostics.Debug.WriteLine("Unable to save inspection layout. "+e.Message);}
    }
}
