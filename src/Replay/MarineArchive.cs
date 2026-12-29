using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;

namespace Nmea.Diagnostics;

public static class MarineArchive
{
    internal static bool Indexed(string file)=>file.EndsWith(MarineManifest.Suffix,StringComparison.OrdinalIgnoreCase) ||
        File.Exists(file+MarineManifest.Suffix);

    // Library listings verify structural metadata and expected lengths. Opening
    // a recording additionally verifies content digests and every lane's order.
    public static MarineArchiveInfo Inspect(string path)
    {
        path=MarineManifest.Base(path);
        if(File.Exists(path+MarineManifest.Suffix))
        {
            var index=MarineManifest.Load(path);
            bool intact=true;
            for(int i=0;i<index.Parts.Count;i++)
            {
                var part=index.Parts[i];
                try
                {
                    if(part.Digest==null || MarineManifest.LocalFile(MarineManifest.Name(path,i+1)).Length!=part.Bytes)intact=false;
                }
                catch(FileNotFoundException){intact=false;}
            }
            return index.Describe(path,intact);
        }
        var packets=MarineTape.Read(path,Path.GetFileNameWithoutExtension(path));
        return new(path,Guid.Empty,packets.Min(p=>p.Utc),packets.Max(p=>p.Utc),new FileInfo(path).Length,
            packets.LongCount(p=>p.Gap==null),packets.LongCount(p=>p.Gap!=null && p.Gap!=MarinePacket.OperatorStop),1,
            packets.Select(p=>p.Network).Distinct().ToArray(),packets.Select(p=>p.Protocol).Distinct().ToArray(),"Unknown",false);
    }

    public static IEnumerable<(DateTime Utc,string Network,string Detail)> Events(string path,CancellationToken cancel=default)
    {
        var replay=FleetReplay.Open([path],false,cancel);
        int emitted=0;
        foreach(var p in replay.Rows())
        {
            cancel.ThrowIfCancellationRequested();
            if(p.Gap==null)continue;
            yield return (p.Utc,p.Network,p.Gap);
            if(++emitted>=4096)yield break;
        }
    }

    // A logical copy in replay order, with fresh identity and the original
    // payloads, network labels and events. This path does not redact evidence.
    public static MarineArchiveInfo Export(string source,string destination,CancellationToken cancel=default)
    {
        if(!destination.EndsWith(".marine",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose a new .marine destination.");
        cancel.ThrowIfCancellationRequested();
        var replay=FleetReplay.Open([source],false,cancel);
        bool recovered=Indexed(source) && MarineManifest.Load(MarineManifest.Base(source)).Recovered;
        return ExportRows(replay.Rows(),destination,cancel,recovered);
    }
    internal static MarineArchiveInfo ExportRows(IEnumerable<MarinePacket> rows,string destination,CancellationToken cancel,bool recovered=false)
    {
        cancel.ThrowIfCancellationRequested();
        var output=new MarineWriter(destination,MarineTape.Limit,255L*1024*1024,recovered:recovered);
        try
        {
            foreach(var p in rows)
            {
                cancel.ThrowIfCancellationRequested();
                output.Append(p);
            }
            cancel.ThrowIfCancellationRequested();
            output.Dispose();
        }
        catch
        {
            output.LeaveIncomplete();
            throw;
        }
        return Inspect(destination);
    }

    // Recovery is a fresh export. Never append to an unclean file or silently
    // merge evidence across a corrupt interval. Keep original sequence numbers
    // where possible and reserve a sequence for each interruption boundary.
    public static MarineArchiveInfo Recover(string source,string destination,CancellationToken cancel=default)
    {
        source=MarineManifest.Base(source);
        destination=Path.GetFullPath(destination);
        if(!source.EndsWith(".marine",StringComparison.OrdinalIgnoreCase) ||
            !destination.EndsWith(".marine",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Choose a .marine recording and a new .marine destination.");
        var doc=File.Exists(source+MarineManifest.Suffix)?MarineManifest.Load(source):null;
        int count=doc?.Parts.Count??1;
        for(int i=1;i<=count;i++)
            if(string.Equals(destination,MarineManifest.Name(source,i),StringComparison.OrdinalIgnoreCase))
                throw new IOException("Recovery requires a new destination outside the original set.");
        cancel.ThrowIfCancellationRequested();
        var last=new Dictionary<string,MarinePacket>();
        string? pending=null;
        MarineWriter? output=null;
        var check=new MarineOrder();
        void Break(string reason)
        {
            if(pending!=null)return;
            pending=reason;
            foreach(var p in last.Values.ToArray())
            {
                if(p.Sequence==long.MaxValue)continue;
                var marker=new MarinePacket(p.Network,p.Protocol,p.Sequence+1,p.Utc,[]){Gap=reason,Can=p.Can,Register=p.Register};
                output!.Append(marker);
                last[p.Network]=marker;
            }
        }
        try
        {
            for(int i=1;i<=count;i++)
            {
                cancel.ThrowIfCancellationRequested();
                string path=MarineManifest.Name(source,i);
                var part=doc?.Parts[i-1];
                var file=new FileInfo(path);
                if(!file.Exists){Break($"Recovery · missing part {i}");continue;}
                file=MarineManifest.LocalFile(path);
                if(file.Length>256L*1024*1024)throw new InvalidDataException("Oversized recording part.");
                using var input=file.OpenRead();
                if(part?.Digest!=null && file.Length>=part.Bytes)
                {
                    if(file.Length!=part.Bytes || Convert.ToHexString(SHA256.HashData(input))!=part.Digest)
                    {
                        Break($"Recovery · invalid checksum in part {i}");
                        continue;
                    }
                    input.Position=0;
                }
                int lines=0;
                foreach(var line in RecoveryLines(input,cancel))
                {
                    cancel.ThrowIfCancellationRequested();
                    if(++lines>MarineTape.Limit){Break($"Recovery · excessive rows in part {i}");break;}
                    MarinePacket p;
                    try
                    {
                        p=JsonSerializer.Deserialize<MarinePacket>(line)??throw new InvalidDataException();
                        check.Accept(p);
                    }
                    catch(Exception ex) when(ex is JsonException or InvalidDataException or ArgumentException or FormatException or OverflowException)
                    {
                        Break($"Recovery · invalid row in part {i}");
                        continue;
                    }
                    output??=new MarineWriter(destination,MarineTape.Limit,255L*1024*1024,recovered:true);
                    if(!last.TryGetValue(p.Network,out var previous) && pending!=null)
                    {
                        previous=new(p.Network,p.Protocol,Math.Max(1,p.Sequence-1),p.Utc,[])
                            {Gap=pending,Can=p.Can,Register=p.Register};
                        output.Append(previous);
                    }
                    if(previous!=null && p.Sequence<=previous.Sequence)
                        p=p with {Sequence=checked(previous.Sequence+1)};
                    output.Append(p);
                    last[p.Network]=p;
                    pending=null;
                }
                if(part!=null && file.Length<part.Bytes)Break($"Recovery · truncated part {i}");
            }
            if(output==null)throw new InvalidDataException("No valid recording rows to recover.");
            if(doc?.ClosedUtc==null)Break("Recovery · unconfirmed end of recording");
            cancel.ThrowIfCancellationRequested();
            output.Dispose();
        }
        catch
        {
            output?.LeaveIncomplete();
            throw;
        }
        return Inspect(destination);
    }

    // Bound a damaged row even if it contains no newline before the end of a part.
    static IEnumerable<byte[]> RecoveryLines(Stream input,CancellationToken cancel)
    {
        var chunk=new byte[65536];
        var row=new byte[16385];
        int n,used=0;
        while((n=input.Read(chunk))!=0)
        {
            cancel.ThrowIfCancellationRequested();
            for(int i=0;i<n;i++)
            {
                if(chunk[i]==10)
                {
                    yield return used>=row.Length?[]:row[..used];
                    used=0;
                }
                else if(used<row.Length)row[used++]=chunk[i];
            }
        }
        if(used>0)yield return used>=row.Length?[]:row[..used];
    }
}
