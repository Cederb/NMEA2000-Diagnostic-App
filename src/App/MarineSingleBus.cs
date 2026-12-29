using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    readonly TableLayoutPanel singleBus=new(){Name="fleetSingleBus",Dock=DockStyle.Fill,ColumnCount=3,RowCount=4,
        Margin=Padding.Empty,TabIndex=0};
    readonly ComboBox singleProtocol=SingleChoice("Protocol"),singleLink=SingleChoice("Interface"),singlePort=SingleChoice("Channel");
    readonly Label singleHint=new(){Name="fleetBusHint",Dock=DockStyle.Fill,AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft,UseMnemonic=false};
    readonly Label portLabel=ViewUi.Caption("Port / channel");
    readonly FlowLayoutPanel singleActions=ViewUi.Tools("fleetBusActions");
    static ComboBox SingleChoice(string field)=>new(){Name="fleetBus"+field,AccessibleName=field,
        DropDownStyle=ComboBoxStyle.DropDownList,IntegralHeight=true,MaxDropDownItems=15,Anchor=AnchorStyles.Left|AnchorStyles.Right};
    sealed record BusOption(string Key,string Label)
    {
        public override string ToString()=>Label;
    }
    string BusKey=>((BusOption)singleProtocol.SelectedItem!).Key;
    string BusLink=>((BusOption)singleLink.SelectedItem!).Key;
    static bool IsLocal(string link)=>link is "Serial" or InputOptions.Usb485 or InputOptions.Usb422 ||
        CanAdapters.Drivers.Contains(link)&&!WaveNetwork.IsGateway(link);
    bool NeedsSettings=>RememberedChoice()==null && BusLink!=""&&
        (!IsLocal(BusLink)||BusKey=="modbus"||CanProfiles.Find(BusKey).RequiresAddress);
    string busScanIssue="";
    bool listingPorts;
    static string LinkLabel(string link)=>link switch
    {
        ""=>"Choose an interface…",
        "UCAN"=>"UCAN · candleLight / gs_usb",
        _ when CanAdapters.Drivers.Contains(link)=>CanAdapters.Features(link).Driver,
        _ when InputOptions.YachtModels.Contains(link)=>link,
        _=>link
    };
    bool sortingLinks;
    internal static (string Key,string Label)[] AvailableFirst(string[] links,Func<string,string[]> channels)
    {
        // Only driver-specific enumeration can provide model evidence. COM
        // endpoints are never attributed to a CAN model by guessing firmware.
        var ranked=links.Select(link=>{
            bool detected=false;
            if(link is "UCAN" or "Kvaser" or "PCAN")
            {
                try{detected=channels(link).Length>0;}
                catch(Exception){/* Driver-specific help is shown when selected. */}
            }
            return (Key:link,Label:LinkLabel(link)+(detected?" · Detected":""),Order:link==""?0:detected?1:2);
        });
        return ranked.OrderBy(item=>item.Order).Select(item=>(item.Key,item.Label)).ToArray();
    }
    void SortInterfaces()
    {
        if(singleLink.SelectedIndex<0)return;
        string selected=BusLink;
        var current=singleLink.Items.Cast<BusOption>().ToArray();
        if(!current.Any(o=>o.Key=="UCAN"))return;
        var links=AvailableFirst(current.Select(o=>o.Key).ToArray(),CanAdapters.Channels);
        if(links.SequenceEqual(current.Select(c=>(c.Key,c.Label))))return;
        sortingLinks=true;
        singleLink.BeginUpdate();
        try
        {
            singleLink.Items.Clear();
            foreach(var (key,label) in links)singleLink.Items.Add(new BusOption(key,label));
            singleLink.SelectedIndex=Array.FindIndex(links,i=>i.Key==selected);
        }
        finally{singleLink.EndUpdate();sortingLinks=false;}
    }
    void BuildSingleBus()
    {
        singleBus.Padding=new(P(16),P(8),P(16),P(8));
        singleBus.ColumnStyles.Add(new(SizeType.Percent,37));
        singleBus.ColumnStyles.Add(new(SizeType.Percent,27));
        singleBus.ColumnStyles.Add(new(SizeType.Percent,36));
        foreach(int n in new[]{24,34,41,49})singleBus.RowStyles.Add(new(SizeType.Absolute,P(n)));
        singleBus.Controls.Add(ViewUi.Caption("Adapter / interface"),0,0);
        singleBus.Controls.Add(portLabel,1,0);
        singleBus.Controls.Add(ViewUi.Caption("Protocol"),2,0);
        int column=0;
        foreach(var choice in new[]{singleLink,singlePort,singleProtocol})
        {
            choice.DropDownWidth=P(365);choice.TabIndex=column;
            choice.Margin=new(0,0,column==2?0:P(14),0);
            singleBus.Controls.Add(choice,column++,1);
        }
        singleHint.Margin=Padding.Empty;
        singleBus.Controls.Add(singleHint,0,2);singleBus.SetColumnSpan(singleHint,3);
        singleActions.Padding=new(0,P(3),0,0);
        singleActions.TabIndex=3;
        singleActions.Controls.AddRange([
            ViewUi.Button("fleetInspect","Connect & monitor",()=>OpenSingle(false)),
            ViewUi.Button("fleetCapture","Connect & record…",()=>OpenSingle(true)),
            ViewUi.Button("fleetBusSettings","Connection settings…",()=>OpenSingle(false,true))]);
        foreach(Button button in singleActions.Controls)
        {
            button.UseMnemonic=false;
            button.MinimumSize=new(P(button.Name=="fleetBusSettings"?0:165),P(36));
            button.Margin=new(0,0,P(8),0);
        }
        tips.SetToolTip(singleActions.Controls[0],"Open the selected input. Raw formats open Traffic. Other profiles open Signals.");
        tips.SetToolTip(singleActions.Controls[1],"Choose a new .marine file before starting the receiver.  ·  Ctrl+R");
        tips.SetToolTip(singleActions.Controls[2],"Change the input name, bitrate, serial format or network settings.");
        tips.SetToolTip(singleLink,"Choose a supported interface. Use Connections for setup by hardware or search by device name.");
        tips.SetToolTip(singleProtocol,"Not sure of the format? Choose Raw CAN or Raw serial at a known rate to inspect traffic first.");
        singleBus.Controls.Add(singleActions,0,3);singleBus.SetColumnSpan(singleActions,3);
        StyleSingleBus();

        foreach(var c in inputChoices.DistinctBy(c=>c.Protocol))
            singleProtocol.Items.Add(new BusOption(c.Protocol,c.Protocol switch {
                "ydraw"=>"Yacht Devices RAW","modbus"=>"Modbus RTU / TCP",_=>c.Title}));
        singleProtocol.SelectedIndexChanged+=(_,_)=>{
            if(singleProtocol.SelectedIndex<0)return;
            string? lastLink=(singleLink.SelectedItem as BusOption)?.Key;
            string? previous=singlePort.SelectedIndex>0?singlePort.Text:null;
            string[] links=MarineEditor.Interfaces(BusKey);
            string? preferred=inputChoices.First(c=>c.Protocol==BusKey).Link;
            if(lastLink!=null && links.Contains(lastLink))preferred=lastLink;
            if(preferred==null)links=["",..links];
            singleLink.Items.Clear();
            foreach(string link in links)singleLink.Items.Add(new BusOption(link,LinkLabel(link)));
            singleLink.SelectedIndex=Math.Max(0,Array.IndexOf(links,preferred));
            if(!restoringQuick && lastLink==BusLink && previous!=null && singlePort.Items.Contains(previous))
                singlePort.SelectedItem=previous;
        };
        singleLink.DropDown+=(_,_)=>SortInterfaces();
        singleLink.SelectedIndexChanged+=(_,_)=>{
            if(sortingLinks||singleLink.SelectedIndex<0)return;
            if(!restoringQuick)displayedInput=null;
            automaticChannel=false;
            ListBusPorts(false);
        };
        singlePort.DropDown+=(_,_)=>ListBusPorts(true);
        singlePort.SelectedIndexChanged+=(_,_)=>{if(!listingPorts)UpdateBusHint();};
        singlePort.SelectionChangeCommitted+=(_,_)=>automaticChannel=false;
        singleProtocol.SelectedIndex=0;
    }

    void StyleSingleBus()
    {
        singleBus.BackColor=style.Surface;
        singleBus.ForeColor=style.Ink;
        singleHint.ForeColor=style.Muted;
        foreach(var c in new[]{singleProtocol,singleLink,singlePort}){c.BackColor=style.Surface;c.ForeColor=style.Ink;}
        foreach(Button button in singleActions.Controls)style.StyleButton(button,button.Name=="fleetInspect");
        if(!SystemInformation.HighContrast && singleActions.Controls[0] is Button inspect)
        {
            inspect.BackColor=style.Accent;inspect.ForeColor=style.Surface;
            inspect.FlatAppearance.MouseOverBackColor=night?Color.FromArgb(147,232,224):Color.FromArgb(7,103,109);
            inspect.FlatAppearance.MouseDownBackColor=style.Accent;
            var recordButton=(Button)singleActions.Controls[1];
            recordButton.ForeColor=recordButton.FlatAppearance.BorderColor=style.Accent;
            ((Button)singleActions.Controls[2]).FlatAppearance.BorderSize=0;
        }
    }

    void ListBusPorts(bool refresh)
    {
        string selected=refresh&&singlePort.SelectedIndex>0?singlePort.Text:"";
        string link=BusLink;
        bool can=CanAdapters.Drivers.Contains(link),local=IsLocal(link),serial=!can||CanAdapters.Serial(link);
        listingPorts=true;
        busScanIssue="";
        try
        {
            singlePort.Items.Clear();singlePort.Enabled=local;
            portLabel.Text=singlePort.AccessibleName=link==""?"Port / channel":!local?"Network endpoint":serial?"COM port":"Adapter channel";
            if(local)
            {
                singlePort.SelectedIndex=singlePort.Items.Add(serial?"Choose a COM port…":"Choose a channel…");
                var ports=can?CanAdapters.Channels(link):WaveshareSource.GetPortNames();
                singlePort.Items.AddRange(ports);
                singlePort.SelectedIndex=Math.Max(0,singlePort.Items.IndexOf(selected));
            }
            else singlePort.SelectedIndex=singlePort.Items.Add(link==""?"Choose interface first":
                RememberedChoice() is {} input?new LiveConnection(input).Channel:"Set on next step");
        }
        catch(Exception ex){busScanIssue=ex.GetBaseException().Message;}
        finally{listingPorts=false;}
        UpdateBusHint();
    }

    internal static string BusRate(InputOptions options)
    {
        string speed=options.Baud==2000000?"2 Mbaud":options.Baud.ToString("N0")+" baud";
        string serial=options.Baud>0?"USB serial "+speed+" · ":"";
        if(options.IsAdapter)
        {
            var rate=$"{options.Can?.Bus.Kbps??250} kbit/s"+(options.Can?.Bus.DataKbps is int d?$" · FD {d/1000} Mbit/s":"");
            return WaveNetwork.IsGateway(options.Transport)?"Gateway controls CAN · Configured "+rate:
                serial+"CAN "+rate+" · Listen-only requested · Unverified";
        }
        return options.LocalSerial?speed+" · "+(options.LineFormat??"8N1")+" · Receive only":
            options.Protocol=="ydraw"?"Yacht Devices RAW · Gateway controls CAN":options.Transport+" · Receive only";
    }

    void UpdateBusHint()
    {
        if(singleLink.SelectedIndex<0||singleProtocol.SelectedIndex<0)return;
        string link=BusLink,key=BusKey;
        bool can=CanAdapters.Drivers.Contains(link),local=IsLocal(link);
        var saved=RememberedChoice();
        bool settings=NeedsSettings;
        string hint;
        if(busScanIssue!="")hint=busScanIssue+" · Choose another interface or refresh the channel list.";
        else if(link=="")hint="Choose the interface and channel to monitor or record. Use Connections for setup by hardware.";
        else if(saved!=null)hint="Remembered · "+BusRate(saved);
        else if(local&&displayedInput!=null&&singlePort.SelectedIndex<=0)
            hint="Remembered settings · Select a port again. The previous channel is unavailable or its identity is uncertain.";
        else if(!local)hint=InputOptions.YachtModels.Contains(link)&&key!="nmea0183"?
            "Yacht Devices RAW · Enter the server address and port on the next step. The gateway controls CAN.":
            "Manual · Review the network address, port and format on the next step.";
        else if(settings)hint=key=="modbus"?"Review the unit and register map. Polling requires a separate confirmation.":
            "Review the configured address and bitrate on the next step.";
        else
        {
            int baud=MarineEditor.DefaultBaud(key,link);
            string speed=baud==2000000?"2 Mbaud":baud.ToString("N0")+" baud";
            string rate=can?(CanAdapters.Serial(link)?"USB serial "+speed+" · ":"")+"CAN "+
                (key=="nmea2000"?250:CanProfiles.Find(key).Defaults.Kbps)+" kbit/s · Listen-only requested · Unverified":
                speed+" · "+(SerialProfiles.Known(key)?SerialProfiles.Format(key):"8N1")+" · Receive only";
            string origin=singlePort.Items.Count==1?"No channels found · Open the list to rescan":
                CanAdapters.Manual(link)?singlePort.SelectedIndex>0?"Manual channel":"Select a manual channel":
                singlePort.SelectedIndex>0?"Detected port · Suggested rates":
                "Select a channel · Suggested rates";
            hint=origin+" · "+rate;
        }
        singleHint.Text=singleHint.AccessibleName=hint;
        string help=hint;
        if(can)help+="\r\n"+CanAdapters.Hint(link)+(local?" Verify listen-only operation on the adapter. Detecting a port does not verify its firmware.":"");
        if(key is "raw" or SerialProfiles.Raw)help+="\r\nTraffic shows candidate formats and evidence. No automatic probing.";
        tips.SetToolTip(singleHint,help);
        tips.SetToolTip(singlePort,singlePort.Text);
        singleActions.Controls[0].Text=singleActions.Controls[0].AccessibleName=settings?"Set up connection…":"Connect & monitor";
        singleActions.Controls[1].Text=singleActions.Controls[1].AccessibleName=settings?"Set up & record…":"Connect & record…";
        singleActions.Controls[2].Visible=!settings;
        singleActions.Controls[0].Enabled=singleActions.Controls[1].Enabled=link!="" && (settings || singlePort.SelectedIndex>0 || saved!=null);
        singleActions.Controls[0].AccessibleDescription=singleActions.Controls[1].AccessibleDescription=hint;
    }

    // Only the simple local, passive cases can skip the full settings dialog.
    internal static InputOptions LocalBus(string name,string key,string link,string port)
    {
        if(!IsLocal(link)||key=="modbus"||CanProfiles.Find(key).RequiresAddress||!MarineEditor.Interfaces(key).Contains(link))
            throw new ArgumentException("Review this input in Connection settings.");
        bool adapter=CanAdapters.Drivers.Contains(link);
        var profile=CanProfiles.Find(key);
        var bus=adapter&&key!="nmea2000"?new CanSettings(profile.Defaults,key):null;
        int baud=!adapter||CanAdapters.Serial(link)?MarineEditor.DefaultBaud(key,link):0;
        var options=new InputOptions(name,key,link,port,0,baud,bus)
        {
            LineFormat=adapter?null:SerialProfiles.Known(key)?SerialProfiles.Format(key):
                link is InputOptions.Usb485 or InputOptions.Usb422?"8N1":null,
            Framing=key==SerialProfiles.Raw?new SerialFraming():null
        };
        options.Validate();
        return options;
    }

    void OpenSingle(bool save,bool settings=false)
    {
        if(busy||closing)return;
        try
        {
            AllStopped();
            string? port=singlePort.Enabled&&singlePort.SelectedIndex>0?singlePort.SelectedItem as string:null;
            InputOptions? input;
            var remembered=RememberedChoice();
            if(BusLink==""&&!settings)
            {
                singleLink.Focus();singleLink.DroppedDown=true;
                Message("Choose a compatible interface first.");return;
            }
            if(settings||NeedsSettings)
            {
                input=MarineEditor.Input(this,style,connections.Count+1,previous:remembered,
                    initialProtocol:BusKey,initialLink:BusLink==""?null:BusLink,
                    initialEndpoint:port,recording:save,recordChoice:value=>save=value,
                    check:o=>VesselSetup.ValidateSet(connections.Select(c=>c.Options).Append(o)));
                if(input==null)return;
                if(input.NeedsPolling && !MarineEditor.ConfirmPolling(this,style,input))return;
            }
            else if(remembered!=null)input=remembered;
            else
            {
                if(port==null)
                {
                    singlePort.Focus();singlePort.DroppedDown=true;
                    Message("Select the channel for "+singleLink.Text+". No input has been opened.");return;
                }
                input=LocalBus("Input "+(connections.Count+1),BusKey,BusLink,port);
            }
            VesselSetup.ValidateSet(connections.Select(c=>c.Options).Append(input));
            string? file=save?RecordingPath():null;
            if(save&&file==null)return;
            CheckRememberedChannel(input);
            StartSingle(input,file,allowPolling:input.NeedsPolling);
        }
        catch(Exception ex){Message(ex.GetBaseException().Message,true);}
    }
    internal void StartSingle(InputOptions input,string? file=null,bool allowPolling=false)
    {
        AllStopped();
        var item=Stage(input);
        try {StartConnection(item,allowPolling,file);}
        catch {if(!item.Started)connections.Remove(item);throw;}
        InspectInput(item);
    }
    void InspectInput(LiveConnection item)
    {
        int destination=item.Options.Protocol is "raw" or SerialProfiles.Raw?7:1;
        ShowPage(destination,"",connections.Count==1?null:item.Options.Network);
        Poll();
    }
    bool CanRestart=>inLiveRun&&connections.Count==1&&connections[0] is {Started:true,Open:false}&&!connections[0].Options.NeedsPolling;
    void Restart(bool save)
    {
        if(!CanRestart||busy||closing)return;
        StartStopped(connections[0],save);
    }
    void StartStopped(LiveConnection item,bool save)
    {
        if(connections.Count!=1 || item.Open || item.Options.NeedsPolling || busy || closing || bench.Running)return;
        try
        {
            string? path=save?RecordingPath():null;
            if(save&&path==null)return;
            StartConnection(item,false,path);
            InspectInput(item);
        }
        catch(Exception ex){Message(ex.GetBaseException().Message,true);}
    }
}
