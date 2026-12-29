using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    void InspectBytes()
    {
        if(Selected?.Model is not MarineWire item || item.Packet.Gap!=null)return;
        var history=(heldPackets??run.Traffic).Select(w=>w.Packet)
            .Where(p=>p.Network==item.Packet.Network && p.Sequence<=item.Packet.Sequence)
            .TakeWhile(p=>p.Gap==null).Take(32).Reverse().ToArray();
        if(history.LastOrDefault()?.Sequence!=item.Packet.Sequence)history=[item.Packet];
        using var inspector=new SerialInspector(style,history);
        inspector.ShowDialog(this);
    }
}

// A fixed snapshot. The preview has its own decoder state and no transport.
internal sealed class SerialInspector : Form
{
    static readonly string[] Decoders=["nmea0183","ydraw","vedirect","modbus",..SerialProfiles.Keys.Where(k=>k!=SerialProfiles.Raw)];
    static string NameOf(string k)=>k switch
    {
        "nmea0183"=>"NMEA 0183 / AIS","ydraw"=>"Yacht Devices RAW","vedirect"=>"VE.Direct TEXT",
        "modbus"=>"Modbus RTU · observe reads",_=>SerialProfiles.Label(k)
    };
    internal SerialInspector(ViewStyle style,MarinePacket[] packets)
    {
        var p=packets[^1];
        Text="Inspect bytes · "+p.Network+" #"+p.Sequence;
        AutoScaleMode=AutoScaleMode.Dpi;StartPosition=FormStartPosition.CenterParent;
        BackColor=style.Background;ForeColor=style.Ink;
        Font=new Font("Segoe UI",10f);
        var area=Screen.FromControl(this).WorkingArea;
        ClientSize=new(Math.Min(this.Px(850),area.Width-70),Math.Min(this.Px(590),area.Height-90));
        MinimumSize=new(this.Px(485),this.Px(330));
        var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=4,Padding=new(this.Px(16))};
        grid.ColumnStyles.Add(new(SizeType.Percent,100));
        grid.RowStyles.Add(new(SizeType.AutoSize));grid.RowStyles.Add(new(SizeType.AutoSize));
        grid.RowStyles.Add(new(SizeType.Percent,100));grid.RowStyles.Add(new(SizeType.AutoSize));
        var title=new Label{AutoSize=true,UseMnemonic=false,ForeColor=style.Ink,Margin=new(3,3,3,this.Px(12)),
            Text=$"{(SerialProfiles.Known(p.Protocol)?SerialProfiles.Label(p.Protocol):p.Protocol)}    ·    {p.Utc:HH:mm:ss.fff} UTC    ·    {p.Data.Length} bytes    ·    {packets.Length} retained packets"};
        var view=new ComboBox{Name="byteView",AccessibleName="Inspect as",Dock=DockStyle.Fill,
            DropDownStyle=ComboBoxStyle.DropDownList,BackColor=style.Surface,ForeColor=style.Ink,MaxDropDownItems=14};
        view.Items.AddRange(["Hex and ASCII","Changes from the previous packet"]);
        if(p.Protocol==SerialProfiles.Raw)
        {
            view.Items.Add("Find matching decoders");
            view.Items.AddRange(Decoders.Select(k=>"Try decoder  ·  "+NameOf(k)).ToArray());
        }
        var report=new TextBox{Name="byteReport",AccessibleName="Packet information",ReadOnly=true,Multiline=true,WordWrap=false,
            Font=new Font("Consolas",10f),Dock=DockStyle.Fill,ScrollBars=ScrollBars.Both,
            ForeColor=style.Ink,BackColor=style.Surface,Margin=new(3,this.Px(12),3,this.Px(10))};
        var close=ViewUi.Button("byteClose","Close",Close);style.StyleButton(close,true);
        var tools=ViewUi.Tools("byteActions");
        var copy=ViewUi.Button("copyBytes","Copy hex",()=>{
            try{if(p.Data.Length!=0)Clipboard.SetText(Convert.ToHexString(p.Data));}
            catch(Exception e){MessageBox.Show(this,e.GetBaseException().Message,"Copy hex");}
        });
        style.StyleButton(copy);tools.Controls.AddRange([close,copy]);CancelButton=close;
        grid.Controls.Add(title,0,0);grid.Controls.Add(view,0,1);grid.Controls.Add(report,0,2);grid.Controls.Add(tools,0,3);
        Controls.Add(grid);
        view.SelectedIndexChanged+=(_,_)=>
        {
            try
            {
                report.Text=view.SelectedIndex switch
                {
                    0=>Dump(p),
                    1=>Changes(packets),
                    2=>Identify(packets),
                    _=>Preview(Decoders[view.SelectedIndex-3],packets)
                };
            }
            catch(Exception ex){report.Text=ex.GetBaseException().Message;}
            report.SelectionStart=0;report.ScrollToCaret();
        };
        view.SelectedIndex=0;
    }

    internal static string Dump(MarinePacket p)
    {
        var text=new StringBuilder();
        if(p.Protocol==SerialProfiles.Raw)text.AppendLine("Clue    "+SerialProfiles.Suggest(p.Data)).AppendLine("Try a decoder above to inspect the retained bytes offline.").AppendLine();
        if(p.ArrivalUtc.HasValue)text.AppendLine($"PC arrival    {p.ArrivalUtc:O}    {p.ClockNote}").AppendLine();
        if(p.ModbusLatencyMs.HasValue)text.AppendLine($"Request to response    {p.ModbusLatencyMs:0.##} ms").AppendLine();
        text.AppendLine("Offset  00 01 02 03 04 05 06 07  08 09 0A 0B 0C 0D 0E 0F   ASCII");
        for(int i=0;i<p.Data.Length;i+=16)
        {
            text.Append($"{i:X4}    ");
            for(int j=0;j<16;j++)
            {
                if(j==8)text.Append(' ');
                text.Append(i+j<p.Data.Length?$"{p.Data[i+j]:X2} ":"   ");
            }
            text.Append("  ");
            foreach(byte b in p.Data.AsSpan(i,Math.Min(16,p.Data.Length-i)))text.Append(b is >=32 and <=126?(char)b:'.');
            text.AppendLine();
        }
        return text.ToString();
    }

    internal static string Changes(MarinePacket[] packets)
    {
        if(packets.Length<2)return "No previous packet in this uninterrupted capture.";
        var a=packets[^2];var b=packets[^1];
        var text=new StringBuilder().AppendLine($"#{a.Sequence} → #{b.Sequence}     {(b.Utc-a.Utc).TotalMilliseconds:0.###} ms     {a.Data.Length} → {b.Data.Length} bytes")
            .AppendLine("Offsets are hexadecimal. Each row compares the same offset.").AppendLine()
            .AppendLine("Offset   Before   After   Changed bits (XOR)");
        int differences=0;
        for(int i=0;i<Math.Max(a.Data.Length,b.Data.Length);i++)
        {
            int before=i<a.Data.Length?a.Data[i]:-1,after=i<b.Data.Length?b.Data[i]:-1;
            if(before==after)continue;
            string Hex(int n)=>n<0?"--":n.ToString("X2");
            string bits=before<0 || after<0?"—":Convert.ToString(before^after,2).PadLeft(8,'0');
            text.AppendLine($"{i:X4}       {Hex(before)}      {Hex(after)}     {bits}");differences++;
        }
        return text.AppendLine().Append($"{differences} changed offsets").ToString();
    }

    internal static string Identify(MarinePacket[] packets)
    {
        // Do not infer DMX timing from chunks or try to identify an addressless
        // reply. Try bounded, independent receive decoders against a copy.
        int first=packets.Length,remaining=16384;
        while(first>0 && packets[first-1].Data.Length<=remaining)remaining-=packets[--first].Data.Length;
        var sample=packets[first..];
        var rows=new List<(string Name,int Readings,int Good,int Rejected)>();
        foreach(string key in Decoders.Where(k=>k!="dmx"))
        {
            var result=TryFrames(key,sample,false);
            if(result.Good>0)rows.Add((NameOf(key),result.Signals,result.Good,result.Total-result.Good));
        }
        var report=new StringBuilder().AppendLine($"Passive decoder check · {sample.Length} retained packets · up to 128 frames per decoder")
            .AppendLine("A match is a clue. Verify the device and framing before interpreting readings.")
            .AppendLine("DMX needs a known frame boundary and is excluded from automatic checks.").AppendLine();
        foreach(var row in rows.OrderByDescending(r=>r.Readings>0).ThenByDescending(r=>r.Good))
            report.AppendLine(row.Name).AppendLine($"    {row.Good} accepted · {row.Rejected} rejected · {row.Readings} latest readings").AppendLine();
        if(rows.Count==0)report.AppendLine("No complete matching frames. Check baud, parity and packet boundaries.");
        return report.ToString();
    }

    internal static string Preview(string key,MarinePacket[] packets)=>TryFrames(key,packets,true).Text;
    static (string Text,int Total,int Good,int Signals) TryFrames(string key,MarinePacket[] packets,bool verbose)
    {
        // Cap work independently of the size and framing of the recorded stream.
        var meter=key=="modbus"?new MeterRegister(1,0,"battery.voltage",1){Map=ModbusMap.Inventory,SerialRtu=true,MonitorOnly=true}:null;
        var monitor=meter==null?null:new RtuMonitor(meter);
        var run=new MarineRun();
        var output=new StringBuilder().AppendLine($"Offline · {NameOf(key)} · {packets.Length} retained packets through #{packets[^1].Sequence}")
            .AppendLine("Only contiguous packets from this input are used. Serial timing and BREAKs may be unavailable.").AppendLine();
        int n=0,accepted=0,errors=0;
        var time=packets[0].Utc;
        void Frame(byte[] bytes)
        {
            if(n>=128)return;
            var w=run.AcceptPacket(new("Preview",key,++n,time,bytes){Register=meter});
            if(!w.Rejected)accepted++;
            if(verbose)output.AppendLine($"#{n}  {w.Kind}  {w.Detail}");
        }
        void Gap(string reason)
        {
            if(++errors<=4 && verbose)output.AppendLine("Gap · "+reason);
            run.Clear();
        }
        var framer=new InputFramer(new("Preview",key,"Serial","COM1",0,9600),Frame,Gap);
        foreach(var p in packets)
        {
            if(n>=128)break;
            if(p.Utc-time>=TimeSpan.FromMilliseconds(40))framer.Idle(true);
            time=p.Utc;
            if(monitor!=null)monitor.Feed(p.Data,p.Utc.Ticks/TimeSpan.TicksPerMillisecond,Frame);
            else framer.Feed(p.Data,key is "dmx" or "rdm");
        }
        framer.Finish();
        run.Publish(time);
        output.AppendLine().AppendLine($"{accepted} of {n} frames accepted · {errors} framing gaps"+(n>=128?" · preview limit reached":""));
        foreach(var v in run.Signals.Take(64))output.AppendLine($"{v.Source}   {v.Label}   {v.Display}");
        if(n==0)output.AppendLine("No complete frames. Check the protocol and packet boundaries.");
        return (output.ToString(),n,accepted,run.Signals.Length);
    }
}
