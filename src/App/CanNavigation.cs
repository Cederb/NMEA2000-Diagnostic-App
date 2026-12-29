using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class CanForm
{
    readonly ToolTip help=new();
    readonly Label sourceLabel=ViewUi.Caption("Device");
    readonly FlowLayoutPanel addressField=InlineField("canAddressField"),sourceField=InlineField("canSourceField");
    static FlowLayoutPanel InlineField(string name)=>new()
    {
        Name=name,Margin=Padding.Empty,Padding=Padding.Empty,AutoSize=true,
        AutoSizeMode=AutoSizeMode.GrowAndShrink,WrapContents=false,Anchor=AnchorStyles.Left
    };
    readonly FlowLayoutPanel tabs=Bar("canTabs");
    readonly Panel home=new() {Name="canHome",Dock=DockStyle.Fill,AutoScroll=true,Margin=Padding.Empty};
    readonly Label welcome=Line("canWelcome");
    bool AtHome=>!shared && timeline==null && live==null && data.TotalFrames==0 && section!=4;

    // Keep an immutable driver key for lookup, even as the ECU announces a name or its fault count changes.
    sealed record DeviceChoice(string Key,string Name)
    {
        public override string ToString()=>Name;
        public static DeviceChoice For(EngineSource source)
        {
            string model=source.Unit??source.Model??source.Make??"";
            string count=source.Active is {AgeSeconds:<10,Faults.Count:>0} active ? $"  ·  {active.Faults.Count} active":"";
            return new(source.Device,source.Device+(model.Length>0?"  ·  "+model:"")+count);
        }
    }
    string DeviceKey=>(device.SelectedItem as DeviceChoice)?.Key??"";

    void ConfigureHome()
    {
        home.BackColor=style.Surface;
        var panel=new TableLayoutPanel
        {
            Dock=DockStyle.Top,AutoSize=true,ColumnCount=2,RowCount=6,Padding=new(22,18,22,18),
            Margin=Padding.Empty,BackColor=style.Surface
        };
        panel.ColumnStyles.Add(new(SizeType.Absolute,this.Px(202)));
        panel.ColumnStyles.Add(new(SizeType.Percent,100));
        welcome.Font=new Font(Font.FontFamily,15,FontStyle.Bold);
        welcome.ForeColor=style.Ink;
        welcome.Margin=Padding.Empty;
        welcome.Height=this.Px(42);
        panel.Controls.Add(welcome,0,0);
        panel.SetColumnSpan(welcome,2);
        var intro=ViewUi.Caption("Choose a profile and bitrate. Choose Adapters… for USB, serial or Ethernet.");
        intro.ForeColor=style.Muted;
        intro.Margin=new(0,0,0,18);
        panel.Controls.Add(intro,0,1);
        panel.SetColumnSpan(intro,2);
        void Row(int index,string name,string text,string detail,Action action,bool primary=false)
        {
            var button=ViewUi.Button(name,text,action);
            button.Dock=DockStyle.Fill;
            button.Margin=new(0,5,20,5);
            button.MinimumSize=new(0,this.Px(40));
            style.StyleButton(button,primary);
            var description=ViewUi.Caption(detail);
            description.ForeColor=style.Ink;
            description.Margin=new(0,3,0,3);
            description.Dock=DockStyle.Fill;
            description.TextAlign=ContentAlignment.MiddleLeft;
            panel.Controls.Add(button,0,index);
            panel.Controls.Add(description,1,index);
        }
        Row(2,"canInspect","Inspect live bus","Use the selected adapter and profile. Change the bitrate above if needed.",()=>{
            if(CanAdapters.Available(port.Text))connect.PerformClick();
            else ManageAdapters();
        },true);
        Row(3,"canOpenRecording","Open CSV…","Restore a recorded profile or inspect the raw frames from a legacy file.",OpenFile);
        Row(4,"canGuide","Engine reference","Search makes, PGNs, SPNs and fault codes without an adapter.",()=>{
            if(!Marine) profiles.SelectedItem=CanProfiles.Marine;
            SetSection(4);filter.Focus();
        });
        home.Controls.Add(panel);
        port.AccessibleName="CAN adapter";
        rate.AccessibleName="CAN bitrate";
        width.AccessibleName="CAN identifier width";
        device.AccessibleName="Selected data source";
        library.AccessibleName="Engine reference collection";
        address.AccessibleName="Cell broadcast identifier in hexadecimal";
        device.DropDownWidth=this.Px(340);
        help.SetToolTip(leave,"Close this workspace and return to NMEA 2000. A live CAN session will stop.");
        help.SetToolTip(Controls.Find("canMarineService",true).Single(),"Marine diagnostics · multiple networks, comparisons and commissioning");
        help.SetToolTip(Controls.Find("canVessel",true).Single(),"Vessel systems · dashboard, signal history and equipment");
        help.SetToolTip(port,CanAdapters.Help);
        help.SetToolTip(profiles,"Choose the decoder for this network. Changing it during replay retains the current frame.");
        help.SetToolTip(connect,"Request silent mode on the selected adapter. Confirm the settings before connecting.");
    }

    void ShowWorkspace()
    {
        var landing=AtHome;
        home.Visible=landing;
        home.Enabled=!busy;
        if(landing) table.Visible=emptyResults.Visible=false;
        tabs.Visible=matches.Visible=!landing;
        welcome.Text=Marine?"Marine engines":Profile==CanProfiles.Raw?"Raw CAN":"Battery measurements";
        bool showSource=!landing && section!=3 && (section!=4 || library.SelectedIndex==5);
        sourceLabel.Text=Marine?"Engine":"Device";
        sourceField.Visible=showSource;
        library.Visible=Marine && section==4;
        showFrames.Visible=section is >=0 and <3;
        returnToSource.Visible=trace!=null;
        RefreshEvidence();
        cards.Visible=!landing && Profile!=CanProfiles.Raw && section is not (3 or 4);
    }
}
