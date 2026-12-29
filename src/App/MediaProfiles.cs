using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nmea.Diagnostics;

// Hardware negotiation stays optional. Many webcams reject requests for a
// particular combination of image size and frame rate.
internal enum CameraInput { Driver, Vga30, Hd30, FullHd30 }

internal sealed record MediaProfile(int Width=640,int Fps=10,int Quality=5,CameraInput Input=CameraInput.Driver,
    int GainDb=0,int DelayMs=0)
{
    internal int Height=>Width*9/16;
    internal bool Valid=>Width is 320 or 640 or 960 && Fps is 8 or 10 or 20 && Quality is 3 or 5 or 9 &&
        Enum.IsDefined(Input) && GainDb is >=-12 and <=24 && DelayMs is >=0 and <=5000;
    internal string? InputSize=>Input switch {
        CameraInput.Vga30=>"640x480",CameraInput.Hd30=>"1280x720",CameraInput.FullHd30=>"1920x1080",_=>null};
    internal void Validate()
    {
        if(!Valid)throw new InvalidDataException("Unsupported capture settings. Reset this profile.");
    }

    // Work on freshly captured PCM, before publication. Digital trim never
    // changes Windows mixer controls and cannot restore a clipped input.
    internal void AdjustPcm(Span<byte> pcm)
    {
        if(GainDb==0)return;
        double scale=Math.Pow(10,GainDb/20d);
        for(int i=0;i<pcm.Length;i+=2)
        {
            double sample=BinaryPrimitives.ReadInt16LittleEndian(pcm[i..])*scale;
            BinaryPrimitives.WriteInt16LittleEndian(pcm[i..],(short)Math.Clamp(Math.Round(sample),short.MinValue,short.MaxValue));
        }
    }
}

// Store one bounded, versioned preference file per selected device. Its key
// distinguishes video and audio pins with the same DirectShow identifier.
// No source names, device addresses, capture paths or grants are persisted.
internal sealed class MediaProfiles(string root)
{
    internal static MediaProfiles Local()=>new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NMEA2000Diagnostics","Media","Profiles"));
    static readonly JsonSerializerOptions format=new(){MaxDepth=4,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow};
    internal string FileFor(MediaDevice device)
    {
        byte[] key=Encoding.UTF8.GetBytes($"{device.Kind}\n{device.Id}");
        return Path.Combine(root,"v1-"+Convert.ToHexString(SHA256.HashData(key))+".json");
    }
    internal MediaProfile? Load(MediaDevice device)
    {
        string path=FileFor(device);
        if(!File.Exists(path))return null;
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
            throw new InvalidDataException("Cannot load a linked media profile.");
        using var file=File.OpenRead(path);
        if(file.Length>2048)throw new InvalidDataException("Invalid media profile size.");
        var profile=JsonSerializer.Deserialize<MediaProfile>(file,format)??throw new InvalidDataException("Empty media profile.");
        profile.Validate();
        return profile;
    }
    internal void Save(MediaDevice device,MediaProfile profile)
    {
        profile.Validate();
        OutputFiles.Write(FileFor(device),file=>file.Write(JsonSerializer.Serialize(profile,format)));
    }
}
