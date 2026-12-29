using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Nmea.Diagnostics;

internal static class MarineBoundaryTests
{
    internal static void Run()=>Task.Run(Capture).WaitAsync(TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();

    static async Task Capture()
    {
        using var limit=new CancellationTokenSource(22000);
        var cancel=limit.Token;
        async Task Await(Func<bool> done)
        {
            while(!done())await Task.Delay(2,cancel);
        }
        var dir=Directory.CreateDirectory(Path.Combine(Runner.OutputDirectory,"boundary-"+Guid.NewGuid())).FullName;
        var path=Path.Combine(dir,"from-first.marine");
        using var listener=new TcpListener(IPAddress.Loopback,0);
        listener.Start();
        int port=((IPEndPoint)listener.LocalEndpoint).Port;
        var options=new InputOptions("Compass","nmea0183","TCP","127.0.0.1",port,4800);
        using var writer=new MarineWriter(path);
        await using var receiver=new MarineReceiver(options,recorder:writer);
        using var remote=await listener.AcceptTcpClientAsync(cancel);
        var output=remote.GetStream();
        async Task Burst(int first,int count)
        {
            var bytes=Encoding.ASCII.GetBytes(string.Concat(Enumerable.Range(first,count).Select(n=>n+"\r\n")));
            await output.WriteAsync(bytes,cancel);
        }

        // More than the 8,192-entry display queue. Do not drain even once
        // before closing the file. The recorder owns its independent cutoff.
        await Burst(1,10000);
        await Await(()=>writer.Progress.Accepted==10000);
        MarineArchiveTests.Require(receiver.Lost>0,"Display overload fixture failed");
        receiver.SetRecorder(null);
        var finish=writer.FinishAsync();
        await Burst(10001,50);
        await finish.WaitAsync(cancel);
        await Await(()=>receiver.Lost>=10050-8192);
        var first=MarineTape.Read(path,"Test");
        MarineArchiveTests.Require(writer.Progress is {Saved:10000,Gaps:0,Dropped:0,Complete:true} &&
            first.Select((p,i)=>p.Gap==null && p.Sequence==i+1 && Encoding.ASCII.GetString(p.Data)==(i+1).ToString()).All(ok=>ok),
            "Recording included post-stop data, omitted the backlog or leaked a display-only gap");

        string secondPath=Path.Combine(dir,"continue.marine");
        using var second=new MarineWriter(secondPath);
        receiver.SetRecorder(second);
        await Burst(10051,200);
        await Await(()=>second.Progress.Accepted==200);
        receiver.SetRecorder(null);
        await second.FinishAsync().WaitAsync(cancel);
        var next=MarineTape.Read(secondPath,"Test");
        MarineArchiveTests.Require(next.Length==200 && Encoding.ASCII.GetString(next[0].Data)=="10051" &&
            Encoding.ASCII.GetString(next[^1].Data)=="10250","Restart crossed a producer boundary");
        receiver.RequestStop();
        await Await(()=>receiver.Finished);
    }
}
