using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed class ModbusMapEditor : Form
{
    // These are starting points for reviewing the installed model's register map.
    // Addresses are decimal PDU offsets. Sources and model-specific caveats are in docs/MODBUS.md.
    internal static readonly (string Name,string Note,string[] Rows)[] Profiles=
    [
        ("Carlo Gavazzi ET112 · single phase","ET112 · FC04, least significant word first. Confirm the unit ID and the role of this meter.",
            ["1,4,0,S32,SWAP,shore.voltage,V,0.1,0,2147483647=?Overflow","1,4,2,S32,SWAP,shore.current,A,0.001,0,2147483647=?Overflow",
             "1,4,4,S32,SWAP,shore.power,W,0.1,0,2147483647=?Overflow"]),
        ("Technoton DFM 232/485 · fuel","DFM manual v8 · Unit 111 is the factory example. Confirm Modbus mode and device address.",
            ["111,3,0,U16,BE,engine.fuelRate,L/h,0.05,0,","111,3,3,U16,BE,engine.fuelTemperature,°C,1,-40,",
             "111,3,4,U32,BE,engine.fuelUsed,L,0.001,0,"]),
        ("DSE GenComm · generator template","Template · Confirm page 4 scaling and unsupported sensor codes with the generator controller manual.",
            ["1,3,1024,U16,BE,generator.oilPressure,kPa,1,0,65532=?Sender fault","1,3,1025,S16,BE,generator.coolantTemperature,°C,1,0,",
             "1,3,1029,U16,BE,generator.batteryVoltage,V,0.1,0,","1,3,1030,U16,BE,generator.rpm,rpm,1,0,"]),
        ("MCS Magnum · chiller template","Template · Enter both addresses from the installed BMS point list. Check sensor meaning, units and assumed decimals.",
            ["1,4,,S16,BE,hvac.sensor1,,0.1,0,","1,1,,BOOL,BE,hvac.relay1,,1,0,0=Off|1=On"]),
        ("Two devices · example only","Synthetic example · Replace all addresses and units with the actual installation before polling.",
            ["1,4,0,U16,BE,battery.voltage,V,0.1,0,","1,4,1,S16,BE,battery.current,A,0.1,0,",
             "2,2,12,BOOL,BE,switch.bilgeHigh,,1,0,0=Clear|1=!High level","2,1,4,BOOL,BE,switch.pump,,1,0,0=Off|1=Running"])
    ];

    internal static string Label(string? map)=>map==null?"Single register · Edit map…":ModbusMap.Describe(map)+" · Edit…";
    internal static MeterRegister Meter(string text)
    {
        var map=ModbusMap.Parse(text);
        var first=map.Points.FirstOrDefault();
        return new(first?.Unit??1,first?.Address??0,first?.Metric??"modbus.observed",first?.Scale??1){Map=map.Snapshot};
    }
    internal static string? Edit(Form owner,ViewStyle style,string? current)
    {
        using var form=new ModbusMapEditor(style,current);
        return form.ShowDialog(owner)==DialogResult.OK?form.Result:current;
    }

    internal string? Result {get;private set;}
    readonly ViewStyle style;
    readonly DataGridView table;
    readonly Label message;
    readonly ComboBox profile;
    readonly Button apply;
    readonly CheckBox observe;
    int P(int n)=>this.Px(n);

    internal ModbusMapEditor(ViewStyle style,string? current)
    {
        this.style=style;
        Text="Modbus · Read map";Name="ModbusMapEditor";
        AutoScaleMode=AutoScaleMode.Dpi;StartPosition=FormStartPosition.CenterParent;
        Font=new Font("Segoe UI",9.5f);ForeColor=style.Ink;BackColor=style.Background;
        var area=Screen.FromControl(this).WorkingArea;
        ClientSize=new(Math.Min(P(1120),area.Width-P(40)),Math.Min(P(570),area.Height-P(88)));
        MinimumSize=new(P(555),P(380));MinimizeBox=false;
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=6,Padding=new(P(16))};
        layout.ColumnStyles.Add(new(SizeType.Percent,100));
        for(int i=0;i<6;i++)layout.RowStyles.Add(i==3?new(SizeType.Percent,100):new(SizeType.AutoSize));
        Controls.Add(layout);

        var actions=ViewUi.Tools("ModbusMapProfiles");
        profile=ViewUi.Choice("ModbusProfile",P(292),Profiles.Select(p=>p.Name).ToArray());
        profile.AccessibleName="Equipment profile";
        actions.Controls.AddRange([profile,ViewUi.Button("ModbusAppend","Append profile",()=>Guard(Append)),
            ViewUi.Button("ModbusImport","Import CSV…",()=>Guard(Import)),ViewUi.Button("ModbusExport","Export CSV…",()=>Guard(Export))]);
        ViewUi.StyleTools(actions,style);
        layout.Controls.Add(actions,0,0);
        var note=new Label{AutoSize=true,ForeColor=style.Warn,Text=Profiles[0].Note,Margin=new(0,0,0,P(10)),UseMnemonic=false};
        profile.SelectedIndexChanged+=(_,_)=>note.Text=Profiles[profile.SelectedIndex].Note;
        layout.Controls.Add(note,0,1);

        var rows=ViewUi.Tools("ModbusMapRows");
        var add=ViewUi.Button("ModbusNew","Add field",()=>Guard(()=>Insert("1,3,0,U16,BE,,,1,0,")));
        var remove=ViewUi.Button("ModbusDelete","Remove selected",()=>Guard(Delete));
        observe=new CheckBox{Name="ModbusObserve",Text="Observe all units · Listen only",AutoSize=true,Anchor=AnchorStyles.Left};
        rows.Controls.AddRange([add,remove,observe]);ViewUi.StyleTools(rows,style);
        layout.Controls.Add(rows,0,2);

        table=new DataGridView{Name="ModbusFields",AccessibleName="Modbus fields",Dock=DockStyle.Fill,
            AllowUserToAddRows=false,AllowUserToResizeRows=false,AllowUserToDeleteRows=false,RowHeadersVisible=false,
            BackgroundColor=style.Surface,GridColor=style.Line,BorderStyle=BorderStyle.None,EnableHeadersVisualStyles=false,
            SelectionMode=DataGridViewSelectionMode.FullRowSelect,EditMode=DataGridViewEditMode.EditOnEnter,Margin=Padding.Empty};
        table.DefaultCellStyle=new DataGridViewCellStyle {BackColor=style.Surface,ForeColor=style.Ink,
            SelectionBackColor=style.Tint,SelectionForeColor=style.Ink};
        table.ColumnHeadersDefaultCellStyle=new DataGridViewCellStyle{BackColor=style.Background,ForeColor=style.Ink};
        table.RowTemplate.Height=P(29);
        table.ColumnHeadersHeightSizeMode=DataGridViewColumnHeadersHeightSizeMode.AutoSize;
        void Column(string key,string title,int width,string tooltip,string[]? choices=null)
        {
            DataGridViewColumn col;
            if(choices!=null)
            {
                var select=new DataGridViewComboBoxColumn{FlatStyle=FlatStyle.Flat};
                select.Items.AddRange(choices);col=select;
            }
            else col=new DataGridViewTextBoxColumn{MaxInputLength=160};
            col.Name=key;col.HeaderText=title;col.Width=P(width);col.ToolTipText=tooltip;
            col.SortMode=DataGridViewColumnSortMode.NotSortable;
            table.Columns.Add(col);
        }
        Column("unit","Unit ID",65,"Device address 1–247 for RTU or 1–255 for TCP");
        Column("fc","FC",53,"1 coils, 2 discrete inputs, 3 holding registers, 4 input registers",["1","2","3","4"]);
        Column("address","Address",85,"Zero-based offset, e.g. enter 0 for holding register 40001");
        Column("type","Type",91,"BOOL for FC01/02. U unsigned, S signed, F floating point. BIT0 reads the least significant bit.",ModbusMap.Types);
        Column("order","Order",87,"BE high word first. SWAP reverses words. BYTE swaps bytes per word. LE reverses all bytes.",ModbusMap.Orders);
        Column("metric","Metric",177,"Unique name per unit, e.g. battery.current");
        Column("symbol","Units",74,"Engineering unit such as V, W, A or °C");
        Column("scale","Scale",80,"Multiply raw value by this number. Use a decimal point.");
        Column("offset","Offset",81,"Added after scaling");
        Column("states","States and alarms",222,"Optional mapping of raw codes. Example 0=Off|1=On|2=!Trip|255=?Unavailable");
        table.Columns["states"]!.MinimumWidth=P(155);table.Columns["states"]!.AutoSizeMode=DataGridViewAutoSizeColumnMode.Fill;
        table.CellValueChanged+=(_,_)=>Preview();
        layout.Controls.Add(table,0,3);

        message=new Label{Name="ModbusFeedback",AutoSize=true,Margin=new(0,P(10),0,P(12)),UseMnemonic=false};
        layout.Controls.Add(message,0,4);
        var footer=ViewUi.Tools("ModbusSave");
        apply=ViewUi.Button("ModbusUse","Use map",()=>Guard(Save));
        var cancel=ViewUi.Button("ModbusCancel","Cancel",()=>DialogResult=DialogResult.Cancel);
        footer.Controls.AddRange([apply,ViewUi.Button("ModbusCheck","Review reads",()=>Guard(Review)),
            ViewUi.Button("ModbusSingle","Use single register",()=>{Result=null;DialogResult=DialogResult.OK;}),cancel]);
        ViewUi.StyleTools(footer,style);style.StyleButton(apply,true);
        CancelButton=cancel;layout.Controls.Add(footer,0,5);
        void SizeHints()=>message.MaximumSize=note.MaximumSize=new(Math.Max(P(240),layout.ClientSize.Width-layout.Padding.Horizontal),0);
        layout.Resize+=(_,_)=>SizeHints();SizeHints();
        observe.CheckedChanged+=(_,_)=>{
            table.Enabled=add.Enabled=remove.Enabled=actions.Enabled=note.Enabled=!observe.Checked;
            apply.Text=observe.Checked?"Use observer":"Use map";apply.AccessibleName=apply.Text;
            Preview();
        };
        if(current==ModbusMap.Inventory)observe.Checked=true;
        else if(current!=null)LoadFields(ModbusMap.Parse(current));
        Preview();
    }

    void Feedback(string text,bool error=false){message.ForeColor=error?style.Error:style.Muted;message.Text=text;}
    void Guard(Action action)
    {
        try{action();}
        catch(Exception ex) when(ex is ArgumentException or IOException or UnauthorizedAccessException or InvalidOperationException)
        {Feedback(ex.Message,true);}
    }
    void Insert(string row)
    {
        if(table.Rows.Count>=ModbusMap.Limit)throw new ArgumentException("A read map supports up to 64 fields.");
        int n=table.Rows.Add(row.Split(','));
        table.FirstDisplayedScrollingRowIndex=n;
        table.CurrentCell=table.Rows[n].Cells[0];Preview();
    }
    void Append()
    {
        var selected=Profiles[profile.SelectedIndex];
        if(table.Rows.Count+selected.Rows.Length>ModbusMap.Limit)throw new ArgumentException("The selected profile would exceed 64 fields.");
        foreach(string row in selected.Rows)Insert(row);
    }
    void Delete()
    {
        table.CancelEdit();
        foreach(var row in table.SelectedRows.Cast<DataGridViewRow>().ToArray())table.Rows.Remove(row);
        Preview();
    }
    void LoadFields(ModbusMap map)
    {
        table.Rows.Clear();
        foreach(string line in map.Snapshot.Split('\n').Skip(1))table.Rows.Add(line.Split(','));
        Preview();
    }
    ModbusMap Parse()
    {
        if(observe.Checked)return ModbusMap.Parse(ModbusMap.Inventory);
        var lines=table.Rows.Cast<DataGridViewRow>().Select(row=>string.Join(',',row.Cells.Cast<DataGridViewCell>().Select(c=>
        {
            var value=c.Value?.ToString()??"";
            if(value.IndexOfAny([',','\r','\n'])>=0)throw new ArgumentException("Use a decimal point and omit commas or line breaks inside fields.");
            return value;
        })));
        return ModbusMap.Parse(ModbusMap.Header+"\n"+string.Join('\n',lines));
    }
    void Preview()
    {
        if(observe.Checked){Feedback("Observe FC01–04 exchanges for every responding unit. Choose Listen only on USB-RS485 or transparent RTU over TCP.");return;}
        if(table.Rows.Count==0){Feedback("Add a field or append an equipment profile. Enter zero-based addresses. Use BOOL for FC01 and FC02.");return;}
        Guard(()=>{
            var plan=Parse();
            Feedback($"{plan.Summary} · {plan.Points.Select(p=>p.Unit).Distinct().Count()} device ID(s) · "+string.Join("   /   ",plan.Blocks.Take(3))+
                (plan.Blocks.Count>3?" …":"")+"\nRaw × scale + offset. Use a decimal point. Optional states use raw codes, e.g. 0=Off|1=On|2=!Trip.");
        });
    }
    void Review()
    {
        table.EndEdit();
        var map=Parse();
        if(map.ObserveAll){Preview();return;}
        using var dialog=new Form{Text="Read blocks · "+map.Summary,StartPosition=FormStartPosition.CenterParent,
            Font=Font,ClientSize=new(P(470),P(335)),Padding=new(P(14)),BackColor=style.Background};
        var list=new TextBox{ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,Dock=DockStyle.Fill,
            BackColor=style.Surface,ForeColor=style.Ink,Text=string.Join(Environment.NewLine,map.Blocks)};
        dialog.Controls.Add(list);dialog.ShowDialog(this);
    }
    void Save()
    {
        table.EndEdit();Result=Parse().Snapshot;DialogResult=DialogResult.OK;
    }
    void Import()
    {
        using var pick=new OpenFileDialog{Filter="Modbus map (*.csv)|*.csv",Title="Import a register map"};
        if(pick.ShowDialog(this)!=DialogResult.OK)return;
        using var file=File.OpenRead(pick.FileName);
        if(file.Length>8192)throw new ArgumentException("Choose a map of up to 8 KiB.");
        using var reader=new StreamReader(file,new UTF8Encoding(false,true),detectEncodingFromByteOrderMarks:false);
        var loaded=ModbusMap.Parse(reader.ReadToEnd().TrimStart('\uFEFF'));
        if(loaded.ObserveAll)throw new ArgumentException("Choose a register CSV or use Observe all units.");
        if(table.Rows.Count>0 && MessageBox.Show(this,"Replace the fields in this editor with the imported map?",
            "Import map",MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        LoadFields(loaded);
    }
    void Export()
    {
        table.EndEdit();string text=Parse().Snapshot;
        using var pick=new SaveFileDialog{Filter="Modbus map (*.csv)|*.csv",FileName="modbus-map.csv",OverwritePrompt=false};
        if(pick.ShowDialog(this)!=DialogResult.OK)return;
        using var output=new StreamWriter(new FileStream(pick.FileName,FileMode.CreateNew,FileAccess.Write),new UTF8Encoding(false));
        output.Write(text);
    }
}
