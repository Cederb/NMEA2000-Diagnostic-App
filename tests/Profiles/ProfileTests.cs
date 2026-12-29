using System;
using System.IO;
using System.Text.Json;
using static Nmea.Diagnostics.ProtocolTrace;

namespace Nmea.Diagnostics;

internal static class ProfileTests
{
    internal static void Run()
    {
        string path=Path.Combine(ReplayTests.Folder,"vessel.json");
        var profile=new VesselProfile{ Name="Trial",UseUtc=false,BaselinePath="trial.csv",Watchlist=["0xC00123456789ABCD|127250||True||Heading"],Dark=true,LearnCadence=true,Aliases = new(){["0xC00123456789ABCD"]="Battery 2"},Deadlines=new(){[127250]=500} };
        profile=profile with { ColumnVisibility=new(){["values/Sequence"]=false}, HeadingDifferenceDegrees=37,RecoveryMs=1500 };
        profile.Save(path);
        var saved=VesselProfile.Load(path);
        Require(saved.Options() is { HeadingDifferenceDegrees:37,RecoveryMs:1500 } &&
            !saved.UseUtc && saved.BaselinePath=="trial.csv" && saved.Watchlist[0]==profile.Watchlist[0] &&
            saved.Dark && !saved.ColumnVisibility["values/Sequence"] && saved.Aliases["0xC00123456789ABCD"]=="Battery 2" &&
            saved.Options().MissingAfterMs?[127250]==500,"Profile round trip");
        (profile with {Aliases=new(){["0xc00123456789abcd"]="Battery 2"}}).Save(path);
        Require(VesselProfile.Load(path).Aliases.ContainsKey("0xC00123456789ABCD"),"Mixed-case alias import");
        (profile with {Aliases=new()}).Save(path);
        Require(VesselProfile.Load(path).Aliases.Count==0,"Deleted alias retained");
        foreach (var text in new[]{"{","{\"Version\":11}","{\"RawCapacity\":-40}","{\"Deadlines\":null}","{\"Watchlist\":null}","{\"Watchlist\":[null]}","{\"BaselinePath\":null}"})
        {
            File.WriteAllText(path,text);
            try { VesselProfile.Load(path); throw new Exception("Invalid profile accepted"); }
            catch(Exception e) when (e is InvalidDataException or JsonException) {}
        }
    }
}
