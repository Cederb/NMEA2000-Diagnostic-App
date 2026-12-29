using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

// One view of one session. A dashboard never opens an adapter or guesses a protocol.
internal sealed class VesselWorkspace
{
    VesselDashboard? window;
    bool useFiles,modal;
    string name="",status="",warning="";
    string? path;
    bool synthetic;
    AnalysisSnapshot data=AnalysisSnapshot.Empty;
    ReplayTimeline? timeline;
    Playback? playback;
    IReadOnlyDictionary<string,string>? aliases;
    EquipmentRegister register=new();
    VesselLimits limits=new();
    readonly VesselHistory history=new();
    (Guid Id,long Generation,string Protocol)? session;
    internal bool IsOpen=>window is {IsDisposed:false};

    internal void Open(Form owner,ViewStyle style,bool loadSettings,Action demo,Action pause,Action refresh,
        DiagnosticViews? diagnostics=null)
    {
        if(IsOpen)
        {
            window!.WindowState=FormWindowState.Normal;
            window.Activate();
            return;
        }
        useFiles=loadSettings;
        var dashboard=window=new VesselDashboard(style);
        dashboard.FormClosed+=(_,_)=>{
            window=null;
            history.Clear();
            data=AnalysisSnapshot.Empty;
            timeline=null;
            playback=null;
            status="";
        };
        dashboard.DiagnosticsRequested+=dashboard.Close;
        if(diagnostics!=null) dashboard.ShowFinding+=diagnostics.ShowFinding;
        dashboard.DemoRequested+=()=>{ if(dashboard.DemoEnabled) demo(); };
        dashboard.EquipmentRequested+=()=>ShowDialog(()=>new EquipmentDialog(register,path,style,name,playback!=null));
        dashboard.Inspect+=signal=>ShowDialog(()=>new VesselDetail(style,signal,history.For(signal,data),
            limits,playback,timeline,diagnostics!=null));
        void Reveal(MarineValue signal)
        {
            diagnostics!.Evidence(signal.Sequence,signal.Address,signal.Pgn);
            dashboard.Close();
        }
        void ShowDialog(Func<Form> create)
        {
            pause();
            modal=true;
            try
            {
                using var dialog=create();
                dialog.ShowDialog(dashboard);
                if(dialog is VesselDetail { RevealRequest: MarineValue selected }) Reveal(selected);
            }
            finally
            {
                modal=false;
                status="";
                if(IsOpen) refresh();
            }
        }
        refresh();
        dashboard.Show(owner);
    }

    internal void Close()
    {
        window?.Close();
        name="";
        history.Clear();
        session=null;
        data=AnalysisSnapshot.Empty;
        timeline=null;
        playback=null;
    }

    void ChangeVessel(string vessel,bool demo)
    {
        name=vessel;
        synthetic=demo;
        session=null;
        warning="";
        path=useFiles && !demo ? EquipmentRegister.DefaultPath(name) : null;
        register=new();
        limits=new();
        if(path==null) return;
        try
        {
            register=EquipmentRegister.Load(path);
            limits=VesselLimits.Load(Path.ChangeExtension(path,"limits.json"));
        }
        catch(Exception ex)
        {
            warning="  ·  Local storage unavailable";
            path=null;
            limits=new();
            modal=true;
            try { MessageBox.Show(window!.Owner,"Using session storage only. "+ex.Message,
                "Vessel settings",MessageBoxButtons.OK,MessageBoxIcon.Warning); }
            finally { modal=false; }
        }
    }

    internal void Present(string vessel,string profile,string source,bool canDemo,bool demo,
        AnalysisSnapshot snapshot,Guid sessionId,long generation,ReplayTimeline? replay,Playback? cursor,
        IReadOnlyDictionary<string,string>? labels=null)
    {
        if(!IsOpen || modal) return;
        if(replay?.Info.ContainsDemo==true)
        {
            demo=true;
            if(!source.StartsWith("Synthetic",StringComparison.Ordinal)) source="Demo data · "+source;
        }
        if(name!=vessel || synthetic!=demo) ChangeVessel(vessel,demo);
        var key=(sessionId,generation,profile);
        if(session!=key)
        {
            session=key;
            register.ResetSession();
            history.Clear();
            limits.ResetSession();
            status="";
        }
        window!.DemoEnabled=canDemo;
        if(ReferenceEquals(data,snapshot) && ReferenceEquals(playback,cursor) && status==source) return;
        timeline=replay;
        playback=cursor;
        data=snapshot;
        aliases=labels;
        status=source;
        var values=MarineMeasurements.Project(data,profile);
        register.Observe(data,profile,values);
        var displayed=values.Select(Decorate).ToArray();
        history.Accept(displayed,data);
        window.Present(name,status+warning,data,displayed);
    }

    MarineValue Decorate(MarineValue value)
    {
        string? alias=register.Alias(value.EquipmentId);
        if(alias==null && aliases!=null && value.EquipmentId.StartsWith("nmea2000:name:",StringComparison.Ordinal))
            aliases.TryGetValue("0x"+value.EquipmentId[^16..],out alias);
        if(alias!=null) value=value with {Source=alias+" · "+value.Source};
        return limits.Apply(value);
    }
}

internal sealed record VesselLimit(double? Low,double? High)
{
    internal bool Valid=>(Low==null || double.IsFinite(Low.Value)) && (High==null || double.IsFinite(High.Value))
        && !(Low>=High);
    internal bool Triggered(MarineValue v)=>!v.Stale && v.Validity==FieldValidity.Valid &&
        v.Value is double n && (n<Low || n>High);
}

// Limits belong to a specific instrument, field, instance and normalized unit.
// Only identified equipment can have persistent limits. A device alarm always wins.
internal sealed class VesselLimits
{
    const int MaxCount=2048;
    readonly Dictionary<string,VesselLimit> temporary=[];
    Dictionary<string,VesselLimit> saved=[];
    string? path;
    internal static VesselLimits Load(string file)
    {
        VesselLimits result=new() {path=file};
        if(!File.Exists(file)) return result;
        using var input=File.OpenRead(file);
        if(input.Length>4*1024*1024) throw new InvalidDataException("Vessel limits file too large.");
        var loaded=JsonSerializer.Deserialize<Dictionary<string,VesselLimit>>(input);
        if(loaded==null || loaded.Count>MaxCount || loaded.Any(x=>x.Key.Length>1024 || x.Value?.Valid!=true))
            throw new InvalidDataException("Invalid vessel limits.");
        result.saved=loaded;
        return result;
    }

    internal void ResetSession()=>temporary.Clear();
    internal bool Persistent(MarineValue v)=>path!=null && new EquipmentItem(v.EquipmentId,v.Protocol).Confirmed;
    static string Key(MarineValue v)=>v.LimitId+"|"+v.Unit;
    internal VesselLimit? Find(MarineValue v)=>v.LimitId.Length==0 ? null :
        temporary.GetValueOrDefault(Key(v))??saved.GetValueOrDefault(Key(v));
    internal MarineValue Apply(MarineValue v)=>Find(v)?.Triggered(v)==true && !v.Alarm ?
        v with {Alarm=true,LimitAlert=true} : v;

    internal void Set(MarineValue v,VesselLimit limit)
    {
        if(!limit.Valid || v.LimitId.Length==0) throw new ArgumentException("Enter a lower minimum than maximum.");
        string key=Key(v);
        bool save=Persistent(v);
        var next=save ? new Dictionary<string,VesselLimit>(saved) : temporary;
        if(limit.Low==null && limit.High==null) next.Remove(key);
        else
        {
            if(key.Length>1024 || next.Count>=MaxCount && !next.ContainsKey(key))
                throw new InvalidDataException("Vessel limit storage is full.");
            next[key]=limit;
        }
        if(!save) return;
        var json=JsonSerializer.Serialize(next);
        if(System.Text.Encoding.UTF8.GetByteCount(json)>4*1024*1024) throw new InvalidDataException("Too many limits.");
        OutputFiles.Write(path!,writer=>writer.Write(json));
        saved=next;
    }
}
