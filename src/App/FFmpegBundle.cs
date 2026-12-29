using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;

namespace Nmea.Diagnostics;

// This is a separate redistributable program. We exchange only ordinary CLI
// arguments and media pipes. No FFmpeg library is loaded into the desktop.
internal static class FFmpegBundle
{
    internal const string Version="9.1";
    internal const string FileName="ffmpeg-9.1-lgpl-win-x64.zip";
    static Assembly Assembly=>typeof(FFmpegBundle).Assembly;
    internal static readonly string Digest=Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
        .Single(x=>x.Key=="FFmpegCliSha256").Value!;
    static Stream Package()=>Assembly.GetManifestResourceStream(FileName)
        ??throw new InvalidDataException("This build is missing the FFmpeg package.");

    internal static void Export(string path)
    {
        if(!string.Equals(Path.GetExtension(path),".zip",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a new .zip file.");
        using var source=Package();
        using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        source.CopyTo(output);
    }

    internal static string ReadText(string name)
    {
        using var archive=new ZipArchive(Package(),ZipArchiveMode.Read);
        using var reader=new StreamReader(archive.GetEntry(name)!.Open());
        return reader.ReadToEnd();
    }

    static void CheckDirectory(string path)
    {
        if(!Path.IsPathFullyQualified(path)||!char.IsAsciiLetter(path[0])||path[1]!=':'||
            new DriveInfo(path[..3]).DriveType!=DriveType.Fixed)
            throw new IOException("Bundled capture needs a local user data folder.");
        for(var dir=new DirectoryInfo(path);dir!=null;dir=dir.Parent)
            if(dir.Exists&&(dir.Attributes&FileAttributes.ReparsePoint)!=0)
                throw new IOException("The FFmpeg cache cannot use redirected directories.");
    }

    // Only the published digest-named cache is trusted implicitly. A replacement
    // build is always an explicit file-picker choice, never discovered in PATH.
    internal static string Prepare(string? localData=null)
    {
        string root=localData??Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string folder=Path.Combine(root,"NMEA2000Diagnostics","Media",Digest);
        CheckDirectory(folder);
        Directory.CreateDirectory(folder);
        CheckDirectory(folder);
        string file=Path.Combine(folder,"ffmpeg.exe");
        if(!File.Exists(file))
        {
            string pending=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
            using var archive=new ZipArchive(Package(),ZipArchiveMode.Read);
            using var source=archive.GetEntry("ffmpeg.exe")!.Open();
            try
            {
                using(var output=new FileStream(pending,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    source.CopyTo(output);
                using(CheckFile(pending)){}
                try {File.Move(pending,file);}
                catch(IOException) when(File.Exists(file)){} // Another instance finished first.
            }
            finally {if(File.Exists(pending))File.Delete(pending);}
        }
        using(CheckFile(file)){}
        return file;
    }

    static FileStream CheckFile(string file)
    {
        if((File.GetAttributes(file)&FileAttributes.ReparsePoint)!=0)
            throw new InvalidDataException("The bundled helper must be a regular file.");
        var handle=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
        try
        {
            if(handle.Length is <=0 or >64*1024*1024 || Convert.ToHexString(SHA256.HashData(handle))!=Digest)
                throw new InvalidDataException("Bundled FFmpeg failed verification. Remove the damaged cached copy or select a trusted replacement.");
            return handle;
        }
        catch {handle.Dispose();throw;}
    }

    // Hold the verified image read-only through CreateProcess, including when
    // the operator started recording long after listing the devices.
    internal static FileStream? LockImage(string executable)
    {
        var dir=Path.GetDirectoryName(executable);
        if(!string.Equals(Path.GetFileName(dir),Digest,StringComparison.OrdinalIgnoreCase))return null;
        CheckDirectory(dir!);
        return CheckFile(executable);
    }
}
