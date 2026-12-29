using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed class AdapterManager : Form
{
    readonly ComboBox driver=ViewUi.Choice("adapterDriver",152,"Select firmware…","Waveshare","CANable","SLCAN","Seeed");
    readonly ComboBox baud=ViewUi.Choice("adapterBaud",110,"2000000","1228800","115200","38400","19200","9600");
    readonly ListView channels=new(){Name="adapterChannels",AccessibleName="Available CAN interfaces",Dock=DockStyle.Fill,
        View=View.Details,FullRowSelect=true,MultiSelect=false,HideSelection=false,HeaderStyle=ColumnHeaderStyle.Nonclickable,
        BorderStyle=BorderStyle.FixedSingle};
    readonly Label summary=new(){Name="adapterScan",Dock=DockStyle.Fill,AutoEllipsis=true};
    readonly Label details=new(){Name="adapterInfo",Dock=DockStyle.Fill,AutoEllipsis=true};
    readonly FlowLayoutPanel serialSettings=ViewUi.Tools("adapterSettings"),usbSettings=ViewUi.Tools("waveSettings"),
        networkSettings=ViewUi.Tools("gatewaySettings");
    readonly ComboBox device=ViewUi.Choice("waveDevice",70,"0","1","2","3","4","5","6","7");
    readonly ComboBox connector=ViewUi.Choice("waveChannel",90,"CAN1","CAN2");
    readonly ComboBox protocol=ViewUi.Choice("gatewayProtocol",126,"TCP client","UDP listener");
    readonly TextBox ip=new(){Name="gatewayIP",AccessibleName="Gateway IPv4 address",Text="192.168.0.7",MaxLength=15};
    readonly ComboBox number=ViewUi.Choice("gatewayPort",90,"20001","20005");
    readonly Label portHint=ViewUi.Caption("Port");
    readonly Button use;
    readonly string current;
    string previousGateway="";
    bool updating;
    internal string Selection {get;private set;}="";
    internal int SerialRate=>int.Parse(baud.Text);
    internal AdapterManager(ViewStyle style,string selected,int serialRate)
    {
        current=selected;
        AutoScaleMode=AutoScaleMode.Dpi;
        Font=new Font("Segoe UI",9.5f);
        Text="CAN adapters";
        StartPosition=FormStartPosition.CenterParent;
        BackColor=style.Background; ForeColor=style.Ink;
        int P(int n)=>this.Px(n);
        var area=Screen.FromControl(this).WorkingArea;
        ClientSize=new(Math.Min(area.Width-50,P(740)),Math.Min(area.Height-90,P(555)));
        MinimumSize=new(P(614),P(456));
        var root=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(P(16)),RowCount=6,ColumnCount=1};
        root.ColumnStyles.Add(new(SizeType.Percent,100));
        foreach(int h in new[]{46,46,0,44,96,44})root.RowStyles.Add(h==0?new(SizeType.Percent,100):new(SizeType.Absolute,P(h)));
        var top=ViewUi.Tools("adapterTitle");
        var title=ViewUi.Caption("Detected interfaces and manual setup");
        title.Font=new Font(Font,FontStyle.Bold);
        top.Controls.AddRange([title,ViewUi.Button("adapterRescan","Refresh",Scan),ViewUi.Caption("RS485 servers · Marine → Add live input")]);
        root.Controls.Add(top,0,0);
        summary.ForeColor=style.Muted;
        root.Controls.Add(summary,0,1);
        channels.BackColor=style.Surface;channels.ForeColor=style.Ink;
        channels.Columns.Add("Interface",P(155));channels.Columns.Add("Driver or firmware",P(227));channels.Columns.Add("Selection",P(286));
        channels.SelectedIndexChanged+=(_,_)=>Choose();
        channels.DoubleClick+=(_,_)=>{if(Selection!="")DialogResult=DialogResult.OK;};
        root.Controls.Add(channels,0,2);
        var settings=new Panel{Dock=DockStyle.Fill,Margin=Padding.Empty};
        settings.Controls.AddRange([serialSettings,usbSettings,networkSettings]);
        device.AccessibleName="Device index";
        connector.AccessibleName="CAN connector";
        device.Width=P(72);connector.Width=P(100);
        usbSettings.Controls.AddRange([ViewUi.Caption("Device index"),device,ViewUi.Caption("Channel"),connector]);
        ip.Width=P(134);ip.Margin=new(0,4,10,4);ip.BackColor=style.Surface;ip.ForeColor=style.Ink;
        protocol.Width=P(132);number.Width=P(90);
        protocol.AccessibleName="Network protocol";
        number.DropDownStyle=ComboBoxStyle.DropDown;
        number.MaxLength=5;
        networkSettings.Controls.AddRange([protocol,ViewUi.Caption("Gateway IP"),ip,portHint,number]);
        if(WavePort.TryParse(current,out var wave))
        {
            device.SelectedIndex=wave.Index;
            connector.SelectedIndex=wave.Connector-1;
        }
        if(WaveNetwork.TryParse(current,out var net))
        {
            previousGateway=net!.Fd?WaveNetwork.FdDriver:WaveNetwork.Driver;
            if(net.Fd){number.Items.Clear();number.Items.Add("502");}
            protocol.SelectedIndex=net.Udp?1:0;
            ip.Text=net.Address.ToString();
            number.Text=net.Port.ToString();
        }
        driver.Width=P(166);baud.Width=P(115);
        driver.AccessibleName="Serial CAN firmware";baud.AccessibleName="Serial baud";
        serialSettings.Controls.AddRange([ViewUi.Caption("Firmware"),driver,ViewUi.Caption("Serial baud"),baud]);
        root.Controls.Add(settings,0,3);
        root.Controls.Add(details,0,4);
        var buttons=ViewUi.Tools("adapterActions");
        use=ViewUi.Button("useAdapter","Use adapter",()=>DialogResult=DialogResult.OK);
        var cancel=ViewUi.Button("cancelAdapter","Cancel",()=>DialogResult=DialogResult.Cancel);
        buttons.Controls.AddRange([use,cancel]);
        foreach(var bar in new[]{top,serialSettings,usbSettings,networkSettings,buttons})ViewUi.StyleTools(bar,style);
        style.StyleButton(use,true);
        root.Controls.Add(buttons,0,5);
        Controls.Add(root);
        AcceptButton=use;CancelButton=cancel;
        baud.SelectedItem=serialRate.ToString();
        driver.SelectedIndexChanged+=(_,_)=>{
            if(updating)return;
            baud.SelectedItem=driver.Text is "CANable" or "SLCAN"?"115200":"2000000";
            Describe();
        };
        foreach(Control field in new Control[]{device,connector,protocol,ip,number})
            field.TextChanged+=(_,_)=>{if(!updating)Describe();};
        Shown+=(_,_)=>Scan();
    }
    void Scan()
    {
        var devices=CanAdapters.Scan(out string status,physicalOnly:true);
        Populate(devices,status);
    }
    internal void Populate(string[] devices,string status)
    {
        updating=true;
        channels.Items.Clear();
        summary.Text=status;
        foreach(string name in devices)
        {
            string key=CanAdapters.Driver(name);
            bool com=WaveshareSource.IsPortName(name);
            var row=new ListViewItem(new[]{name,com?"Serial · choose firmware":CanAdapters.Features(key).Driver,
                com?"Unidentified COM port":"Available · connect to check mode"}){Tag=name};
            channels.Items.Add(row);
            if(name==CanAdapters.Endpoint(current))row.Selected=true;
        }
        void Manual(string key,string model,string status)
        {
            var row=new ListViewItem(new[]{model,"Waveshare · manual",status}){Tag=key};
            channels.Items.Add(row);
            if(CanAdapters.Driver(current)==key)row.Selected=true;
        }
        Manual(WavePort.Classic,WavePort.Classic,WaveLibrary.Classic.Status);
        Manual(WavePort.Fd,"USB-CAN-FD / FD-B",WaveLibrary.Fd.Status);
        Manual(WaveNetwork.Driver,WaveNetwork.Driver,"TCP client or UDP listener");
        Manual(WaveNetwork.FdDriver,WaveNetwork.FdDriver,"Also CAN FD ETH RS232/RS485");
        updating=false;Choose();
        if(channels.SelectedItems.Count==1)channels.SelectedItems[0].EnsureVisible();
    }
    string Endpoint=>channels.SelectedItems.Count==1?(string)channels.SelectedItems[0].Tag!:"";
    void Choose()
    {
        if(updating)return;
        updating=true;
        bool serial=WaveshareSource.IsPortName(Endpoint);
        serialSettings.Visible=!CanAdapters.Manual(Endpoint);
        usbSettings.Visible=Endpoint is WavePort.Classic or WavePort.Fd;
        networkSettings.Visible=WaveNetwork.IsGateway(Endpoint);
        if(WaveNetwork.IsGateway(Endpoint) && previousGateway!=Endpoint)
        {
            previousGateway=Endpoint;
            number.Items.Clear();
            if(Endpoint==WaveNetwork.FdDriver)number.Items.Add("502");
            else number.Items.AddRange(["20001","20005"]);
            number.SelectedIndex=0;
        }
        driver.Enabled=baud.Enabled=serial;
        driver.SelectedIndex=serial && Endpoint==CanAdapters.Endpoint(current)?
            Math.Max(0,driver.Items.IndexOf(CanAdapters.Driver(current))):0;
        updating=false;Describe();
    }
    void Describe()
    {
        string endpoint=Endpoint;
        string key=driver.Enabled?(driver.SelectedIndex==0?"":driver.Text):CanAdapters.Driver(endpoint);
        if(WaveNetwork.IsGateway(endpoint))
        {
            bool udp=protocol.SelectedIndex==1;
            portHint.Text=number.AccessibleName=udp?"Local port":"Remote port";
            string label=WaveNetwork.Label(udp,endpoint==WaveNetwork.FdDriver,ip.Text.Trim(),number.Text.Trim());
            use.Enabled=WaveNetwork.TryParse(label,out _);
            Selection=use.Enabled?label:"";
            details.Text=CanAdapters.Hint(endpoint)+Environment.NewLine+(udp?
                "Set UDP Client on the gateway with this PC as target. Use a different local port for each channel.":
                endpoint==WaveNetwork.FdDriver?"Set TCP Server on the converter and use its configured port. Waveshare uses 502 in its example.":
                "Set TCP Server on the gateway. Default remote ports are 20001 for CAN1 and 20005 for CAN2.")+
                (use.Enabled?"":Environment.NewLine+"Enter a valid IPv4 address and port.");
            return;
        }
        if(endpoint is WavePort.Classic or WavePort.Fd)
        {
            key=endpoint;
            endpoint=new WavePort(key,device.SelectedIndex,connector.SelectedIndex+1).ToString();
        }
        Selection=key==""?"":CanAdapters.Label(key,endpoint);
        use.Enabled=Selection!="";
        if(!use.Enabled)
        {
            details.Text=endpoint==""?"Select an interface above. Refresh lists devices without opening CAN channels. Connect from the workspace when ready.":
                "Select the firmware installed on this COM device. CANable uses the stock serial protocol. Use SLCAN for LAWICEL-style firmware. The app does not probe serial ports.";
            return;
        }
        var caps=CanAdapters.Features(key);
        details.Text=CanAdapters.Hint(key)+Environment.NewLine+
            (CanAdapters.Manual(key)?"Presence checked on Connect. Verify silent mode independently.":"125 / 250 / 500 / 1000 kbit/s   ·   Silent by default   ·   Normal available in NMEA")+Environment.NewLine+

            (caps.StatusEvents?"Controller events   ·   ":"")+"Host timestamps   ·   Send from Tools → Active output only";
    }
}
