using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    WorkshopReportEditor? workshopEditor;

    internal void OpenWorkshopReport()
    {
        if(busy||closing)return;
        if(workshopEditor is {IsDisposed:false})
        {
            workshopEditor.WindowState=FormWindowState.Normal;workshopEditor.Activate();return;
        }
        try
        {
            bool simulated=mode.StartsWith("Simulation",StringComparison.Ordinal)||mode.Contains("Virtual bench");
            var snapshot=WorkshopReport.Capture(run,job,simulated?WorkshopSource.Simulation:
                replay!=null?WorkshopSource.Replay:WorkshopSource.Workspace,serviceChecks,SourceName);
            var media=recordingMedia;
            var paused=replay;
            MediaSample? Frame()
            {
                if(media==null||recordingMedia!=media||replay!=paused||playing||busy||closing||run.Now!=snapshot.Cursor)
                    return null;
                return MediaReview.Current(media,MediaKind.Video,snapshot.Cursor,false);
            }
            bool available=media!=null&&!playing&&paused!=null&&media.Track(MediaKind.Video)!=null;
            workshopEditor=new WorkshopReportEditor(style,snapshot,available?Frame:null);
            workshopEditor.FormClosed+=(_,_)=>workshopEditor=null;
            workshopEditor.Show(this);
        }
        catch(Exception e){Message("Cannot prepare the report. "+e.GetBaseException().Message,true);}
    }
}

internal sealed class WorkshopReportEditor:Form
{
    readonly WorkshopSnapshot snapshot;
    readonly Func<MediaSample?>? readPhoto;
    readonly ViewStyle style;
    readonly TextBox vessel=Entry("reportVessel",160),technician=Entry("reportTechnician",160),reference=Entry("reportReference",160);
    readonly TextBox notes=Entry("reportObservations",16384,true),recommendations=Entry("reportFollowUp",4096,true),
        annotation=Entry("reportAnnotation",1024,true);
    readonly CheckedListBox plots=new(){Name="reportPlots",AccessibleName="Signal plots",CheckOnClick=true,HorizontalScrollbar=true,IntegralHeight=false};
    readonly CheckBox photo=new(){Name="reportPhoto",AutoSize=true,Text="Include paused camera image"};
    readonly Panel editors=new(){Name="privateReportFields",AutoScroll=true,Dock=DockStyle.Fill,Visible=false};
    readonly Panel overview=new(){Name="redactedReportSummary",AutoScroll=true,Dock=DockStyle.Fill};
    readonly ComboBox scope=ViewUi.Choice("reportScope",190,"Redacted","Private details");
    readonly Label notice=new(){Name="reportNotice",AutoSize=true,UseMnemonic=false};
    readonly Label position=ViewUi.Caption("Page");
    readonly PictureBox paper=new(){Name="reportPreview",Dock=DockStyle.Fill,SizeMode=PictureBoxSizeMode.Zoom,
        AccessibleName="Service report page preview",BackColor=Color.FromArgb(202,214,224)};
    readonly System.Windows.Forms.Timer debounce=new(){Interval=240};
    readonly Button prev,next,html,pdf;
    WorkshopDocument? document;
    WorkshopPage[] pages=[];
    MediaSample? frame;
    int index;
    bool saving;
    int P(int n)=>this.Px(n);
    static TextBox Entry(string name,int max,bool multi=false)=>new(){Name=name,MaxLength=max,Multiline=multi,
        ScrollBars=multi?ScrollBars.Vertical:ScrollBars.None,AcceptsReturn=multi};

    internal WorkshopReportEditor(ViewStyle style,WorkshopSnapshot snapshot,Func<MediaSample?>? readPhoto)
    {
        this.style=style;this.snapshot=snapshot;this.readPhoto=readPhoto;
        Name="workshopReportEditor";Text="Service report   ·   Marine diagnostics";
        StartPosition=FormStartPosition.CenterParent;AutoScaleMode=AutoScaleMode.Dpi;
        Font=new Font("Segoe UI",9.5f);ForeColor=style.Ink;BackColor=style.Background;
        var bounds=Screen.FromPoint(Cursor.Position).WorkingArea;
        ClientSize=new(Math.Min(P(1040),bounds.Width-58),Math.Min(P(740),bounds.Height-94));
        MinimumSize=new(Math.Min(P(780),bounds.Width-42),Math.Min(P(510),bounds.Height-65));
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new(P(12)),ColumnCount=2,RowCount=3};
        layout.ColumnStyles.Add(new(SizeType.Percent,42));layout.ColumnStyles.Add(new(SizeType.Percent,58));
        layout.RowStyles.Add(new(SizeType.AutoSize));layout.RowStyles.Add(new(SizeType.Percent,100));layout.RowStyles.Add(new(SizeType.AutoSize));
        var controls=ViewUi.Tools("reportControls");
        var privacy=ViewUi.Caption("Report contents");
        scope.AccessibleName=privacy.Text;scope.Width=P(157);
        pdf=ViewUi.Button("reportPdf","Save PDF…",()=>_=Save(true));
        html=ViewUi.Button("reportHtml","Save HTML…",()=>_=Save(false));
        controls.Controls.AddRange([privacy,scope,pdf,html]);ViewUi.StyleTools(controls,style);style.StyleButton(pdf,true);
        layout.Controls.Add(controls,0,0);layout.SetColumnSpan(controls,2);
        var scroll=editors;
        scroll.Padding=new(0,0,P(10),0);
        var fields=new TableLayoutPanel{AutoSize=true,Dock=DockStyle.Top,ColumnCount=1,RowCount=0};
        fields.ColumnStyles.Add(new(SizeType.Percent,100));
        var warnings=new List<Label>();
        void Help(string text)
        {
            var label=new Label{AutoSize=true,UseMnemonic=false,Text=text,ForeColor=style.Muted,Margin=new(0,P(5),0,P(7))};
            warnings.Add(label);fields.RowStyles.Add(new(SizeType.AutoSize));fields.Controls.Add(label,0,fields.RowCount++);
        }
        void Add(string name,Control control,int height=0)
        {
            var label=new Label{AutoSize=true,UseMnemonic=false,Text=name,ForeColor=style.Ink,Margin=new(0,P(7),0,P(2))};
            fields.RowStyles.Add(new(SizeType.AutoSize));fields.Controls.Add(label,0,fields.RowCount++);
            control.AccessibleName=name;control.Dock=DockStyle.Fill;control.Margin=new(0,0,P(4),P(4));
            control.ForeColor=style.Ink;control.BackColor=style.Surface;
            fields.RowStyles.Add(height==0?new(SizeType.AutoSize):new(SizeType.Absolute,P(height)));
            fields.Controls.Add(control,0,fields.RowCount++);
        }
        Help("Edit this private copy. Changes apply to the report only. Check that the open commissioning job matches the workspace.");
        var draft=WorkshopDraft.From(snapshot.Job);
        vessel.Text=draft.Vessel;technician.Text=draft.Technician;reference.Text=draft.Reference;notes.Text=draft.Observations;
        Add("Vessel",vessel);Add("Technician",technician);Add("Job reference",reference);
        Add("Observations",notes,84);Add("Recommendations",recommendations,84);
        foreach(var trace in snapshot.Traces)plots.Items.Add(trace);
        if(plots.Items.Count>0)Add("Signal plots · up to three",plots,107);
        else Help("No signal history available for plotting. Advance the replay or collect more readings.");
        fields.RowStyles.Add(new(SizeType.AutoSize));fields.Controls.Add(photo,0,fields.RowCount++);
        if(readPhoto==null)Help("For camera evidence, pause an original recording before opening the report.");
        Add("Evidence annotation",annotation,70);
        scroll.Controls.Add(fields);
        scroll.Resize+=(_,_)=>{foreach(var label in warnings)label.MaximumSize=new(Math.Max(P(180),scroll.ClientSize.Width-P(38)),0);};
        var side=new Panel{Dock=DockStyle.Fill};
        side.Controls.AddRange([editors,overview]);
        var overviewFlow=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Top,FlowDirection=FlowDirection.TopDown,WrapContents=false};
        overview.Controls.Add(overviewFlow);
        void Line(string text,bool heading=false)
        {
            var label=new Label{AutoSize=true,Text=text,UseMnemonic=false,Margin=new(0,P(9),P(4),P(4)),ForeColor=heading?style.Accent:style.Ink};
            if(heading)label.Font=new Font(Font.FontFamily,11,FontStyle.Bold);
            overviewFlow.Controls.Add(label);
        }
        Line("Review before handover",true);
        Line($"Snapshot taken {snapshot.Created:HH:mm:ss} UTC. Reopen the report to refresh the readings.");
        Line($"Inputs  {snapshot.Inputs.Length}     Signals  {snapshot.Signals}     Alerts  {snapshot.Alerts}");
        Line($"Findings  {snapshot.IssueCount}     Pending inspections  {snapshot.Job.Checks.Count(x=>x.Status=="Pending")}");
        Line("Sequence results",true);
        if(snapshot.Checks.Length==0)Line("No retained test results.");
        else
        {
            Line($"Passed  {snapshot.Checks.Count(c=>c.Outcome=="Pass")}     Failed  {snapshot.Checks.Count(c=>c.Outcome=="Fail")}     Other  {snapshot.Checks.Count(c=>c.Outcome is not ("Pass" or "Fail"))}");
            Line($"Simulated  {snapshot.Checks.Count(c=>c.Simulated)}     Observed  {snapshot.Checks.Count(c=>!c.Simulated)}");
        }
        Line("Private evidence",true);
        Line("Choose Private details to edit technician notes and recommendations, add up to three annotated plots or include an image from paused replay.");
        var editCopy=ViewUi.Button("reportEditPrivate","Edit private copy",()=>scope.SelectedIndex=1);
        style.StyleButton(editCopy);editCopy.Margin=new(0,P(10),0,0);overviewFlow.Controls.Add(editCopy);
        side.Resize+=(_,_)=>{
            int width=Math.Max(P(170),side.ClientSize.Width-P(32));
            foreach(var label in overviewFlow.Controls.OfType<Label>())label.MaximumSize=new(width,0);
            notice.MaximumSize=new(width,0);
        };
        layout.Controls.Add(side,0,1);layout.Controls.Add(paper,1,1);
        var navigation=ViewUi.Tools("reportNavigation");
        prev=ViewUi.Button("reportPrevious","Previous",()=>ShowPage(index-1));
        next=ViewUi.Button("reportNext","Next",()=>ShowPage(index+1));
        navigation.Controls.AddRange([prev,position,next]);ViewUi.StyleTools(navigation,style);
        navigation.Margin=new(0,P(9),0,0);layout.Controls.Add(navigation,1,2);
        notice.Margin=new(0,P(8),P(5),0);layout.Controls.Add(notice,0,2);
        Controls.Add(layout);
        void Change(){if(scope.SelectedIndex==1){debounce.Stop();debounce.Start();}}
        foreach(var edit in new[]{vessel,technician,reference,notes,recommendations,annotation})edit.TextChanged+=(_,_)=>Change();
        plots.ItemCheck+=(_,e)=>{
            if(e.NewValue==CheckState.Checked&&plots.CheckedIndices.Count>=3){e.NewValue=e.CurrentValue;Tell("Choose up to three plots.",true);return;}
            Change();
        };
        scope.SelectedIndexChanged+=(_,_)=>Rebuild(true);
        photo.CheckedChanged+=(_,_)=>{
            frame=null;
            if(photo.Checked&&scope.SelectedIndex==1)
            {
                try{frame=this.readPhoto?.Invoke();}catch(Exception){frame=null;}
                if(frame==null){photo.Checked=false;Tell("No current frame. Pause at a valid image and reopen the report.",true);return;}
            }
            Rebuild(false);
        };
        debounce.Tick+=(_,_)=>Rebuild(false);
        Shown+=(_,_)=>Rebuild(true);
        FormClosing+=(_,e)=>{if(saving&&e.CloseReason==CloseReason.UserClosing)e.Cancel=true;};
    }

    void Tell(string text,bool warning=false)
    {
        notice.Text=text;notice.ForeColor=warning?style.Error:style.Muted;
    }
    void ShowPage(int n)
    {
        index=Math.Clamp(n,0,Math.Max(0,pages.Length-1));
        var old=paper.Image;paper.Image=null;old?.Dispose();
        if(pages.Length>0)paper.Image=pages[index].Preview();
        position.Text=pages.Length==0?"No preview":$"Page {index+1} of {pages.Length}";
        prev.Enabled=index>0;next.Enabled=index+1<pages.Length;
    }
    void Rebuild(bool first)
    {
        debounce.Stop();
        bool privateCopy=scope.SelectedIndex==1;
        if(!privateCopy){frame=null;photo.Checked=false;}
        editors.Visible=privateCopy;overview.Visible=!privateCopy;
        photo.Enabled=privateCopy&&readPhoto!=null;
        plots.Enabled=privateCopy&&plots.Items.Count>0;
        annotation.Enabled=privateCopy;
        try
        {
            var data=new WorkshopDraft(vessel.Text,technician.Text,reference.Text,notes.Text,recommendations.Text,annotation.Text);
            document=WorkshopReport.Compose(snapshot,data,privateCopy,plots.CheckedIndices.Cast<int>(),frame);
            pages=WorkshopPage.Layout(document);
            ShowPage(first?0:index);
            Tell(privateCopy?"Private copy includes identifiers and notes. Verify the vessel and evidence before saving.":"Redacted copy excludes private fields, readings, plots and images.",privateCopy);
        }
        catch(Exception e)
        {
            document=null;pages=[];ShowPage(0);
            Tell("Cannot prepare report. "+e.GetBaseException().Message,true);
        }
        html.Enabled=pdf.Enabled=!saving&&document!=null;
    }

    async Task Save(bool asPdf)
    {
        if(saving)return;
        Rebuild(false);
        if(document is not {} copy)return;
        var rendered=pages;
        string ext=asPdf?"pdf":"html";
        using var picker=new SaveFileDialog {Filter=asPdf?"PDF report|*.pdf":"HTML report|*.html",
            Title="Save "+copy.Scope.ToLowerInvariant()+" report as a new file",DefaultExt=ext,OverwritePrompt=false,
            FileName=$"Marine-service-{copy.Scope.ToLowerInvariant()}-{DateTime.Now:yyyyMMdd-HHmmss}.{ext}"};
        if(picker.ShowDialog(this)!=DialogResult.OK)return;
        saving=true;scope.Enabled=html.Enabled=pdf.Enabled=false;
        try
        {
            string path=picker.FileName;
            await Task.Run(()=>SaveNew(path,asPdf,copy,rendered));
            if(!IsDisposed)Tell($"Saved {copy.Scope.ToLowerInvariant()} report to {path}");
        }
        catch(Exception e){if(!IsDisposed)Tell("Could not save report. "+e.GetBaseException().Message,true);}
        finally
        {
            saving=false;
            if(!IsDisposed){scope.Enabled=true;html.Enabled=pdf.Enabled=document!=null;}
        }
    }

    internal static void SaveNew(string path,bool pdf,WorkshopDocument document,WorkshopPage[] pages)
    {
        if(!path.EndsWith(pdf?".pdf":".html",StringComparison.OrdinalIgnoreCase))throw new IOException("Check the report file extension.");
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                if(pdf)WorkshopPdf.Write(output,pages);
                else output.Write(Encoding.UTF8.GetBytes(WorkshopReport.Html(document)));
            }
            File.Move(tmp,path);
        }
        finally {if(File.Exists(tmp))File.Delete(tmp);}
    }

    protected override void Dispose(bool disposing)
    {
        if(disposing&&!IsDisposed)
        {
            debounce.Dispose();paper.Image?.Dispose();frame=null;document=null;pages=[];
            if(plots.Parent==null)plots.Dispose();
        }
        base.Dispose(disposing);
    }
}
