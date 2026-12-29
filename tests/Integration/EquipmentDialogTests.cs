using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using static Nmea.Diagnostics.EquipmentRegisterTests;
using static Nmea.Diagnostics.ProtocolTrace;

namespace Nmea.Diagnostics;

internal static class EquipmentDialogTests
{
    static T Find<T>(Control form,string id) where T:Control=>(T)form.Controls.Find("equipment"+id,true).Single();
    static void Press(Control form,string id)=>Find<Button>(form,id).PerformClick();

    static void Render(Form form,string name)
    {
        using var bitmap=new Bitmap(form.Width,form.Height);
        form.DrawToBitmap(bitmap,new Rectangle(Point.Empty,form.Size));
        bitmap.Save(Path.Combine(Runner.OutputDirectory,name+".png"),ImageFormat.Png);
    }

    static DialogResult Open(EquipmentDialog form,Action<EquipmentDialog> exercise)
    {
        using(form)
        {
            form.ShowInTaskbar=false;
            form.StartPosition=FormStartPosition.Manual;
            form.Location=new(-30000,-30000);
            Exception? failure=null;
            form.Shown+=(_,_)=>form.BeginInvoke(new Action(()=>
            {
                try { exercise(form); }
                catch(Exception e) { failure=e; }
                finally { if(form.DialogResult==DialogResult.None) form.Close(); }
            }));
            var result=form.ShowDialog();
            if(failure!=null) throw failure;
            return result;
        }
    }

    static void Run()
    {
        var path=Path.Combine(Runner.OutputDirectory,"dialog-inventory.json");
        var register=new EquipmentRegister();
        register.Observe(Sample(),"nmea2000",[Depth()]);
        var result=Open(new(register,path,ViewStyle.For(false),"Seabird",true),form=>
        {
            var tree=Find<TreeView>(form,"Tree");
            var nickname=Find<TextBox>(form,"Nickname");
            var search=Find<TextBox>(form,"Search");
            Require(tree.Nodes.Count==1 && tree.Nodes[0].Nodes.Count==2 &&
                Find<Label>(form,"Status").Text.Contains("replay"),"Network grouping and explicit replay warning");
            tree.SelectedNode=tree.Nodes[0];
            Require(!nickname.Visible && Find<DataGridView>(form,"Details").Rows.Count==2,
                "Selecting a logical network shows all matching devices without editing one");
            search.Text="128267";
            Require(tree.Nodes[0].Nodes.Count==1 && !nickname.ReadOnly,"Find confirmed device by PGN");
            nickname.Text="Forward depth";
            Find<TextBox>(form,"Location").Text="Forward cabin";
            search.Text="Unclaimed";
            Require(nickname.ReadOnly && !Find<Button>(form,"Journal").Enabled,"Temporary source has no durable edits");
            search.Text="Forward";
            Require(nickname.Text=="Forward depth","Changing search preserves staged edits");
            search.Clear();
            Render(form,"equipment");
            Press(form,"Signals");
            var details=Find<DataGridView>(form,"Details");
            Require(details.Rows.Cast<DataGridViewRow>().Any(r=>r.Cells[1].Value is string s && s.Contains("Water depth")),
                "Linked measurements visible in inventory");
            Press(form,"Journal");
            Find<TextBox>(form,"Notes").Text="Beside the speed sensor";
            Find<TextBox>(form,"Service").Text="2026-01-15    Cleaned transducer";
            Require(register.Alias(Id)==null && !File.Exists(path),"Only explicit save persists edits");
            Press(form,"Save");
        });
        Require(result==DialogResult.OK && register.Alias(Id)=="Forward depth","Apply saved dialog edits");
        register=EquipmentRegister.Load(path);
        Require(register.Items.Single().Notes=="Beside the speed sensor","Service notes persist");
        result=Open(new(register,path,ViewStyle.For(true),"Seabird"),form=>
        {
            Require(Find<Label>(form,"Detail").Text.Contains("Saved only"),"Offline identity remains accessible");
            form.Size=form.MinimumSize;
            Press(form,"Journal");
            Render(form,"equipment-service");
            Require(Find<TextBox>(form,"Service").Height>=form.Font.Height*2,"Service history usable at minimum size");
            Find<TextBox>(form,"Nickname").Text="Discard me";
            Press(form,"Cancel");
        });
        Require(result==DialogResult.Cancel && register.Alias(Id)=="Forward depth","Cancel leaves committed inventory alone");
        result=Open(new(register,null,ViewStyle.For(true)),form=>
        {
            Require(!Find<Button>(form,"Save").Visible,"Session-only mode cannot save equipment");
            Find<TextBox>(form,"Nickname").Text="Local change";
            Press(form,"Apply");
        });
        Require(result==DialogResult.OK && register.Alias(Id)=="Local change" &&
            EquipmentRegister.Load(path).Alias(Id)=="Forward depth","Session edits leave stored inventory intact");
        Open(new(new EquipmentRegister(),path,ViewStyle.For(false)),form=>
        {
            Require(!Find<Button>(form,"Save").Enabled && !Find<Button>(form,"Apply").Enabled,
                "Empty inventory disables edits");
            Press(form,"Cancel");
        });
    }
}
