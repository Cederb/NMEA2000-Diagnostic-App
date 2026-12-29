using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal static class HomeTests
{
    internal static void Run()
    {
        using var form=new MainForm(loadSettings:false)
            {ShowInTaskbar=false,StartPosition=FormStartPosition.Manual,Location=new Point(-27000,-27000)};
        Exception? error=null;
        form.Shown+=(_,_)=>form.BeginInvoke(new Action(()=>
        {
            try{Exercise(form);}
            catch(Exception e){error=e;}
            finally{form.Close();}
        }));
        Application.Run(form);
        if(error!=null)throw new Exception("Home workflow failed",error);
    }

    static void Exercise(MainForm form)
    {
        var views=(DiagnosticViews)form.Controls.Find("diagnosticViews",true).Single();
        Button Button(string id)=>(Button)form.Controls.Find(id,true).Single();
        void Capture(Form target,string name)
        {
            Application.DoEvents();
            using var image=new Bitmap(target.Width,target.Height);
            target.DrawToBitmap(image,new Rectangle(Point.Empty,target.Size));
            image.Save(Path.Combine(Runner.OutputDirectory,"home-"+name+".png"),ImageFormat.Png);
        }
        foreach(var size in new[]{new Size(950,640),new Size(1100,700),new Size(1320,840),new Size(form.Px(1250),form.Px(800))})
        {
            form.Size=size;
            Capture(form,size.Width.ToString());
            foreach(string panel in new[]{"toolbar","adapterSetup"})
            {
                var tools=(FlowLayoutPanel)form.Controls.Find(panel,true).Single();
                foreach(Control item in tools.Controls)
                    if(item.Visible && !tools.ClientRectangle.Contains(item.Bounds))
                        throw new Exception($"Toolbar clipped {item.Name} {item.Bounds} in {tools.ClientRectangle} at {size} {form.DeviceDpi} DPI");
            }
            if(!Button("findTask").CanSelect || !Button("tools").CanSelect)throw new Exception("Task launcher or Tools hidden");
            var actions=new[]{"startAdapter","openCsv","connectAdapter","startSettings","startMarine","startVessel",
                "startFiles","startEngines","startBattery","startCatalog","startAgent","startBench"}.Select(Button).ToArray();
            foreach(var b in actions)
            {
                if(!b.CanSelect || !b.Parent!.ClientRectangle.Contains(b.Bounds) || b.Height<form.Font.Height ||
                    actions.Any(other=>b!=other && b.Bounds.IntersectsWith(other.Bounds)))
                    throw new Exception($"Unusable home action {b.Name} {b.Bounds} at {size} {form.DeviceDpi} DPI");
            }
        }
        var port=(ComboBox)form.Controls.Find("Port",true).Single();
        var baud=(ComboBox)form.Controls.Find("Baud",true).Single();
        port.Items.Add("UCAN A123BC");
        port.SelectedIndex=port.Items.Count-1;
        Capture(form,"ucan");
        if(baud.Visible || baud.Enabled || !Button("connect").Enabled)throw new Exception("UCAN serial controls");
        port.Items.Add("TCP 192.168.0.7:20001");
        port.SelectedIndex=port.Items.Count-1;
        Capture(form,"gateway");
        if(form.Controls.Find("Mode",true).Single().Visible || baud.Visible)throw new Exception("Gateway displayed physical CAN mode");
        port.SelectedIndex=0;
        if(!baud.Visible || !baud.Enabled)throw new Exception("Serial controls not restored");
        views.SetPreferences(true,true);
        Capture(form,"dark");
        views.SetPreferences(false,true);
        using var finder=form.CreateFinder();
        finder.Show(form);
        Capture(finder,"find");
        var search=(TextBox)finder.Controls.Find("taskSearch",true).Single();
        var launch=(Button)finder.Controls.Find("openTask",true).Single();
        foreach(var (term,expected) in new[]{("gateway","Gateways"),("mcp","AI sharing"),
            ("serial workshop","Serial workshop"),("find input","Find input"),("PCAN","Select CAN adapter"),("Kvaser","Select CAN adapter"),("SLCAN","Select CAN adapter"),("UCAN","Select CAN adapter"),("fysetc","Select CAN adapter"),("test bench","Test bench"),("gauge","Test bench"),
            ("JK demo","Battery demo"),("engine demo","Engine demo"),("127250","Find PGN 127250"),
            ("PGN 127250","Find PGN 127250"),("service report","Commissioning"),("zzzzzzz",null),("raw traffic","Raw traffic")})
        {
            search.Text=term;
            if(finder.Selection?.Title!=expected || launch.Enabled!=(expected!=null))
                throw new Exception($"Task search '{term}' gave '{finder.Selection?.Title}' instead of '{expected}'");
        }
        foreach(var (term,expected) in new[]{("engine","J1939 engines"),("NMEA0183","Marine diagnostics"),
            ("0183","Marine diagnostics"),("1939","J1939 engines"),("tank","Vessel systems"),("wind","Vessel systems")})
        {
            search.Text=term;
            if(finder.Selection?.Title!=expected)throw new Exception($"'{term}' selected '{finder.Selection?.Title}' instead of '{expected}'");
        }
        search.Text="compare recordings";
        if(launch.Enabled || finder.Selection?.Blocked==null)throw new Exception("Replay action should be blocked");
        search.Text="raw traffic";
        finder.Selection!.Open();
        if(views.ActiveView!="traffic")throw new Exception("Launcher failed to navigate");
        finder.Close();
        form.BeginInvoke(new Action(()=>
        {
            var modal=Application.OpenForms.OfType<MainForm.TaskFinder>().Single();
            try
            {
                ((TextBox)modal.Controls.Find("taskSearch",true).Single()).Text="graphs";
                ((Button)modal.Controls.Find("openTask",true).Single()).PerformClick();
            }
            finally{if(modal.DialogResult==DialogResult.None)modal.DialogResult=DialogResult.Cancel;}
        }));
        Button("findTask").PerformClick();
        if(views.ActiveView!="plots")throw new Exception("Find task did not open the chosen view");
    }
}
