using System;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    WatchHost? background;
    internal void OpenLongWatch()
    {
        if(!closing&&!busy)(background??=NewWatch()).Show();
    }
    WatchHost NewWatch()=>new(this,()=>connections.Select(c=>c.Options).ToArray(),
        profile=>{
            if(benchActive||bench.Running||activeExchange!=null||closing||busy)
                throw new InvalidOperationException("Finish the current operation before starting monitoring.");
            foreach(var input in receivers)
                if(profile.Inputs.Any(input.Options.Conflicts))throw new InvalidOperationException(
                    $"Disconnect {input.Options.Network} in Connections before handing its channel to the watch.");
        },()=>!benchActive&&!bench.Running&&activeExchange==null&&!receivers.Any(c=>c.Polling)&&!busy&&!closing,
        ()=>{if(!closing)Footer();});
    internal async void AutoWatch(bool signIn)
    {
        try
        {
            var profile=WatchStartup.Local().Candidate(signIn);
            if(profile==null)return;
            background??=NewWatch();
            await background.AutoStart(profile,signIn);
        }
        catch(Exception ex){Message("Automatic watch unavailable · "+ex.Message,true);}
    }
    string WatchBanner=>background?.Active==true?"Background watch · Tools → Unattended monitoring   ·   ":"";
}

internal sealed class WatchHost(Form owner,Func<InputOptions[]> inputs,Action<WatchProfile> check,Func<bool> canHide,
    Action changed,WatchStartup? settings=null):IDisposable
{
    readonly WatchStartup startup=settings??WatchStartup.Local();
    WatchWindow? dashboard;
    NotifyIcon? tray;
    ContextMenuStrip? menu;
    IDisposable? lease;
    Task? stopping;
    bool disposed;
    internal LongWatch? Current {get;private set;}
    internal WatchProfile? Profile {get;private set;}
    internal bool Active=>Current!=null&&!Current.Completion.IsCompleted;
    internal string Status {get;private set;}="Automatic startup off";
    internal bool Conflicts(InputOptions target)=>Active&&Profile?.Inputs.Any(target.Conflicts)==true;
    void Display(WatchProfile? profile)
    {
        Profile=profile;
        Status=(profile?.StartAtSignIn==true?"Start at sign-in":"Sign-in off")+" · "+
            (profile?.Resume==true?"Resume after interruption":"Resume off");
    }
    internal void Show()
    {
        if(disposed)return;
        Restore();
        if(dashboard==null||dashboard.IsDisposed)
        {
            if(Profile==null)try{Display(startup.Profile);}catch(Exception ex){Status="Automatic profile unavailable · "+ex.Message;}
            dashboard=new(this,inputs());
        }
        if(!dashboard.Visible)dashboard.Show(owner);
        dashboard.WindowState=FormWindowState.Normal;dashboard.Activate();
    }
    void Restore()
    {
        if(!owner.Visible)owner.Show();
        if(owner.WindowState==FormWindowState.Minimized)owner.WindowState=FormWindowState.Normal;
        owner.Activate();
    }
    void EnsureTray()
    {
        if(tray!=null)return;
        menu=new();
        menu.Items.Add("Show monitoring",null,(_,_)=>Show());
        menu.Items.Add("Open diagnostics",null,(_,_)=>Restore());
        menu.Items.Add("Stop monitoring",null,async(_,_)=>{
            Restore();
            try{await StopWatchAsync();Show();}
            catch(Exception e){MessageBox.Show(owner,e.Message,"Stopping background watch");}
        });
        tray=new(){Icon=owner.Icon??SystemIcons.Application,Text="Marine diagnostics · Monitoring",ContextMenuStrip=menu,Visible=true};
        tray.DoubleClick+=(_,_)=>Show();
    }
    internal void HideToTray()
    {
        if(!Active||!canHide())throw new InvalidOperationException("Start a watch and finish polling or output before hiding.");
        EnsureTray();dashboard?.Hide();owner.Hide();
    }
    internal void ApplyWatchStartup(WatchProfile profile)
    {
        if(Active||lease!=null)throw new InvalidOperationException("Stop monitoring before changing automatic startup.");
        using var access=startup.Claim();
        startup.Apply(profile);Display(profile);
    }
    internal void DisableStartup()
    {
        using var access=lease==null?startup.Claim():null;
        startup.Disable();
        Display(Profile is {} p?p with{StartAtSignIn=false,Resume=false}:null);
    }
    internal Task StartWatchAsync(WatchProfile profile)=>Start(profile,null);
    internal async Task AutoStart(WatchProfile profile,bool signIn)
    {
        await Start(profile,signIn);
        if(signIn&&Active)HideToTray();
        else Show();
    }
    Task Start(WatchProfile profile,bool? signIn)
    {
        if(disposed||lease!=null||Active||stopping is {IsCompleted:false})
            throw new InvalidOperationException("Stop the current watch and wait for finalization.");
        check(profile);profile.Validate();
        lease=startup.Claim();
        try
        {
            if(signIn==null)startup.Apply(profile);
            else if(startup.Candidate(signIn.Value)?.ToJson()!=profile.ToJson())
                throw new InvalidOperationException("The startup profile changed. Review it before starting.");
            Display(profile);
            startup.Started(profile);
            EnsureTray();
            Current=new(profile);
            _=Observe(Current);
        }
        catch
        {
            Release();
            throw;
        }
        changed();
        return Task.CompletedTask;
    }
    async Task Observe(LongWatch watch)
    {
        string? error=null;
        try{await watch.Completion;error=watch.Snapshot().Error;}
        catch(Exception ex){error=ex.Message;}
        if(disposed||Current!=watch)return;
        try{Release();}catch(Exception ex){error??=ex.Message;}
        if(stopping is not {IsCompleted:false})
        {
            if(!owner.Visible)Show();
            if(error!=null)Status="Stopped · "+error;
            changed();
        }
    }
    void Release()
    {
        if(lease==null)return;
        try{startup.Finish();}
        finally
        {
            lease.Dispose();lease=null;
            tray?.Dispose();tray=null;menu?.Dispose();menu=null;
        }
    }
    internal Task StopWatchAsync()=>stopping is {IsCompleted:false}?stopping:stopping=Stop();
    async Task Stop()
    {
        var watch=Current;
        if(watch==null)return;
        try{await watch.StopAsync();}
        finally{if(watch==Current&&watch.Completion.IsCompleted)Release();if(!disposed)changed();}
    }
    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        dashboard?.Dispose();
        if(Active)_=StopWatchAsync();
        else Release();
    }
}
