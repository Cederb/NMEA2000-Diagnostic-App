using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineEditor : Form
{
    readonly TableLayoutPanel fields;
    readonly ViewStyle style;
    readonly Label message,head;
    readonly Button ok;
    Action? submit;
    bool staging,recording,outputSetup;
    (string Text,string Action,bool Sensitive) explanation;
    readonly Dictionary<Control,Label> captions=[];
    int P(int n)=>this.Px(n);
    internal MarineEditor(ViewStyle style,string title,string hint,string action)
    {
        this.style=style;
        Text=title;
        AutoScaleMode=AutoScaleMode.Dpi;Font=new Font("Segoe UI",9.5f);
        StartPosition=FormStartPosition.CenterParent;MinimizeBox=false;MaximizeBox=false;
        BackColor=style.Background;ForeColor=style.Ink;
        var area=Screen.FromControl(this).WorkingArea;
        ClientSize=new(Math.Min(P(685),area.Width-45),Math.Min(P(560),area.Height-90));
        MinimumSize=new(P(480),P(320));
        var root=new TableLayoutPanel {Dock=DockStyle.Fill,Padding=new(P(18)),ColumnCount=1,RowCount=4};
        root.ColumnStyles.Add(new(SizeType.Percent,100));
        root.RowStyles.Add(new(SizeType.AutoSize));root.RowStyles.Add(new(SizeType.Percent,100));
        root.RowStyles.Add(new(SizeType.AutoSize));root.RowStyles.Add(new(SizeType.AutoSize));
        head=new Label {Text=hint,ForeColor=style.Muted,AutoSize=true,UseMnemonic=false,
            MaximumSize=new(P(610),0),Margin=new(0,0,0,P(15))};
        root.Controls.Add(head,0,0);
        fields=new(){Dock=DockStyle.Top,AutoSize=true,ColumnCount=2,Margin=Padding.Empty};
        fields.ColumnStyles.Add(new(SizeType.Absolute,P(212)));fields.ColumnStyles.Add(new(SizeType.Percent,100));
        var scroll=new Panel {Dock=DockStyle.Fill,AutoScroll=true,Margin=Padding.Empty};
        scroll.Controls.Add(fields);root.Controls.Add(scroll,0,1);
        message=new(){AutoSize=true,ForeColor=style.Error,UseMnemonic=false,MaximumSize=new(P(600),0),Margin=new(0,4,0,4)};
        root.Controls.Add(message,0,2);
        root.Resize+=(_,_)=>head.MaximumSize=message.MaximumSize=new(Math.Max(P(240),root.ClientSize.Width-root.Padding.Horizontal),0);
        var buttons=ViewUi.Tools("marineEditActions");
        ok=ViewUi.Button("marineApply",action,()=>
        {
            try {submit?.Invoke();DialogResult=DialogResult.OK;}
            catch(Exception e){message.Text=e.GetBaseException().Message;}
        });
        var cancel=ViewUi.Button("marineCancel","Cancel",()=>DialogResult=DialogResult.Cancel);
        buttons.Controls.AddRange([ok,cancel]);ViewUi.StyleTools(buttons,style);style.StyleButton(ok,true);
        AcceptButton=ok;CancelButton=cancel;
        root.Controls.Add(buttons,0,3);Controls.Add(root);
    }

    T Field<T>(string caption,T control) where T:Control
    {
        int row=fields.RowCount++;
        fields.RowStyles.Add(new(SizeType.AutoSize));
        var text=ViewUi.Caption(caption);
        control.Name=control.AccessibleName=caption;
        control.Anchor=AnchorStyles.Left|AnchorStyles.Right;
        control.Margin=new(0,P(5),P(10),P(5));control.ForeColor=style.Ink;control.BackColor=style.Surface;
        captions.Add(control,text);fields.Controls.Add(text,0,row);fields.Controls.Add(control,1,row);
        return control;
    }
    internal void VisibleField(Control field,bool visible)=>captions[field].Visible=field.Visible=visible;
    internal void Explain(string text,string action,bool sensitive)
    {
        explanation=(text,action,sensitive);
        if(staging)
        {
            action="Save stopped";
            text="Setup only · "+text.Replace("Active Modbus read. Sends","When started, sends")
                .Replace("Silent mode requested.","Silent requested on start.").Replace("Silent requested. Verify","Silent requested on start. Verify")
                .Replace("No port opens until you select Start listening.","The port stays closed until you start this input.");
        }
        if(recording)
        {
            text+=" Choose a new recording file before capture starts.";
            action=sensitive?"Review polling & recording…":"Connect & record…";
        }
        if(outputSetup)
        {
            text="Output only · No channel opens during setup. Use the remote IP and port for TCP or UDP. Check the target on an isolated bench.";
            action="Use output target";sensitive=false;
        }
        head.Text=text;head.ForeColor=sensitive?style.Warn:style.Muted;
        ok.UseMnemonic=false;
        ok.AccessibleName=ok.Text=action;
        AcceptButton=sensitive&&!staging?null:ok;
        style.StyleButton(ok,true);
        if(sensitive)ok.ForeColor=ok.FlatAppearance.BorderColor=style.Warn;
    }
    internal TextBox Line(string label,string value="",bool multiline=false)=>
        Field(label,new TextBox {Text=value,Multiline=multiline,AcceptsReturn=multiline,Height=P(multiline?125:26),
            BorderStyle=BorderStyle.FixedSingle,MaxLength=multiline?16384:160,ScrollBars=multiline?ScrollBars.Vertical:ScrollBars.None});
    internal ComboBox Choose(string label,IEnumerable<string> options,int index=0)
    {
        var control=Field(label,new ComboBox {DropDownStyle=ComboBoxStyle.DropDownList,DropDownWidth=P(520),MaxDropDownItems=16,IntegralHeight=true});
        control.Items.AddRange(options.Cast<object>().ToArray());
        if(control.Items.Count!=0) control.SelectedIndex=Math.Clamp(index,0,control.Items.Count-1);
        return control;
    }
    internal bool Edit(Form owner,Action handler)
    {
        submit=handler;
        if(fields.RowCount<=5) Height=Math.Min(Height,P(fields.RowCount*40+300));
        return ShowDialog(owner)==DialogResult.OK;
    }
    internal static double Number(TextBox field)
    {
        if((double.TryParse(field.Text,NumberStyles.Float,CultureInfo.CurrentCulture,out double n) ||
            double.TryParse(field.Text,NumberStyles.Float,CultureInfo.InvariantCulture,out n)) && double.IsFinite(n)) return n;
        throw new ArgumentException("Enter a number for "+field.Name);
    }
    internal static double? Optional(TextBox field)=>string.IsNullOrWhiteSpace(field.Text)?null:Number(field);
    static void Invalid(Control field,string text)
    {
        field.Focus();
        if(field is TextBox value)value.SelectAll();
        if(field is ComboBox {DropDownStyle:ComboBoxStyle.DropDown} choice)choice.SelectAll();
        throw new ArgumentException(text);
    }
    static int Range(Control field,int min,int max)
    {
        if(!int.TryParse(field.Text,out int n)||n<min||n>max)
            Invalid(field,$"{field.AccessibleName} must be a whole number from {min} to {max}.");
        return n;
    }
    internal static int Integer(TextBox field)=>int.TryParse(field.Text,out int n)?n:throw new ArgumentException("Enter a whole number for "+field.Name);

    internal static string? ChooseHardware(Form owner,ViewStyle style,int initialFamily=0,string? previousDriver=null)
    {
        using var e=new MarineEditor(style,"Add a connection · 1 of 2","Choose how this instrument reaches the computer. The next step lists compatible protocols. Choose Save stopped to review settings before starting.","Next");
        var family=e.Choose("Hardware",["USB CAN","CAN over Ethernet","RS485 over Ethernet","Serial instrument","TCP or UDP instrument",InputOptions.Usb485,"Yacht Devices · Wi-Fi / Ethernet",InputOptions.Usb422],initialFamily);
        var model=e.Choose("Interface",[]);
        var id=Array.Empty<string>();
        void Models()
        {
            id=family.SelectedIndex switch
            {
                0=>CanAdapters.Drivers.Where(d=>!WaveNetwork.IsGateway(d)).ToArray(),
                1=>[WaveNetwork.Driver,WaveNetwork.FdDriver],
                2=>InputOptions.SerialServers,
                3=>["Serial"],5=>[InputOptions.Usb485],6=>InputOptions.YachtModels,7=>[InputOptions.Usb422],_=>["TCP","UDP"]
            };
            model.Items.Clear();
            foreach(var key in id)model.Items.Add(CanAdapters.Drivers.Contains(key)?CanAdapters.Features(key).Driver:key);
            model.SelectedIndex=0;
            e.VisibleField(model,id.Length>1);
            string hint=family.SelectedIndex switch
            {
                0=>"Select the driver that matches your adapter firmware. You will choose the channel and CAN decoder next.",
                1=>"Match the gateway protocol. The next step uses the channel IP address and configured port.",
                2=>"Choose the serial server. Add each channel separately and set its baud and parity on the server.",
                3=>"Use a compatible Windows COM port for VE.Direct, MK3 or another serial stream. Choose Raw serial if the format is unknown.",
                4=>"Select TCP to connect to a server, or UDP to listen on a local port. Choose TCP for Modbus.",
                5=>"Choose a decoder and COM port next. Modbus RTU starts in listen-only mode. Select polling only on an appropriate bus.",
                6=>"Match the gateway model. Use its RAW server for full NMEA 2000 frames or its NMEA 0183 output for translated sentences.",
                _=>"Connect a compatible NMEA 0183, AIS or wind instrument. Raw serial is available for other formats."
            };
            e.Explain(hint+" You can save the input without starting it.","Next",false);
        }
        family.SelectedIndexChanged+=(_,_)=>Models();
        if(previousDriver!=null)
            family.SelectedIndex=WaveNetwork.IsGateway(previousDriver)?1:InputOptions.SerialServers.Contains(previousDriver)?2:
                InputOptions.YachtModels.Contains(previousDriver)?6:previousDriver==InputOptions.Usb422?7:previousDriver==InputOptions.Usb485?5:previousDriver=="Serial"?3:previousDriver is "TCP" or "UDP"?4:0;
        Models();
        if(previousDriver!=null && Array.IndexOf(id,previousDriver)>=0)model.SelectedIndex=Array.IndexOf(id,previousDriver);
        return e.Edit(owner,()=>{})?id[model.SelectedIndex]:null;
    }

    internal static string[] Interfaces(string protocol)
    {
        if(protocol=="nmea2000")return [..CanAdapters.Drivers,..InputOptions.YachtModels];
        if(CanProfiles.All.Any(p=>p.Key==protocol))return CanAdapters.Drivers;
        string[] links=["Serial","TCP","UDP",..InputOptions.SerialServers,InputOptions.Usb485,InputOptions.Usb422,..InputOptions.YachtModels];
        return links.Where(link=>InputOptions.Supports(link,protocol)).ToArray();
    }
    internal static int DefaultBaud(string key,string link)=>CanAdapters.Serial(link)?
        link is "SLCAN" or "CANable"?115200:2000000:
        SerialProfiles.Known(key)?SerialProfiles.Baud(key):key=="modbus"?9600:key=="vedirect"?19200:4800;

    internal static InputOptions? Input(Form owner,ViewStyle style,int ordinal,InputOptions? previous=null,
        bool duplicate=false,string? guided=null,bool stage=false,Action<InputOptions>? check=null,Action? back=null,
        string? initialProtocol=null,string? initialLink=null,string? initialEndpoint=null,bool recording=false,Action<bool>? recordChoice=null,bool outputSetup=false)
    {
        using var e=new MarineEditor(style,outputSetup?"Configure active output":guided!=null?"Add a connection · 2 of 2":
            recording?"Connect & record":initialProtocol!=null&&!stage?"Connection settings":initialProtocol!=null?"Set up an input":duplicate?"Duplicate connection":previous!=null?"Edit connection":"Add live input","","Start input");
        e.staging=stage;e.recording=recording;e.outputSetup=outputSetup;
        if(back!=null)
        {
            var change=ViewUi.Button("marineBack","‹ Change hardware",()=>{
                if(e.fields.Controls.OfType<TextBox>().Any(field=>field.Modified) &&
                    MessageBox.Show(e,"Changing hardware discards unfinished settings in this step. Continue?",
                        "Change hardware",MessageBoxButtons.OKCancel,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
                back();e.DialogResult=DialogResult.Cancel;
            });
            style.StyleButton(change);e.ok.Parent!.Controls.Add(change);
        }
        var name=e.Line("Network",outputSetup?"Bench output":"Input "+ordinal);
        e.captions[name].Text=name.AccessibleName=outputSetup?"Output name":"Input name";
        name.PlaceholderText="For example, port engine";
        string[] protocols=["nmea0183","ydraw","vedirect","modbus","nmea2000",..CanProfiles.All.Select(p=>p.Key),..SerialProfiles.Keys];
        bool IsCan(int i)=>i>=4 && i<protocols.Length-SerialProfiles.Keys.Length;
        var protocol=e.Choose("Protocol",["NMEA 0183 and AIS","Yacht Devices RAW","Victron VE.Direct TEXT","Modbus TCP / RTU · read",
            "NMEA 2000 / VE.Can",..CanProfiles.All.Select(p=>p.Name),..SerialProfiles.Keys.Select(SerialProfiles.Label)]);
        var choices=Enumerable.Range(0,protocols.Length).Where(i=>guided==null ||
            (CanAdapters.Drivers.Contains(guided)?IsCan(i):!IsCan(i) && InputOptions.Supports(guided,protocols[i]))).ToArray();
        if(InputOptions.YachtModels.Contains(guided))choices=[1,0];
        if(guided!=null)
        {
            var labels=choices.Select(i=>i==3 && guided==InputOptions.Usb485?"Modbus RTU · read":protocol.Items[i]!).ToArray();
            protocol.Items.Clear();protocol.Items.AddRange(labels);protocol.SelectedIndex=0;
        }
        int Index()=>choices[protocol.SelectedIndex];
        var transport=e.Choose("Interface",["Serial","TCP","UDP"]);
        var endpoint=e.Choose("COM port or IP address",[]);
        endpoint.DropDownStyle=ComboBoxStyle.DropDown;
        endpoint.MaxLength=160;
        var gatewayMode=e.Choose("Gateway connection",["TCP client",outputSetup?"UDP sender":"UDP listener"]);
        var port=e.Line("TCP or UDP port","10110");
        bool Yacht()=>InputOptions.YachtModels.Contains(transport.Text);
        string Decoder()=>Yacht()&&Index()==4?"ydraw":protocols[Index()];
        bool Server()=>InputOptions.SerialServers.Contains(transport.Text);
        void PortCaption()=>e.captions[port].Text=port.AccessibleName=outputSetup?"Remote port":WaveNetwork.IsGateway(transport.Text) || Yacht() || Server() && Index()!=3?
            gatewayMode.SelectedIndex==0?"Remote TCP port":"Local UDP port":Index()==3?"Remote TCP port":"TCP or UDP port";
        gatewayMode.SelectedIndexChanged+=(_,_)=>PortCaption();
        var clock=e.Choose("Packet timing",["PC arrival time","Use gateway intervals"]);
        var test=e.Field("Gateway test",new Button{Text="Listen for up to 6 seconds",AutoSize=true});
        style.StyleButton(test);
        using var lifetime=new CancellationTokenSource();
        e.FormClosing+=(_,_)=>lifetime.Cancel();
        test.Click+=async(_,_)=>
        {
            if(outputSetup||!Yacht())return;
            e.fields.Enabled=e.ok.Enabled=false;
            e.message.ForeColor=style.Muted;
            e.message.Text="Listening for gateway traffic…";
            try
            {
                var probe=new InputOptions("Gateway test",Decoder(),gatewayMode.SelectedIndex==1?"UDP":"TCP",
                    endpoint.Text.Trim(),Integer(port),0){YachtModel=transport.Text};
                var result=await GatewayCheck.Listen(probe,lifetime.Token);
                if(!e.IsDisposed)e.message.Text=result;
            }
            catch(Exception ex){if(!e.IsDisposed)e.message.Text=ex.GetBaseException().Message;}
            finally
            {
                if(!e.IsDisposed)
                {
                    e.fields.Enabled=e.ok.Enabled=true;
                    e.message.ForeColor=style.Ink;
                }
            }
        };
        string[] rates=["4800","9600","19200","38400","57600","115200","1228800","2000000"];
        var baud=e.Choose("Serial baud",rates);
        var format=e.Choose("Serial format",InputOptions.Formats);
        var split=e.Choose("Packet boundary",SerialFraming.Modes);
        var idle=e.Line("Idle interval · ms","40");
        var length=e.Line("Bytes per packet","32");
        var delimiter=e.Line("Delimiter · hex byte","0A");
        void ShowRawFields()
        {
            bool raw=protocols[Index()]==SerialProfiles.Raw;
            e.VisibleField(split,raw);
            e.VisibleField(idle,raw && split.Text=="Idle");
            e.VisibleField(length,raw && split.Text=="Fixed length");
            e.VisibleField(delimiter,raw && split.Text=="Byte delimiter");
        }
        split.SelectedIndexChanged+=(_,_)=>ShowRawFields();
        var operation=e.Choose("Modbus operation",["Listen only · observe reads","Poll · send read requests"]);
        bool Direct()=>transport.Text==InputOptions.Usb485;
        var bitrate=e.Choose("CAN kbit/s",["125","250","500","1000"]);
        var width=e.Choose("CAN frame width",["11-bit","29-bit"]);
        var fd=e.Choose("CAN data rate",["Classic CAN","FD 2 Mbit/s","FD 5 Mbit/s"]);
        var address=e.Line("Configured cell ID · hex");
        var framing=e.Choose("Modbus framing",["Modbus TCP · gateway conversion","RTU over TCP · transparent"]);
        string? map=previous?.Register?.Map;
        var editMap=e.Field("Register map",new Button{Text=ModbusMapEditor.Label(map),AutoSize=true});
        style.StyleButton(editMap);
        var unit=e.Line("Modbus unit");var register=e.Line("Register · zero based");
        var metric=e.Choose("Register meaning",ModbusMeter.Units.Select(x=>x.Key+" · "+x.Value));
        var scale=e.Line("Multiplier per count","1");
        var signed=e.Choose("Word type",["Unsigned 16-bit","Signed 16-bit"]);
        bool changing=false;
        bool Rtu()=>Direct() || framing.SelectedIndex==1;
        void ModbusFields()
        {
            bool meter=Index()==3;
            e.VisibleField(operation,meter && Rtu());
            e.VisibleField(framing,meter && !Direct());
            e.VisibleField(editMap,meter);
            foreach(Control c in new Control[]{unit,register,metric,scale,signed})e.VisibleField(c,meter && map==null);
            if(!meter)return;
            if(Rtu() && operation.SelectedIndex==0)
                e.Explain("Listen only. Observe another controller’s RTU reads and replies. Select a register map to monitor multiple devices or discover traffic. No requests are sent.","Start listening",false);
            else
                e.Explain("Active Modbus read. Sends repeating FC01–04 requests for your configured addresses. Review the plan before starting. Check for another controller first. No register writes.","Start polling",true);
        }
        editMap.Click+=(_,_)=>
        {
            map=ModbusMapEditor.Edit(e,style,map);
            editMap.Text=ModbusMapEditor.Label(map);
            ModbusFields();
        };
        operation.SelectedIndexChanged+=(_,_)=>{if(!changing)ModbusFields();};
        void ScanChannels()
        {
            string previous=endpoint.Text;
            endpoint.Items.Clear();
            string hint;
            try
            {
                endpoint.Items.AddRange(CanAdapters.Channels(transport.Text));
                endpoint.SelectedIndex=endpoint.Items.IndexOf(previous);
                hint=CanAdapters.Hint(transport.Text)+
                    (CanAdapters.Manual(transport.Text)?" Manual selection. Connect checks presence.":
                    endpoint.Items.Count==0?" No channel found. Open the list to rescan.":" Select a channel.");
            }
            catch(Exception ex){hint=ex.Message;}
            e.Explain(hint+" Listen-only requested · Unverified. Check the mode on the adapter."+
                (Index()==4?" NMEA 2000 uses 250 kbit/s.":" Both CAN identifier widths are received."),"Connect adapter",false);
        }
        endpoint.DropDown+=(_,_)=>{if(transport.Text is "UCAN" or "PCAN" or "Kvaser")ScanChannels();};
        void LayoutFields(bool keepPort=false)
        {
            int idx=Index();
            bool gateway=WaveNetwork.IsGateway(transport.Text);
            string key=Decoder();
            bool server=Server(),yacht=Yacht(),special=SerialProfiles.Known(key);
            bool local=Direct() || transport.Text is "Serial" or InputOptions.Usb422;
            bool configured=Direct() || transport.Text==InputOptions.Usb422 || transport.Text=="Serial" && special;
            e.VisibleField(clock,!outputSetup&&key=="ydraw");
            clock.SelectedIndex=yacht&&key=="ydraw"?1:0;
            e.VisibleField(test,!outputSetup&&yacht);
            e.message.Text="";
            ShowRawFields();
            bool usb=transport.Text is "UCAN" or "PCAN" or "Kvaser" or WavePort.Classic or WavePort.Fd;
            e.VisibleField(gatewayMode,gateway || yacht || server && idx!=3);
            PortCaption();
            bool serial=local || CanAdapters.Serial(transport.Text);
            baud.Items.Clear();
            baud.DropDownStyle=local?ComboBoxStyle.DropDown:ComboBoxStyle.DropDownList;
            baud.Items.AddRange(local?InputOptions.UsbRates.Select(b=>b.ToString()).ToArray():rates);
            int defaultRate=DefaultBaud(key,transport.Text);
            baud.Text=defaultRate.ToString(CultureInfo.InvariantCulture);
            format.Items.Clear();format.Items.AddRange(key==SerialProfiles.Raw?InputOptions.TextFormats:InputOptions.Formats);
            format.SelectedItem=special?SerialProfiles.Format(key):idx==3?"8E1":"8N1";
            operation.SelectedIndex=0;
            e.VisibleField(format,configured);
            transport.Enabled=guided==null;
            string localPort=keepPort?endpoint.Text:"";
            endpoint.Items.Clear();
            endpoint.DropDownStyle=usb?ComboBoxStyle.DropDownList:ComboBoxStyle.DropDown;
            endpoint.Text=transport.Text=="UDP"?"127.0.0.1":localPort;
            if(serial)
            {
                endpoint.Items.AddRange(WaveshareSource.GetPortNames().Cast<object>().ToArray());
                if(IsCan(idx))endpoint.SelectedIndex=-1;
            }
            e.captions[endpoint].Text=endpoint.AccessibleName=usb?transport.Text+" adapter":serial?"COM port":transport.Text=="UDP"?"Local bind address":"Remote host";
            if(gateway)
            {
                e.captions[endpoint].Text=endpoint.AccessibleName="Gateway IPv4";
                endpoint.Text="192.168.0.7";
                bool fdGateway=transport.Text==WaveNetwork.FdDriver;
                port.Text=fdGateway?"502":"20001";
                e.Explain(CanAdapters.Hint(transport.Text)+(fdGateway?" Match the configured port.":" TCP ports default to 20001 for CAN1 and 20005 for CAN2.")+
                    " For UDP, target this PC from the gateway.","Receive CAN",false);
            }
            else if(yacht)
            {
                e.captions[endpoint].Text=endpoint.AccessibleName="Gateway IPv4";
                endpoint.Text=transport.Text.StartsWith("YDEN")?"":"192.168.4.1";
                port.Text=key=="ydraw"?"1459":"1456";
                string help=key=="ydraw"?"NMEA 2000 over Yacht Devices RAW. Set a server to RAW and Transmit Only. Port 1459 is an example. Match it to your gateway.":
                    "Select the gateway’s NMEA 0183 output for converted sentences. Choose RAW for original NMEA 2000 frames.";
                e.Explain(help+" UDP listens locally for this gateway IP. The optional test opens a temporary listener.","Start listening",false);
            }
            else if(idx==3)
            {
                if(server)e.captions[endpoint].Text=endpoint.AccessibleName="RS485 channel IPv4";
                port.Text=framing.SelectedIndex==0?"502":server?"4196":"";
            }
            else if(special || local && transport.Text!="Serial")
            {
                string hint=key switch
                {
                    SerialProfiles.Raw=>"Preserve every byte. Inspect hex, text, changes and protocol clues in Traffic. Partial packets are kept at stop.",
                    "vebusmk3"=>"Use the serial side of an MK2 or MK3 interface. Observe exchanges only. A silent adapter may need its usual controller.",
                    "vedirecthex"=>"Use a VE.Direct interface carrying HEX frames. TEXT blocks have a separate decoder.",
                    "j1587"=>"Use a suitable J1708 interface or a framed bridge. Standard J1587 only. Proprietary Volvo EDC messages require separate verification.",
                    "fastnet"=>"Use a compatible Fastnet receiver. Match baud rate and polarity to the instrument generation.",
                    "dmx" or "rdm"=>"Requires reliable BREAK detection or a bridge sending one complete frame per UDP datagram.",
                    "lls" or "dfm"=>"Select the exact sensor. LLS and DFM can have identical packets. Verify binary DFM byte order against the meter.",
                    "tqbus"=>"Monitor telemetry through a compatible Torqeedo TQ Bus interface. No commands are sent.",
                    "pylon485" or "jkpb" or "jkserial"=>"Match BMS model, port protocol and baud rate. Observe both requests and replies where present.",
                    _=>"Match the protocol and serial settings of the instrument. No data is sent."
                };
                if(server){port.Text="4196";e.captions[endpoint].Text=endpoint.AccessibleName="RS485 channel IPv4";}
                string setup=server?"Set serial format on the transparent server. ":local?"Select the COM port. ":transport.Text=="UDP"?"Bind a local address and port. ":"Enter a remote host and port. ";
                e.Explain(setup+hint,"Start listening",false);
            }
            else if(server)
            {
                e.captions[endpoint].Text=endpoint.AccessibleName="RS485 channel IPv4";
                port.Text="4196";
                e.Explain("Waveshare serial server · use transparent mode. Enter this channel’s IP and port. Set serial format on the server. For UDP, target this PC and choose a unique local port. Only receive data matching the selected protocol.","Receive serial data",false);
            }
            else if(usb)ScanChannels();
            else if(IsCan(idx))
                e.Explain(CanAdapters.Hint(transport.Text)+" Listen-only requested · Unverified. Check the mode on the adapter."+
                    (idx==4?" NMEA 2000 uses 250 kbit/s and 29-bit identifiers.":""),"Connect adapter",false);
            else if(transport.Text=="UDP")
                e.Explain("Bind a local address and port for this network. Only the first sender is accepted. Separate devices need separate listeners.","Listen on UDP",false);
            else if(transport.Text=="TCP")
                e.Explain("Use a unique network name. Enter the remote host and TCP port of the instrument or gateway. The app only receives data.","Connect to TCP",false);
            else e.Explain("Use a unique name for this network. Choose the instrument's COM port and baud rate. No port opens until you select Start listening.","Start listening",false);
            if(outputSetup&&!serial&&!usb)
            {
                if(!keepPort)endpoint.Text="";
                if(!gateway&&!yacht&&!server)e.captions[endpoint].Text=endpoint.AccessibleName="Remote IPv4";
            }
            e.captions[baud].Text=baud.AccessibleName=IsCan(idx)?"USB serial baud":"Serial baud";
            e.VisibleField(baud,serial);e.VisibleField(port,!serial && !usb);
            e.captions[bitrate].Text=bitrate.AccessibleName=gateway?(outputSetup?"Gateway kbit/s · match device":"Gateway kbit/s · record only"):"CAN kbit/s";
            e.captions[fd].Text=fd.AccessibleName=gateway?"Gateway data rate":"CAN data rate";
            e.VisibleField(bitrate,idx>=5 && IsCan(idx));e.VisibleField(width,idx>=5 && IsCan(idx) && protocols[idx]!="j1939");
            e.VisibleField(fd,CanAdapters.HasFd(transport.Text) && protocols[idx]=="raw");
            fd.SelectedIndex=0;
            e.VisibleField(address,CanProfiles.Find(protocols[idx]).RequiresAddress);
            ModbusFields();
        }
        void DefaultSettings()
        {
            int idx=Index();
            changing=true;
            string previous=transport.Text;
            transport.Items.Clear();
            if(guided!=null)transport.Items.Add(guided);
            else transport.Items.AddRange(Interfaces(protocols[idx]));
            string preferred=idx==1?"TCP":SerialProfiles.Known(protocols[idx]) && protocols[idx] is not ("vebusmk3" or "vedirecthex")?InputOptions.Usb485:"";
            if(IsCan(idx) || previous is InputOptions.Usb485 or InputOptions.Usb422 || InputOptions.YachtModels.Contains(previous)
                || InputOptions.SerialServers.Contains(previous))preferred=previous;
            transport.SelectedIndex=Math.Max(0,transport.Items.IndexOf(preferred));
            changing=false;
            port.Text=idx==3?"502":idx==1?"1456":"10110";
            var profile=CanProfiles.Find(protocols[idx]);
            bitrate.SelectedItem=profile.Defaults.Kbps.ToString();
            width.SelectedIndex=profile.Defaults.Extended?1:0;
            bool same=transport.Text==previous;
            string keepEndpoint=endpoint.Text;
            LayoutFields(same);
            if(same && !string.IsNullOrEmpty(keepEndpoint))
            {
                if(endpoint.DropDownStyle!=ComboBoxStyle.DropDownList)endpoint.Text=keepEndpoint;
                else endpoint.SelectedIndex=endpoint.Items.IndexOf(keepEndpoint);
            }
        }
        framing.SelectedIndexChanged+=(_,_)=>{
            operation.SelectedIndex=0;
            ModbusFields();
            if(Index()==3 && port.Text is "502" or "4196" or "")
                port.Text=framing.SelectedIndex==0?"502":Server()?"4196":"";
        };
        transport.SelectedIndexChanged+=(_,_)=>{if(!changing)LayoutFields();};
        if(initialProtocol!=null)
        {
            int selected=Array.IndexOf(choices,Array.IndexOf(protocols,initialProtocol));
            if(selected<0)throw new ArgumentException("Choose a supported protocol.");
            protocol.SelectedIndex=selected;
        }
        protocol.SelectedIndexChanged+=(_,_)=>DefaultSettings();
        DefaultSettings();
        if(initialLink!=null)
        {
            if(!transport.Items.Contains(initialLink))throw new ArgumentException("Choose a compatible interface.");
            transport.SelectedItem=initialLink;
        }
        if(initialEndpoint!=null)
        {
            if(endpoint.DropDownStyle==ComboBoxStyle.DropDownList)endpoint.SelectedIndex=endpoint.Items.IndexOf(initialEndpoint);
            else endpoint.Text=initialEndpoint;
        }
        if(previous is {} old)
        {
            name.Text=duplicate?old.Network+" copy":old.Network;
            protocol.SelectedIndex=Array.IndexOf(choices,Array.IndexOf(protocols,old.Protocol));
            transport.SelectedItem=old.YachtModel??old.SerialServer??old.Transport;
            if(WaveNetwork.TryParse(old.Endpoint,out var net))
            {
                gatewayMode.SelectedIndex=net!.Udp?1:0;
                endpoint.Text=net.Address.ToString();port.Text=net.Port.ToString();
            }
            else
            {
                if(old.FilterSender)gatewayMode.SelectedIndex=old.Transport=="UDP"?1:0;
                if(endpoint.DropDownStyle==ComboBoxStyle.DropDownList && !endpoint.Items.Contains(old.Endpoint))
                    endpoint.Items.Add(old.Endpoint);
                endpoint.Text=old.Endpoint;
            }
            if(old.SpecialSerial)format.SelectedItem=old.LineFormat;
            if(old.Baud>0)
            {
                string savedRate=old.Baud.ToString(CultureInfo.InvariantCulture);
                if(!baud.Items.Contains(savedRate))baud.Items.Add(savedRate);
                baud.SelectedItem=savedRate;
            }
            clock.SelectedIndex=old.GatewayClock?1:0;
            if(old.Framing is {} f)
            {
                split.SelectedItem=f.Mode;idle.Text=f.IdleMs.ToString();
                if(f.Mode=="Byte delimiter")delimiter.Text=f.Size.ToString("X2");
                else length.Text=f.Size.ToString();
            }
            if(old.Can is {} bus)
            {
                bitrate.SelectedItem=bus.Bus.Kbps.ToString();width.SelectedIndex=bus.Bus.Extended?1:0;
                fd.SelectedIndex=bus.Bus.DataKbps switch {2000=>1,5000=>2,_=>0};address.Text=bus.Address?.ToString("X")??"";
            }
            if(old.Register is {} m)
            {
                framing.SelectedIndex=m.RtuOverTcp?1:0;
                if(old.Direct485 || m.RtuOverTcp)operation.SelectedIndex=m.MonitorOnly?0:1;
                if(m.Map==null)
                {
                    unit.Text=m.Unit.ToString();register.Text=m.Address.ToString();
                    metric.SelectedIndex=Array.IndexOf(ModbusMeter.Units.Keys.ToArray(),m.Metric);
                    signed.SelectedIndex=m.Signed?1:0;scale.Text=m.Scale.ToString();
                }
                ModbusFields();
            }
            if(old.Port>0)port.Text=old.Port.ToString();
        }
        InputOptions? result=null;
        if(recordChoice!=null)
        {
            var capture=new CheckBox{Name="marineRecordAtStart",AutoSize=true,Text="Record from start",Checked=recording,
                Margin=new(e.P(8),e.P(5),0,0)};
            capture.CheckedChanged+=(_,_)=>{
                e.recording=capture.Checked;
                var info=e.explanation;
                e.Explain(info.Text,info.Action,info.Sensitive);
            };
            e.ok.Parent!.Controls.Add(capture);
        }
        if(!e.Edit(owner,()=>
        {
            int idx=Index();
            string key=Decoder();
            if(string.IsNullOrWhiteSpace(name.Text)||name.Text.Trim().Length>64||name.Text.Any(c=>c=='|'||char.IsControl(c)))
                Invalid(name,"Enter an input name of up to 64 characters without the | symbol.");
            if(string.IsNullOrWhiteSpace(endpoint.Text))
                Invalid(endpoint,"Choose or enter a value for "+endpoint.AccessibleName+".");
            if(port.Visible)Range(port,1,65535);
            if(baud.Visible)Range(baud,300,3000000);
            uint? cell=null;
            if(CanProfiles.Find(key).RequiresAddress)
            {
                if(!uint.TryParse(address.Text,NumberStyles.HexNumber,CultureInfo.InvariantCulture,out uint id) || id>0x7ff)
                    Invalid(address,"Enter the configured 11-bit cell ID in hexadecimal.");
                cell=id;
            }
            CanSettings? can=idx>=5 && IsCan(idx)?new(new(int.Parse(bitrate.Text),width.SelectedIndex==1),key,cell):null;
            if(can!=null && fd.Visible && fd.SelectedIndex>0)
                can=can with {Bus=can.Bus with {DataKbps=fd.SelectedIndex==1?2000:5000}};
            MeterRegister? meter=idx==3?(map==null?new MeterRegister((byte)Range(unit,1,Rtu()?247:255),(ushort)Range(register,0,65535),
                ModbusMeter.Units.Keys.ElementAt(metric.SelectedIndex),Number(scale),signed.SelectedIndex==1):ModbusMapEditor.Meter(map)) with
                {RtuOverTcp=!Direct() && framing.SelectedIndex==1,SerialRtu=Direct(),MonitorOnly=Rtu() && operation.SelectedIndex==0}:null;
            string target=endpoint.Text.Trim();
            bool gateway=WaveNetwork.IsGateway(transport.Text);
            if(gateway)target=WaveNetwork.Parse(WaveNetwork.Label(gatewayMode.SelectedIndex==1,transport.Text==WaveNetwork.FdDriver,target,port.Text.Trim())).ToString();
            string link=Server() || Yacht()?(idx!=3 && gatewayMode.SelectedIndex==1?"UDP":"TCP"):transport.Text;
            SerialFraming? raw=null;
            if(key==SerialProfiles.Raw)
            {
                int size=split.Text=="Fixed length"?Range(length,1,4096):32;
                if(split.Text=="Byte delimiter")
                {
                    if(!byte.TryParse(delimiter.Text,NumberStyles.HexNumber,CultureInfo.InvariantCulture,out byte value))
                        Invalid(delimiter,"Enter one hex byte, for example 0A.");
                    size=value;
                }
                raw=new(split.Text,size,split.Text=="Idle"?Range(idle,5,5000):40);
            }
            result=new(name.Text.Trim(),key,link,target,port.Visible && !gateway?Integer(port):0,baud.Visible?int.Parse(baud.Text):0,can,meter)
                {SerialServer=Server()?transport.Text:null,LineFormat=format.Visible?format.Text:null,
                    YachtModel=Yacht()?transport.Text:null,GatewayClock=!outputSetup&&key=="ydraw" && clock.SelectedIndex==1,Framing=raw};
            result.Validate();check?.Invoke(result);
        })) return null;
        recordChoice?.Invoke(e.recording);
        return result;
    }
}
