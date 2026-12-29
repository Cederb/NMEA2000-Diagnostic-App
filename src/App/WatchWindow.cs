using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

// The host owns the lifetime of the receivers. Closing or reopening the view
// never stops a recording, starts a connection or changes automatic settings.
internal sealed partial class WatchWindow:Form
{
    internal sealed record Actions(Func<WatchSnapshot?> Snapshot,Func<WatchProfile?> Profile,Func<string> Status,
        Func<WatchProfile,Task> Start,Func<Task> Stop,Action<WatchProfile> Enable,Action Disable,Action Tray);
    readonly Actions host;
    readonly InputOptions[] workspace;
    readonly ViewStyle style=ViewStyle.For(false);
    readonly System.Windows.Forms.Timer pulse=new(){Interval=1000};
    readonly TabControl pages=new(){Name="watchPages",Dock=DockStyle.Fill};
    readonly TabPage setup=new("Inputs and storage"){Name="watchSetup"};
    readonly TabPage live=new("Recording status"){Name="watchDashboard"};
    readonly TextBox name=ViewUi.Entry("watchName","Profile name",250),folder=ViewUi.Entry("watchFolder","Existing local folder",450);
    readonly CheckedListBox inputs=new(){Name="watchInputs",IntegralHeight=false,CheckOnClick=true,HorizontalScrollbar=true,
        Dock=DockStyle.Fill,BorderStyle=BorderStyle.FixedSingle,AccessibleName="Select passive inputs"};
    readonly NumericUpDown minutes=Number("watchMinutes",1,1440,30),size=Number("watchMiB",1,240,64),
        budget=Number("watchBudget",8,1048576,1024),count=Number("watchKeep",1,4096,10),limit=Number("watchRetries",1,1000,3),
        delay=Number("watchDelay",1,3600,15),quiet=Number("watchQuiet",1,86400,60);
    readonly CheckBox prune=Choice("watchPrune","Keep latest"),retry=Choice("watchRetry","Reconnect up to"),
        awake=Choice("watchAwake","Keep the computer awake while recording"),
        signIn=Choice("watchSignIn","Start recording at Windows sign-in"),
        resume=Choice("watchResume","Resume interrupted recording on next app launch");
    readonly Label heading=Line("watchHeading"),automation=Line("watchAutomatic"),notice=Line("watchNotice"),
        estimate=Line("watchEstimate"),saved=Line("watchSaved"),info=Line("watchInfo"),target=Line("watchTarget");
    readonly Button start,stop,apply,disable,repair,hide;
    readonly DataGridView table=new(){Name="watchReceivers",Dock=DockStyle.Fill,BorderStyle=BorderStyle.None,ReadOnly=true,
        RowHeadersVisible=false,AllowUserToAddRows=false,AllowUserToDeleteRows=false,AllowUserToResizeRows=false,MultiSelect=false,
        SelectionMode=DataGridViewSelectionMode.FullRowSelect,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill};
    readonly TextBox intervals=new(){Name="watchIntervals",Multiline=true,ReadOnly=true,Dock=DockStyle.Fill,
        BorderStyle=BorderStyle.None,ScrollBars=ScrollBars.Vertical,AccessibleName="Recent interruption intervals"};
    readonly ToolTip tips=new();
    bool working,running;
    WatchSnapshot? snapshot;
    int P(int n)=>this.Px(n);
    static CheckBox Choice(string id,string label)=>new(){Name=id,Text=label,AutoSize=true,Margin=new(0,6,9,3)};
    static Label Line(string id)=>new(){Name=id,TextAlign=ContentAlignment.MiddleLeft,AutoEllipsis=true,UseMnemonic=false,Dock=DockStyle.Fill};
    static NumericUpDown Number(string id,int min,int max,int value)=>new(){Name=id,AccessibleName=id,Minimum=min,Maximum=max,
        Value=value,ThousandsSeparator=true,Margin=new(0,3,7,3)};
    Button ButtonFor(string id,string text,Action action,bool selected=false)
    {
        var b=ViewUi.Button("watch"+id,text,action);style.StyleButton(b,selected);return b;
    }
    static string Describe(InputOptions input)
    {
        string endpoint=input.SocketAddress() is {} socket?$"{socket.Host}:{socket.Port}":input.Endpoint;
        return $"{input.Network}    ·    {input.Protocol}    ·    {input.Transport}    ·    {endpoint}"+
            (input.Baud>0?$"    ·    {input.Baud} baud":"");
    }
    sealed record Row(InputOptions Options)
    {
        public override string ToString()=>Describe(Options);
    }

    internal WatchWindow(WatchHost host,InputOptions[] inputs):this(new Actions(
        ()=>host.Current?.Snapshot(),()=>host.Profile,()=>host.Status,host.StartWatchAsync,host.StopWatchAsync,
        host.ApplyWatchStartup,host.DisableStartup,host.HideToTray),inputs){}
    internal WatchWindow(Actions actions,InputOptions[] options)
    {
        host=actions;workspace=options;
        Name="watchWindow";Text="Unattended monitoring   ·   Marine diagnostics";
        StartPosition=FormStartPosition.CenterParent;AutoScaleMode=AutoScaleMode.Dpi;Font=new Font("Segoe UI",9.75f);
        BackColor=style.Background;ForeColor=style.Ink;
        var bounds=Screen.FromControl(this).WorkingArea;
        ClientSize=new(Math.Min(P(1000),bounds.Width-45),Math.Min(P(740),bounds.Height-94));
        MinimumSize=new(Math.Min(P(775),bounds.Width-40),Math.Min(P(530),bounds.Height-56));
        var body=new TableLayoutPanel{Dock=DockStyle.Fill,RowCount=5,ColumnCount=1,Padding=new(P(15),P(10),P(15),P(10))};
        body.ColumnStyles.Add(new(SizeType.Percent,100));
        foreach(int n in new[]{37,34,-1,50,0})
            body.RowStyles.Add(n<0?new(SizeType.Percent,100):n==0?new(SizeType.AutoSize):new(SizeType.Absolute,P(n)));
        heading.Font=new Font(Font.FontFamily,13,FontStyle.Bold);automation.ForeColor=style.Muted;
        body.Controls.Add(heading,0,0);body.Controls.Add(automation,0,1);
        pages.TabPages.AddRange([setup,live]);setup.BackColor=live.BackColor=style.Background;
        body.Controls.Add(pages,0,2);body.Controls.Add(notice,0,3);Controls.Add(body);
        var bottom=ViewUi.Tools("watchActions");
        start=ButtonFor("Start","Start recording",()=>_ = Run(true),true);
        stop=ButtonFor("Stop","Stop recording",()=>_ = Run(false));stop.ForeColor=style.Error;
        disable=ButtonFor("Disable","Disable automatic start",Disable);
        hide=ButtonFor("Tray","Hide to tray",()=>Guard(host.Tray));
        repair=ButtonFor("Recover","Recover session…",Recover);
        var close=ButtonFor("Close","Close window",Close);CancelButton=close;
        bottom.Controls.AddRange([start,stop,hide,repair,disable,close]);body.Controls.Add(bottom,0,4);
        apply=ButtonFor("Enable","Apply automatic start…",()=>Guard(Enable));
        ConfigureSetup();ConfigureDashboard();
        if(host.Profile() is {} prior)ShowProfile(prior);
        else{name.Text="Overnight watch";UseWorkspace();}
        pulse.Tick+=(_,_)=>RefreshDashboard();
        Shown+=(_,_)=>{RefreshDashboard();pulse.Start();};
        VisibleChanged+=(_,_)=>{if(Visible)RefreshDashboard();};
        FormClosing+=(_,e)=>{if(working&&e.CloseReason==CloseReason.UserClosing){e.Cancel=true;Notice("Wait for the current operation to finish.");}};
        RefreshDashboard();
    }
    void ConfigureSetup()
    {
        var scroll=new Panel{AutoScroll=true,Dock=DockStyle.Fill};
        var rows=new TableLayoutPanel{AutoSize=true,ColumnCount=2,Dock=DockStyle.Top,Padding=new(P(12))};
        rows.ColumnStyles.Add(new(SizeType.Absolute,P(145)));rows.ColumnStyles.Add(new(SizeType.Percent,100));
        scroll.Controls.Add(rows);setup.Controls.Add(scroll);
        void RowOf(string caption,params Control[] choices)
        {
            int row=rows.RowCount++;
            rows.RowStyles.Add(new(SizeType.AutoSize));
            var label=ViewUi.Caption(caption);label.ForeColor=style.Muted;
            var bar=ViewUi.Tools("watchSettings"+row);bar.Padding=new(0,0,0,P(5));
            foreach(var item in choices)
            {
                if(item is NumericUpDown){item.Width=P(item==budget?100:75);item.AccessibleName=caption+" · "+item.Name[5..];}
                if(item is TextBox or NumericUpDown){item.BackColor=style.Surface;item.ForeColor=style.Ink;}
                bar.Controls.Add(item);
            }
            rows.Controls.Add(label,0,row);rows.Controls.Add(bar,1,row);
        }
        name.Width=P(237);name.MaxLength=80;
        RowOf("Profile",name,ButtonFor("Open","Open…",()=>Guard(OpenProfile)),ButtonFor("Save","Save as…",()=>Guard(SaveProfile)));
        int channel=rows.RowCount++;
        rows.RowStyles.Add(new(SizeType.Absolute,P(93)));
        rows.Controls.Add(ViewUi.Caption("Passive inputs"),0,channel);
        rows.Controls.Add(inputs,1,channel);
        RowOf("",ButtonFor("Add","+ Add input…",()=>Guard(()=>Edit(false))),ButtonFor("Edit","Edit…",()=>Guard(()=>Edit(true))),
            ButtonFor("Remove","Remove",()=>{if(inputs.SelectedIndex>=0)inputs.Items.RemoveAt(inputs.SelectedIndex);}),
            ButtonFor("Workspace","Use workspace inputs",UseWorkspace));
        inputs.ItemCheck+=(_,_)=>{if(IsHandleCreated)BeginInvoke(new Action(()=>{if(!IsDisposed)RefreshDashboard();}));};
        folder.Width=P(405);
        RowOf("Recordings",folder,ButtonFor("Browse","Choose folder…",Browse));
        RowOf("New file after",minutes,ViewUi.Caption("minutes or"),size,ViewUi.Caption("MiB, whichever comes first"));
        RowOf("Session budget",budget,ViewUi.Caption("MiB maximum on this disk"));
        RowOf("Retention",prune,count,ViewUi.Caption("files and delete older files from this session only"));
        RowOf("Receiver failure",retry,limit,ViewUi.Caption("times with"),delay,ViewUi.Caption("s between attempts"));
        RowOf("No messages",quiet,ViewUi.Caption("s before flagging a quiet input"));
        RowOf("Sleep",awake);
        RowOf("Automatic start",signIn,resume);
        RowOf("",apply,ViewUi.Caption("Profile files exclude automatic start and sleep choices."));
        void UpdateChoices()
        {
            count.Enabled=prune.Checked;delay.Enabled=limit.Enabled=retry.Checked;
            apply.Enabled=signIn.Checked||resume.Checked;
        }
        foreach(var c in new[]{prune,retry,signIn,resume})c.CheckedChanged+=(_,_)=>UpdateChoices();
        tips.SetToolTip(awake,"Request system wakefulness only while recording. A locked screen can remain off.");
        tips.SetToolTip(resume,"Restarts an interrupted recording when you next open the app. A normal stop clears interruption status.");
        tips.SetToolTip(apply,"Store automatic monitoring settings without starting a recording now.");
        tips.SetToolTip(disable,"Disable automatic sign-in and interrupted-session startup without stopping an active receiver.");
        tips.SetToolTip(prune,"Only recording files in this new monitoring session are eligible for deletion.");
        UpdateChoices();
    }
    void ConfigureDashboard()
    {
        var body=new TableLayoutPanel{ColumnCount=1,RowCount=7,Dock=DockStyle.Fill,Padding=new(P(13))};
        body.ColumnStyles.Add(new(SizeType.Percent,100));
        foreach(int n in new[]{39,34,32,31,-66,32,-34})body.RowStyles.Add(n<0?new(SizeType.Percent,-n):new(SizeType.Absolute,P(n)));
        live.Controls.Add(body);
        saved.ForeColor=style.Accent;saved.Font=new Font(Font.FontFamily,11,FontStyle.Bold);
        estimate.ForeColor=target.ForeColor=style.Muted;target.AutoEllipsis=true;
        body.Controls.Add(saved,0,0);body.Controls.Add(info,0,1);body.Controls.Add(estimate,0,2);body.Controls.Add(target,0,3);
        table.BackgroundColor=style.Surface;table.GridColor=style.Line;table.DefaultCellStyle.BackColor=style.Surface;
        table.DefaultCellStyle.ForeColor=style.Ink;table.RowTemplate.Height=P(27);
        foreach(var pair in new[]{("Input",130),("Protocol",100),("State",130),("Packets",85),("Gaps",60),("Lost",60),("Retries",65),("Last UTC",106),("Retry UTC",106)})
        {
            int c=table.Columns.Add(pair.Item1,pair.Item1);table.Columns[c].FillWeight=pair.Item2;
            table.Columns[c].SortMode=DataGridViewColumnSortMode.NotSortable;
        }
        body.Controls.Add(table,0,4);
        var label=Line("watchLogTitle");label.Text="Recent interruptions · UTC";label.Font=new Font(Font,FontStyle.Bold);
        body.Controls.Add(label,0,5);
        intervals.BackColor=style.Surface;intervals.ForeColor=style.Ink;
        body.Controls.Add(intervals,0,6);
        saved.Text="No unattended recording in this session.";
        info.Text="Select passive inputs and a local recording folder under Inputs and storage.";
    }
    static bool Eligible(InputOptions input)
    {
        try{input.Validate();return !input.NeedsPolling&&LongWatch.Supports(input);}
        catch(Exception){return false;}
    }
    void UseWorkspace()
    {
        inputs.Items.Clear();
        int excluded=0;
        foreach(var input in workspace)
        {
            if(Eligible(input))inputs.Items.Add(new Row(input),true);
            else excluded++;
        }
        Notice((excluded>0?$"{excluded} unsupported or polling inputs excluded. ":"")+
            "Use stopped passive channels. Recordings contain private bus data. Camera, microphone and active output remain separate.");
    }
    void Edit(bool existing)
    {
        int selected=existing?inputs.SelectedIndex:-1;
        if(existing&&selected<0)throw new ArgumentException("Select an input to edit.");
        var previous=selected<0?null:((Row)inputs.Items[selected]).Options;
        void Verify(InputOptions input)
        {
            if(!Eligible(input))throw new ArgumentException("Choose a supported passive input without polling or output.");
            VesselSetup.ValidateSet(inputs.Items.Cast<Row>().Where((_,i)=>i!=selected).Select(c=>c.Options).Append(input));
        }
        var input=MarineEditor.Input(this,style,inputs.Items.Count+1,previous,stage:true,check:Verify);
        if(input==null)return;
        Verify(input);
        if(existing){inputs.Items[selected]=new Row(input);inputs.SetItemChecked(selected,true);}
        else inputs.Items.Add(new Row(input),true);
        Notice("Input staged for unattended monitoring. The workspace setup remains unchanged.");
    }
    static int Read(NumericUpDown n)=>(int)n.Value;
    internal WatchProfile Selection()
    {
        var result=new WatchProfile(name.Text.Trim(),inputs.CheckedItems.Cast<Row>().Select(row=>row.Options).ToArray(),
            folder.Text.Trim(),Read(minutes),Read(size),Read(budget),prune.Checked?Read(count):0,retry.Checked?Read(limit):0,
            Read(delay),Read(quiet),awake.Checked,signIn.Checked,resume.Checked);
        result.Validate();return result;
    }
    internal void ShowProfile(WatchProfile profile)
    {
        name.Text=profile.Name;folder.Text=profile.Folder;
        inputs.Items.Clear();foreach(var input in profile.Inputs)inputs.Items.Add(new Row(input),true);
        minutes.Value=profile.SegmentMinutes;size.Value=profile.SegmentMiB;budget.Value=profile.BudgetMiB;
        count.Value=profile.KeepSegments>0?profile.KeepSegments:10;prune.Checked=profile.KeepSegments>0;
        limit.Value=profile.RetryLimit>0?profile.RetryLimit:3;retry.Checked=profile.RetryLimit>0;
        delay.Value=profile.RetrySeconds;quiet.Value=profile.QuietSeconds;
        awake.Checked=profile.PreventSleep;signIn.Checked=profile.StartAtSignIn;resume.Checked=profile.Resume;
        pages.SelectedTab=setup;
    }
    void Browse()
    {
        using var picker=new FolderBrowserDialog{Description="Choose a private local folder for unattended recordings",UseDescriptionForTitle=true};
        if(picker.ShowDialog(this)==DialogResult.OK)folder.Text=picker.SelectedPath;
    }
    void OpenProfile()
    {
        using var file=new OpenFileDialog{Title="Open a passive recording profile",Filter="Watch profiles|*.watch.json|JSON|*.json"};
        if(file.ShowDialog(this)!=DialogResult.OK)return;
        ShowProfile(WatchProfile.Load(file.FileName));
        Notice("Review input destinations, rotation and retention. Opening a profile leaves Windows and automatic settings unchanged.");
    }
    void SaveProfile()
    {
        var profile=Selection();
        using var file=new SaveFileDialog{Title="Save a private profile containing input and folder settings",FileName="Monitoring.watch.json",Filter="Watch profiles|*.watch.json",OverwritePrompt=false};
        if(file.ShowDialog(this)!=DialogResult.OK)return;
        profile.Save(file.FileName);
        Notice("Saved profile. Automatic start and sleep choices are private to this computer.");
    }
    bool Confirm(WatchProfile profile,bool startNow)
    {
        var lines=new List<string>{
            startNow?"Start a passive recording now?":"Apply automatic recording settings?",
            profile.Name+"   ·   "+profile.Inputs.Length+" inputs",
            string.Join(Environment.NewLine,profile.Inputs.Select(Describe)),profile.Folder,
            $"Up to {profile.BudgetMiB:N0} MiB in this session."};
        if(profile.KeepSegments>0)lines.Add($"Keep {profile.KeepSegments} files and delete older recording files from this session.");
        if((profile.KeepSegments+1L)*profile.SegmentMiB+1>=profile.BudgetMiB)
            lines.Add("The budget may be reached before the next rotation. Increase the budget for longer runs.");
        if(profile.RetryLimit>0)lines.Add($"After receiver failure, attempt reconnection up to {profile.RetryLimit} times.");
        if(profile.PreventSleep)lines.Add("Keep the computer awake while recording.");
        if(profile.StartAtSignIn)lines.Add("Launch and record automatically at Windows sign-in.");
        if(profile.Resume)lines.Add("Resume an interrupted recording when this app next opens.");
        if(!profile.StartAtSignIn&&!profile.Resume&&host.Profile() is {StartAtSignIn:true} or {Resume:true})
            lines.Add("The previous automatic start settings will be disabled.");
        lines.Add("Recorded traffic is private. Closing this window leaves monitoring active.");
        return MessageBox.Show(this,string.Join("\r\n",lines),"Confirm unattended recording",MessageBoxButtons.OKCancel,
            MessageBoxIcon.Information,MessageBoxDefaultButton.Button2)==DialogResult.OK;
    }
    void Enable()
    {
        var profile=Selection();
        if(!Confirm(profile,false))return;
        host.Enable(profile);Notice("Automatic recording settings applied. No input was opened.");RefreshDashboard();
    }
    void Disable()=>Guard(()=>{
        host.Disable();signIn.Checked=resume.Checked=false;
        Notice(running?"Automatic start disabled. Current receivers continue until you stop recording.":
            "Automatic start disabled. Confirm your inputs and local recording folder before starting.");RefreshDashboard();
    });
    async void Recover()
    {
        if(working||running)return;
        using var file=new FolderBrowserDialog{Description="Select an interrupted monitoring session folder",UseDescriptionForTitle=true};
        if(file.ShowDialog(this)!=DialogResult.OK)return;
        string path=file.SelectedPath;
        working=true;RefreshDashboard();Notice("Inspecting the selected session…");
        try{var note=await Task.Run(()=>LongWatch.Recover(path));Notice(note);}
        catch(Exception e){Notice(e.GetBaseException().Message,true);}
        finally{working=false;if(!IsDisposed)RefreshDashboard();}
    }
    async Task Run(bool begin)
    {
        if(working)return;
        try
        {
            WatchProfile? profile=null;
            if(begin)
            {
                profile=Selection();
                if(!Confirm(profile,true))return;
            }
            working=true;RefreshDashboard();
            Notice(begin?"Starting passive inputs…":"Closing receivers and saving the last segment…");
            if(begin)await host.Start(profile!);
            else await host.Stop();
            Notice(begin?"Monitoring continues in the tray when you close this window. Use Stop recording to finish.":
                "Recording stopped. Check the recording folder and session summary.");
        }
        catch(Exception e){Notice(e.GetBaseException().Message,true);}
        finally{working=false;if(!IsDisposed)RefreshDashboard();}
    }
    void Guard(Action action)
    {
        try{action();}catch(Exception e){Notice(e.GetBaseException().Message,true);}
    }
    void Notice(string text,bool error=false)
    {
        if(IsDisposed)return;
        notice.Text=text;notice.ForeColor=error?style.Error:style.Muted;tips.SetToolTip(notice,text);
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing){pulse.Dispose();tips.Dispose();}
        base.Dispose(disposing);
    }
}
