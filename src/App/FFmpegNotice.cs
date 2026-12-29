using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed class FFmpegNotice : Form
{
    internal static void ShowFor(Form owner,ViewStyle style)
    {
        using var dialog=new FFmpegNotice(owner,style);
        dialog.ShowDialog(owner);
    }

    internal FFmpegNotice(Form owner,ViewStyle style)
    {
        Name="ffmpegNotice";Text="FFmpeg license and source";
        AutoScaleMode=AutoScaleMode.Dpi;Font=owner.Font;
        StartPosition=FormStartPosition.CenterParent;
        BackColor=style.Background;ForeColor=style.Ink;
        int P(int n)=>this.Px(n);
        var bounds=Screen.FromControl(owner).WorkingArea;
        ClientSize=new(Math.Min(P(680),bounds.Width-56),Math.Min(P(530),bounds.Height-94));
        MinimumSize=new(Math.Min(P(490),bounds.Width-40),Math.Min(P(360),bounds.Height-62));
        var body=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new(P(16)),RowCount=4,ColumnCount=1};
        body.ColumnStyles.Add(new(SizeType.Percent,100));
        for(int i=0;i<4;i++)body.RowStyles.Add(i==2?new(SizeType.Percent,100):new(SizeType.AutoSize));
        var heading=new Label{AutoSize=true,Font=new Font(Font.FontFamily,13,FontStyle.Bold),
            Text="FFmpeg "+FFmpegBundle.Version+"   ·   LGPL 2.1 or later",ForeColor=style.Accent};
        var summary=new Label{AutoSize=true,Margin=new(0,P(7),0,P(10)),Text=
            "The camera and microphone use a separate program. Save its source code, license, build instructions and static ffmpeg.exe together. To use your own build, open Camera & microphone and choose Change FFmpeg.",UseMnemonic=false};
        var text=new TextBox{Name="ffmpegLicense",Multiline=true,ReadOnly=true,Dock=DockStyle.Fill,
            ScrollBars=ScrollBars.Vertical,BackColor=style.Surface,ForeColor=style.Ink,BorderStyle=BorderStyle.FixedSingle,
            AccessibleName="FFmpeg notices and LGPL license",
            Text=(FFmpegBundle.ReadText("NOTICE.txt")+"\n\n"+FFmpegBundle.ReadText("COPYING.LGPLv2.1")).ReplaceLineEndings("\r\n")};
        var actions=ViewUi.Tools("ffmpegActions");
        actions.Margin=new(0,P(12),0,0);
        var save=ViewUi.Button("ffmpegExport","Save source package…",SavePackage);
        var done=ViewUi.Button("ffmpegClose","Close",Close);
        actions.Controls.AddRange([save,done]);style.StyleButton(save,true);style.StyleButton(done);
        body.Controls.Add(heading,0,0);body.Controls.Add(summary,0,1);body.Controls.Add(text,0,2);body.Controls.Add(actions,0,3);
        body.SizeChanged+=(_,_)=>summary.MaximumSize=new(Math.Max(P(240),body.Width-P(44)),0);
        Controls.Add(body);CancelButton=done;ActiveControl=save;
    }

    void SavePackage()
    {
        using var pick=new SaveFileDialog{Title="Save the complete FFmpeg package as a new file",Filter="ZIP archive|*.zip",
            FileName=FFmpegBundle.FileName,DefaultExt="zip",OverwritePrompt=false};
        pick.FileOk+=(_,e)=>{
            if(!File.Exists(pick.FileName))return;
            e.Cancel=true;
            MessageBox.Show(this,"Choose a new file name. Existing files are never replaced.",Text);
        };
        if(pick.ShowDialog(this)!=DialogResult.OK)return;
        try {FFmpegBundle.Export(pick.FileName);}
        catch(Exception e){MessageBox.Show(this,e.GetBaseException().Message,Text,MessageBoxButtons.OK,MessageBoxIcon.Error);}
    }
}
