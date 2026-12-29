using System;
using System.Diagnostics;
using System.Linq;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal static class Runner
{
    internal static string OutputDirectory { get; private set; } = "";

    [STAThread]
    static int Main(string[] args)
    {
        string destination = args.Length>0 && !args[0].StartsWith("--",StringComparison.Ordinal)
            ? args[0]
            : Path.Combine(AppContext.BaseDirectory,"runs",Guid.NewGuid().ToString("N"));
        OutputDirectory=Directory.CreateDirectory(destination).FullName;
        // Never block unattended verification on a WinForms exception dialog.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Console.WriteLine($"Test output {OutputDirectory}");
        if (args.Contains("--logical-dpi"))
        {
            // Exercise the 96-DPI logical layout in this test process only.
            // No display configuration changes, and no effect on the shipping app.
            Application.SetHighDpiMode(HighDpiMode.DpiUnaware);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using var probe=new Form();
            Console.WriteLine($"Logical layout check at {probe.DeviceDpi} DPI");
            if (probe.DeviceDpi!=96) throw new InvalidOperationException("96 DPI virtualization unavailable");
        }
        else ApplicationConfiguration.Initialize();
        var selected=args.Where(a=>a.StartsWith("--suite=",StringComparison.Ordinal)).Select(a=>a[8..]).ToHashSet();
        var cases = Assembly.GetExecutingAssembly().GetTypes()
            .Where(t=>selected.Count==0 || selected.Contains(t.Name))
            .Where(t => t.Name.EndsWith("Tests", StringComparison.Ordinal))
            .Where(t => args.Contains("--load") || !t.Name.Contains("LoadTests"))
            .Select(t => t.GetMethod("Run", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, Type.EmptyTypes))
            .OfType<MethodInfo>().OrderBy(m => m.DeclaringType!.Name).ToList();
        if(selected.Count>0 && cases.Count!=selected.Count) throw new ArgumentException("Selected test suite unavailable.");
        var failures = 0;
        foreach (var test in cases)
        {
            var watch = Stopwatch.StartNew();
            try
            {
                if (test.Invoke(null, null) is Task task) task.GetAwaiter().GetResult();
                Console.WriteLine($"PASS {test.DeclaringType!.Name} ({watch.ElapsedMilliseconds} ms)");
            }
            catch (Exception ex)
            {
                failures++;
                Console.Error.WriteLine($"FAIL {test.DeclaringType!.Name}: {ex.GetBaseException()}");
            }
        }
        Console.WriteLine($"{cases.Count} suites, {failures} failures");
        return failures == 0 && cases.Count > 0 ? 0 : 1;
    }
}
