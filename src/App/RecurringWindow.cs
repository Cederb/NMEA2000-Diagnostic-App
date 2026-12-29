using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class RecurringWindow:Form
{
    readonly HistoryIndex index;
    readonly ViewStyle style;
    readonly Action<HistoryHit> locate;
    readonly ComboBox recording=ViewUi.Choice("patternsRecording",280),mode=ViewUi.Choice("patternsMode",246),
        examples=ViewUi.Choice("patternsExamples",346),evidence=ViewUi.Choice("patternsEvidence",425);
    readonly CheckBox interval=new(){Name="patternsInterval",Text="UTC interval",AutoSize=true,Margin=new(0,6,6,0)},
        signals=new(){Name="patternsSignals",Text="Matched signals",AutoSize=true,Margin=new(0,6,5,0)};
    readonly DateTimePicker from=Date("From"),through=Date("Through");
    readonly NumericUpDown minimum=new(){Name="patternsMinimum",AccessibleName="Minimum occurrences",
        Minimum=1,Maximum=1000,Value=2,Margin=new(0,4,8,4)};
    readonly FlowLayoutPanel scope=ViewUi.Tools("patternsScope"),faults=ViewUi.Tools("patternsRepetition"),
        conditions=ViewUi.Tools("patternsConditions"),actions=ViewUi.Tools("patternsActions");
    readonly Label summary=Line("Summary"),hint=Line("Hint");
    readonly TextBox filter=ViewUi.Entry("patternsFilter","Signal, source or finding",220);
    readonly TextBox explanation=new(){Name="patternsExplanation",Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,
        BorderStyle=BorderStyle.None,ScrollBars=ScrollBars.Vertical,AccessibleName="Observation, alternatives and next steps"};
    readonly DataGridView table=new(){Name="patternsResults",AccessibleName="Matching findings",Dock=DockStyle.Fill,ReadOnly=true,
        MultiSelect=false,AllowUserToResizeRows=false,AllowUserToAddRows=false,AllowUserToDeleteRows=false,RowHeadersVisible=false,
        BorderStyle=BorderStyle.None,SelectionMode=DataGridViewSelectionMode.FullRowSelect,AutoSizeColumnsMode=DataGridViewAutoSizeColumnsMode.Fill};
    readonly ToolTip tips=new();
    readonly Button repeated,operating,cancel,inspect,compare,save;
    OperatingLibrary? library;
    CancellationTokenSource? active;
    bool comparing,refreshing;
    int P(int n)=>this.Px(n);
    internal Task Work {get;private set;}=Task.CompletedTask;
    HistoryRecording? Selected=>recording.SelectedIndex<1?null:index.Recordings[recording.SelectedIndex-1];
    static DateTimePicker Date(string id)=>new(){Name="patterns"+id,AccessibleName=id+" UTC",Format=DateTimePickerFormat.Custom,
        CustomFormat="yyyy-MM-dd HH:mm:ss",Margin=new(0,4,8,4),Enabled=false};
    static Label Line(string name)=>new(){Name="patterns"+name,UseMnemonic=false,AutoEllipsis=true,
        TextAlign=ContentAlignment.MiddleLeft,Dock=DockStyle.Fill};
    Button ButtonFor(string name,string label,Action action,bool selected=false)
    {
        var b=ViewUi.Button("patterns"+name,label,action);style.StyleButton(b,selected);return b;
    }
    internal RecurringWindow(HistoryIndex index,ViewStyle style,Action<HistoryHit> locate)
    {
        this.index=index;this.style=style;this.locate=locate;
        Name="recurringWindow";Text="Recurring faults and operating conditions   ·   Marine diagnostics";
        StartPosition=FormStartPosition.CenterParent;AutoScaleMode=AutoScaleMode.Dpi;Font=new Font("Segoe UI",9.75f);
        BackColor=style.Background;ForeColor=style.Ink;
        var bounds=Screen.FromControl(this).WorkingArea;
        ClientSize=new(Math.Min(P(1040),bounds.Width-40),Math.Min(P(704),bounds.Height-94));
        MinimumSize=new(Math.Min(P(828),bounds.Width-40),Math.Min(P(552),bounds.Height-56));
        var host=new Panel{AutoScroll=true,Dock=DockStyle.Fill};
        var body=new TableLayoutPanel{Dock=DockStyle.Fill,RowCount=10,ColumnCount=1,Padding=new(P(14),P(12),P(14),P(8)),
            MinimumSize=new(P(775),P(552))};
        host.Controls.Add(body);Controls.Add(host);
        body.ColumnStyles.Add(new(SizeType.Percent,100));
        foreach(int n in new[]{0,0,0,28,0,29,-1,0,118,0})
            body.RowStyles.Add(n<0?new(SizeType.Percent,100):n==0?new(SizeType.AutoSize):new(SizeType.Absolute,P(n)));
        foreach(var c in new[]{recording,mode,examples,evidence})
        {
            c.Width=P(c.Width);c.DropDownWidth=P(575);c.BackColor=style.Surface;c.ForeColor=style.Ink;
        }
        recording.AccessibleName="Selected recording";mode.AccessibleName="Operating condition or custom name";
        examples.AccessibleName="Example occurrence UTC";evidence.AccessibleName="Evidence packet UTC";
        filter.Width=P(filter.Width);filter.BackColor=style.Surface;filter.ForeColor=style.Ink;
        mode.DropDownStyle=ComboBoxStyle.DropDown;mode.MaxLength=80;
        minimum.Width=P(65);from.Width=through.Width=P(192);
        var tabs=ViewUi.Tools("patternsTabs");
        repeated=ButtonFor("Faults","Recurring faults",()=>Switch(false));
        operating=ButtonFor("Operating","Operating conditions",()=>Switch(true));
        tabs.Controls.AddRange([repeated,operating]);
        body.Controls.Add(tabs,0,0);
        recording.BeginUpdate();recording.Items.Add($"All {index.Recordings.Length:N0} recordings");
        foreach(var item in index.Recordings)recording.Items.Add($"{Path.GetFileName(item.Path)}  ·  {item.Start:yyyy-MM-dd HH:mm}");
        recording.EndUpdate();
        recording.SelectedIndex=index.Recordings.Length==1?1:0;
        scope.Controls.AddRange([ViewUi.Caption("Recording"),recording,interval,from,ViewUi.Caption("to"),through]);
        body.Controls.Add(scope,0,1);
        faults.Controls.AddRange([ViewUi.Caption("Minimum occurrences"),minimum,ButtonFor("Find","Find patterns",()=>Work=Analyze(),true)]);
        compare=ButtonFor("Compare","Compare",()=>Work=Analyze(),true);
        save=ButtonFor("Save","Save reference…",ConfirmSave);
        conditions.Controls.AddRange([ButtonFor("Folder","Choose library…",ChooseFolder),ViewUi.Caption("Condition"),mode,save,compare,signals]);
        body.Controls.Add(faults,0,2);body.Controls.Add(conditions,0,4);
        hint.ForeColor=style.Muted;body.Controls.Add(hint,0,3);
        cancel=ButtonFor("Cancel","Cancel",()=>active?.Cancel());
        actions.Controls.AddRange([ViewUi.Caption("Filter results"),filter,cancel]);body.Controls.Add(actions,0,7);
        summary.Font=new Font(Font,FontStyle.Bold);body.Controls.Add(summary,0,5);
        table.BackgroundColor=style.Surface;table.GridColor=style.Line;table.DefaultCellStyle.BackColor=style.Surface;
        table.DefaultCellStyle.ForeColor=style.Ink;table.RowTemplate.Height=P(29);
        table.DefaultCellStyle.SelectionBackColor=style.Tint;table.DefaultCellStyle.SelectionForeColor=style.Accent;
        table.EnableHeadersVisualStyles=false;table.ColumnHeadersDefaultCellStyle.BackColor=style.Background;
        table.ColumnHeadersDefaultCellStyle.ForeColor=style.Muted;table.ColumnHeadersHeight=P(29);
        table.ColumnHeadersDefaultCellStyle.SelectionBackColor=style.Background;
        table.ColumnHeadersDefaultCellStyle.SelectionForeColor=style.Ink;
        body.Controls.Add(table,0,6);
        explanation.BackColor=style.Surface;explanation.ForeColor=style.Ink;body.Controls.Add(explanation,0,8);
        var foot=ViewUi.Tools("patternsFoot");
        inspect=ButtonFor("Inspect","Open packet",()=>Work=OpenPacket(),true);
        var close=ButtonFor("Close","Close",Close);CancelButton=close;
        foot.Controls.AddRange([ViewUi.Caption("Evidence"),evidence,inspect,close]);body.Controls.Add(foot,0,9);
        var exampleLabel=ViewUi.Caption("Example");exampleLabel.Name="patternsExampleLabel";
        actions.Controls.AddRange([exampleLabel,examples]);
        ConfigureRange();
        interval.CheckedChanged+=(_,_)=>{from.Enabled=through.Enabled=interval.Checked;ResetResults();};
        recording.SelectedIndexChanged+=(_,_)=>{ConfigureRange();ResetResults();};
        minimum.ValueChanged+=(_,_)=>ResetResults();
        from.ValueChanged+=(_,_)=>ResetResults();through.ValueChanged+=(_,_)=>ResetResults();
        mode.TextChanged+=(_,_)=>ResetResults();
        signals.CheckedChanged+=(_,_)=>RenderResults();
        filter.TextChanged+=(_,_)=>RenderResults();
        table.CurrentCellChanged+=(_,_)=>{if(!refreshing)ShowResult();};
        examples.SelectedIndexChanged+=(_,_)=>ShowEvidence();
        evidence.SelectedIndexChanged+=(_,_)=>inspect.Enabled=active==null&&evidence.SelectedIndex>=0;
        table.CellDoubleClick+=(_,e)=>{if(e.RowIndex>=0&&inspect.Enabled)Work=OpenPacket();};
        FormClosing+=(_,_)=>active?.Cancel();
        Switch(false);
        Shown+=(_,_)=>Work=Analyze();
    }
    void ConfigureRange()
    {
        var item=Selected;
        DateTime first=item?.Start??index.Recordings.Min(r=>r.Start),last=item?.End??index.Recordings.Max(r=>r.End);
        static DateTime Bound(DateTime t)=>new(Math.Clamp(t.Ticks,DateTimePicker.MinimumDateTime.Ticks,DateTimePicker.MaximumDateTime.Ticks),DateTimeKind.Unspecified);
        from.Value=Bound(first);through.Value=Bound(last);
        tips.SetToolTip(recording,item?.Path??"All indexed recordings");
    }
    void Switch(bool compareMode)
    {
        comparing=compareMode;
        style.StyleButton(repeated,!comparing);style.StyleButton(operating,comparing);
        conditions.Visible=comparing;faults.Visible=!comparing;
        if(comparing&&Selected==null)recording.SelectedIndex=1;
        examples.Visible=actions.Controls["patternsExampleLabel"]!.Visible=!comparing;
        if(mode.Items.Count==0){mode.Items.AddRange(OperatingLibrary.Presets);mode.SelectedIndex=0;}
        filter.Clear();ResetResults();
    }
    void UpdateActions()
    {
        bool ready=active==null;
        operating.Enabled=repeated.Enabled=faults.Enabled=conditions.Enabled=scope.Enabled=ready;
        filter.Enabled=ready;
        examples.Enabled=ready&&examples.Items.Count>0;
        evidence.Enabled=ready&&evidence.Items.Count>0;table.Enabled=ready;
        cancel.Visible=!ready;cancel.Enabled=active!=null;
        inspect.Enabled=ready&&evidence.SelectedIndex>=0;
        compare.Enabled=Selected!=null&&library?.Contains(mode.Text)==true;
        save.Enabled=Selected!=null&&library!=null&&!library.Contains(mode.Text)&&!string.IsNullOrWhiteSpace(mode.Text);
        mode.Enabled=library!=null;
        signals.Enabled=report!=null;
        hint.Text=!comparing?"Counts include separate occurrences in the same recording. Choose 1 to include single events.":
            library==null?"Choose a local folder for this vessel. Select a saved condition or enter a name for a new healthy reference.":
            $"{new DirectoryInfo(library.Folder).Name}   ·   {library.Names.Length} saved   ·   "+
            (library.Contains(mode.Text)?"Select a recording in the same operating condition, then compare.":"Select a healthy interval, then save. You can also type a custom condition.");
        tips.SetToolTip(hint,library?.Folder??hint.Text);
    }
    void Status(string text,bool issue=false)
    {
        summary.Text=text;summary.ForeColor=issue?style.Warn:style.Accent;tips.SetToolTip(summary,text);
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing){active?.Cancel();tips.Dispose();}
        base.Dispose(disposing);
    }
}
