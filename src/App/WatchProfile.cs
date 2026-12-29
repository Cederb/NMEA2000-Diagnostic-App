using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nmea.Diagnostics;

// This passive profile never includes a live session, polling approval, output
// permission, media stream, agent key or existing capture. The private automatic
// startup copy is stored separately from operator-selected, portable profiles.
internal sealed record WatchProfile(string Name,InputOptions[] Inputs,string Folder,int SegmentMinutes=30,
    int SegmentMiB=64,int BudgetMiB=1024,int KeepSegments=0,int RetryLimit=0,int RetrySeconds=15,int QuietSeconds=60,
    bool PreventSleep=false,bool StartAtSignIn=false,bool Resume=false,int Version=1)
{
    internal const int MaximumSize=131072;
    static readonly JsonSerializerOptions format=new()
    {
        PropertyNamingPolicy=JsonNamingPolicy.CamelCase,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        MaxDepth=12,AllowDuplicateProperties=false,WriteIndented=true
    };
    void CheckSettings()
    {
        if(Version!=1||string.IsNullOrWhiteSpace(Name)||Name.Length>80||Name.Any(char.IsControl)||Name.Trim()!=Name)
            throw new ArgumentException("Use profile format 1 and a name with 1–80 characters.");
        if(Inputs is not {Length:>=1 and <=16}||Inputs.Any(i=>i==null))
            throw new ArgumentException("Select 1–16 distinct passive inputs.");
        foreach(var input in Inputs)
        {
            input.Validate();
            if(input.NeedsPolling||!LongWatch.Supports(input))
                throw new ArgumentException("Use receive-only inputs without polling or output.");
        }
        VesselSetup.ValidateSet(Inputs);
        if(string.IsNullOrWhiteSpace(Folder)||Folder.Length>4096||Folder.Any(char.IsControl)||Folder.Trim()!=Folder||
            !Path.IsPathFullyQualified(Folder)||Folder.StartsWith(@"\\",StringComparison.Ordinal)||
            Folder.StartsWith("//",StringComparison.Ordinal)||Folder.AsSpan(2).Contains(':'))
            throw new ArgumentException("Choose a local folder for the recordings.");
        if(SegmentMinutes is <1 or >1440||SegmentMiB is <1 or >240||BudgetMiB is <8 or >1048576||
           KeepSegments is <0 or >4096||RetryLimit is <0 or >1000||RetrySeconds is <1 or >3600||QuietSeconds is <1 or >86400)
            throw new ArgumentException("Check the rotation, retention, disk and retry settings.");
    }
    internal void Validate(){CheckSettings();LongWatch.Validate(this);}
    internal string ToJson()
    {
        CheckSettings();
        var text=JsonSerializer.Serialize(this,format);
        if(Encoding.UTF8.GetByteCount(text)>MaximumSize)throw new ArgumentException("Reduce the profile to 128 KiB.");
        return text;
    }
    internal static WatchProfile Parse(string json)
    {
        if(string.IsNullOrWhiteSpace(json)||Encoding.UTF8.GetByteCount(json)>MaximumSize)
            throw new ArgumentException("Choose a passive profile up to 128 KiB.");
        try
        {
            var profile=JsonSerializer.Deserialize<WatchProfile>(json,format)??throw new ArgumentException("Missing profile.");
            // Allow relocation when moving a saved profile to another computer.
            // Revalidate the actual directory before starting or enabling startup.
            profile.CheckSettings();
            return profile;
        }
        catch(JsonException ex){throw new ArgumentException("Check the passive profile format and fields.",ex);}
    }
    internal WatchProfile Portable()=>this with {StartAtSignIn=false,Resume=false,PreventSleep=false};
    internal static WatchProfile Load(string path)
    {
        using var file=File.OpenRead(path);
        if(file.Length>MaximumSize)throw new ArgumentException("Choose a passive profile up to 128 KiB.");
        byte[] bytes=new byte[file.Length];file.ReadExactly(bytes);
        return Parse(new UTF8Encoding(false,true).GetString(bytes).TrimStart('\ufeff')).Portable();
    }
    internal void Save(string path)
    {
        var bytes=Encoding.UTF8.GetBytes(Portable().ToJson());
        using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write);
        file.Write(bytes);
        file.Flush(true);
    }
}
