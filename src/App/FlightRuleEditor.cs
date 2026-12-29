using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed class FlightRuleEditor:Form
{
    static readonly string[] modes=["any","all","sequence"];
    static readonly string[] kindNames=["Below","Above","Fall within interval","Rise within interval","Difference between sources",
        "Missing PGN","Repeated address claim","Sound or tone","Brightness change"];
    static readonly FlightCondition example=new("fall",Metric:"battery.voltage",Unit:"V",Limit:2,WindowMs:200);
    readonly MarinePacket[] packets;
    readonly MarineValue[] signals;
    readonly List<FlightCondition> draft=[];
    readonly ViewStyle style=ViewStyle.For(false);
    readonly ComboBox join=ViewUi.Choice("triggerJoin",146,"Any condition","All together","In sequence"),
        kind=ViewUi.Choice("triggerKind",275,kindNames),network=Editable("triggerNetwork"),metric=Editable("triggerMetric"),
        source=Editable("triggerSource"),peer=Editable("triggerPeer"),peerSignal=Editable("triggerPeerSignal");
    readonly TextBox order=Entry("triggerOrder"),cooldown=Entry("triggerCooldown"),unit=Entry("triggerUnit"),limit=Entry("triggerLimit"),
        window=Entry("triggerWindow"),hold=Entry("triggerHold"),hysteresis=Entry("triggerHysteresis"),fresh=Entry("triggerFresh"),
        pgn=Entry("triggerPgn"),address=Entry("triggerAddress"),frequency=Entry("triggerHz");
    readonly ListBox steps=new(){Name="triggerSteps",Dock=DockStyle.Fill,IntegralHeight=false,HorizontalScrollbar=true,BorderStyle=BorderStyle.FixedSingle};
    readonly Label state=new(){Name="triggerStatus",Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,UseMnemonic=false},
        hint=new(){Name="triggerHint",Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleLeft,UseMnemonic=false};
    readonly TableLayoutPanel fields=new(){Name="triggerFields",ColumnCount=2,AutoSize=true,Dock=DockStyle.Top};
    readonly Dictionary<Control,Label> labels=[];
    readonly Button test;
    bool updating;
    int index;
    internal FlightRule? Rule{get;private set;}
    static TextBox Entry(string key)=>ViewUi.Entry(key,"",130);
    static ComboBox Editable(string key)
    {
        var box=ViewUi.Choice(key,300);
        box.DropDownStyle=ComboBoxStyle.DropDown;
        box.DropDownWidth=550;
        return box;
    }
    int P(int n)=>this.Px(n);
    internal FlightRuleEditor(FlightRule? rule,IEnumerable<MarineValue> signals,IEnumerable<MarinePacket>? history=null)
    {
        this.signals=signals.Where(v=>v.Value.HasValue&&!v.Tentative).Take(2048).ToArray();
        packets=history?.TakeLast(4096).ToArray()??[];
        Rule=rule;
        Name="flightRuleEditor";Text="Advanced trigger   ·   Incident monitor";
        StartPosition=FormStartPosition.CenterParent;ShowInTaskbar=false;
        Font=new Font("Segoe UI",10);AutoScaleMode=AutoScaleMode.Dpi;BackColor=style.Background;ForeColor=style.Ink;
        var bounds=Screen.FromControl(this).WorkingArea;
        ClientSize=new(Math.Min(P(958),bounds.Width-40),Math.Min(P(660),bounds.Height-94));
        MinimumSize=new(Math.Min(P(820),bounds.Width-40),Math.Min(P(546),bounds.Height-55));
        var body=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new(P(16)),ColumnCount=1,RowCount=6};
        body.ColumnStyles.Add(new(SizeType.Percent,100));
        foreach(int size in new[]{36,0,-1,65,56,0})body.RowStyles.Add(size==0?new(SizeType.AutoSize):
            size<0?new(SizeType.Percent,100):new(SizeType.Absolute,P(size)));
        body.Controls.Add(new Label{Text="Capture an incident when…",Dock=DockStyle.Fill,Font=new Font(Font,FontStyle.Bold)},0,0);
        Button B(string id,string caption,Action action,bool primary=false)
        {
            var b=ViewUi.Button("trigger"+id,caption,action);style.StyleButton(b,primary);return b;
        }
        var config=ViewUi.Tools("triggerConfig");
        order.Width=P(81);cooldown.Width=P(81);join.Width=P(156);
        config.Controls.AddRange([join,ViewUi.Caption("Within (ms)"),order,ViewUi.Caption("Rule cooldown (ms)"),cooldown,
            B("Open","Open…",()=>Guard(Open)),B("Save","Save as…",()=>Guard(Save))]);
        body.Controls.Add(config,0,1);
        var main=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=new(0,P(7),0,0)};
        main.ColumnStyles.Add(new(SizeType.Percent,37));main.ColumnStyles.Add(new(SizeType.Percent,63));
        main.RowStyles.Add(new(SizeType.Percent,100));
        var left=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=2,Margin=new(0,0,P(12),0)};
        left.RowStyles.Add(new(SizeType.Percent,100));left.RowStyles.Add(new(SizeType.AutoSize));
        var actions=ViewUi.Tools("triggerConditions");actions.Padding=new(0,P(7),0,0);
        actions.Controls.AddRange([B("Add","+ Add",()=>Guard(Add)),B("Remove","Remove",Remove),
            B("Up","Up",()=>Guard(()=>MoveStep(-1))),B("Down","Down",()=>Guard(()=>MoveStep(1)))]);
        left.Controls.Add(steps,0,0);left.Controls.Add(actions,0,1);main.Controls.Add(left,0,0);
        fields.ColumnStyles.Add(new(SizeType.Absolute,P(173)));fields.ColumnStyles.Add(new(SizeType.Percent,100));
        var scroll=new Panel{AutoScroll=true,Dock=DockStyle.Fill};
        scroll.Controls.Add(fields);main.Controls.Add(scroll,1,0);body.Controls.Add(main,0,2);
        void Row(string caption,Control c)
        {
            int n=fields.RowCount++;
            fields.RowStyles.Add(new(SizeType.AutoSize));
            var label=ViewUi.Caption(caption);label.ForeColor=style.Muted;
            labels.Add(c,label);fields.Controls.Add(label,0,n);
            c.AccessibleName=caption;
            if(c is ComboBox)c.Anchor=AnchorStyles.Left|AnchorStyles.Right;
            else c.Width=P(170);
            fields.Controls.Add(c,1,n);
        }
        Row("Condition",kind);Row("Network",network);Row("Metric",metric);Row("Unit",unit);Row("Signal ID",source);
        Row("Compare network",peer);Row("Compare signal ID",peerSignal);Row("PGN",pgn);Row("Source address",address);
        Row("Limit",limit);Row("Window (ms)",window);Row("Frequency (Hz)",frequency);
        Row("Hold for (ms)",hold);Row("Hysteresis",hysteresis);Row("Fresh for (ms)",fresh);
        hint.ForeColor=style.Muted;
        body.Controls.Add(hint,0,3);body.Controls.Add(state,0,4);
        var bottom=ViewUi.Tools("triggerActions");
        test=B("Test","Test recent packets",Test);test.Enabled=packets.Length>0;
        var cancel=B("Cancel","Cancel",()=>DialogResult=DialogResult.Cancel);CancelButton=cancel;
        bottom.Controls.AddRange([B("Apply","Use rule",()=>Guard(()=>{Rule=Read();DialogResult=DialogResult.OK;}),true),
            test,B("Check","Validate",()=>Guard(()=>{var r=Read();Notice("Valid   ·   "+r.Summary+". Arming is a separate step.");})),
            B("Clear","Clear rule",()=>{Rule=null;DialogResult=DialogResult.OK;}),cancel]);
        body.Controls.Add(bottom,0,5);Controls.Add(body);
        foreach(var net in this.signals.Select(v=>v.Network).Distinct().Order()){network.Items.Add(net);peer.Items.Add(net);}
        foreach(var m in this.signals.Select(v=>v.Metric).Append("battery.voltage").Append("engine.rpm").Append("navigation.heading").Distinct().Order())
            metric.Items.Add(m);
        join.SelectedIndexChanged+=(_,_)=>order.Enabled=join.SelectedIndex==2;
        kind.SelectedIndexChanged+=(_,_)=>{if(!updating)Configure(true);};
        metric.TextChanged+=(_,_)=>{if(!updating){source.Text=peerSignal.Text="";Sources(true);}};
        network.TextChanged+=(_,_)=>{if(!updating){source.Text="";Sources(false);}};
        peer.TextChanged+=(_,_)=>{if(!updating){peerSignal.Text="";Sources(false);}};
        steps.SelectedIndexChanged+=(_,_)=>{
            if(updating||steps.SelectedIndex<0||steps.SelectedIndex==index)return;
            int next=steps.SelectedIndex;
            if(Guard(Commit))SelectStep(next);else{updating=true;steps.SelectedIndex=index;updating=false;}
        };
        LoadRule(rule??new("any",[example]));
    }
    static string N(double n)=>n.ToString("R",CultureInfo.CurrentCulture);
    static int Number(TextBox box)=>int.TryParse(box.Text,out int n)?n:throw new ArgumentException("Enter a whole number for "+box.AccessibleName+".");
    static double Real(TextBox box)
    {
        if(double.TryParse(box.Text,NumberStyles.Float,CultureInfo.CurrentCulture,out double n)||
           double.TryParse(box.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out n))return n;
        throw new ArgumentException("Enter a number for "+box.AccessibleName+".");
    }
    void Sources(bool assignUnit)
    {
        var rows=signals.Where(v=>v.Metric==metric.Text).ToArray();
        void Fill(ComboBox c,string net)
        {
            string text=c.Text;
            c.Items.Clear();c.Items.AddRange(rows.Where(v=>v.Network==net).Select(v=>v.Id).Distinct().ToArray());c.Text=text;
        }
        Fill(source,network.Text);Fill(peerSignal,peer.Text);
        if(assignUnit)unit.Text=rows.FirstOrDefault()?.Unit??metric.Text switch{"engine.rpm"=>"rpm","battery.voltage"=>"V","navigation.heading"=>"°",_=>unit.Text};
    }
    void Configure(bool changed)
    {
        string k=FlightCondition.Kinds[kind.SelectedIndex];
        bool numeric=new FlightCondition(k).Numeric,media=k is "tone" or "light",pair=k=="difference";
        void ShowField(Control field,bool displayed,string? title=null)
        {
            if(title!=null){field.AccessibleName=title;labels[field].Text=title;}
            field.Visible=labels[field].Visible=displayed;
        }
        fields.SuspendLayout();
        ShowField(network,!media);ShowField(metric,numeric);ShowField(unit,numeric);ShowField(source,numeric);
        ShowField(peer,pair);ShowField(peerSignal,pair);ShowField(address,k is "missing" or "claim");ShowField(pgn,k=="missing");
        ShowField(limit,media||numeric,k switch{"tone"=>"Peak (0–1)","light"=>"Change (0–1)","difference" or "rise" or "fall"=>"Minimum change",_=>"Limit"});
        ShowField(window,k is "rise" or "fall" or "missing" or "difference",pair?"Max skew (ms)":"Window (ms)");
        ShowField(frequency,k=="tone");ShowField(hold,media||numeric);ShowField(fresh,media||numeric);ShowField(hysteresis,media||numeric);
        if(changed&&media){limit.Text=N(.2);hysteresis.Text="0";}
        if(changed&&numeric&&limit.Text=="")limit.Text="1";
        fields.ResumeLayout();
        hint.Text=k switch {
            "tone"=>"Use 0 Hz for any sound or a target frequency within ±25 Hz. Peak is a fraction of full scale. Enable microphone capture before arming.",
            "light"=>"Compare the center of the image with the first frame after arming or a gap. Enable camera capture before arming.",
            "claim"=>"Match a repeated NAME on one network. A repeat can follow a request or an address conflict. Leave network or address blank for any.",
            "missing"=>"Watch each source after its first matching PGN. Leave network or source address blank for any. An interruption resets the watch.",
            "difference"=>"Choose two networks with the same metric and unit. Pin signal IDs when multiple devices report it. Max skew limits the timing difference between readings.",
            _=>"Leave network and signal ID blank for any matching input. Set hold to require repeated observations. Hysteresis controls the return to normal in the same unit."};
    }
    void LoadRule(FlightRule rule)
    {
        draft.Clear();draft.AddRange(rule.Conditions);join.SelectedIndex=Array.IndexOf(modes,rule.Join);
        order.Enabled=join.SelectedIndex==2;order.Text=rule.SequenceMs.ToString();cooldown.Text=rule.CooldownMs.ToString();
        SelectStep(0);
        Notice(packets.Length==0?"No recent packets to test. Validate the rule, then review the monitored inputs before arming.":
            $"Test this draft against {packets.Length:N0} recent packets. Testing opens no devices and saves no incident.");
    }
    void SelectStep(int i)
    {
        updating=true;index=i;
        steps.Items.Clear();
        for(int j=0;j<draft.Count;j++)steps.Items.Add($"{j+1}.  {draft[j].Caption}");
        steps.SelectedIndex=i;
        var c=draft[i];
        kind.SelectedIndex=Array.IndexOf(FlightCondition.Kinds,c.Kind);metric.Text=c.Metric;network.Text=c.Network;
        unit.Text=c.Unit;source.Text=c.Signal;peer.Text=c.Peer;peerSignal.Text=c.PeerSignal;Sources(false);
        limit.Text=N(c.Limit);window.Text=c.WindowMs.ToString();hysteresis.Text=N(c.Hysteresis);hold.Text=c.HoldMs.ToString();
        fresh.Text=c.FreshMs.ToString();pgn.Text=c.Pgn.ToString();address.Text=c.Address?.ToString()??"";
        frequency.Text=c.FrequencyHz.ToString();Configure(false);updating=false;
    }
    void Commit()
    {
        var k=FlightCondition.Kinds[kind.SelectedIndex];
        bool numeric=new FlightCondition(k).Numeric,media=k is "tone" or "light",level=numeric||media,pair=k=="difference";
        var c=new FlightCondition(k,media?"":network.Text.Trim(),numeric?metric.Text.Trim():"",numeric?unit.Text.Trim():"",
            level?Real(limit):0,pair||k is "rise" or "fall" or "missing"?Number(window):1000,level?Number(hold):0,level?Real(hysteresis):0,pair?peer.Text.Trim():"",
            k=="missing"?Number(pgn):0,!level&&address.Text.Trim()!=""?Number(address):null,k=="tone"?Number(frequency):0,
            numeric?source.Text.Trim():"",pair?peerSignal.Text.Trim():"",level?Number(fresh):2000);
        c.Validate();draft[index]=c;
        updating=true;steps.Items[index]=$"{index+1}.  {c.Caption}";updating=false;
    }
    FlightRule Read()
    {
        Commit();
        var result=new FlightRule(modes[join.SelectedIndex],draft.ToArray(),join.SelectedIndex==2?Number(order):2000,Number(cooldown));
        result.Validate();return result;
    }
    void Add()
    {
        if(draft.Count>=8)throw new ArgumentException("Up to eight conditions per rule.");
        Commit();draft.Add(new("below",Metric:"battery.voltage",Unit:"V",Limit:11.5));SelectStep(draft.Count-1);
    }
    void Remove()
    {
        if(draft.Count<=1){Notice("Use Clear rule to remove the last condition.");return;}
        draft.RemoveAt(index);SelectStep(Math.Min(index,draft.Count-1));
    }
    void MoveStep(int delta)
    {
        int next=index+delta;
        if(next<0||next>=draft.Count)return;
        Commit();(draft[index],draft[next])=(draft[next],draft[index]);SelectStep(next);
    }
    void Open()
    {
        using var picker=new OpenFileDialog{Filter="Flight trigger (*.json)|*.json",Title="Review a saved or proposed rule"};
        if(picker.ShowDialog(this)!=DialogResult.OK)return;
        using var file=File.OpenRead(picker.FileName);
        if(file.Length>FlightRule.MaxBytes)throw new ArgumentException("Rule exceeds 32 KiB.");
        byte[] bytes=new byte[file.Length];file.ReadExactly(bytes);
        LoadRule(FlightRule.Parse(Encoding.UTF8.GetString(bytes).TrimStart('\ufeff')));
    }
    void Save()
    {
        var json=Read().ToJson();
        using var picker=new SaveFileDialog{Filter="Flight trigger (*.json)|*.json",FileName="trigger.json",Title="Save a new rule · may include network and signal IDs"};
        if(picker.ShowDialog(this)!=DialogResult.OK)return;
        using var stream=new FileStream(picker.FileName,FileMode.CreateNew,FileAccess.Write);
        stream.Write(Encoding.UTF8.GetBytes(json));Notice("Saved a new rule. Existing files are preserved.");
    }
    internal static string Preview(FlightRule rule,MarinePacket[] packets)
    {
        if(rule.NeedsVideo||rule.NeedsAudio)return "Media checks require the corresponding track when armed. Packet preview skips media rules.";
        if(packets.Length==0)return "No packets available.";
        DateTime now=packets[0].ArrivalUtc??packets[0].Utc;
        var engine=new FlightTriggers(rule,now);
        var run=new MarineRun();int count=0,gaps=0;
        DateTime? first=null;
        foreach(var p in packets)
        {
            var at=p.ArrivalUtc??p.Utc;
            if(at>now)now=at;
            if(engine.Tick(now)){first??=now;count++;}
            var wire=run.AcceptFresh(p,out var values);
            if(wire.Rejected||p.Gap!=null){engine.Reset();gaps++;continue;}
            if(engine.Offer(p,values,now)){first??=now;count++;}
        }
        return $"{count} {(count==1?"match":"matches")} in {packets.Length:N0} retained packets · {gaps} gaps or rejects"+
            (first.HasValue?$" · first at {first:HH:mm:ss.fff} UTC.":".")+" Preview uses the standard decoder and excludes the recorder cooldown.";
    }
    async void Test()
    {
        if(packets.Length==0)return;
        test.Enabled=false;
        try
        {
            var rule=Read();
            Notice("Checking the packet snapshot…");
            string message=await Task.Run(()=>Preview(rule,packets));
            if(!IsDisposed)Notice(message);
        }
        catch(Exception e){if(!IsDisposed)Notice(e.Message,true);}
        finally{if(!IsDisposed)test.Enabled=true;}
    }
    bool Guard(Action action)
    {
        try{action();return true;}catch(Exception e){Notice(e.Message,true);return false;}
    }
    void Notice(string text,bool error=false){state.Text=text;state.ForeColor=error?style.Error:style.Accent;}
}
