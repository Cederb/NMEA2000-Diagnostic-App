using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

// Explicitly opt in to building real multipart JSONL captures. The ordinary
// --load gate never creates these archives, particularly on a field laptop.
internal static class HistoryIndexLoadTests
{
    internal static void Run()
    {
        if(Environment.GetEnvironmentVariable("NMEA_HISTORY_BENCH_ROWS") is not string requested)return;
        if(!int.TryParse(requested,out int count)||count is <7000 or >100000000)
            throw new ArgumentException("Choose 7,000 to 100,000,000 rows.");
        string folder=Directory.CreateDirectory(Path.Combine(Runner.OutputDirectory,"history-benchmark")).FullName;
        var existing=Environment.GetEnvironmentVariable("NMEA_HISTORY_BENCH_REUSE");
        if(existing!=null)
        {
            existing=Path.GetFullPath(existing);
            if(!existing.StartsWith(Path.GetFullPath(".build")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)||
                !Directory.Exists(existing)||string.Equals(existing,folder,StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Point NMEA_HISTORY_BENCH_REUSE at a previous synthetic archive directory inside .build.");
            for(var parent=new DirectoryInfo(existing);parent!=null;parent=parent.Parent)
                if((parent.Attributes&FileAttributes.ReparsePoint)!=0)
                    throw new ArgumentException("Choose a local synthetic archive directory without redirected paths.");
        }
        var drive=new DriveInfo(Path.GetPathRoot(folder)!);
        if(drive.AvailableFreeSpace<(existing==null?400L:80L)*count+1024L*1024*1024)throw new IOException("Not enough disk for the requested benchmark.");
        string[] paths=new string[7];
        var timer=Stopwatch.StartNew();
        var parallel=new ParallelOptions{MaxDegreeOfParallelism=Math.Min(4,Math.Max(1,Environment.ProcessorCount/2))};
        Console.WriteLine($"History benchmark · {count} observations · 7 days · {parallel.MaxDegreeOfParallelism} parallel workers");
        var origin=new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc);
        string cache=Path.Combine(folder,"cache");
        var creation=new long[7];
        var cold=new long[7];
        Parallel.For(0,7,parallel,day=>{
            int rows=count/7+(day<count%7?1:0);
            string file=paths[day]=Path.Combine(existing??folder,$"Day-{day+1}.marine");
            var clock=Stopwatch.StartNew();
            if(existing==null)
            using(var output=new MarineWriter(file,Math.Min(500000,rows/2+1),255L*1024*1024))
            {
                var start=origin.AddDays(day);
                byte[] rpm=[0,160,169,192,43,255,255,255];
                byte[] heading=[17,91,61,255,127,255,127,252];
                byte[] level=[0,236,4,0,0,72,115,45];
                byte[] low=level.ToArray();
                BinaryPrimitives.WriteUInt16LittleEndian(low.AsSpan(1),920);
                for(int i=0;i<rows;i++)
                {
                    bool engine=i%10==2,volts=i%10==1;
                    var utc=start.AddTicks((long)(i*(double)TimeSpan.TicksPerDay/rows));
                    var p=new MarinePacket(engine?"Engine":"Bridge",engine?"j1939":"nmea2000",i+1,utc,
                        engine?rpm:volts?(i%100000<50?low:level):heading)
                        {CanId=engine?0x0cf00400u:volts?0x09f21424u:0x09f11223u};
                    output.Append(p);
                }
            }
            creation[day]=clock.ElapsedMilliseconds;
            if(existing==null)Console.WriteLine($"Day {day+1} · {rows} rows saved in {creation[day]} ms");
            else Console.WriteLine($"Day {day+1} · reusing synthetic archive");
            clock.Restart();
            var index=HistoryIndex.Build([file],cache);
            cold[day]=clock.ElapsedMilliseconds;
            Check(index.Rows==rows,"Indexed row count");
            Console.WriteLine($"Day {day+1} · cold scan {cold[day]} ms, {index.CacheBytes} cache bytes");
        });
        long generationAndScan=timer.ElapsedMilliseconds;
        timer.Restart();
        var combined=HistoryIndex.Build(paths,cache);
        long open=timer.ElapsedMilliseconds;
        Check(combined.Rows==count&&combined.ReusedPages>7,"Cache reuse");
        timer.Restart();
        var all=combined.Search(new(Key:"metric:engine.rpm",Limit:50));
        long rpmMs=timer.ElapsedMilliseconds;
        timer.Restart();
        var lowPoints=combined.Search(new(Key:"metric:battery.voltage",Below:10.5,Limit:100));
        long voltageMs=timer.ElapsedMilliseconds;
        timer.Restart();
        var nearEnd=combined.Search(new(From:origin.AddDays(7).AddMinutes(-5),Limit:10));
        long tailMs=timer.ElapsedMilliseconds;
        timer.Restart();
        var hit=combined.Resolve(nearEnd.Items.Last());
        long resolveMs=timer.ElapsedMilliseconds;
        Check(all.Total>0&&lowPoints.Total>=35&&hit.Utc>=origin.AddDays(7).AddMinutes(-5),"Benchmark query correctness");
        using var process=Process.GetCurrentProcess();
        var result=new{count,reuseArchives=existing!=null,workers=parallel.MaxDegreeOfParallelism,creation,cold,generationAndScanMs=generationAndScan,
            cachedOpenMs=open,rpmMs,voltageMs,tailMs,resolveMs,engineReadings=all.Total,voltageHits=lowPoints.Total,
            combined.CacheBytes,combined.ReusedPages,peakBytes=process.PeakWorkingSet64};
        string json=JsonSerializer.Serialize(result);
        File.WriteAllText(Path.Combine(folder,"results.json"),json);
        Console.WriteLine(json);
    }
}
