using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Nmea.Diagnostics;

internal sealed record MediaDevice(MediaKind Kind,string Name,string Id)
{
    public override string ToString()=>Name;
}

internal static class MediaCapture
{
    const int MaxJpeg=MediaArchiveFormat.MaxVideo;
    const int PcmBlock=3200; // 100 ms of signed little-endian 16 kHz mono samples.

    static bool LocalExecutable(string path)=>Path.IsPathFullyQualified(path) && char.IsAsciiLetter(path[0]) &&
        path[1]==':' && !path[2..].Contains(':') && Path.GetFileName(path).Equals("ffmpeg.exe",StringComparison.OrdinalIgnoreCase)
        && new DriveInfo(path[..3]).DriveType!=DriveType.Network;

    static ProcessStartInfo Helper(string path)
    {
        if(!LocalExecutable(path) || !File.Exists(path))
            throw new FileNotFoundException("Choose a trusted local ffmpeg.exe with DirectShow support.");
        string file=Path.GetFullPath(path);
        var start=new ProcessStartInfo(file)
        {
            UseShellExecute=false,CreateNoWindow=true,RedirectStandardError=true,RedirectStandardOutput=true,
            WorkingDirectory=Path.GetDirectoryName(file)!
        };
        // Never write an FFmpeg report containing the local device address.
        start.Environment.Remove("FFREPORT");
        start.Environment["AV_LOG_FORCE_NOCOLOR"]="1";
        Add(start,"-nostdin","-nostats","-hide_banner");
        return start;
    }

    static void Add(ProcessStartInfo start,params string[] args)
    {
        foreach(string value in args) start.ArgumentList.Add(value);
    }

    internal static Task<MediaDevice[]> ListAsync(string path,CancellationToken cancel)
    {
        var start=Helper(path);
        Add(start,"-loglevel","info","-f","dshow","-list_devices","true","-i","dummy");
        return MediaCaptureProcess.Run(start,true,cancel,(stream,_)=>{
            // DirectShow writes its inventory to stderr and normally exits nonzero.
            byte[] data=new byte[256*1024];
            int count=stream.ReadAtLeast(data,data.Length,false);
            if(count==data.Length) throw new InvalidDataException("FFmpeg returned an oversized device list.");
            return ParseDevices(Encoding.UTF8.GetString(data,0,count));
        });
    }

    static bool ValidId(string id)=>id.Length is >8 and <=2048 && id.StartsWith("@device_",StringComparison.Ordinal)
        && !id.Any(c=>c is ':' or '"' or '\uFFFD' || char.IsControl(c));

    internal static MediaDevice[] ParseDevices(string listing)
    {
        // Bind an alternative ID only to its immediately preceding typed display entry.
        // Friendly names alone can silently point to a different device after unplugging.
        var found=new List<MediaDevice>();
        string? name=null,deviceLabel=null;
        bool inventory=false;
        string[] types=[];
        using var reader=new StringReader(listing);
        while(reader.ReadLine() is {} line)
        {
            int labelEnd=line.IndexOf(']');
            // FFmpeg 9.1 logs the device inventory under the first input context.
            // Older versions use the DirectShow context itself.
            if(labelEnd<=0 || !(line.StartsWith("[dshow @ ",StringComparison.Ordinal) ||
                                line.StartsWith("[in#0 @ ",StringComparison.Ordinal)))
            {
                name=null;
                continue;
            }
            string label=line[..(labelEnd+1)];
            string value=line[(labelEnd+1)..].Trim();
            if(value.StartsWith("Could not enumerate ",StringComparison.Ordinal))inventory=true;
            const string alternative="Alternative name \"";
            if(name!=null && label==deviceLabel && value.StartsWith(alternative,StringComparison.Ordinal) && value.EndsWith('"') && value.Length>alternative.Length)
            {
                string id=value[alternative.Length..^1];
                if(ValidId(id))
                {
                    if(types.Contains("video"))found.Add(new(MediaKind.Video,name,id));
                    if(types.Contains("audio"))found.Add(new(MediaKind.Audio,name,id));
                }
            }
            name=null;
            if(!value.StartsWith('"') || !value.EndsWith(')'))continue;
            int end=value.LastIndexOf("\" (",StringComparison.Ordinal);
            if(end is <2 or >257 || value[1..end].Any(char.IsControl))continue;
            name=value[1..end];
            deviceLabel=label;
            inventory=true;
            types=value[(end+3)..^1].Split(',',StringSplitOptions.TrimEntries);
        }
        var unique=found.GroupBy(d=>(d.Kind,d.Id)).Where(g=>g.Count()==1).Select(g=>g.Single());
        var result=new List<MediaDevice>();
        foreach(var group in unique.GroupBy(d=>(d.Kind,d.Name)))
        {
            if(group.Count()==1)result.Add(group.Single());
            else
            {
                int ordinal=0;
                foreach(var d in group.OrderBy(d=>d.Id,StringComparer.Ordinal))
                    result.Add(d with {Name=$"{d.Name} ({++ordinal})"});
            }
        }
        if(!inventory)
            throw new InvalidDataException("FFmpeg could not list devices. Check that the selected build includes DirectShow.");
        return result.ToArray();
    }

    internal static Task RunAsync(string path,MediaDevice device,MediaClock clock,Action<MediaSample> emit,CancellationToken cancel,
        MediaProfile? settings=null)
    {
        var profile=settings??new();
        return Capture(PrepareDevice(path,device,profile),device.Kind,clock,emit,cancel,profile);
    }

    internal static ProcessStartInfo PrepareDevice(string path,MediaDevice device,MediaProfile profile)
    {
        profile.Validate();
        if(!ValidId(device.Id) || device.Kind is not (MediaKind.Video or MediaKind.Audio))
            throw new ArgumentException("Refresh the device list and select a camera or microphone.");
        bool video=device.Kind==MediaKind.Video;
        var start=Helper(path);
        Add(start,"-loglevel","error","-f","dshow","-probesize","32","-analyzeduration","1");
        if(video)
        {
            Add(start,"-rtbufsize","16M","-threads","1");
            if(profile.InputSize is {} size)Add(start,"-video_size",size,"-framerate","30");
        }
        else Add(start,"-audio_buffer_size","100");
        Add(start,"-i",(video?"video=":"audio=")+device.Id);
        return start;
    }

    // Fixed test signals are separate from physical-device selection. Red and tone
    // occupy the first half of each two-second cycle. Blue and silence follow.
    internal static Task SimulateAsync(string path,MediaKind kind,MediaClock clock,Action<MediaSample> emit,CancellationToken cancel,
        MediaProfile? settings=null)
    {
        var profile=settings??new();
        profile.Validate();
        var start=Helper(path);
        Add(start,"-loglevel","error","-re","-readrate_initial_burst","0.001","-f","lavfi","-i",
            kind==MediaKind.Video
                ? $"color=c=blue:s={profile.Width}x{profile.Height}:r={profile.Fps},drawbox=color=red:t=fill:enable='lt(mod(t,2),1)'"
                : "aevalsrc='0.25*sin(2*PI*440*t)*lt(mod(t,2),1)':s=16000:n=1600");
        return Capture(start,kind,clock,emit,cancel,profile);
    }

    static Task Capture(ProcessStartInfo start,MediaKind kind,MediaClock clock,Action<MediaSample> emit,CancellationToken cancel,
        MediaProfile profile)
    {
        bool video=kind==MediaKind.Video;
        if(video)
        {
            // At most one real image per source-time interval. Never generate
            // duplicate images to fill in for a stalled camera.
            string size=$"{profile.Width}:{profile.Height}";
            string filter=$"select='isnan(prev_selected_t)+gt(floor(t*{profile.Fps}+0.00001),floor(prev_selected_t*{profile.Fps}+0.00001))',"+
                $"scale={size}:force_original_aspect_ratio=decrease:force_divisible_by=2,pad={size}:(ow-iw)/2:(oh-ih)/2,setsar=1,format=yuvj420p";
            Add(start,"-an","-vf",filter,"-fps_mode","passthrough","-threads","1","-c:v","mjpeg","-q:v",
                profile.Quality.ToString(CultureInfo.InvariantCulture),"-f","mpjpeg");
        }
        else Add(start,"-vn","-ac","1","-ar","16000","-c:a","pcm_s16le","-f","s16le");
        Add(start,"-flush_packets","1","pipe:1");
        return MediaCaptureProcess.Run<bool>(start,false,cancel,(stream,reset)=>{
            var timeline=new MediaTimeline(kind,1000/profile.Fps);
            using var input=new BufferedStream(stream,16384);
            while(true)
            {
                cancel.ThrowIfCancellationRequested();
                byte[] data=ReadBlock(input,kind);
                var (utc,revision)=clock.Read();
                if(!video)profile.AdjustPcm(data);
                cancel.ThrowIfCancellationRequested();
                if(timeline.Stamp(utc,revision,data) is {} sample)
                {
                    reset();
                    emit(sample);
                }
            }
        });
    }

    internal static byte[] ReadBlock(Stream input,MediaKind kind)
    {
        if(kind==MediaKind.Audio)
        {
            byte[] pcm=new byte[PcmBlock];
            input.ReadExactly(pcm);
            return pcm;
        }
        string boundary=Line(input);
        if(boundary.Length==0)boundary=Line(input);
        const string prefix="Content-length: ";
        if(boundary!="--ffmpeg" || !Line(input).Equals("Content-type: image/jpeg",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid FFmpeg camera stream.");
        string header=Line(input);
        if(!header.StartsWith(prefix,StringComparison.OrdinalIgnoreCase) ||
            !int.TryParse(header.AsSpan(prefix.Length),NumberStyles.None,CultureInfo.InvariantCulture,out int size) ||
            size is <4 or >MaxJpeg || Line(input).Length!=0)
            throw new InvalidDataException("Invalid camera frame or JPEG over 384 KiB. Reduce picture size or quality and retry.");
        byte[] image=new byte[size];
        input.ReadExactly(image);
        if(image[0]!=255 || image[1]!=216 || image[^2]!=255 || image[^1]!=217)
            throw new InvalidDataException("Incomplete JPEG from the camera.");
        return image;
    }

    static string Line(Stream input)
    {
        Span<byte> bytes=stackalloc byte[128];
        for(int i=0;i<bytes.Length;i++)
        {
            int b=input.ReadByte();
            if(b<0)throw new EndOfStreamException();
            if(b=='\n' && i>0 && bytes[i-1]=='\r')return Encoding.ASCII.GetString(bytes[..(i-1)]);
            bytes[i]=(byte)b;
        }
        throw new InvalidDataException("Oversized camera header.");
    }
}
