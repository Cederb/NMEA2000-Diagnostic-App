using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using Node=Nmea.Diagnostics.VesselTopology.Device;
using Relation=Nmea.Diagnostics.TopologyNotes.Connection;

namespace Nmea.Diagnostics;

internal sealed class VesselTopologyEditor : Form
{
    sealed record Choice(Node Node)
    {
        public override string ToString()=>Node.Network+" · "+Node.Source+" · "+(Node.Model==""?Node.Protocol:Node.Model);
    }
    sealed record Row(Relation Relation,string Summary)
    {
        public override string ToString()=>Summary;
    }
    internal TopologyNotes Result {get;private set;}
    internal VesselTopologyEditor(Node author,VesselTopology map,TopologyNotes notes,ViewStyle style,Font font)
    {
        Result=notes;
        Name="topologyEditor";Text="Edit equipment   ·   "+author.Network+"   ·   "+author.Source;
        Font=font;ForeColor=style.Ink;BackColor=style.Background;AutoScaleMode=AutoScaleMode.Dpi;
        StartPosition=FormStartPosition.CenterParent;MinimizeBox=false;MaximizeBox=false;
        int P(int n)=>n*DeviceDpi/96;
        var bounds=Screen.FromControl(this).WorkingArea;
        ClientSize=new(Math.Min(P(615),bounds.Width-40),Math.Min(P(500),bounds.Height-84));
        MinimumSize=new(Math.Min(P(535),bounds.Width-28),Math.Min(P(470),bounds.Height-46));
        var body=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new(P(15)),ColumnCount=2,RowCount=9};
        body.ColumnStyles.Add(new(SizeType.Absolute,P(142)));body.ColumnStyles.Add(new(SizeType.Percent,100));
        var existing=notes.Labels.FirstOrDefault(l=>l.DeviceId==author.Id);
        var links=notes.Relations.ToList();
        var nodes=map.Devices.ToDictionary(d=>d.Id);
        int row=0;
        void Section(Control content,bool fill=false)
        {
            body.RowStyles.Add(fill?new(SizeType.Percent,100):new(SizeType.AutoSize));
            body.Controls.Add(content,0,row++);body.SetColumnSpan(content,2);
        }
        void Field(string text,Control content)
        {
            body.RowStyles.Add(new(SizeType.AutoSize));
            body.Controls.Add(ViewUi.Caption(text),0,row);
            content.Dock=DockStyle.Top;
            content.Margin=new(3,4,3,7);
            body.Controls.Add(content,1,row++);
        }
        TextBox Entry(string key,string prompt,string? value)
        {
            var box=ViewUi.Entry(key,prompt,180);box.MaxLength=128;box.Text=value??"";
            Field(prompt,box);return box;
        }
        Section(ViewUi.Caption("Manual information applies to this source. Save the map notes separately."));
        var name=Entry("equipmentName","Display name",existing?.Name);
        var location=Entry("equipmentLocation","Location",existing?.Location);
        var supply=Entry("equipmentSupply","Power feed",existing?.Supply);
        var peer=ViewUi.Choice("equipmentPeer",275);
        foreach(var device in map.Devices.Where(d=>d.Id!=author.Id))peer.Items.Add(new Choice(device));
        if(peer.Items.Count>0)peer.SelectedIndex=0;
        Field("Other equipment",peer);
        var signal=ViewUi.Choice("equipmentSignal",275);
        signal.Items.AddRange(author.Signals);
        if(signal.Items.Count>0)signal.SelectedIndex=0;
        Field("Signal provided",signal);
        var list=new ListBox{Name="equipmentLinks",Dock=DockStyle.Fill,HorizontalScrollbar=true,IntegralHeight=false,
            ForeColor=style.Ink,BackColor=style.Surface,AccessibleName="Manual relationships"};
        void RefreshLinks()
        {
            list.Items.Clear();
            foreach(var relation in links.Where(r=>r.From==author.Id||r.To==author.Id))
            {
                bool from=relation.From==author.Id;
                var other=nodes.GetValueOrDefault(from?relation.To:relation.From);
                string direction=relation.Kind=="Power"?(from?"Powers ":"Powered by "):
                    (from?"Supplies ":"Receives ")+relation.Metric+(from?" to ":" from ");
                list.Items.Add(new Row(relation,direction+(other==null?"Unmatched equipment":new Choice(other).ToString())));
            }
        }
        void Add(string kind)
        {
            if(peer.SelectedItem is not Choice target)return;
            var link=new Relation(author.Id,target.Node.Id,kind,kind=="Power"?"":signal.SelectedItem?.ToString()??"");
            if(!links.Contains(link)&&links.Count<2048)links.Add(link);
            RefreshLinks();
        }
        var actions=ViewUi.Tools("equipmentActions");
        var power=ViewUi.Button("equipmentPower","Powers selected device",()=>Add("Power"));
        var consumes=ViewUi.Button("equipmentConsumer","Sends signal to device",()=>Add("Consumer"));
        power.Enabled=peer.Items.Count!=0;consumes.Enabled=power.Enabled&&signal.Items.Count!=0;
        actions.Controls.AddRange([power,consumes,ViewUi.Button("equipmentRemove","Remove link",()=>{
            if(list.SelectedItem is Row item){links.Remove(item.Relation);RefreshLinks();}
        })]);
        ViewUi.StyleTools(actions,style);Section(actions);Section(list,true);RefreshLinks();
        var buttons=ViewUi.Tools("equipmentFooter");
        var apply=ViewUi.Button("equipmentApply","Apply",()=>{
            var labels=notes.Labels.Where(l=>l.DeviceId!=author.Id).ToList();
            var value=new TopologyNotes.Label(author.Id,name.Text.Trim(),location.Text.Trim(),supply.Text.Trim());
            if(value.Name!=""||value.Location!=""||value.Supply!="")labels.Add(value);
            try
            {
                var update=new TopologyNotes(1,labels.ToArray(),links.ToArray());
                update.Validate();Result=update;DialogResult=DialogResult.OK;
            }
            catch(Exception e){MessageBox.Show(this,e.GetBaseException().Message,"Equipment notes");}
        });
        var cancel=ViewUi.Button("equipmentCancel","Cancel",()=>DialogResult=DialogResult.Cancel);
        buttons.Controls.AddRange([apply,cancel]);ViewUi.StyleTools(buttons,style);style.StyleButton(apply,true);
        Section(buttons);Controls.Add(body);AcceptButton=apply;CancelButton=cancel;
    }
}
