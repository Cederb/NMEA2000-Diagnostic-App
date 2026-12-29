using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Nmea.Diagnostics;

internal static class MarineArchiveTests
{
    internal static void Require(bool ok,string reason)
    {
        if(!ok)throw new Exception(reason);
    }
    static void Reject(Action action)
    {
        try {action();}
        catch(Exception ex) when(ex is IOException or InvalidDataException){return;}
        throw new Exception("Invalid recording accepted");
    }
    internal static MarinePacket Example(long n)=>new("Helm","nmea0183",n,DateTime.UnixEpoch.AddMilliseconds(n),"$IIHDT,34.4,T*00"u8.ToArray());
    static void Legacy(string dir,string set)
    {
        string csv=Path.Combine(dir,"raw.csv");
        string text=Path.Combine(dir,"instrument.nmea");
        string standalone=Path.Combine(dir,"legacy.marine");
        var frame=new Frame(Guid.NewGuid(),1,new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc),0,new("SIM"),
            0x09F1120F,true,false,8,Convert.FromHexString("011027FF7FFF7FFC"));
        File.WriteAllLines(csv,[CsvRecorder.HeaderLine,CsvRecorder.FormatRow(frame,0,""),"corrupt",CsvRecorder.FormatRow(frame,0.1,"")]);
        File.WriteAllLines(text,["$IIHDT,34.4,T*00","$IIHDT,33.4,T*00"]);
        var raw=Example(1) with {Network="Serial",Protocol=SerialProfiles.Raw,Data=[1,2,3]};
        File.WriteAllLines(standalone,[JsonSerializer.Serialize(raw),JsonSerializer.Serialize(raw with {Sequence=2,Gap="Interrupted",Data=[]})]);
        var old=new[]{csv,text,standalone};
        foreach(bool align in new[]{true,false})
        {
            var baseline=MarineTape.Merge(old.Select(p=>MarineTape.Read(p,Path.GetFileNameWithoutExtension(p))),align);
            var replay=FleetReplay.Open(old,align);
            Require(baseline.Select(p=>JsonSerializer.Serialize(p)).SequenceEqual(replay.Rows().Select(p=>JsonSerializer.Serialize(p))),
                "Changed legacy CSV, NMEA text or standalone ordering");
            var mixed=FleetReplay.Open([csv,text,standalone,set],align);
            Require(mixed.Count==baseline.Length+4 && mixed.Rows().Select(p=>p.Utc).SequenceEqual(mixed.Rows().Select(p=>p.Utc).Order()),
                "Mixed archive timestamps or missing legacy rows");
        }
        var agent=FleetReplay.Open([csv],false,anonymizeNames:true);
        Require(agent.Rows().All(p=>p.Network=="Input 1") && agent.Rows().Any(p=>p.Gap!=null),"CSV alias or rejected line lost");
        Require(MarineArchive.Inspect(standalone) is {Quality:"Unknown",Packets:1,Gaps:1},"Legacy quality overstated");
        Reject(()=>FleetReplay.Open([set,set],false));
    }

    static void LossAcrossInputs(string path)
    {
        using var waiting=new ManualResetEventSlim();using var release=new ManualResetEventSlim();
        using var file=new MarineWriter(path,100,900000,2,()=>{waiting.Set();if(!release.Wait(5000))throw new TimeoutException();});
        MarinePacket B(long n)=>Example(n) with {Network="Second"};
        file.Offer(Example(1));
        try
        {
            Require(waiting.Wait(5000),"Missing blocked writer");
            file.Offer(Example(2));file.Offer(B(1));
            file.Offer(Example(3));file.Offer(B(2));file.Offer(B(3));
            file.Offer(B(4) with {Gap=MarinePacket.OperatorStop,Data=[]});
            Require(file.Progress is {Accepted:3,Saved:0,Pending:3,Dropped:3},"Counted a dropped marker as a packet");
        }
        finally {release.Set();}
        Require(SpinWait.SpinUntil(()=>file.Written==3,5000),"Writer did not resume");
        file.Offer(Example(4));
        Require(SpinWait.SpinUntil(()=>file.Written==4,5000),"Writer did not publish resumed input");
        file.Offer(B(5));
        file.FinishAsync().GetAwaiter().GetResult();
        var rows=MarineTape.Read(path,"Test");
        var first=rows.Where(p=>p.Network=="Helm").ToArray();
        var second=rows.Where(p=>p.Network=="Second").ToArray();
        Require(file.Progress is {Complete:true,Saved:5,Dropped:3,Gaps:2,Pending:0} &&
            first.Select(p=>p.Sequence).SequenceEqual(new long[]{1,2,3,4}) && first[2].Gap!.Contains("1 packet and 0 events") &&
            second.Select(p=>p.Sequence).SequenceEqual(new long[]{1,2,5}) && second[1].Gap!.Contains("2 packets and 1 event"),
            "Recording loss was omitted, duplicated, misattributed or reordered");
    }

    internal static void Run()
    {
        var dir=Directory.CreateDirectory(Path.Combine(Runner.OutputDirectory,"archive-"+Guid.NewGuid())).FullName;
        string PathFor(string stem)=>Path.Combine(dir,stem+".marine");
        var path=PathFor("trip");
        var tape=MarineExample.Create();
        using(var writer=new MarineWriter(path,127,900000))
        {
            foreach(var p in tape)writer.Append(p);
            writer.FinishAsync().GetAwaiter().GetResult();
            Require(writer.Progress is {Complete:true,Pending:0,Gaps:0} && writer.Written==tape.Length,"Final progress");
        }
        var description=MarineArchive.Inspect(path);
        Require(description.Parts>1 && description.Complete && description.Networks.Length==6 && description.Packets==tape.Length,"Indexed set metadata");
        Reject(()=>new MarineWriter(path));
        var cursor=FleetReplay.Open([path+".index.json"],false);
        var expected=new FleetReplay(tape);
        var run=new MarineRun();var reference=new MarineRun();
        foreach(var stamp in new[]{cursor.End,cursor.Start.AddSeconds(3),cursor.Start.AddSeconds(17),cursor.End})
        {
            cursor.Advance(run,stamp);
            expected.Advance(reference,stamp);
            Require(cursor.Position==expected.Position && run.Signals.Select(s=>(s.Id,s.Value)).SequenceEqual(reference.Signals.Select(s=>(s.Id,s.Value))),
                "Changed decoded readings on part boundary or seek");
        }
        Require(cursor.AtEnd && cursor.Fork().Position==0,"Fork shared a mutable reader");
        var small=PathFor("small");
        using(var writer=new MarineWriter(small,500000,380))
        {
            writer.Append(Example(1));writer.Append(Example(2) with {Gap="No reply",Data=[]});
            writer.Append(Example(3));writer.Append(Example(4) with {Gap=MarinePacket.OperatorStop,Data=[]});
        }
        var index=MarineManifest.Load(small);
        Require(index.Parts.Count==4 && MarineArchive.Inspect(small) is {Packets:2,Gaps:1,Quality:"Saved with gaps"},"Byte rollover or marker accounting");
        Require(MarineArchive.Events(small).Count()==2,"Missing interruption or operator boundary");
        var copy=MarineArchive.Export(small,PathFor("private-copy"));
        Require(copy is {Complete:true,Packets:2,Gaps:1} && copy.RunId!=index.RunId &&
            FleetReplay.Open([copy.Path],false).Rows().Select(p=>JsonSerializer.Serialize(p))
                .SequenceEqual(FleetReplay.Open([small],false).Rows().Select(p=>JsonSerializer.Serialize(p))),
            "Private copy changed evidence, markers or reused the source identity");
        Reject(()=>MarineArchive.Export(small,small));
        Reject(()=>MarineArchive.Export(small,copy.Path));
        using(var cancel=new CancellationTokenSource())
        {
            var aborted=PathFor("cancelled");
            var interruptedRows=Enumerable.Range(1,10).Select(n=>{if(n==4)cancel.Cancel();return Example(n);});
            try {MarineArchive.ExportRows(interruptedRows,aborted,cancel.Token);throw new Exception("Ignored cancellation");}
            catch(OperationCanceledException) { }
            Require(MarineArchive.Inspect(aborted) is {Complete:false,Packets:3,Quality:"Incomplete"},"Cancelled copy reported success");
            Reject(()=>FleetReplay.Open([aborted],false));
        }
        Legacy(dir,small);
        LossAcrossInputs(PathFor("queues"));
        var marker=PathFor("empty");
        using(var writer=new MarineWriter(marker))writer.Append(Example(1) with {Gap=MarinePacket.OperatorStop,Data=[]});
        Require(MarineArchive.Inspect(marker).Packets==0,"Operator stop counted as traffic");

        // Copies omit one part or contain a truncated tail. The original remains intact.
        string CopySet(string folder,int skip=0)
        {
            string target=Path.Combine(Directory.CreateDirectory(Path.Combine(dir,folder)).FullName,"small.marine");
            File.Copy(small+".index.json",target+".index.json");
            for(int i=1;i<=index.Parts.Count;i++)
                if(i!=skip)File.Copy(MarineManifest.Name(small,i),MarineManifest.Name(target,i));
            return target;
        }
        var missing=CopySet("missing",2);
        Require(!MarineArchive.Inspect(missing).Complete,"Missing part marked complete");
        Reject(()=>FleetReplay.Open([missing],false));
        var recovered=MarineArchive.Recover(missing,PathFor("rescue"));
        Require(recovered.Complete && recovered.Packets==2 && recovered.Gaps>=1 && MarineArchive.Events(recovered.Path).First().Detail.Contains("missing"),"Lost a valid range or concealed the gap");
        var corrupt=CopySet("truncated");
        string tail=MarineManifest.Name(corrupt,4);
        File.WriteAllBytes(tail,File.ReadAllBytes(tail)[..32]);
        Reject(()=>FleetReplay.Open([corrupt],false));
        Require(MarineArchive.Recover(corrupt,PathFor("tail")).Gaps>=2 && new FileInfo(tail).Length==32,"Truncated tail handling");
        var tampered=CopySet("invalid");
        var tamperedIndex=MarineManifest.Load(tampered);
        tamperedIndex.Parts[0].File="../small.marine";
        File.WriteAllText(tampered+".index.json",JsonSerializer.Serialize(tamperedIndex));
        Reject(()=>FleetReplay.Open([tampered],false));
        Reject(()=>MarineArchive.Recover(tampered,PathFor("unsafe")));
        var stale=CopySet("stale");
        var read=FleetReplay.Open([stale],false);
        var bytes=File.ReadAllBytes(stale);
        bytes[Array.IndexOf(bytes,(byte)'H')]=(byte)'X';
        File.WriteAllBytes(stale,bytes);
        Reject(()=>read.Advance(new MarineRun(),read.End));
        Reject(()=>FleetReplay.Open([stale],false));
        Reject(()=>MarineArchive.Export(stale,PathFor("corrupt-export")));
        Require(!File.Exists(PathFor("corrupt-export")),"Invalid source created a destination");
        var unclean=CopySet("unclean");
        var interrupted=MarineManifest.Load(unclean);
        interrupted.ClosedUtc=null;interrupted.Save(unclean);
        Reject(()=>FleetReplay.Open([unclean],false));
        Require(MarineArchive.Recover(unclean,PathFor("recovered")).Packets==2,"Interrupted index recovery");

        using var waiting=new ManualResetEventSlim();using var release=new ManualResetEventSlim();
        var slow=PathFor("slow");
        var stalled=new MarineWriter(slow,100,900000,1,()=>{waiting.Set();if(!release.Wait(5000))throw new TimeoutException();});
        stalled.Offer(Example(1));
        try
        {
            Require(waiting.Wait(5000),"Writer did not reach blocked flush");
            stalled.Offer(Example(2));stalled.Offer(Example(3));
            Require(stalled.Progress is {Saved:0,Accepted:2,Pending:2,Dropped:1},"Unflushed progress or dropped row misreported");
        }
        finally {release.Set();}
        Task.WhenAll(stalled.FinishAsync(),stalled.FinishAsync()).GetAwaiter().GetResult();
        Require(stalled.Progress is {Complete:true,Saved:2,Pending:0,Gaps:1,Dropped:1} && MarineTape.Read(slow,"Test").Last().Gap!=null,"Missing terminal loss marker");
        var fail=PathFor("failed");
        var fault=new MarineWriter(fail,100,900000,beforeFlush:()=>throw new IOException("Simulated disk failure"));
        fault.Offer(Example(1));
        Reject(()=>fault.Dispose());
        Require(fault.Progress is {Saved:0,Complete:false,Pending:0,Unconfirmed:1,Fault:"Simulated disk failure"} && !MarineArchive.Inspect(fail).Complete,"Failed file marked complete");
        string failedClose=PathFor("failed-close");
        int flushes=0;
        var closing=new MarineWriter(failedClose,100,900000,beforeFlush:()=>{
            if(++flushes>1)throw new IOException("Final flush failed");
        });
        closing.Offer(Example(1));
        Require(SpinWait.SpinUntil(()=>closing.Written==1,5000),"Initial flush not acknowledged");
        Reject(()=>closing.Dispose());
        Require(closing.Progress is {Saved:1,Complete:false,Fault:"Final flush failed"} && !MarineArchive.Inspect(failedClose).Complete,
            "Final flush failure reported as a successful close");
        var collide=PathFor("occupied");
        string sibling=MarineManifest.Name(collide,2);
        File.WriteAllText(sibling,"Keep");
        var limited=new MarineWriter(collide,1,900000);
        limited.Append(Example(1));limited.Append(Example(2));
        Reject(()=>limited.Dispose());
        Require(File.ReadAllText(sibling)=="Keep" && limited.Progress is {Saved:1,Complete:false},"Overwritten part or misleading final count");
    }
}

internal static class MarineArchiveLoadTests
{
    internal static void Run()
    {
        const int n=MarineTape.Limit+11;
        string path=Path.Combine(Runner.OutputDirectory,"continuous-"+Guid.NewGuid()+".marine");
        using(var recorder=new MarineWriter(path))
            for(int i=1;i<=n;i++)recorder.Append(MarineArchiveTests.Example(i));
        var index=MarineArchive.Inspect(path);
        MarineArchiveTests.Require(index is {Complete:true,Parts:2,Packets:n},"Default count rollover");
        var cursor=FleetReplay.Open([path],false);
        var run=new MarineRun();
        cursor.Advance(run,cursor.End);
        MarineArchiveTests.Require(cursor.Position==n && cursor.AtEnd && run.Inputs.Single().Count==n && run.Traffic.Count()==4096 &&
            run.Traffic.First().Packet.Sequence==n,"Long capture truncated");
        cursor.Advance(run,cursor.Start.AddMilliseconds(4));
        MarineArchiveTests.Require(cursor.Position==5 && run.Traffic.Count()==5,"Long recording rewind");
        Console.WriteLine($"Continuous capture · {index.Packets:N0} packets · {index.Parts} parts · {index.Bytes:N0} bytes");
    }
}
