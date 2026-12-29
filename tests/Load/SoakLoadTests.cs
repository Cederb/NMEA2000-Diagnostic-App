using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using static Nmea.Diagnostics.ProtocolTrace;

namespace Nmea.Diagnostics;

// Same deterministic virtual timeline for CI and the optional 30-minute wall-clock run.
internal static class SoakLoadTests
{
    internal static void Run()
    {
        bool paced=Environment.GetCommandLineArgs().Contains("--paced-soak");
        var watch=Stopwatch.StartNew();
        var trace=new ProtocolTrace();
        var log=new EventArchive(ReplayTests.Folder,trace,new VesselProfile{SegmentMinutes=5},sessionId:Session);
        using var process=Process.GetCurrentProcess();
        var samples=new List<object>();
        uint[] ids=[0x09F1120F,0x09F11223,0x19F21440,0x19FD022C];
        byte[][] payloads=[[1,16,39,255,127,255,127,252],[2,120,31,255,127,255,127,252],
                           [1,220,4,0,0,0,116,2],[3,52,1,16,39,250,255,255]];
        int frames=0, peak=0, gaps=0;
        try
        {
            for(int ms=0;ms<1800000;ms+=10)
            {
                if (paced && ms%100==0) WaitUntil(ms);
                if (ms%100==0) trace.Tick(ms);
                else trace.Ticks=ms;
                if (ms%300000==100000)
                {
                    var gap=new Observation(Session,trace.UtcNow,ms,Severity.Warning,"SyntheticGap","2 s pause",IsGap:true);
                    trace.Analysis.Observe(gap);
                    trace.Analysis.Reset(ResetReason.Gap);
                    log.Incident(gap);
                    gaps++;
                }
                if (ms%300000 is >=100000 and <102000) continue;
                int index=frames%ids.Length;
                var frame=trace.Raw(ids[index],payloads[index]);
                trace.Analysis.Accept(frame);
                log.Observe(frame);
                frames++;
                peak=Math.Max(peak,log.Queued);
                if (!paced && log.Queued>8192)
                    Require(SpinWait.SpinUntil(()=>log.Queued<4096 || log.Error!=null,5000),"Archive drain stalled");
                Require(log.Error==null,log.Error??"Archive failure");
                if ((ms+10)%60000==0)
                {
                    process.Refresh();
                    var s=trace.Current;
                    Require(s.RawFrames.Count<=500 && s.TotalFrames==frames,"Raw history or totals diverged");
                    samples.Add(new{minute=(ms+10)/60000,frames,workingSet=process.WorkingSet64,managed=GC.GetTotalMemory(false),
                        queued=log.Queued,peak,streams=s.Streams.Count,measurements=s.Measurements.Count});
                }
            }
            if (paced) WaitUntil(1800000);
        }
        finally { log.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        string[] files=Directory.GetFiles(log.DirectoryPath,"*.csv").Order().ToArray();
        Require(log.Error==null && log.Saved==frames && frames==178800 && files.Length==6,"Archive count or rotation");
        int rows=0;
        foreach (var file in files)
            foreach (var row in TrafficLog.Read(file,Session))
            {
                int i=rows%4;
                int ms=rows/29800*300000+rows%29800*10+(rows%29800>=10000?2000:0);
                Require(row.Warning==null && row.Frame is {} f && f.CanId==ids[i] &&
                    f.Data.AsSpan().SequenceEqual(payloads[i]) && row.Ticks==ms*TimeSpan.TicksPerMillisecond,"Archive sequence");
                rows++;
            }
        Require(rows==frames && File.ReadLines(Path.Combine(log.DirectoryPath,"index.jsonl"))
            .Count(x=>x.Contains("SyntheticGap"))==gaps,"Archive missing rows or gaps");
        var seconds=watch.Elapsed.TotalSeconds;
        File.WriteAllText(Path.Combine(ReplayTests.Folder,"soak.json"),
            JsonSerializer.Serialize(new{paced,seconds,frames,rows,gaps,segments=files.Length,peak,samples},new JsonSerializerOptions{WriteIndented=true}));
        Console.WriteLine($"30 min {(paced?"paced":"accelerated")} · {rows} rows · {gaps} gaps · {files.Length} segments · queue peak {peak} · wall {seconds:F2}s");

        void WaitUntil(int ms)
        {
            long remaining=ms-watch.ElapsedMilliseconds;
            if (remaining>0) Thread.Sleep((int)remaining);
        }
    }
}
