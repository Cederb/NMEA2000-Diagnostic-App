using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MainForm
{
    internal const string ExampleDatabase = """
        {
          "Version": 1,
          "PGNs": [
            {
              "PGN": 130999,
              "Id": "demoCabinMonitor",
              "Description": "Synthetic cabin monitor",
              "Notes": "Example format only. Replace with your own verified definitions.",
              "Type": "Single",
              "Length": 8,
              "Fields": [
                { "Name": "Device code", "BitOffset": 0, "BitLength": 16, "Match": 39679 },
                { "Name": "Zone", "BitOffset": 16, "BitLength": 8, "Key": true },
                { "Name": "Temperature", "BitOffset": 24, "BitLength": 16,
                  "Signed": true, "Resolution": 0.01, "Unit": "°C", "UnknownValue": 32767 },
                { "Name": "Fan", "BitOffset": 40, "BitLength": 2,
                  "Labels": { "0": "Off", "1": "On" }, "UnknownValue": 3 }
              ]
            }
          ]
        }
        """;

    internal Form DatabaseDialog()
    {
        var dialog=EvidenceDialog("Custom PGN database · JSON",850,610);
        dialog.Name="database";
        bool editable=databasePath!=null && !IsOpen && !IsRecording && timeline==null &&
            !advancing && !busy && archive==null && !closing;
        var active=Canboat.Custom;
        var description=new Label
        {
            AutoSize=false,Dock=DockStyle.Top,Height=Font.Height*3,UseMnemonic=false,
            Text=(active==null ? "Built-in catalog active." :
                $"{active.Entries.Count} custom {(active.Entries.Count==1 ? "definition" : "definitions")} active · revision {active.Revision}.") +
                (editable ? " Apply replaces the complete custom layer for future sessions." :
                    " Disconnect and close replay before applying changes.") +
                "\r\nBit offsets start at zero in the assembled payload. Validate checks the layout against installed decoders."
        };
        var editor=new TextBox
        {
            Name="databaseEditor",AccessibleName="Custom database JSON",Multiline=true,WordWrap=false,
            MaxLength=1024*1024,AcceptsTab=false,AcceptsReturn=true,ScrollBars=ScrollBars.Both,
            Font=new Font(FontFamily.GenericMonospace,9.5f),BackColor=style.Surface,ForeColor=style.Ink,
            Dock=DockStyle.Fill,PlaceholderText="Open a JSON file or choose Example to start.",
            Text=(active?.Json ?? "").ReplaceLineEndings()
        };
        var result=new TextBox
        {
            Name="databaseResult",AccessibleName="Database validation results",ReadOnly=true,
            Multiline=true,ScrollBars=ScrollBars.Vertical,Dock=DockStyle.Bottom,Height=Font.Height*5,
            BackColor=style.Surface,ForeColor=style.Ink
        };
        var top=ViewUi.Tools("databaseFiles");
        var bottom=ViewUi.Tools("databaseActions");
        bottom.Dock=DockStyle.Bottom;
        bottom.Padding=new Padding(0,8,0,0);
        dialog.Controls.AddRange([editor,result,bottom,top,description]);

        CustomDatabase? candidate=null;
        var apply=ViewUi.Button("applyDatabase","Apply database",()=>{
            if (!editable || candidate==null) return;
            Try(()=>{
                CustomDatabase.Install(candidate,databasePath!);
                Message($"Custom PGNs applied · {candidate.Entries.Count} {(candidate.Entries.Count==1 ? "definition" : "definitions")} · {candidate.Revision}");
                dialog.DialogResult=DialogResult.OK;
            });
        });
        var save=ViewUi.Button("saveDatabase","Save copy…",()=>{
            if (candidate==null) return;
            using var picker=new SaveFileDialog { Filter="JSON database|*.json",FileName="custom-pgns.json" };
            if (picker.ShowDialog(dialog)!=DialogResult.OK) return;
            Try(()=>{
                if (string.Equals(picker.FileName,databasePath,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Choose another location for the copy. Use Apply to update the installed file.");
                candidate.Export(picker.FileName);
                result.Text="Saved a copy to "+picker.FileName;
            });
        });
        var restore=ViewUi.Button("restoreDatabase","Restore built-ins",()=>{
            if (MessageBox.Show(dialog,"Remove the installed custom database? Your imported source file is unchanged.",
                "Restore built-ins",MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)!=DialogResult.OK) return;
            Try(()=>{
                CustomDatabase.Install(null,databasePath!);
                Message("Custom definitions removed. Built-in catalog active.");
                dialog.DialogResult=DialogResult.OK;
            });
        });
        restore.Enabled=editable && File.Exists(databasePath);
        var close=ViewUi.Button("closeDatabase","Cancel",dialog.Close);
        dialog.CancelButton=close;
        bottom.Controls.AddRange([apply,save,restore,close]);

        void Try(Action action)
        {
            try { action(); }
            catch(Exception e)
            {
                result.ForeColor=style.Warn;
                result.Text=e.Message+"\r\nThe installed database has not changed.";
            }
        }
        void Changed()
        {
            candidate=null;
            apply.Enabled=save.Enabled=false;
            result.ForeColor=style.Ink;
            result.Text="Validate to preview the definitions before saving or applying them.";
        }
        void ValidateJson()
        {
            Changed();
            Try(()=>{
                candidate=CustomDatabase.Parse(editor.Text);
                result.Text=$"Valid · {candidate.Entries.Count} {(candidate.Entries.Count==1 ? "definition" : "definitions")} · revision {candidate.Revision}\r\n"+
                    string.Join("\r\n",candidate.Entries.Select(e=>$"{e.Pgn}   {e.Description}   ·   {e.Transport}   ·   {e.Size} bytes   ·   {e.Fields}"));
                apply.Enabled=editable;
                save.Enabled=true;
            });
        }
        editor.TextChanged+=(_,_)=>Changed();
        top.Controls.AddRange([
            ViewUi.Button("importDatabase","Open JSON…",()=>{
                using var picker=new OpenFileDialog { Filter="JSON database|*.json|All files|*.*" };
                if (picker.ShowDialog(dialog)!=DialogResult.OK) return;
                Changed();
                Try(()=>{
                    editor.Text=CustomDatabase.Read(picker.FileName).Json.ReplaceLineEndings();
                    ValidateJson();
                });
            }),
            ViewUi.Button("exampleDatabase","Example",()=>{
                editor.Text=ExampleDatabase.ReplaceLineEndings();
                ValidateJson();
            }),
            ViewUi.Button("reloadDatabase","Reload active",()=>{
                editor.Text=(Canboat.Custom?.Json ?? "").ReplaceLineEndings();
                if (Canboat.Custom!=null) ValidateJson();
            }),
            ViewUi.Button("validateDatabase","Validate",ValidateJson)
        ]);
        ViewUi.StyleTools(top,style);
        ViewUi.StyleTools(bottom,style);
        Changed();
        if (active!=null) ValidateJson();
        return dialog;
    }
}
