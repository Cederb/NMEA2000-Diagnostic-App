using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        if(args.Length>0 && args[0]=="--mcp")return AgentServer.Start(args);
        if(args.Length>0 && args[0]=="--export-ffmpeg")
        {
            if(args.Length!=2)return 2;
            try {FFmpegBundle.Export(args[1]);return 0;}
            catch(Exception e){Console.Error.WriteLine(e.Message);return 1;}
        }
        bool smoke = Array.Exists(args,a=>a=="--smoke");
        try
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            ApplicationConfiguration.Initialize();
            if(!Array.Exists(args,a=>a=="--single-bus"))
            {
                using var desktop=MarineCentre.Desktop(!smoke);
                if(args.Length==0||args is ["--watch-signin"])
                    desktop.Shown+=(_,_)=>desktop.AutoWatch(args.Length>0);
                if(smoke)desktop.Shown+=(_,_)=>desktop.BeginInvoke(new Action(desktop.Close));
                Application.Run(desktop);
                if(!smoke)return 0;
            }
            using var form = new MainForm(smoke);
            Application.Run(form);
            return smoke && !form.SmokePassed ? 2 : 0;
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(Path.Combine(Path.GetTempPath(),"NMEA2000Diagnostics-preview-error.log"),ex.ToString()); }
            catch { }
            if (!smoke) MessageBox.Show(ex.Message,"NMEA 2000 Diagnostics",MessageBoxButtons.OK,MessageBoxIcon.Error);
            return 1;
        }
    }
}
