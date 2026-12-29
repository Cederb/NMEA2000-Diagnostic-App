using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class CanForm
{
    int baud;
    void ManageAdapters()
    {
        using var picker=new AdapterManager(style,port.Text,baud);
        if(picker.ShowDialog(this)!=DialogResult.OK)return;
        RefreshPorts(picker.Selection);
        baud=picker.SerialRate;
        note=port.Text==picker.Selection?CanAdapters.Hint(CanAdapters.Driver(port.Text)):"Refresh and select an available adapter.";
        UpdateControls();
    }
    readonly System.Windows.Forms.Timer timer=new() { Interval=200 };
    readonly CancellationTokenSource lifetime=new();
    readonly Stopwatch watch=new();
    CaptureSession? live;
    ReplayTimeline? timeline;
    Playback? cursor;
    AnalysisSnapshot data=AnalysisSnapshot.Empty;
    long anchor;
    string note="",demoPath="",enginePath="";
    bool setting,busy,playing,closing,ready;
    uint? activeAddress;
    CanProfile? replayProfile;
    bool Recording => live?.Latest.Recording.State is RecordingState.Recording or RecordingState.Stopping;

    void RefreshPorts(string previous)
    {
        try
        {
            var names=CanAdapters.Scan(out string status,selected:previous);
            help.SetToolTip(refresh,status);
            port.Items.Clear();
            port.Items.Add(names.Length==0?"No adapter":"Choose…");
            port.Items.AddRange(names);
            port.SelectedIndex=Math.Max(0,port.Items.IndexOf(previous));
        }
        catch(Exception ex) { note=ex.Message; }
        UpdateControls();
    }

    void UpdateControls()
    {
        if(shared)
        {
            sections[4].Visible=Marine;
            sections[1].Text=Marine?"ECU / PGNs":"Cells";
            for(int i=0;i<5;i++)captions[i].Text=(Marine?EngineLabels:BatteryLabels)[i];
            for(int i=0;i<3;i++)sections[i].Visible=Profile!=CanProfiles.Raw;
            hint.Text=trace!=null?"Inspect the retained frames. Alt+Left returns to the source.":
                Profile.Name+" · Use Marine diagnostics to manage connections and recording.";
            ShowWorkspace();
            return;
        }
        bool offline=timeline!=null, idle=live==null, hardware=idle && !offline;
        bool raw=Profile==CanProfiles.Raw;
        sections[4].Visible=Marine;
        engineFiles.Visible=Marine && trace==null;
        engineFiles.Enabled=idle && !busy && !playing && trace==null;
        engineFiles.Text=engineDb.LocalCount==0?"Database…":$"Database ({engineDb.LocalCount})…";
        sections[1].Text=Marine?"ECU / PGNs":"Cells";
        for(int i=0;i<5;i++) captions[i].Text=(Marine?EngineLabels:BatteryLabels)[i];
        open.Enabled=demo.Enabled=idle && !busy;
        profiles.Enabled=address.Enabled=apply.Enabled=idle && !busy && !playing && trace==null;
        addressField.Visible=Profile.RequiresAddress;
        apply.Visible=Profile.RequiresAddress && offline;
        apply.Enabled=apply.Enabled && offline;
        bool fdLog=timeline?.Info.RecordedCan?.Bus.DataKbps!=null;
        if(fdLog)profiles.Enabled=false;
        fdRate.Visible=fdLog || !offline && raw && CanAdapters.HasFd(CanAdapters.Driver(port.Text));
        fdRate.Enabled=hardware && !busy;
        bool gateway=CanAdapters.Mode(port.Text)==CanMode.Gateway;
        help.SetToolTip(connect,gateway?CanAdapters.Hint(CanAdapters.Driver(port.Text)):"Request silent mode on the selected adapter. Confirm the settings before connecting.");
        help.SetToolTip(port,gateway?port.Text:CanAdapters.Help);
        help.SetToolTip(rate,gateway?"Match the gateway bitrate for analysis. This does not change the gateway.":"CAN bitrate");
        rate.Enabled=hardware && !busy;
        width.Enabled=rate.Enabled && !Marine;
        port.Visible=refresh.Visible=connect.Visible=record.Visible=!offline;
        port.Enabled=refresh.Enabled=hardware && !busy;
        connect.Enabled=!busy && (!idle || CanAdapters.Available(port.Text));
        connect.Text=connect.AccessibleName=idle?"Connect":"Disconnect";
        style.StyleButton(connect,connect.Enabled);
        record.Enabled=!busy && live?.Latest.State==CaptureState.Connected && live.Latest.Recording.State!=RecordingState.Stopping;
        record.Visible=!offline && !idle;
        record.Text=record.AccessibleName=Recording ? "Stop recording" : "Record…";
        hint.Text=trace!=null ? "Inspect the retained frames below. Choose Back to source or press Alt+Left to return." : Profile.RequiresAddress && offline
            ? activeAddress is uint id ? $"Decoding cell broadcasts at 0x{id:X3}. Choose Apply ID after editing."
              : "Raw frames only. Enter a configured 11-bit cell broadcast ID in hexadecimal and choose Apply ID."
            : Marine && engineWarning!="" ? engineWarning : Profile.Hint;
        transport.Visible=offline;
        start.Visible=step.Visible=end.Visible=play.Visible=seek.Visible=trace==null;
        closeLog.Enabled=!busy && !playing;
        start.Enabled=step.Enabled=end.Enabled=seek.Enabled=closeLog.Enabled && trace==null;
        play.Text=play.AccessibleName=playing?"Pause":cursor?.AtEnd==true?"Replay":"Play";
        play.Enabled=playing || !busy && trace==null;
        ShowWorkspace();
        for(int i=0;i<3;i++) sections[i].Visible=!raw;
        UpdateStatus();
    }

    void UpdateStatus()
    {
        var rec=live?.Latest.Recording;
        var info=timeline?.Info;
        string source=info!=null ? (info.Path==demoPath ? "Synthetic JK replay" :
            info.Path==enginePath ? "Synthetic twin-engine replay" : Path.GetFileName(info.Path)) :
            CanAdapters.Mode(port.Text)==CanMode.Gateway ? $"{live?.Latest.State.ToString()??"Offline"}   ·   Gateway controls CAN   ·   {port.Text}" :
            live==null ? "Offline   ·   Silent mode" :
            $"{live.Latest.State}   ·   Silent requested   ·   {port.Text}";
        if (Recording) source+=$"   ·   REC  {rec!.Written:N0}";
        state.Text=source;
        if(live?.Latest.AdapterDetails is {} details)help.SetToolTip(state,details);
        if(vessel.IsOpen)
        {
            var current=live?.Latest;
            vessel.Present(vesselName,(replayProfile??Profile).Key,source,live==null && timeline==null && !busy,
                info!=null && (info.Path==demoPath || info.Path==enginePath),data,
                cursor?.SessionId??current?.SessionId??Guid.Empty,cursor?.Generation??current?.Generation??0,
                timeline,cursor);
        }
        if (info!=null && cursor!=null && !seek.Capture)
            seek.Value=info.Duration==0 ? 0 : (int)(cursor.Ticks*1000d/info.Duration);
        if (info!=null && cursor!=null)
            position.Text=$"{cursor.Seconds:N1} / {info.Seconds:N1} s    ·    {info.Count:N0} frames    ·    {info.WarningCount} warnings";
        var snapshot=data.Can;
        string? warning=rec?.Error ?? live?.Latest.LastFault ?? snapshot?.LastIssue;
        footer.ForeColor=warning!=null ? style.Error : style.Muted;
        string summary=$"{data.TotalFrames:N0} frames    ·    {data.CompletedMessages:N0} decoded    ·    {snapshot?.Rejected??0:N0} rejected    ·    {snapshot?.Gaps??0:N0} gaps";
        footer.Text=warning!=null ? $"{summary}    ·    {warning}" :
            note!="" ? $"{summary}    ·    {note}" :
            info==null && CanAdapters.Mode(port.Text)==CanMode.Gateway?CanAdapters.Hint(CanAdapters.Driver(port.Text)) :
            AtHome?"Live input requests silent mode. Check the adapter, bitrate and profile before connecting." :
            live?.Latest.AdapterDetails is {} adapterInfo?$"{summary}    ·    {adapterInfo}" :
            trace!=null?$"{summary}    ·    Frame snapshot. Select Raw frames for all sources." :
            section==4?"Reference library    ·    Verify the controller model and firmware before interpreting a match." :
            $"{summary}    ·    "+
            (section==3 ? "Latest 500 frames. Capture settings are unverified." : "Values age out after 10 s. Stale alarms are unconfirmed.");
    }

    async void Run(Func<Task> action)
    {
        if(shared || busy || closing || setting) return;
        busy=true;
        note="";
        UpdateControls();
        try { await action(); }
        catch(OperationCanceledException) { playing=false; note="Cancelled."; }
        catch(Exception ex)
        {
            playing=false;
            note=ex.GetBaseException().Message;
            if(!closing) MessageBox.Show(this,note,"CAN diagnostics",MessageBoxButtons.OK,MessageBoxIcon.Warning);
        }
        finally
        {
            busy=false;
            if(!closing) UpdateControls();
        }
    }

    void SelectProfile(CanSettings options)
    {
        setting=true;
        profiles.SelectedItem=CanProfiles.Find(options.Profile);
        address.Text=options.Address?.ToString("X")??"";
        SetBus(options.Bus);
        setting=false;
        SetSection(Profile==CanProfiles.Raw ? 3 : 0);
    }

    void SetBus(CanBus bus)
    {
        rate.SelectedIndex=CanBus.Rates.IndexOf(bus.Kbps);
        width.SelectedIndex=bus.Extended ? 1 : 0;
        fdRate.SelectedIndex=bus.DataKbps switch {2000=>1,5000=>2,_=>0};
    }

    CanSettings Options()
    {
        uint? id=null;
        if(Profile.RequiresAddress)
        {
            string hex=address.Text.Trim();
            if(hex.StartsWith("0x",StringComparison.OrdinalIgnoreCase)) hex=hex[2..];
            if (!uint.TryParse(hex,NumberStyles.HexNumber,CultureInfo.InvariantCulture,out uint parsed) || parsed>0x7FF)
                throw new FormatException("Enter the configured 11-bit cell broadcast ID in hexadecimal, from 000 to 7FF.");
            id=parsed;
        }
        int? data=Profile==CanProfiles.Raw && CanAdapters.HasFd(CanAdapters.Driver(port.Text)) ?
            fdRate.SelectedIndex switch {1=>2000,2=>5000,_=>(int?)null} : null;
        return new(new(CanBus.Rates[rate.SelectedIndex],width.SelectedIndex==1){DataKbps=data},Profile.Key,id);
    }

    async Task ApplyProfile()
    {
        if(timeline==null) SetBus(Profile.Defaults);
        else
        {
            // Validate edits before replacing a working replay. An unset
            // configured address can only produce a raw session.
            try { await Rebuild(timeline.Info,cursor); }
            catch
            {
                if (activeAddress==null)
                {
                    SelectProfile(new(new(CanBus.Rates[rate.SelectedIndex],width.SelectedIndex==1),"raw"));
                    await Rebuild(timeline.Info,cursor);
                }
                else address.Text=activeAddress.Value.ToString("X");
                throw;
            }
        }
        if(timeline==null) data=AnalysisSnapshot.Empty;
        SetSection(timeline==null && Marine ? 4 : Profile==CanProfiles.Raw || Profile.RequiresAddress && activeAddress==null ? 3 : 0);
        Present();
    }

    async Task ToggleLive()
    {
        if (live!=null) { await ReleaseLive(); return; }
        var config=Options();
        if(Marine) SetSection(0);
        else if(trace!=null)SetSection(3);
        var clock=SystemClock.Instance;
        data=AnalysisSnapshot.Empty;
        Present();
        string adapterName=port.Text;
        live=new CaptureSession(()=>CanAdapters.Create(adapterName),clock,Marine ? new J1939Analysis(clock,engineDb,bindings) :
            Profile.Create(clock,config));
        try
        {
            var result=await live.ConnectAsync(new AdapterContext(CanAdapters.ContextName(adapterName),CanAdapters.Baud(adapterName,baud),CanAdapters.Mode(adapterName)) { Can=config });
            if (!result.Success) throw new IOException(result.Message);
        }
        catch { await ReleaseLive(); throw; }
    }

    async Task ReleaseLive()
    {
        if(live==null) return;
        if(Recording) await live.StopRecordingAsync();
        await live.DisconnectAsync();
        await live.DisposeAsync();
        var recording=live.Latest.Recording;
        data=live.Latest.Analysis;
        live=null;
        bindings.Clear();
        if(!closing) Present();
        if(recording.Error!=null) throw new IOException("Partial recording. "+recording.Error);
        note=recording.State==RecordingState.Saved ? $"Saved {recording.Written:N0} rows · {recording.Path}" : "Disconnected · frozen snapshot";
    }

    void ToggleRecord()
    {
        if (live==null || busy) return;
        string? path=null;
        if (!Recording)
        {
            using var save=new SaveFileDialog { Filter="CAN log|*.csv",DefaultExt="csv",
                FileName=$"CAN-{Profile.Key}-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}Z.csv" };
            if (save.ShowDialog(this)!=DialogResult.OK) return;
            path=save.FileName;
            if(File.Exists(path)) { MessageBox.Show(this,"Choose a new file name for the recording."); return; }
        }
        Run(async()=>{
            var result=path==null ? await live.StopRecordingAsync() : await live.StartRecordingAsync(path,false,lifetime.Token);
            if(!result.Success) throw new IOException(result.Message);
            note=result.Message;
        });
    }

    void OpenFile()
    {
        playing=false;
        UpdateControls();
        using var picker=new OpenFileDialog { Filter="Traffic CSV|*.csv|All files|*.*" };
        if (picker.ShowDialog(this)!=DialogResult.OK) return;
        string path=picker.FileName;
        Run(async()=>await LoadLog(await Task.Run(()=>TrafficLog.Inspect(path,lifetime.Token))));
    }

    Task Demo()=>DemoFor(Marine);
    async Task DemoFor(bool engines)
    {
        playing=false;
        string path=engines ? enginePath : demoPath;
        if(path=="")
        {
            path=Path.Combine(Path.GetTempPath(),$"CAN-{Guid.NewGuid():N}.csv");
            if(engines) { EngineDemo.Write(path); enginePath=path; }
            else { CanDemo.Write(path); demoPath=path; }
        }
        filter.Clear();
        await LoadLog(TrafficLog.Inspect(path));
    }

    internal async Task LoadLog(LogInfo info)
    {
        if (info.Count==0) throw new InvalidDataException("This recording has no valid frames.");
        CloseLog();
        var options=info.RecordedCan ?? new(CanProfiles.Raw.Defaults,"raw");
        var chosen=CanProfiles.Find(options.Profile);
        if (chosen.RequiresAddress && options.Address is null or > 0x7FF)
            options=options with { Profile="raw", Address=null };
        SelectProfile(options);
        await Rebuild(info,null);
        if (info.RecordedCan==null) note="Legacy file · bus settings unknown. Choose a decoder to reinterpret.";
        if (Profile.Key!=options.Profile) note="Unrecognized profile. Showing raw frames.";
        Present();
        UpdateControls();
    }

    async Task Rebuild(LogInfo info,Playback? previous,EngineDatabase? replacement=null,
        System.Collections.Generic.Dictionary<int,string>? newBindings=null)
    {
        var profile=Profile.RequiresAddress && address.Text.Trim()=="" ? CanProfiles.Raw : Profile;
        var options=profile==CanProfiles.Raw ? new CanSettings(new(CanBus.Rates[rate.SelectedIndex],width.SelectedIndex==1),"raw") : Options();
        var token=lifetime.Token;
        var selectedDatabase=replacement??engineDb;
        var selectedBindings=new System.Collections.Generic.Dictionary<int,string>(newBindings??bindings);
        var next=new ReplayTimeline(info,c=>profile==CanProfiles.Marine ? new J1939Analysis(c,selectedDatabase,selectedBindings) :
            profile.Create(c,options));
        try
        {
            // Keep the exact row on a decoder change, even for equal timestamps.
            var position=await Task.Run(()=>previous==null
                ? next.Advance(info.Duration,token:token)
                : next.Advance(previous.Ticks,seek:true,token:token,throughRow:previous.ConsumedRows));
            if(replacement!=null && replacement!=engineDb) replacement.Save(enginePathJson);
            cursor=position;
        }
        catch { next.Dispose(); throw; }
        timeline?.Dispose();
        timeline=next;
        replayProfile=profile;
        activeAddress=options.Address;
        data=cursor.Analysis;
    }

    void CloseLog()
    {
        playing=false;
        timeline?.Dispose();
        timeline=null;
        trace=null;
        replayProfile=null;
        bindings.Clear();
        cursor=null;
        activeAddress=null;
        data=AnalysisSnapshot.Empty;
        note="";
        SetBus(Profile.Defaults);
        Present();
        UpdateControls();
    }

    void SeekPosition()
    {
        if (timeline==null || playing || busy) return;
        long target=(long)(timeline.Info.Duration*(seek.Value/1000d));
        Run(()=>AdvanceReplay(target,true));
    }

    void TogglePlay()
    {
        if(playing) { playing=false; UpdateControls(); return; }
        Run(async()=>{
            if(cursor!.AtEnd) await AdvanceReplay(0,true,true);
            anchor=cursor!.Ticks;
            watch.Restart();
            playing=!cursor.AtEnd;
        });
    }

    async Task AdvanceReplay(long target,bool seek=false,bool single=false)
    {
        var current=timeline!;
        cursor=await Task.Run(()=>current.Advance(target,seek,single,lifetime.Token));
        if(cursor.AtEnd) playing=false;
        data=cursor.Analysis;
        Present();
    }

    void Poll()
    {
        if(closing || busy) return;
        if (playing) Run(()=>AdvanceReplay(anchor+watch.Elapsed.Ticks));
        else if(live!=null)
        {
            data=live.Latest.Analysis;
            Present();
            UpdateControls();
        }
    }

    async void OnClosing(object? sender,FormClosingEventArgs e)
    {
        if(ready||shared) return;
        e.Cancel=true;
        if(closing) return;
        closing=true;
        vessel.Close();
        lifetime.Cancel();
        timer.Stop();
        Enabled=false;
        footer.Text="Finishing pending operations and flushing any recording…";
        await Task.Yield();
        try
        {
            while(busy) await Task.Delay(20);
            timeline?.Dispose();
            await ReleaseLive();
        }
        catch(Exception ex) { MessageBox.Show(this,ex.Message,"CAN shutdown",MessageBoxButtons.OK,MessageBoxIcon.Warning); }
        ready=true;
        Close();
    }

    protected override void Dispose(bool disposing)
    {
        if(disposing)
        {
            help.Dispose();
            lifetime.Dispose();
            timer.Dispose();
            foreach(string path in new[]{demoPath,enginePath})
                if(path!="")
                {
                    try { File.Delete(path); } catch(IOException) { } catch(UnauthorizedAccessException) { }
                }
        }
        base.Dispose(disposing);
    }
}
