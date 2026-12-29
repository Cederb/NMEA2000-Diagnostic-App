using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Nmea.Diagnostics;

// Explicit long-running test. Registered by Test-MarineStorage.ps1 only.
// No device discovery or transport operations. Timing includes flush and close.
internal static class MarineStorageProfileTests
{
    internal static void Run()
    {
        CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
        string folder=Runner.OutputDirectory;
        string file=Path.Combine(folder,"storage-profiles.csv");
        Console.WriteLine($"{RuntimeInformation.OSDescription} · .NET {Environment.Version} · {Environment.ProcessorCount} logical processors");
        const string header="PacketsPerSecond,Speedup,Inputs,Packets,Parts,Bytes,ElapsedSeconds,FinishMs,PeakPending,PeakWorkingSetMiB,ProcessorSeconds,P95StatusReadUs,Missing";
        Console.WriteLine(header);
        File.WriteAllText(file,header+Environment.NewLine);
        foreach(int rate in new[]{100,500,1000,2000})Profile(rate,10,1);
        Profile(2000,1,2);
        Console.WriteLine("Results "+file);

        void Profile(int rate,int speedup,int lanes)
        {
            const int seconds=60;
            int total=rate*seconds;
            int groups=seconds*100/speedup;
            string path=Path.Combine(folder,$"rate-{rate}-x{speedup}.marine");
            int limit=speedup==1?50000:MarineTape.Limit;
            using var process=Process.GetCurrentProcess();
            var latency=new List<double>();
            long peakPending=0,peakBytes=0;
            long[] seq=new long[lanes];
            int offered=0;
            var cpu=process.TotalProcessorTime;
            using var writer=new MarineWriter(path,limit,255L*1024*1024);
            var timer=Stopwatch.StartNew();
            for(int batch=0;batch<groups;batch++)
            {
                double due=(batch+1)*10;
                while(timer.Elapsed.TotalMilliseconds<due)Thread.Sleep(1);
                int until=(batch+1)*total/groups;
                for(;offered<until;offered++)
                {
                    int lane=lanes==1||offered%8<5?0:1;
                    var utc=DateTime.UnixEpoch.AddTicks((long)offered*TimeSpan.TicksPerSecond/rate);
                    writer.Offer(new(lane==0?"Helm":"Cabin","nmea2000",++seq[lane],utc,
                        [1,16,39,255,127,255,127,252]){CanId=0x09F1120F});
                }
                long before=Stopwatch.GetTimestamp();
                var progress=writer.Progress;
                latency.Add(Stopwatch.GetElapsedTime(before).TotalMicroseconds);
                peakPending=Math.Max(peakPending,progress.Pending);
                if(batch%10==0)
                {
                    process.Refresh();
                    peakBytes=Math.Max(peakBytes,process.WorkingSet64);
                }
            }
            var stop=Stopwatch.StartNew();
            writer.FinishAsync().GetAwaiter().GetResult();
            stop.Stop();timer.Stop();
            var end=writer.Progress;
            var consumed=process.TotalProcessorTime-cpu;
            latency.Sort();
            double us=latency[(int)Math.Ceiling(latency.Count*.95)-1];
            string result=$"{rate},{speedup},{lanes},{end.Saved},{end.Part},{end.Bytes},{timer.Elapsed.TotalSeconds:F3},{stop.Elapsed.TotalMilliseconds:F2},{peakPending},{peakBytes/1048576d:F1},{consumed.TotalSeconds:F2},{us:F2},{total-end.Saved}";
            Console.WriteLine(result);
            File.AppendAllText(file,result+Environment.NewLine);
            if(!end.Complete || end.Saved!=total || end.Pending!=0 || end.Dropped!=0 || end.Gaps!=0 ||
                end.Part!=(total+limit-1)/limit)throw new Exception("Storage profile lost packets or failed to rotate");
            var replay=FleetReplay.Open([path],false);
            Array.Clear(seq);
            int read=0;
            foreach(var p in replay.Rows())
            {
                int lane=p.Network=="Helm"?0:1;
                if(p.Sequence!=++seq[lane] || p.Gap!=null || p.Utc!=DateTime.UnixEpoch.AddTicks((long)read*TimeSpan.TicksPerSecond/rate))
                    throw new Exception("Sequence or timestamp mismatch on replay");
                read++;
            }
            if(read!=total)throw new Exception("Replayed row count mismatch");
        }
    }
}
