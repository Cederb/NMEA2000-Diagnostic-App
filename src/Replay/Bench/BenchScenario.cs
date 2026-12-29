using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;

[assembly: InternalsVisibleTo("NMEA2000Diagnostics")]
namespace Nmea.Diagnostics;

// All times on the bench are offsets from the beginning of a finite, immutable trial.
// A missing field in a hybrid step retains its recording value. Zero is a real reading.
internal sealed record BenchStep(int Seconds=5,int? Rpm=null,int? EndRpm=null,double? OilKpa=null,
    double? CoolantC=null,double? Volts=null,bool? LowOil=null,bool? Hot=null,
    bool Gap=false,bool Unavailable=false,int? SecondRpm=null,int? ExpectedRpm=null);
internal sealed record BenchSpec(BenchStep[] Steps,string Mode="synthetic",string Engine="port",
    int Track=1,int Start=0,int Tolerance=50,int SettleMs=400,int GatewayOffset=0,
    string Target="gateway",int DelayMs=60,BenchChannel[]? Channels=null)
{
    internal bool UsesRecording=>Mode is "recorded" or "hybrid" || Channels?.Any(c=>c.Wave=="recorded")==true;
    internal static BenchSpec Example()=>new([new(5,800),new(5,1500),new(5,2500),new(5,3000,LowOil:true,Hot:true),
        new(5,1500),new(5,800)]);
    internal void Validate()
    {
        if(Mode is not ("synthetic" or "recorded" or "hybrid" or "discovery" or "signals") ||
           Engine is not ("port" or "starboard" or "both") || Target is not ("gateway" or "panel"))
            throw new ArgumentException("Choose a supported mode, engine and target.");
        if(Steps is not {Length:>=1 and <=24} || Steps.Any(s=>s==null||s.Seconds is <1 or >60) ||
            Steps.Sum(s=>s.Seconds)>180)throw new ArgumentException("Use 1–24 steps of 1–60 s, up to 180 seconds in total.");
        if(Tolerance is <0 or >1000 || SettleMs is <0 or >5000 || DelayMs is <0 or >500 ||
           GatewayOffset is <-1000 or >1000 || Track is <1 or >256 || Start is <0 or >86400)
            throw new ArgumentException("Check tolerance, timing, recording and gateway limits.");
        if(Mode is "recorded" or "hybrid" && Engine=="both")
            throw new ArgumentException("Select one recording track and one output instance.");
        if(Mode=="signals" && Channels is not {Length:>0})throw new ArgumentException("Add a preset or define a signal first.");
        if(Mode=="discovery" && Channels is {Length:>0})throw new ArgumentException("Keep discovery and signal tests separate.");
        if(Channels is {Length:>0})BenchChannels.Validate(this);
        if(Mode=="discovery" && (Steps.Length!=1 || Steps[0].Seconds<4))
            throw new ArgumentException("Discovery requires one step of at least four seconds.");
        foreach(var s in Steps)
        {
            static bool Outside(double? value,double min,double max)=>value is double x &&
                (!double.IsFinite(x)||x<min||x>max);
            if(Outside(s.Rpm,0,8000)||Outside(s.EndRpm,0,8000)||Outside(s.ExpectedRpm,0,8000)||
                Outside(s.SecondRpm,0,8000)||Outside(s.OilKpa,0,1500)||Outside(s.CoolantC,-40,150)||Outside(s.Volts,0,60))
                throw new ArgumentException("Use 0–8000 rpm, 0–1500 kPa, −40 to 150 °C and 0–60 V.");
            if(s.EndRpm!=null && s.Rpm==null || s.SecondRpm!=null && Engine!="both" ||
               s.Unavailable && (s.Rpm!=null||s.ExpectedRpm!=null||s.SecondRpm!=null) ||
               s.Gap && s!=new BenchStep(s.Seconds,Gap:true))
                throw new ArgumentException("Check ramp start, second engine and gap / unavailable combinations.");
            if(Mode=="signals" && s!=new BenchStep(s.Seconds,Gap:s.Gap,Unavailable:s.Unavailable))
                throw new ArgumentException("Signal-only scenarios take durations, gaps and unavailable intervals.");
            if(Mode is "recorded" or "discovery" && s!=new BenchStep(s.Seconds))
                throw new ArgumentException("Use Hybrid for recording overrides. Discovery takes duration only.");
            if(Mode!="discovery" && !s.Gap && SettleMs+DelayMs>=s.Seconds*1000)
                throw new ArgumentException("Each dwell must exceed settling time plus response delay.");
        }
    }
}

internal sealed record BenchSample(int Ms,int Pgn,byte[] Bytes,long[] Frames);
internal sealed record BenchTrack(int Number,string Network,int Address,int Instance,BenchSample[] Samples)
{
    public override string ToString()=>$"Track {Number}  ·  {Network}  ·  SA {Address}  ·  instance {Instance}";
}
internal sealed record BenchRecording(BenchTrack[] Tracks,int Count,int Incomplete)
{
    internal MarinePacket[] Tape {get;init;}=[];
    internal static BenchRecording Read(IEnumerable<MarinePacket> tape,CancellationToken cancel=default)
    {
        var packets=tape as MarinePacket[]??tape.ToArray();
        var streams=new Dictionary<(string,int,int),List<BenchSample>>();
        var lanes=new Dictionary<string,MessageAssembler>();
        DateTime? start=null;
        int count=0,bad=0;
        var context=new AdapterContext("RECORDING");
        foreach(var p in packets)
        {
            cancel.ThrowIfCancellationRequested();
            start??=p.Utc;
            count++;
            if(p.Protocol!="nmea2000")continue;
            if(p.Gap!=null)
            {
                if(lanes.Remove(p.Network,out var old))old.Discard("Recording interrupted");
                bad++;continue;
            }
            if(p.Flags!=CanFrameFlags.None || p.CanId is not uint id || !p.Extended || p.RemoteDlc!=null ||
                Header.Decode(id,true) is not {Pgn:127488 or 127489,Source:<254} h) continue;
            var age=p.Utc-start.Value;
            if(age.TotalMilliseconds is <0 or >86580000)continue;
            byte[] data=p.Data;
            long[] frames=[p.Sequence];
            if(h.Pgn==127489)
            {
                if(!lanes.TryGetValue(p.Network,out var a))
                    lanes.Add(p.Network,a=new(TimeSpan.TicksPerSecond/4,(_,_)=>bad++));
                a.Expire(age.Ticks);
                if(data.Length<2){bad++;a.Discard("Truncated",h.Source);continue;}
                var msg=a.Fast(new Frame(Guid.Empty,p.Sequence,p.Utc,age.Ticks,context,id,true,false,data.Length,data),0);
                if(msg==null)continue;
                data=msg.Data.ToArray();frames=msg.Sequences.ToArray();
            }
            if(data.Length!=(h.Pgn==127488?8:26) || data[0]>252){bad++;continue;}
            var key=(p.Network,h.Source,(int)data[0]);
            if(!streams.TryGetValue(key,out var samples))
            {
                if(streams.Count>=256)throw new ArgumentException("Select a shorter recording with fewer engine tracks.");
                streams.Add(key,samples=[]);
            }
            samples.Add(new((int)age.TotalMilliseconds,h.Pgn,data,frames));
        }
        foreach(var lane in lanes.Values)lane.Discard("End of recording");
        return new(streams.Select((kv,i)=>new BenchTrack(i+1,kv.Key.Item1,kv.Key.Item2,kv.Key.Item3,
            kv.Value.OrderBy(s=>s.Ms).ToArray())).ToArray(),count,bad){Tape=packets};
    }
}

internal sealed record BenchMessage(int Ms,int Step,int Instance,int Pgn,byte[] Payload,long[] Evidence)
{
    public int Frames=>Payload.Length<=8?1:1+(Payload.Length-6+6)/7;
    public double? Rpm=>Pgn==127488 && Read(Payload,1)<65533?Read(Payload,1)*.25:null;
    internal static int Read(byte[] data,int pos)=>BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(pos));
    internal static void Word(byte[] data,int pos,double value)=>
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(pos),checked((ushort)Math.Round(value)));
}
internal sealed record BenchPlan(string Id,BenchSpec Spec,BenchMessage[] Messages,int DurationMs,int Excluded,int Incomplete)
{
    internal Dictionary<string,BenchSample[]> Recorded {get;init;}=[];
    internal static BenchPlan Compile(BenchSpec spec,BenchRecording? file=null,CancellationToken cancel=default)
    {
        spec.Validate();
        spec=spec with { Steps=[..spec.Steps],Channels=spec.Channels?.ToArray() };
        bool recorded=spec.Mode is "recorded" or "hybrid";
        var track=recorded ? file?.Tracks.ElementAtOrDefault(spec.Track-1) ??
            throw new ArgumentException("Choose a recording with the selected NMEA 2000 engine track.") : null;
        int start=0,used=0;
        List<BenchMessage> messages=[];
        int[] instances=spec.Engine switch {"both"=>[0,1],"starboard"=>[1],_=>[0]};
        for(int i=0;i<spec.Steps.Length;i++)
        {
            var step=spec.Steps[i];
            int end=start+step.Seconds*1000;
            if(!step.Gap && spec.Mode is not ("discovery" or "signals"))
            {
                if(track!=null)
                {
                    foreach(var sample in track.Samples)
                    {
                        cancel.ThrowIfCancellationRequested();
                        int at=sample.Ms-spec.Start*1000;
                        if(at<start)continue;
                        if(at>=end)break;
                        Emit(at,instances[0],sample.Pgn,sample);
                        used+=sample.Frames.Length;
                    }
                }
                else for(int at=start;at<end;at+=100)
                {
                    cancel.ThrowIfCancellationRequested();
                    foreach(int instance in instances)
                    {
                        Emit(at,instance,127488,null);
                        if(at%500==0)Emit(at,instance,127489,null);
                    }
                }
            }
            void Emit(int at,int instance,int pgn,BenchSample? sample)
            {
                if(messages.Count>=5000)throw new ArgumentException("Too many reports. Choose a shorter interval.");
                byte[] b=sample==null?Enumerable.Repeat((byte)255,pgn==127488?8:26).ToArray():[..sample.Bytes];
                b[0]=(byte)instance;
                bool second=spec.Engine=="both" && instance==1;
                if(pgn==127488)
                {
                    double? rpm=step.Rpm;
                    if(step.EndRpm!=null)rpm+=(step.EndRpm.Value-rpm)*Math.Min(1,(at-start)/Math.Max(1.0,end-start-100));
                    if(second) rpm=step.SecondRpm??800;
                    if(step.Unavailable)BenchMessage.Word(b,1,65535);
                    else if(rpm!=null || sample==null)BenchMessage.Word(b,1,Math.Clamp(rpm??800,0,8000)*4);
                    if(sample==null){BenchMessage.Word(b,3,1000);b[5]=0;}
                    b[6]=b[7]=255;
                }
                else
                {
                    if(sample==null)
                    {
                        BenchMessage.Word(b,3,3600);BenchMessage.Word(b,9,180);
                        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(11),(uint)(360000+at/1000));
                        b[20]=b[21]=b[22]=b[23]=0;b[24]=50;b[25]=40;
                    }
                    if(step.OilKpa!=null || sample==null)BenchMessage.Word(b,1,(step.OilKpa??400)*10);
                    if(step.CoolantC!=null || sample==null)BenchMessage.Word(b,5,((step.CoolantC??82)+273.15)*100);
                    if(step.Volts!=null || sample==null)BenchMessage.Word(b,7,(step.Volts??13.8)*100);
                    b[19]=255;
                    if(step.LowOil!=null)b[20]=(byte)((b[20]&~4)|(step.LowOil.Value?4:0));
                    if(step.Hot!=null)b[20]=(byte)((b[20]&~2)|(step.Hot.Value?2:0));
                }
                messages.Add(new(at,i,instance,pgn,b,sample?.Frames??[]));
            }
            start=end;
        }
        if(recorded && messages.Count==0)throw new ArgumentException("No complete engine reports in that interval.");
        if(messages.GroupBy(m=>m.Ms/100).Any(g=>g.Sum(m=>m.Frames)>16))
            throw new ArgumentException("Recording exceeds the bench burst limit. Choose a different interval.");
        var selected=BenchChannels.Extract(spec,file,cancel);
        used+=selected.Values.Sum(items=>items.Sum(s=>s.Frames.Length));
        return new(Guid.NewGuid().ToString("N"),spec,messages.ToArray(),start,
            spec.UsesRecording?Math.Max(0,file!.Count-used):0,recorded?file!.Incomplete:0){Recorded=selected};
    }
}
