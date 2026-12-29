using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Windows.Forms;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class FFmpegBundleTests
{
    static string Hash(ZipArchive zip,string name)
    {
        using var entry=zip.GetEntry(name)!.Open();
        return Convert.ToHexString(SHA256.HashData(entry));
    }

    internal static void Run()
    {
        string root=Directory.CreateDirectory(Path.Combine(Runner.OutputDirectory,"blank user profile")).FullName;
        string export=Path.Combine(root,FFmpegBundle.FileName);
        FFmpegBundle.Export(export);
        try {FFmpegBundle.Export(export);throw new Exception("Replaced an existing export");}
        catch(IOException){}
        using(var zip=ZipFile.OpenRead(export))
        {
            string[] contents=["NOTICE.txt","REBUILD.txt","COPYING.LGPLv2.1","COPYING.GPLv3",
                "COPYING.MinGW-w64-runtime.txt","COPYING.RUNTIME","LICENSE.md","IJG-NOTICES.txt",
                "ffmpeg-9.1.tar.xz","ffmpeg-9.1.tar.xz.asc","ffmpeg-devel.asc","ffmpeg.exe","build-static.sh",
                "SHA256SUMS","BUILD.txt","WINDOWS-IMPORTS.txt"];
            Check(contents.Order().SequenceEqual(zip.Entries.Select(e=>e.FullName).Order()),"Unexpected bundled file or missing notice");
            Check(Hash(zip,"ffmpeg.exe")==FFmpegBundle.Digest,"Unreviewed CLI");
            Check(Hash(zip,"ffmpeg-9.1.tar.xz")=="1A4D394AE63D190A526CD052EB4415C156B5C5E2DF37EFAB41A7DE0B8FDE2433","Wrong corresponding source");
            Check(FFmpegBundle.ReadText("COPYING.LGPLv2.1").Contains("GNU LESSER GENERAL PUBLIC LICENSE"),"Missing license");
            foreach(string item in FFmpegBundle.ReadText("SHA256SUMS").Split('\n',StringSplitOptions.RemoveEmptyEntries))
                Check(item[..64].Equals(Hash(zip,item[66..]),StringComparison.OrdinalIgnoreCase),"Package checksum "+item[66..]);
        }
        // Two starting desktops can populate the same fresh cache simultaneously.
        var paths=new string[4];
        Parallel.For(0,paths.Length,i=>paths[i]=FFmpegBundle.Prepare(root));
        string path=paths[0];
        Check(paths.All(p=>p==path)&&path.StartsWith(root)&&Directory.GetFiles(Path.GetDirectoryName(path)!).Length==1,"Cache race");
        using(var pin=FFmpegBundle.LockImage(path))Check(pin!=null,"Missing verified launch handle");
        File.WriteAllBytes(path,[0,1,2]);
        try {using var stale=FFmpegBundle.LockImage(path);throw new Exception("Modified CLI was not rejected");}
        catch(InvalidDataException){}
        try {FFmpegBundle.Prepare(root);throw new Exception("Modified CLI was reused");}
        catch(InvalidDataException){}

        using var owner=new Form();
        using var dialog=new FFmpegNotice(owner,ViewStyle.For(false));
        dialog.ShowInTaskbar=false;dialog.StartPosition=FormStartPosition.Manual;dialog.Location=new(-26000,-26000);
        dialog.Show();dialog.Refresh();
        var terms=dialog.Controls.Find("ffmpegLicense",true).Single();
        Check(terms.Text.Contains("LGPL-2.1-or-later")&&terms.Text.Contains("END OF TERMS AND CONDITIONS")&&
            dialog.Controls.Find("ffmpegExport",true).Single().Visible,"Incomplete license or hidden export");
        VesselWorkspaceTests.Render(dialog,"preview54-license");
        dialog.Close();
    }
}
