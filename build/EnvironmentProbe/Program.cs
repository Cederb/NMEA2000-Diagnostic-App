using System;
using System.Windows.Forms;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        ApplicationConfiguration.Initialize();
        using var form = new Form { ShowInTaskbar = false, Opacity = 0 };
        using var timer = new Timer { Interval = 20 };
        var fired = false;
        timer.Tick += (_, _) =>
        {
            fired = form.IsHandleCreated;
            timer.Stop();
            form.Close();
        };
        timer.Start();
        Application.Run(form);
        return fired && form.IsDisposed ? 0 : 1;
    }
}
