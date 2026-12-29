using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MainForm
{
    internal sealed record Destination(string Title,string Detail,string Keywords,Action Open,string? Blocked=null)
    {
        public override string ToString()=>Title;
    }

    // Only navigation and user-facing dialogs belong in the launcher. Selecting a
    // search result must never open hardware, edit settings or start recording.
    internal IEnumerable<Destination> Destinations()
    {
        string? idle=IsOpen || IsRecording?(demoInput?"Stop the current demo first.":"Stop the current capture first."):
            timeline!=null?"Close the current CSV replay first.":null;
        string? replayOnly=timeline==null?"Open a CSV recording first.":null;
        yield return new("Marine demo","Trace a 200 rpm gateway fault across six simulated inputs.",
            "simulation bridge mismatch rpm six network",()=>OpenMarine("demo"));
        yield return new("Marine diagnostics","Follow this session or add independent inputs.",
            "multi network nmea 0183 nmea0183 ais serial yacht devices wifi ydwg yden ydnr rs422 usb-rs422 torqeedo fastnet j1708 j1587 pylontech jk bms dmx rdm mk3 gill usb-rs485 usb-rs-485 rs485 rs-485 2ch 4ch 8ch rtu waveshare tcp udp can ve.direct vedirect victron modbus yacht devices",()=>OpenMarine());
        yield return new("Serial workshop","Compare two battery meters on 16 simulated inputs.",
            "offline workshop serial demonstration monitor",()=>OpenMarine("serial"));
        yield return new("Find input","Choose a marine device or protocol, then review the stopped setup.",
            "equipment setup serial find input add connection",()=>OpenMarine("finder"));
        yield return new("Open recordings","Replay .marine logs, NMEA 0183 text or several files.",
            "marine files csv nmea 0183 nmea0183 log file import compare merge",()=>OpenMarine("open"));
        yield return new("Vessel systems","Inspect the dashboard and equipment register.",
            "inventory service devices alarms maintenance vessel demo propulsion fuel tanks wind weather depth gps navigation heading speed",ShowVessel);
        yield return new("J1939 engines","Inspect propulsion, engine faults and controller references.",
            "spn fmi ecu dtc diesel controller engine database dbc oil pressure coolant temperature",()=>OpenCan(enginesOnly:true),idle);
        yield return new("Battery / Raw CAN","Inspect a BMS, individual cells or raw CAN frames.",
            "battery bms jk jkbms jbd pytes byd lithium inverter voltages temperature",()=>OpenCan(),idle);
        yield return new("AI sharing","Review local agent permissions in Marine diagnostics.",
            "agent mcp assistant attach codex chatgpt",()=>OpenMarine("agent"));
        yield return new("NMEA 2000 demo","Investigate an intermittent heading sensor.",
            "n2k nmea2000 simulation compass example",()=>demo.PerformClick(),idle);
        yield return new("Engine demo","Explore a simulated twin-engine J1939 recording.",
            "engine simulation j1939 trial faults port starboard",()=>OpenCan(enginesOnly:true,startDemo:true),idle);
        yield return new("Battery demo","Explore a simulated JK battery and its cells.",
            "jk jkbms bms simulation cells",()=>OpenCan(startDemo:true),idle);
        yield return new("Test bench","Simulate instruments, autopilot inputs or custom CAN signals.",
            "bench simulate engine replay rpm panel gauge sweep active node diagnostic test mcp navigation wind",()=>OpenMarine("bench"));
        yield return new("Open CSV","Inspect a single NMEA 2000 or CAN log.",
            "recording replay playback file load",()=>open.PerformClick(),!open.Enabled?idle:null);
        yield return new("Select CAN adapter","Choose a USB adapter, serial firmware or CAN Ethernet gateway.",
            "connect com port usb waveshare usb-can-b usb-can-fd usb-can-fd-b 2-ch-can-to-eth can fd to eth rs232 ethernet tcp udp gateway baud silent fysetc gs_usb canable ucan candlelight cantact pcan peak kvaser seeed slcan lawicel adapters",ManageAdapters,idle);
        yield return new("PGN catalog","Search by number, manufacturer or field. Type a PGN here for a shortcut.",
            "lookup dictionary database reference custom victron canboat register",()=>catalog.PerformClick());
        yield return new("Decoder coverage","Review support for PGNs seen in this session.",
            "unknown missing unsupported vendor",ShowCoverage,Snapshot.Pgns.Count==0?"Start a session or replay with PGNs first.":null);
        yield return new("Settings","Edit appearance, units, labels, archives and alerts.",
            "profile color dark light theme local utc clock alarm limits watchlist",EditSettings);
        yield return new("Session report","Preview and export a printable NMEA 2000 report.",
            "print export save html redacted private",SaveReport);
        yield return new("Compare recordings","Compare this CSV with another trip.",
            "baseline reference replay difference",()=>Run(Compare),replayOnly);
        yield return new("Export time range","Save an interval of the current CSV.",
            "clip replay recording extract trip",()=>Run(ExportRange),replayOnly);
        yield return new("Fault history","Marine diagnostics · automatic findings and rules.",
            "incident history diagnostics cause severity stale alerts limits",()=>OpenMarine("faults"));
        yield return new("Gateways","Marine diagnostics · compare two matching signals.",
            "gateway signal correlation translated mismatch offset",()=>OpenMarine("gateways"));
        yield return new("Energy flow","Marine diagnostics · power, bank settings and energy history.",
            "power victron ve.direct vedirect alternator shore inverter generator electrical energy battery bank solar charge runtime wh",()=>OpenMarine("energy"));
        yield return new("Switching","Marine diagnostics · circuit reports and transitions.",
            "digital switch light state panel czone",()=>OpenMarine("switching"));
        yield return new("Commissioning","Marine diagnostics · inspections, jobs and service reports.",
            "service report export handover job technician print checklist",()=>OpenMarine("commissioning"));

        (string Id,string Title,string Hint)[] pages=[
            ("overview","Overview","Network activity and open issues"),
            ("health","Health","Findings, incidents and session events"),
            ("devices","Devices","Device identity, model and software version"),
            ("sources","Sources","Sender addresses and activity"),
            ("pgns","PGNs","Received messages by parameter group"),
            ("streams","Streams","Refresh rates and update deadlines"),
            ("values","Live data","Decoded measurements and watchlist"),
            ("traffic","Raw traffic","Frame evidence, hexadecimal payloads and filters"),
            ("plots","Graphs","Plot signals and compare trends")
        ];
        int index=0;
        foreach(var page in pages)
            yield return new(page.Title,$"NMEA 2000 · {page.Hint}   ·   Ctrl+{++index}",
                page.Id,()=>views.Navigate(page.Id));
    }

    internal TaskFinder CreateFinder()=>new(style,Destinations().ToArray(),number=>{
        using var dialog=CatalogDialog(number);
        dialog.ShowDialog(this);
    });

    void ShowFinder()
    {
        if(busy||closing)return;
        using var dialog=CreateFinder();
        if(dialog.ShowDialog(this)==DialogResult.OK && !busy && !closing)
            dialog.Selection?.Open();
    }

    internal sealed class TaskFinder : Form
    {
        readonly TextBox query=ViewUi.Entry("taskSearch","Try ‘gateway’, ‘battery’, ‘report’ or a PGN number",500);
        readonly ListBox results=new(){Name="taskResults",AccessibleName="Matching tasks",DrawMode=DrawMode.OwnerDrawFixed,
            BorderStyle=BorderStyle.None,IntegralHeight=false,Dock=DockStyle.Fill};
        readonly Label info=new(){Name="taskHint",Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true};
        readonly Button open;
        readonly ViewStyle style;
        readonly Font strong;
        readonly Destination[] all;
        readonly Action<string> catalog;
        internal Destination? Selection=>results.SelectedItem as Destination;
        int P(int n)=>this.Px(n);

        internal TaskFinder(ViewStyle colors,Destination[] list,Action<string> openCatalog)
        {
            style=colors;all=list;catalog=openCatalog;
            Text="Find a task   ·   Ctrl+K";
            Name="taskFinder";
            Font=new Font("Segoe UI",9.5f);
            strong=new Font(Font,FontStyle.Bold);
            BackColor=style.Background;ForeColor=style.Ink;
            AutoScaleMode=AutoScaleMode.Dpi;StartPosition=FormStartPosition.CenterParent;
            ShowInTaskbar=false;MinimizeBox=false;MaximizeBox=false;
            var area=Screen.FromControl(this).WorkingArea;
            ClientSize=new(Math.Min(P(650),area.Width-P(50)),Math.Min(P(496),area.Height-P(88)));
            MinimumSize=new(P(420),P(250));
            var body=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new(P(14)),RowCount=4,ColumnCount=1};
            body.ColumnStyles.Add(new(SizeType.Percent,100));
            body.RowStyles.Add(new(SizeType.AutoSize));
            body.RowStyles.Add(new(SizeType.AutoSize));
            body.RowStyles.Add(new(SizeType.Percent,100));
            body.RowStyles.Add(new(SizeType.Absolute,P(45)));
            var caption=ViewUi.Caption("Search by task, protocol or PGN number");
            caption.Font=strong;caption.Margin=new(0,0,0,P(8));
            query.AccessibleName=caption.Text;
            query.Dock=DockStyle.Fill;query.Margin=new(0,0,0,P(10));
            query.ForeColor=results.ForeColor=style.Ink;
            query.BackColor=results.BackColor=style.Surface;
            results.ItemHeight=P(53);results.Margin=Padding.Empty;
            info.ForeColor=style.Muted;
            var commands=new Panel{Dock=DockStyle.Fill,Margin=Padding.Empty,Padding=new(0,P(9),0,0)};
            open=ViewUi.Button("openTask","Open",Choose);
            var cancel=ViewUi.Button("cancelTask","Cancel",()=>DialogResult=DialogResult.Cancel);
            style.StyleButton(open,true);style.StyleButton(cancel);
            open.Dock=cancel.Dock=DockStyle.Right;
            commands.Controls.AddRange([info,open,cancel]);
            body.Controls.Add(caption,0,0);body.Controls.Add(query,0,1);body.Controls.Add(results,0,2);body.Controls.Add(commands,0,3);
            Controls.Add(body);
            AcceptButton=open;CancelButton=cancel;
            results.DrawItem+=DrawRow;
            results.SelectedIndexChanged+=(_,_)=>Describe();
            results.MouseDoubleClick+=(_,e)=>{if(results.IndexFromPoint(e.Location)>=0)Choose();};
            query.TextChanged+=(_,_)=>Filter();
            query.KeyDown+=(_,e)=>{
                if(e.KeyCode is not (Keys.Up or Keys.Down))return;
                if(results.Items.Count>0)
                    results.SelectedIndex=Math.Clamp(results.SelectedIndex+(e.KeyCode==Keys.Down?1:-1),0,results.Items.Count-1);
                e.SuppressKeyPress=true;
            };
            Shown+=(_,_)=>query.Focus();
            Filter();
        }

        void Choose()
        {
            if(Selection is {Blocked:null})DialogResult=DialogResult.OK;
        }

        void Describe()
        {
            open.Enabled=Selection is {Blocked:null};
            info.Text=Selection?.Blocked??(Selection==null?"No matching task. Try a shorter search.":$"{results.Items.Count} {(results.Items.Count==1?"match":"matches")}    ·    ↑ ↓ select    ·    Enter opens");
            info.ForeColor=Selection?.Blocked==null?style.Muted:style.Warn;
        }

        void Filter()
        {
            var words=query.Text.Trim().Split(' ',StringSplitOptions.RemoveEmptyEntries);
            var matches=all.Where(entry=>{
                var text=$"{entry.Title} {entry.Detail} {entry.Keywords}";
                return words.All(word=>text.Contains(word,StringComparison.OrdinalIgnoreCase));
            }).OrderByDescending(entry=>entry.Title.Equals(query.Text.Trim(),StringComparison.OrdinalIgnoreCase))
                .ThenBy(entry=>entry.Blocked!=null)
                .ThenBy(entry=>!words.Any(w=>"demo".StartsWith(w,StringComparison.OrdinalIgnoreCase)) &&
                    (entry.Title.Contains("demo",StringComparison.OrdinalIgnoreCase)||entry.Title=="Serial workshop"))
                .ThenByDescending(entry=>entry.Title.StartsWith(query.Text.Trim(),StringComparison.OrdinalIgnoreCase))
                .ToArray();
            results.BeginUpdate();
            try
            {
                results.Items.Clear();
                var number=words.LastOrDefault();
                // Short protocol names such as 0183, 1939 and 2000 must remain discoverable.
                bool explicitPgn=words.Length==2 && words[0].Equals("PGN",StringComparison.OrdinalIgnoreCase);
                if(number is {Length:>=1 and <=6} && number.All(char.IsAsciiDigit) &&
                    (explicitPgn || words.Length==1 && number.Length>=5))
                    results.Items.Add(new Destination("Find PGN "+number,"Search the offline PGN catalog.","",()=>catalog(number)));
                results.Items.AddRange(matches);
                if(results.Items.Count>0)results.SelectedIndex=0;
            }
            finally{results.EndUpdate();}
            Describe();
        }

        void DrawRow(object? sender,DrawItemEventArgs e)
        {
            if(e.Index<0 || e.Index>=results.Items.Count || results.Items[e.Index] is not Destination item)return;
            bool selected=(e.State&DrawItemState.Selected)!=0;
            using var brush=new SolidBrush(selected?style.Tint:style.Surface);
            e.Graphics.FillRectangle(brush,e.Bounds);
            if(selected)
            {
                using var accent=new SolidBrush(style.Accent);
                e.Graphics.FillRectangle(accent,e.Bounds.Left,e.Bounds.Top,P(4),e.Bounds.Height);
            }
            var b=Rectangle.Inflate(e.Bounds,-P(12),-P(4));
            b.Height/=2;
            const TextFormatFlags flags=TextFormatFlags.NoPadding|TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix|
                TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis;
            TextRenderer.DrawText(e.Graphics,item.Title,strong,b,item.Blocked!=null?style.Muted:style.Ink,flags);
            b.Offset(0,b.Height);
            TextRenderer.DrawText(e.Graphics,item.Blocked??item.Detail,Font,b,item.Blocked!=null?style.Warn:style.Muted,flags);
            if(selected)e.DrawFocusRectangle();
        }

        protected override void Dispose(bool disposing)
        {
            if(disposing)strong.Dispose();
            base.Dispose(disposing);
        }
    }
}
