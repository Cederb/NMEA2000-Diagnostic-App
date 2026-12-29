using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    readonly Panel map=new(){Name="fleetTopology",Dock=DockStyle.Fill,AutoScroll=true,Visible=false};
    string? mapSignature;
    bool expandSources;
    void ConfigureMap(Panel parent)
    {
        map.BackColor=style.Surface;
        parent.Controls.Add(map);
    }
    sealed record PathRow(string Left,string Middle,string Right,Action? From,Action? To,bool Comparison=false);
    string DrawNetworkMap(string term)
    {
        List<PathRow> paths=[];
        bool Matches(string value)=>value.Contains(term,StringComparison.OrdinalIgnoreCase);
        var now=DateTime.UtcNow;
        var observed=run.Signals.ToLookup(v=>v.Network);
        var feeds=run.Inputs.ToDictionary(i=>i.Network);
        var inputs=connections.ToDictionary(c=>c.Options.Network);
        foreach(var name in feeds.Keys.Union(inputs.Keys).Order())
        {
            feeds.TryGetValue(name,out var f);
            inputs.TryGetValue(name,out var input);
            // Do not connect a replay source to a configured endpoint with the same label.
            if(input!=null && (!inLiveRun||f==null))
            {
                string saved=name+" · "+input.Health(now,run.Diagnostics.Rules.StaleSeconds);
                if(Matches(saved+" "+input.Channel+" "+input.Driver))
                    paths.Add(new(input.Channel,saved,"Configured · "+ProtocolName(input.Options.Protocol),
                        ()=>AgentNavigate(9,name),()=>AgentNavigate(9,name)));
            }
            if(f==null)continue;
            var live=inLiveRun?input:null;
            string origin=live?.Channel??(following?"Current session":mode.StartsWith("Simulation")?"Simulation":"Recording");
            string label=name+" · "+(live?.Health(now,run.Diagnostics.Rules.StaleSeconds)??ProtocolName(f.Protocol));
            Action left=live==null?()=>AgentNavigate(0,name):()=>AgentNavigate(9,name);
            var devices=observed[name].GroupBy(EquipmentKey).ToArray();
            if(devices.Length==0 && Matches(origin+" "+label))
                paths.Add(new(origin,label,"No decoded sources · traffic",left,()=>{Remember();ShowPage(7,"",name);}));
            if(devices.Length>1 && !expandSources && term.Length==0)
            {
                int stale=devices.Count(g=>g.All(v=>v.Stale));
                int alarms=devices.Count(g=>g.Any(v=>v.Alarm&&!v.Stale));
                string info=$"{devices.Length} sources · {observed[name].Count()} signals"+
                    (alarms==1?" · 1 alert":alarms>0?$" · {alarms} alerts":stale>0?$" · {stale} stale":"");
                paths.Add(new(origin,label,info,left,()=>{Remember();ShowPage(12,"",name);}));
                continue;
            }
            foreach(var group in devices)
            {
                var v=group.First();
                string right=SourceName(v)+" · "+group.Count()+" signals";
                if(Matches(origin+" "+label+" "+right+" "+v.Source))
                    paths.Add(new(origin,label,right,left,()=>AgentNavigate(12,group.Key)));
                if(paths.Count>=100)break;
            }
            if(paths.Count>=100)break;
        }
        int lanes=paths.Count;
        var index=run.Signals.DistinctBy(v=>v.Id).ToDictionary(v=>v.Id);
        string NameOf(MarineValue v)=>v.Network+" · "+SourceName(v)+" · "+v.Label;
        var paired=new HashSet<(string,string)>();
        foreach(var link in run.Diagnostics.Links)
        {
            string a=index.TryGetValue(link.Original,out var x)?NameOf(x):link.Original;
            string b=index.TryGetValue(link.Translated,out var y)?NameOf(y):link.Translated;
            paired.Add((link.Original,link.Translated));paired.Add((link.Translated,link.Original));
            if(Matches(a+" "+b))paths.Add(new(a,"Paired · "+run.Diagnostics.Compare(link,index).State,b,
                ()=>AgentNavigate(3,link.Translated),()=>AgentNavigate(3,link.Translated),true));
        }
        int hints=0;
        foreach(var group in run.Signals.Where(v=>!v.Stale&&!v.Tentative&&v.Value.HasValue).GroupBy(MarineDiagnostics.ComparisonKey))
        {
            var a=group.First();
            var b=group.FirstOrDefault(b=>b.Network!=a.Network && !paired.Contains((a.Id,b.Id)) && MarineDiagnostics.Compatible(a,b));
            if(b==null || !Matches(NameOf(a)+" "+NameOf(b)))continue;
            paths.Add(new(NameOf(a),"Possible · "+a.Label,NameOf(b),()=>AgentNavigate(1,a.Id),()=>AgentNavigate(1,b.Id),true));
            if(++hints>=8)break;
        }
        string signature=expandSources+"|"+term+"|"+string.Join('\n',paths.Select(r=>r.Left+"\t"+r.Middle+"\t"+r.Right));
        if(signature!=mapSignature)
        {
            mapSignature=signature;
            var previous=map.AutoScrollPosition;
            map.SuspendLayout();
            while(map.Controls.Count>0)map.Controls[0].Dispose();
            var grid=new TableLayoutPanel{Name="fleetPaths",Dock=DockStyle.Top,AutoSize=true,ColumnCount=5,Padding=new(P(10))};
            grid.ColumnStyles.Add(new(SizeType.Percent,27));
            grid.ColumnStyles.Add(new(SizeType.Absolute,P(28)));
            grid.ColumnStyles.Add(new(SizeType.Percent,33));
            grid.ColumnStyles.Add(new(SizeType.Absolute,P(28)));
            grid.ColumnStyles.Add(new(SizeType.Percent,40));
            int row=0;
            void Node(string text,int col,Action? action=null,bool note=false)
            {
                Control control;
                if(action==null)
                {
                    var line=Line("fleetNote");line.Text=text;line.TextAlign=ContentAlignment.MiddleCenter;
                    line.ForeColor=note?style.Warn:style.Accent;
                    control=line;
                }
                else
                {
                    var button=ViewUi.Button("fleetNode",text,()=>{
                        if(busy)return;
                        try{action();}catch(InvalidOperationException ex){Message(ex.Message,true);}
                    });
                    style.StyleButton(button,col==4);button.AutoSize=false;button.AutoEllipsis=true;
                    button.UseMnemonic=false;button.Padding=Padding.Empty;button.Dock=DockStyle.Fill;
                    button.Margin=new(0,P(3),0,P(3));control=button;
                }
                tips.SetToolTip(control,text);grid.Controls.Add(control,col,row);
            }
            void Heading(string left,string middle,string right)
            {
                grid.RowStyles.Add(new(SizeType.Absolute,P(36)));
                Node(left,0);Node(middle,2);Node(right,4);row++;
            }
            if(lanes>0)Heading("Input","Network","Observed sources");
            if(paths.Count==0)Heading("No matching paths","Open Connections","Or open a recording");
            for(int i=0;i<paths.Count;i++)
            {
                if(i==lanes)Heading("Reading A","Signal comparisons","Reading B");
                var path=paths[i];
                grid.RowStyles.Add(new(SizeType.Absolute,P(48)));
                Node(path.Left,0,path.From);Node(path.Comparison?"—":"→",1);
                Node(path.Middle,2,note:path.Comparison);Node(path.Comparison?"—":"→",3);
                Node(path.Right,4,path.To);row++;
            }
            map.Controls.Add(grid);map.ResumeLayout(true);
            map.AutoScrollPosition=new(-previous.X,-previous.Y);
        }
        return $"{lanes} input paths{(lanes>=100?" · filter to refine":"")}    ·    {paths.Count-lanes-hints} paired    ·    {hints} possible matches";
    }
}
