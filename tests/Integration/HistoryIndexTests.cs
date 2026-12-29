using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Threading;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class HistoryIndexTests
{
    sealed class Pause(CancellationTokenSource c):IProgress<HistoryProgress>
    {
        public void Report(HistoryProgress progress)
        {
            if(progress.Phase=="Indexed page")c.Cancel();
        }
    }
    static void Expect<T>(Action action,string name) where T:Exception
    {
        try{action();}catch(T){return;}
        throw new Exception(name);
    }
    internal static void Run()
    {
        string root=Directory.CreateDirectory(Path.Combine(Runner.OutputDirectory,"history")).FullName;
        string folder=Path.Combine(root,"cache");
        var paths=new[]{Path.Combine(root,"healthy.marine"),Path.Combine(root,"sag.marine")};
        var fixture=VesselFaultExample.Build(true);
        foreach(var path in paths)
        {
            using var output=new MarineWriter(path,151,1024*1024);
            foreach(var p in path==paths[0]?VesselFaultExample.Build(false):fixture)output.Append(p);
        }
        using var pause=new CancellationTokenSource();
        Expect<OperationCanceledException>(()=>HistoryIndex.Build(paths,folder,pause.Token,new Pause(pause)),"Cancellation ignored");
        var index=HistoryIndex.Build(paths,folder);
        Check(index.ReusedPages==1&&index.Recordings.Length==2&&index.CacheBytes>0,"Resume failed");
        var faulty=index.Recordings[1];
        Check(faulty.Rows==fixture.Length&&!faulty.Limited&&faulty.Gaps==0,"Recording coverage");
        const string metric="metric:battery.voltage";
        var stream=index.Streams.Single(s=>s.Recording==faulty.Id&&s.Key==metric&&s.Network=="Bridge");
        Check(stream.Minimum is >9.19 and <9.21&&stream.Maximum is >12.59 and <12.61&&stream.Unit=="V","Voltage summary.");
        var query=new HistoryQuery(Network:"Bridge",Key:metric,Below:10.5,Limit:3,Unit:"V");
        var under=index.Search(query);
        Check(under.Total==25&&under.HasMore&&under.Items.Length==3&&under.Items.All(h=>h.Value<10.5&&h.Recording==faulty.Id),"Incorrect threshold search.");
        var first=under.Items.First();
        var last=index.Search(query with {Offset=24});
        Check(last.Total==25&&!last.HasMore&&last.Items.Length==1&&last.Items[0].Part>first.Part,"Paging across recording parts.");
        var paired=index.Resolve(first);
        Check(paired.Utc==VesselFaultExample.Start.AddSeconds(12)&&paired.Sequence==first.Sequence,"Wrong source locator.");
        Check(index.Search(query with {Recurring=true}).Total==1,"Counted sustained threshold as repeated incidents.");
        var silence=index.Search(new(Recording:faulty.Id,Key:"pgn:127250",Interruptions:true,QuietMs:1000));
        Check(silence.Total==1&&silence.Items.Single().Utc==VesselFaultExample.Start.AddMilliseconds(16300),"Gap after interrupted heading.");
        Check(index.Search(new(Recording:faulty.Id,Key:"metric:engine.rpm")).Total>100,"Missing merged engine readings.");
        Check(index.Search(new(Recording:faulty.Id,Network:"Bridge",Key:"claim")).Total==4&&
            index.Search(new(Recording:faulty.Id,Key:"pgn:60928")).Total==5,"Address claims on NMEA 2000 and J1939.");
        Check(index.Search(new(Offset:int.MaxValue-100)).Items.Length==0,"Deep pagination.");
        var window=index.Window(faulty.Id,paired.Utc,paired.Utc.AddSeconds(1)).ToArray();
        var wanted=fixture.Where(p=>p.Utc>=paired.Utc&&p.Utc<=paired.Utc.AddSeconds(1)).Select(p=>(p.Network,p.Sequence)).ToHashSet();
        Check(window.Length==wanted.Count&&window.OrderBy(p=>p.Utc).SequenceEqual(window)&&
            wanted.SetEquals(window.Select(p=>(p.Network,p.Sequence))),"UTC window.");
        var warm=HistoryIndex.Build(paths,folder);
        Check(warm.ReusedPages>3&&warm.Search(query).Items.SequenceEqual(under.Items),"Warm query changed evidence.");
        Check(warm.Resolve(first).Data.SequenceEqual(paired.Data),"Persistent evidence mismatch.");
        Expect<InvalidDataException>(()=>warm.Resolve(first with {Sequence=99}),"Forged packet locator accepted.");
        Expect<OperationCanceledException>(()=>warm.Search(query,new CancellationToken(true)),"Query cancellation ignored.");
        Expect<InvalidDataException>(()=>HistoryIndex.Build([paths[0],paths[0]],folder),"Duplicate accepted.");
        string part=MarineManifest.Name(paths[1],first.Part);
        var original=File.GetLastWriteTimeUtc(part);
        using(var edit=new FileStream(part,FileMode.Open,FileAccess.Write,FileShare.None))
        {
            edit.Position=first.Offset;edit.WriteByte((byte)'!');
        }
        File.SetLastWriteTimeUtc(part,original);
        Expect<InvalidDataException>(()=>warm.Resolve(first),"Recording changed with preserved timestamps.");
        Expect<InvalidDataException>(()=>HistoryIndex.Build(paths,folder),"Reused a changed recording.");
        Markers(root,folder);
        Thresholds(root,folder);
    }
    static void Thresholds(string root,string folder)
    {
        string path=Path.Combine(root,"levels.marine");
        var t=VesselFaultExample.Start;
        int[] values=Enumerable.Range(0,600).Select(i=>900+100*(i<300?i%3:i%12)).ToArray();
        using(var output=new MarineWriter(path,150,1024*1024))
        {
            for(int i=0;i<values.Length;i++)
            {
                byte[] data=[0,0,0,0,0,72,115,45];
                BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(1),(ushort)values[i]);
                output.Append(new("Bridge","nmea2000",i+1,t.AddMilliseconds(i),data){CanId=0x09f21424});
            }
        }
        var warm=HistoryIndex.Build([path],folder);
        warm=HistoryIndex.Build([path],folder);
        var wanted=Enumerable.Range(0,values.Length).Where(i=>values[i] is >900 and <1100).ToArray();
        var query=new HistoryQuery(Key:"metric:battery.voltage",Above:9,Below:11,Offset:wanted.Length-1,Limit:1);
        var tail=warm.Search(query);
        Check(tail.Total==wanted.Length&&tail.Items.Single().Sequence==wanted.Last()+1,"Sparse and dense threshold counts.");
        var filtered=warm.Search(query with {From=t.AddMilliseconds(4),Through=t.AddMilliseconds(584),Offset=0});
        Check(filtered.Total==wanted.Count(i=>i>=4&&i<=584)&&filtered.Items.Single().Sequence==5,"Boundary-bin false positives.");
        Check(warm.Search(query with {Above=9,Below=9.9,Offset=0}).Total==0,"Matched empty interval between discrete values.");
    }
    static void Markers(string root,string folder)
    {
        var path=Path.Combine(root,"gap.marine");
        var t=VesselFaultExample.Start;
        using(var output=new MarineWriter(path))
        {
            for(int i=1;i<=6;i++)
            {
                var p=new MarinePacket(i%2==0?"B":"A","nmea2000",i,t.AddSeconds(i%2==0?i:i+30),
                    [0,0,0,255,127,255,127,252]) {CanId=0x09f11202};
                output.Append(i==1?p with{ClockNote="test"}:i==3?p with{Gap="overflow",Data=[]}:p);
            }
        }
        var watch=HistoryIndex.Build([path],folder);
        Check(watch.Rows==6&&watch.Uncertain==1&&watch.Gaps==1,"Missing coverage markers.");
        Check(watch.Search(new(Key:"gap")).Total==1,"Gap search");
        Check(watch.Search(new()).Items.Select(h=>h.Sequence).SequenceEqual(new long[]{2,4,6,1,3,5}),"Interleaved network order.");
        var s=watch.Search(new(Network:"A",Key:"pgn:127250",Interruptions:true,QuietMs:1000));
        Check(s.Total==0,"Capture gap promoted to a missing source incident.");
        var legacy=Path.Combine(root,"legacy.marine");
        File.Copy(path,legacy);
        Check(HistoryIndex.Build([legacy],folder).Rows==6,"Legacy tape.");
    }
}
