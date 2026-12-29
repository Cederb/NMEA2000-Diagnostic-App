using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Nmea.Diagnostics;

internal sealed partial class FlightStorage
{
    // One session writes at most one unfinished event. The pending marker
    // names its sibling by convention, never by a user-provided JSON path.
    internal static string Recover(string watchFolder)
    {
        string directory=Folder(watchFolder);
        var drive=new DriveInfo(Path.GetPathRoot(directory)!);
        const string suffix=".pending.json";
        static bool Event(string name)=>Regex.IsMatch(name,@"^Event-[0-9]{4}-[0-9]{8}-[0-9]{6}-[0-9]{3}\.marine$",RegexOptions.CultureInvariant);
        var journals=Directory.EnumerateFiles(directory,"*.marine"+suffix)
            .Where(p=>Event(Path.GetFileName(p)[..^suffix.Length])).Take(2).ToArray();
        if(journals.Length>1)throw new IOException("More than one pending event. Check the original session folder.");
        string? recovered=null,mediaState=null;
        Pending? pending=null;
        string? source=null;
        var completed=new List<object>();
        foreach(var path in Directory.EnumerateFiles(directory,"Event-*.marine").Where(p=>Event(Path.GetFileName(p))).Take(513))
        {
            if(completed.Count>=512)throw new IOException("Unexpected number of events in the session.");
            if(journals.Contains(path+suffix,StringComparer.OrdinalIgnoreCase))continue;
            if(!File.Exists(path+MarineManifest.Suffix))continue;
            var saved=MarineArchive.Inspect(path);
            completed.Add(new{File=Path.GetFileName(path),saved.Start,saved.End,saved.Complete,saved.Packets,saved.Gaps,saved.MediaMask});
        }
        if(drive.AvailableFreeSpace<Reserve+MiB)throw new IOException("Leave at least 513 MiB free before recovery.");
        var tag=Guid.NewGuid().ToString("N");
        if(journals.Length==1)
        {
            string marker=journals[0];
            var file=MarineManifest.LocalFile(marker);
            if(file.Length>8192)throw new InvalidDataException("Invalid incident metadata.");
            using var lease=file.Open(FileMode.Open,FileAccess.Read,FileShare.None);
            pending=JsonSerializer.Deserialize<Pending>(lease);
            if(pending==null||pending.Version!=1||pending.MediaMask is <0 or >3||pending.TriggerUtc.Kind!=DateTimeKind.Utc||
               pending.Reason==null||pending.Reason.Length>512||pending.FromUtc>pending.TriggerUtc||pending.TriggerUtc>pending.UntilUtc)
                throw new InvalidDataException("Invalid incident metadata.");
            string path=marker[..^suffix.Length];
            source=Path.GetFileName(path);
            if(File.Exists(path)&&MarineManifest.LocalFile(path).Length>0)
            {
                var index=MarineManifest.Load(path);
                if(index.Parts.Count>16)throw new InvalidDataException("Unexpected number of event parts.");
                long size=0;
                for(int n=1;n<=index.Parts.Count;n++)
                {
                    string part=MarineManifest.Name(path,n);
                    if(File.Exists(part))size+=MarineManifest.LocalFile(part).Length;
                }
                bool hasMedia=pending.MediaMask!=0&&File.Exists(path+".media");
                if(hasMedia)size+=MarineManifest.LocalFile(path+".media").Length;
                if(drive.AvailableFreeSpace<Reserve+2*size+MiB)throw new IOException("Insufficient space to make a recovery copy.");
                recovered="Recovered-"+tag+".marine";
                string copy=Path.Combine(directory,recovered);
                var result=MarineArchive.Recover(path,copy);
                if(pending.MediaMask!=0)
                {
                    mediaState="Missing";
                    if(hasMedia)
                    {
                        try
                        {
                            using var original=MediaArchive.Open(path,index.RunId);
                            if(original!=null)
                            {
                                int mask=0;
                                using(var target=new FlightCompanion(copy,result.RunId,original.VideoDelayMs,original.AudioDelayMs))
                                {
                                    foreach(var track in new[]{MediaKind.Audio,MediaKind.Video})
                                    {
                                        if((pending.MediaMask&(int)track)==0)continue;
                                        long next=0;
                                        while(original.Next(track,next) is {} sample)
                                        {
                                            target.Write(sample);
                                            next=sample.Sequence;
                                            mask|=(int)track;
                                        }
                                    }
                                    target.Complete();
                                }
                                var doc=MarineManifest.Load(copy);
                                doc.MediaMask=mask;
                                doc.Save(copy);
                                mediaState=mask==0?"No samples":original.Incomplete||mask!=pending.MediaMask?"Partial":"Recovered";
                            }
                        }
                        catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException)
                        {mediaState="Unavailable · see original companion";}
                    }
                }
            }
        }
        if(completed.Count==0&&source==null)throw new IOException("Choose a watch folder that contains a saved or interrupted incident.");
        string report="Recovery-"+tag+".json";
        using(var output=new FileStream(Path.Combine(directory,report),FileMode.CreateNew,FileAccess.Write,FileShare.None))
        {
            JsonSerializer.Serialize(output,new{Version=1,RecoveredUtc=DateTime.UtcNow,CompletedEvents=completed,
                PendingEvent=pending,Source=source,RecoveryCopy=recovered,Media=mediaState,Partial=true});
            output.Flush(true);
        }
        string message=recovered!=null?"Saved a recovery copy. Check missing intervals before drawing conclusions.\n"+recovered:
            pending!=null?"The pending event has no saved packets.":"No pending event. Rebuilt the event inventory.";
        return message+(mediaState==null?"":"\nMedia · "+mediaState)+"\n"+report;
    }
}
