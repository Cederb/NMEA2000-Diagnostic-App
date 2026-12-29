using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed class EquipmentDialog : Form
{
    readonly EquipmentRegister register;
    readonly string? path;
    readonly ViewStyle style;
    readonly Dictionary<string,EquipmentItem> draft;
    readonly TreeView tree=new()
    {
        Name="equipmentTree",AccessibleName="Devices by network",Dock=DockStyle.Fill,HideSelection=false,
        BorderStyle=BorderStyle.None,ShowLines=false,FullRowSelect=true,ShowNodeToolTips=true,Margin=Padding.Empty
    };
    readonly TextBox search=ViewUi.Entry("equipmentSearch","Find a device, NAME or PGN",220);
    readonly TextBox nickname=ViewUi.Entry("equipmentNickname","Vessel nickname",220);
    readonly TextBox location=ViewUi.Entry("equipmentLocation","Installation location",220);
    readonly TextBox notes=Editor("equipmentNotes","Equipment notes",4096);
    readonly TextBox service=Editor("equipmentService","Service history",8192);
    readonly Label title=Line("equipmentTitle"), detail=Line("equipmentDetail"), status=Line("equipmentStatus");
    readonly Button identity,signals,journal,save,apply;
    readonly Panel pages=new() {Dock=DockStyle.Fill,Margin=Padding.Empty};
    readonly DataGridView grid=new()
    {
        Name="equipmentDetails",AccessibleName="Equipment details",Dock=DockStyle.Fill,
        ReadOnly=true,RowHeadersVisible=false,AllowUserToResizeRows=false,AllowUserToAddRows=false,
        AllowUserToDeleteRows=false,ColumnHeadersVisible=false,MultiSelect=false,BorderStyle=BorderStyle.None,
        AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill,SelectionMode=DataGridViewSelectionMode.FullRowSelect,
        CellBorderStyle=DataGridViewCellBorderStyle.SingleHorizontal
    };
    readonly TableLayoutPanel entries=Table(1,4),fields=Table(2,2);
    readonly FlowLayoutPanel tabs=ViewUi.Tools("equipmentSections");

    string? editing;
    int tab;
    bool rebuilding;

    public EquipmentDialog(EquipmentRegister register,string? path,ViewStyle style,string? vesselName=null,bool replay=false)
    {
        this.register=register;
        this.path=path;
        this.style=style;
        draft=register.Items.ToDictionary(i=>i.Id);
        Name="equipmentInventory";
        Text="Vessel equipment";
        Font=new Font("Segoe UI",9.5f);
        AutoScaleMode=AutoScaleMode.Dpi;
        StartPosition=FormStartPosition.CenterParent;
        BackColor=style.Background;
        ForeColor=style.Ink;
        var screen=Screen.FromControl(this).WorkingArea;
        ClientSize=new(Math.Min(this.Px(1020),screen.Width-65),Math.Min(this.Px(654),screen.Height-96));
        MinimumSize=new(Math.Min(this.Px(820),screen.Width-35),Math.Min(this.Px(545),screen.Height-55));
        var root=Table(1,4);
        Rows(root,0,-1,0,0);
        Controls.Add(root);
        var heading=Table(2,1);
        heading.Padding=new(17,12,17,12);
        heading.BackColor=SystemInformation.HighContrast ? style.Surface : Color.FromArgb(16,43,64);
        heading.AutoSize=true;
        heading.ColumnStyles.Add(new(SizeType.Percent,100));
        heading.ColumnStyles.Add(new(SizeType.AutoSize));
        var caption=ViewUi.Caption("Equipment inventory"+(string.IsNullOrWhiteSpace(vesselName)?"":"    /    "+vesselName));
        caption.Font=new Font(Font.FontFamily,13,FontStyle.Bold);
        caption.ForeColor=SystemInformation.HighContrast?style.Ink:Color.White;
        caption.AutoSize=false;
        caption.AutoEllipsis=true;
        caption.Height=caption.Font.Height+3;
        caption.Anchor=AnchorStyles.Left|AnchorStyles.Right;
        var totals=ViewUi.Caption($"{draft.Values.Count(d=>d.Active)} active    ·    {draft.Values.Count(d=>!d.Seen)} saved only    ·    "+
            $"{draft.Values.Count(d=>!d.Confirmed)} temporary");
        totals.ForeColor=caption.ForeColor;
        heading.Controls.Add(caption,0,0);
        heading.Controls.Add(totals,1,0);
        root.Controls.Add(heading,0,0);

        var body=Table(2,1);
        body.ColumnStyles.Add(new(SizeType.Percent,31));
        body.ColumnStyles.Add(new(SizeType.Percent,69));
        body.Padding=new(14,12,14,6);
        root.Controls.Add(body,0,1);
        var left=Table(1,3);
        Rows(left,0,0,-1);
        left.Padding=new(11);
        left.Margin=new(0,0,10,0);
        left.BackColor=style.Surface;
        left.Controls.Add(Caption("Search logical networks"),0,0);
        search.Dock=DockStyle.Fill;
        search.Margin=new(0,6,0,9);
        left.Controls.Add(search,0,1);
        tree.BackColor=style.Surface;
        tree.ForeColor=style.Ink;
        tree.ItemHeight=Math.Max(this.Px(30),Font.Height+8);
        tree.Indent=this.Px(15);
        tree.AfterSelect+=(_,e)=>{
            if(rebuilding) return;
            ShowDevice(e.Node?.Tag as string);
            if(e.Node is { Tag:null } group)
            {
                title.Text=group.Text;
                detail.Text="Choose a device to see its identity, signals and service history.";
                foreach(TreeNode leaf in group.Nodes)
                    if(leaf.Tag is string id) grid.Rows.Add(State(draft[id]),leaf.Text);
                grid.ClearSelection();
            }
        };
        left.Controls.Add(tree,0,2);
        body.Controls.Add(left,0,0);

        var right=Table(1,5);
        right.BackColor=style.Surface;
        right.Padding=new(14,8,14,10);
        Rows(right,32,28,0,0,-1);
        body.Controls.Add(right,1,0);
        title.Font=new Font(Font.FontFamily,13,FontStyle.Bold);
        detail.ForeColor=style.Muted;
        right.Controls.Add(title,0,0);
        right.Controls.Add(detail,0,1);
        fields.ColumnStyles.Add(new(SizeType.Percent,50));
        fields.ColumnStyles.Add(new(SizeType.Percent,50));
        fields.AutoSize=true;
        fields.Padding=new(0,5,0,4);
        fields.Controls.Add(Caption("Nickname"),0,0);
        fields.Controls.Add(Caption("Location"),1,0);
        fields.Controls.Add(nickname,0,1);
        fields.Controls.Add(location,1,1);
        nickname.MaxLength=100;
        location.MaxLength=150;
        nickname.Dock=location.Dock=DockStyle.Fill;
        right.Controls.Add(fields,0,2);
        tabs.Controls.AddRange([
            identity=ViewUi.Button("equipmentIdentity","Identity",()=>ShowSection(0)),
            signals=ViewUi.Button("equipmentSignals","Signals and PGNs",()=>ShowSection(1)),
            journal=ViewUi.Button("equipmentJournal","Notes and service",()=>ShowSection(2))
        ]);
        tabs.Padding=new(0,3,0,6);
        right.Controls.Add(tabs,0,3);
        right.Controls.Add(pages,0,4);
        grid.BackgroundColor=style.Surface;
        grid.GridColor=style.Line;
        grid.DefaultCellStyle=new DataGridViewCellStyle { BackColor=style.Surface,ForeColor=style.Ink,
            SelectionBackColor=style.Tint,SelectionForeColor=style.Ink,Padding=new Padding(5,0,5,0) };
        grid.AlternatingRowsDefaultCellStyle.BackColor=style.Background;
        grid.RowTemplate.Height=Math.Max(this.Px(28),Font.Height+7);
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name="Field",FillWeight=34,MinimumWidth=this.Px(135),
            DefaultCellStyle=new DataGridViewCellStyle {ForeColor=style.Muted} });
        grid.Columns.Add(new DataGridViewTextBoxColumn { Name="Value",FillWeight=66 });
        pages.Controls.Add(grid);
        entries.RowStyles.Add(new(SizeType.AutoSize));
        entries.RowStyles.Add(new(SizeType.Percent,44));
        entries.RowStyles.Add(new(SizeType.AutoSize));
        entries.RowStyles.Add(new(SizeType.Percent,56));
        entries.Controls.Add(Caption("Equipment notes"),0,0);
        entries.Controls.Add(notes,0,1);
        entries.Controls.Add(Caption("Service history    ·    Record the date, work and engine hours when relevant"),0,2);
        entries.Controls.Add(service,0,3);
        pages.Controls.Add(entries);
        foreach(var field in new[]{search,nickname,location,notes,service})
        {
            field.BackColor=style.Background;
            field.ForeColor=style.Ink;
        }

        status.AutoSize=true;
        status.Padding=new(15,4,15,4);
        status.ForeColor=replay ? style.Warn:style.Muted;
        status.Text=path==null ? "Session only. Apply keeps edits in memory. No equipment file will be written." :
            replay ? "Viewing a replay. Save includes all confirmed devices from the recording, even when filtered out." :
            "Apply keeps edits in memory. Save writes all confirmed devices and notes to the local vessel file.";
        root.Controls.Add(status,0,2);
        var tools=ViewUi.Tools("equipmentActions");
        tools.Padding=new(15,5,8,9);
        var cancel=ViewUi.Button("equipmentCancel","Cancel",()=>DialogResult=DialogResult.Cancel);
        apply=ViewUi.Button("equipmentApply","Apply",()=>Commit(null));
        save=ViewUi.Button("equipmentSave","Save locally",()=>Commit(path));
        tools.Controls.AddRange([save,apply,cancel]);
        save.Visible=path!=null;
        save.Enabled=path!=null && draft.Values.Any(i=>i.Confirmed);
        apply.Enabled=draft.Values.Any(i=>i.Confirmed);
        ViewUi.StyleTools(tools,style);
        style.StyleButton(path==null ? apply:save,true);
        root.Controls.Add(tools,0,3);
        CancelButton=cancel;
        search.TextChanged+=(_,_)=>Rebuild();
        Rebuild();
    }

    static TableLayoutPanel Table(int columns,int rows)
    {
        var table=new TableLayoutPanel { Dock=DockStyle.Fill,Margin=Padding.Empty,ColumnCount=columns,RowCount=rows };
        if(columns==1) table.ColumnStyles.Add(new(SizeType.Percent,100));
        return table;
    }

    void Rows(TableLayoutPanel layout,params int[] heights)
    {
        foreach(var size in heights)
            layout.RowStyles.Add(size<0 ? new(SizeType.Percent,100) : size==0 ? new(SizeType.AutoSize) :
                new(SizeType.Absolute,this.Px(size)));
    }

    static TextBox Editor(string name,string label,int length)=>new()
    {
        Name=name,AccessibleName=label,MaxLength=length,Dock=DockStyle.Fill,Multiline=true,AcceptsReturn=true,
        ScrollBars=ScrollBars.Vertical,BorderStyle=BorderStyle.FixedSingle,Margin=new(0,4,0,9)
    };

    static Label Line(string name)=>new()
    {
        Name=name,AutoEllipsis=true,Dock=DockStyle.Fill,Margin=Padding.Empty,
        TextAlign=ContentAlignment.MiddleLeft,UseMnemonic=false
    };

    Label Caption(string text)
    {
        var label=ViewUi.Caption(text);
        label.ForeColor=style.Muted;
        label.Margin=new(0,2,2,2);
        return label;
    }

    static string Network(EquipmentItem item)=>item.Protocol switch
    {
        "nmea2000"=>"NMEA 2000","j1939"=>"J1939",_=>CanProfiles.Find(item.Protocol).Name
    };

    static string State(EquipmentItem item)=>item.Active ? "Active":item.Seen ? "Inactive":"Saved only";
    static string NodeLabel(EquipmentItem item)=>item.Title+
        (item.Address is int source?$"  ·  0x{source:X2}":"")+
        (!item.Confirmed ? "  ·  Temporary":!item.Active ? "  ·  "+State(item):"");

    static bool Matches(EquipmentItem item,string term)=>term=="" ||
        new[]{Network(item),item.NameHex,item.Title,item.Location,item.Manufacturer,item.Make,item.Model,
            item.Serial,item.Firmware,item.Role,item.Installation,State(item),NodeLabel(item)}
            .Any(s=>ViewUi.Match(s,term)) ||
        item.ObservedPgns.Concat(item.TransmittedPgns).Concat(item.ReceivedPgns).Any(n=>n.ToString()==term) ||
        item.Sensors.Any(s=>ViewUi.Match(s,term));

    void Rebuild()
    {
        Stage();
        rebuilding=true;
        tree.BeginUpdate();
        TreeNode? select=null;
        try
        {
            tree.Nodes.Clear();
            foreach(var group in draft.Values.Where(i=>Matches(i,search.Text.Trim())).GroupBy(Network).OrderBy(g=>g.Key))
            {
                var branch=tree.Nodes.Add($"{group.Key}   ·   {group.Count()}");
                branch.ForeColor=style.Accent;
                foreach(var item in group.OrderByDescending(i=>i.Active).ThenByDescending(i=>i.Seen).ThenBy(i=>i.Title))
                {
                    var node=branch.Nodes.Add(item.Id,NodeLabel(item));
                    node.Tag=item.Id;
                    node.ForeColor=item.Active?style.Ink:style.Muted;
                    node.ToolTipText=$"{item.Title}   ·   {State(item)}   ·   "+(item.Confirmed?item.NameHex:"Temporary");
                    if(item.Id==editing || select==null ||
                        select.Tag is string current && current!=editing && !draft[current].Active && item.Active)
                        select=node;
                }
                branch.Expand();
            }
            tree.SelectedNode=select;
        }
        finally { tree.EndUpdate(); rebuilding=false; }
        editing=null;
        ShowDevice(select?.Tag as string);
    }

    void Stage()
    {
        if(editing==null || !draft[editing].Confirmed) return;
        var item=draft[editing] with
        {
            Nickname=nickname.Text.Trim(), Location=location.Text.Trim(),
            Notes=notes.Text.TrimEnd(), Service=service.Text.TrimEnd()
        };
        draft[editing]=item;
        if(!rebuilding && tree.Nodes.Find(editing,true).FirstOrDefault() is {} node) node.Text=NodeLabel(item);
    }

    void ShowDevice(string? id)
    {
        Stage();
        editing=id;
        EquipmentItem? item=id==null ? null:draft[id];
        title.Text=item?.Title ?? (draft.Count==0 ? "No equipment yet":"No matching equipment");
        detail.Text=item==null ? (draft.Count==0 ? "Connect, open a recording or run a demo to discover equipment." :
            "Try a different manufacturer, nickname or group number.") :
            $"{Network(item)}    ·    {State(item)}    ·    "+(item.Confirmed ? item.NameHex :
            "Temporary device without a confirmed NAME.");
        fields.Visible=tabs.Visible=item!=null;
        bool editable=item?.Confirmed==true;
        nickname.Text=item?.Nickname??"";
        location.Text=item?.Location??"";
        notes.Text=item?.Notes??"";
        service.Text=item?.Service??"";
        nickname.ReadOnly=location.ReadOnly=notes.ReadOnly=service.ReadOnly=!editable;
        journal.Enabled=editable;
        identity.Enabled=signals.Enabled=item!=null;
        ShowSection(!editable && tab==2 ? 0:tab);
    }

    void ShowSection(int index)
    {
        tab=index;
        style.StyleButton(identity,index==0);
        style.StyleButton(signals,index==1);
        style.StyleButton(journal,index==2);
        entries.Visible=index==2;
        grid.Visible=index!=2;
        grid.Rows.Clear();
        if(editing==null || index==2) return;
        var item=draft[editing];
        void Row(string key,string? value)=>grid.Rows.Add(key,string.IsNullOrWhiteSpace(value)?"—":value);
        static string Stamp(DateTime? time)=>time?.ToString("yyyy-MM-dd HH:mm:ss 'UTC'")??"—";
        if(index==0)
        {
            Row("Manufacturer",item.Manufacturer);
            if(item.Protocol=="j1939") Row("Reported make",item.Make);
            Row("Model",item.Model);
            Row("Function",item.Role);
            Row("Serial number",item.Serial);
            Row("Software",item.Firmware);
            Row("Reported installation",item.Installation);
            Row("Current address",item.Address is int a?$"0x{a:X2}  /  {a}":null);
            Row("Known addresses",string.Join(", ",item.AddressHistory.Select(a=>$"0x{a:X2}")));
            Row("First seen",Stamp(item.FirstUtc));
            Row("Last seen",Stamp(item.LastUtc));
            Row("Linked signals",item.Sensors.Count.ToString("N0"));
        }
        else
        {
            void PgnRows(string title,IReadOnlyList<int> values)
            {
                if(values.Count==0) Row(title,null);
                foreach(var chunk in values.Chunk(5)) Row(title,string.Join(", ",chunk));
            }
            PgnRows("Observed PGNs",item.ObservedPgns);
            PgnRows("Reports transmitting",item.TransmittedPgns);
            PgnRows("Reports receiving",item.ReceivedPgns);
            foreach(var stream in item.Streams.OrderBy(s=>s.Key.Pgn))
            {
                var key=stream.Key;
                string mean=stream.MeanIntervalMs.HasValue?$"Mean {ViewUi.Age(stream.MeanIntervalMs)}":"No interval yet";
                string timeout=stream.MissingAfterMs.HasValue?$"   ·   Timeout {ViewUi.Age(stream.MissingAfterMs)}":"";
                Row($"PGN {key.Pgn}"+(key.Instance.HasValue?$" / {key.Instance}":""),mean+timeout);
            }
            if(item.Sensors.Count==0) Row("Linked signals","No decoded signals observed");
            foreach(string sensor in item.Sensors) Row("Signal",sensor);
        }
        grid.ClearSelection();
    }

    void Commit(string? file)
    {
        Stage();
        try
        {
            register.Apply(draft.Values,file);
            DialogResult=DialogResult.OK;
        }
        catch(Exception ex)
        {
            status.ForeColor=style.Error;
            status.Text="Could not apply equipment changes. "+ex.Message;
        }
    }
}
