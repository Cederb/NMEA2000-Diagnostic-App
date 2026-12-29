using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Nmea.Diagnostics.Discovery;
using static Nmea.Diagnostics.ProtocolTrace;

namespace Nmea.Diagnostics;

internal static class DiscoveryTests
{
    internal static void Run()
    {
        SimulationInputs good = new(1,true,true,true,true,true,42,false);
        foreach (var bad in new[]
        {
            good with { Live = false }, good with { Connected = false }, good with { Normal = false },
            good with { Verified = false }, good with { Supported = false }, good with { Session = 0 },
            good with { FictionalIdentity = null }, good with { Conflict = true }
        })
        {
            var spy = new CountingBus();
            var sim = new DiscoverySimulation(spy);
            sim.Update(bad);
            Require(!sim.UserArm(), "Unsafe simulator arm");
            sim.SimulatedClaimConfirmed();
            Require(!sim.Query(22,126996) && spy.Count == 0, "Unsafe simulator query");
            sim.Update(good);
            Require(sim.UserArm(), "Explicit arm");
            Require(!sim.Query(22,126996), "Missing claim");
            sim.SimulatedClaimConfirmed();
            sim.Update(bad);
            sim.Update(good);
            sim.Advance(1000);
            Require(!sim.Query(22,126996) && spy.Count == 0, "Stale arming state");
        }

        var bus = new CountingBus();
        var scenario = new DiscoverySimulation(bus);
        scenario.Update(good);
        Require(scenario.Stage==DiscoveryStage.Disarmed && !scenario.Query(22,126996), "Startup is armed");
        scenario.UserArm();
        scenario.SimulatedClaimConfirmed();
        Require(!scenario.Query(255,126996) && !scenario.Query(22,126208), "Allowlist");
        Require(scenario.Query(22,126996), "Initial discovery");
        for (int i=0; i<20; i++) Require(!scenario.Query(22,126996), "Concurrent request");
        scenario.Reply(23,126996,true);
        scenario.Reply(22,126998,true);
        Require(scenario.Stage==DiscoveryStage.Waiting, "Unrelated reply");
        scenario.Reply(22,126996,true);
        scenario.Reply(22,126996,false);
        Require(scenario.Stage==DiscoveryStage.Acknowledged && bus.Count==1, "Duplicate reply");
        scenario.Advance(499);
        Require(!scenario.Query(22,126998), "Pacing");
        scenario.Advance(500);
        Require(scenario.Query(22,126998), "Pacing boundary");
        scenario.Reply(22,126998,false);
        Require(scenario.Stage==DiscoveryStage.Rejected, "Negative response");
        scenario.Advance(1000);
        scenario.Query(22,126464);
        scenario.Advance(2000);
        Require(bus.Last is {Attempt:2,Peer:22,Pgn:126464} && bus.Count==4, "One retry");
        scenario.Advance(3000);
        scenario.Reply(22,126464,true);
        Require(scenario.Stage==DiscoveryStage.TimedOut && bus.Count==4, "Late response");
        scenario.UserArm();
        scenario.SimulatedClaimConfirmed();
        scenario.Query(22,126996);
        scenario.Cancel();
        scenario.Advance(4000);
        Require(bus.Count==5 && !scenario.Query(22,126996), "Cancelled request retried");
        scenario.UserArm();
        scenario.SimulatedClaimConfirmed();
        scenario.Query(22,126996);
        scenario.Update(good with { Connected=false });
        scenario.Update(good with { Session=2 });
        scenario.Advance(5000);
        Require(bus.Count==6 && !scenario.Query(22,126996), "Redial inherited permission");
        scenario.UserArm();
        scenario.SimulatedClaimConfirmed();
        scenario.Advance(15000);
        Require(!scenario.Query(22,126996) && bus.Count==6, "Expired permission");

        // The passive product must not compile a transmitter by default or via globs.
        DirectoryInfo? root=new(Environment.CurrentDirectory);
        while (root!=null && !File.Exists(Path.Combine(root.FullName,"src","Nmea.Core.csproj"))) root=root.Parent;
        if (root==null) throw new DirectoryNotFoundException("Run the discovery exclusion test inside the source checkout.");
        string source=Path.Combine(root.FullName,"src");
        foreach (var project in Directory.EnumerateFiles(source,"*.csproj",SearchOption.AllDirectories))
        {
            var xml=XDocument.Load(project);
            Require(xml.Descendants("EnableDefaultCompileItems").Any(x=>x.Value=="false"), "Passive source allowlist");
            foreach (var glob in xml.Descendants("Compile").SelectMany(x=>(x.Attribute("Include")?.Value??"").Split(';')))
            {
                string path=glob.Replace('\\','/');
                Require(!path.Contains("Discovery",StringComparison.OrdinalIgnoreCase) && !path.StartsWith("**") &&
                    !path.StartsWith("../**"), $"Broad or discovery source inclusion in {project}");
            }
        }
        foreach (var path in Directory.EnumerateFiles(source,"*.cs",SearchOption.AllDirectories))
        {
            if (path.Replace('\\','/').Contains("/Discovery/")) continue;
            string code=File.ReadAllText(path);
            Require(!code.Contains("DiscoverySimulation") && !code.Contains(".UserArm("), $"Production reference in {path}");
        }
    }
}
