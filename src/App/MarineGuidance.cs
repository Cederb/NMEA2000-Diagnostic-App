using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    readonly TableLayoutPanel totals=new()
    {
        Name="fleetTotals",Dock=DockStyle.Fill,Margin=Padding.Empty,ColumnCount=4,RowCount=1,Visible=false
    };
    void BuildSummary()
    {
        var strip=new Panel{Dock=DockStyle.Fill,Margin=Padding.Empty};
        strip.Controls.Add(summary);strip.Controls.Add(totals);body.Controls.Add(strip,0,1);
        void Count(string key,string hint,int page,string filter="")
        {
            int col=totals.ColumnStyles.Count;
            totals.ColumnStyles.Add(new(SizeType.Percent,25));
            var button=ViewUi.Button("fleetTotal"+key,"",()=>{if(!busy){Remember();ShowPage(page,filter);}});
            button.MinimumSize=Size.Empty;button.AutoSize=false;button.Dock=DockStyle.Fill;
            button.Padding=Padding.Empty;
            button.Margin=new(0,P(3),col==3?0:P(7),P(4));button.AccessibleDescription=hint;
            tips.SetToolTip(button,hint);
            totals.Controls.Add(button,col,0);
        }
        Count("Signals","Browse readings across all networks.",1);
        Count("Active","See active findings across all networks.",2,"Active");
        Count("Stale","Inspect readings past their update interval.",1,"Stale");
        Count("Rejected","Inspect rejected packets in the retained traffic window.",7,"Rejected");
    }
    void SizeSummary()
    {
        bool compact=body.ClientSize.Height<P(500);
        body.RowStyles[1].Height=P(totals.Visible?(compact?38:48):(compact?22:28));
    }
    void ShowSummary(int active)
    {
        bool overview=page==0&&!IdleSession&&!Filtered;
        summary.Visible=!overview;
        totals.Visible=overview;
        SizeSummary();
        if(!overview)return;
        void Set(int i,string title,int count,bool warn)
        {
            var b=(Button)totals.Controls[i];
            b.Text=b.AccessibleName=$"{count:N0} {title}  ›";
            style.StyleButton(b,warn&&count>0);
            if(warn&&count>0){b.ForeColor=style.Warn;b.FlatAppearance.BorderColor=style.Warn;b.BackColor=style.Surface;}
        }
        Set(0,"signals",run.Signals.Length,false);
        Set(1,"active findings",active,true);
        Set(2,"stale",run.Signals.Count(v=>v.Stale),true);
        Set(3,"rejected",run.Traffic.Count(w=>w.Rejected),true);
    }
    readonly TableLayoutPanel emptyPanel=new()
    {
        Name="fleetEmptyPanel",Dock=DockStyle.Fill,Margin=Padding.Empty,ColumnCount=1,RowCount=4,Visible=false
    };
    readonly Label emptyTitle=Line("fleetEmptyTitle");
    Button emptyAction=null!,emptyAlternative=null!;
    Action? primaryStep,secondaryStep;
    Control EmptyPanel()
    {
        emptyPanel.BackColor=style.Surface;emptyPanel.Padding=new(P(22),0,P(22),0);
        emptyPanel.ColumnStyles.Add(new(SizeType.Percent,100));
        emptyPanel.RowStyles.Add(new(SizeType.Percent,50));
        emptyPanel.RowStyles.Add(new(SizeType.AutoSize));
        emptyPanel.RowStyles.Add(new(SizeType.AutoSize));
        emptyPanel.RowStyles.Add(new(SizeType.Percent,50));
        emptyTitle.Font=new Font(Font.FontFamily,13,FontStyle.Bold);
        emptyTitle.TextAlign=ContentAlignment.BottomLeft;
        emptyTitle.Padding=new(0,0,0,P(7));
        blank.Visible=true;blank.Font=Font;blank.AutoSize=true;
        blank.Padding=new(0,0,0,P(14));blank.AutoEllipsis=false;
        emptyPanel.SizeChanged+=(_,_)=>blank.MaximumSize=new(Math.Clamp(emptyPanel.ClientSize.Width-emptyPanel.Padding.Horizontal,P(200),P(650)),0);
        var tools=ViewUi.Tools("fleetNextSteps");
        emptyAction=ViewUi.Button("fleetNext","",()=>FollowStep(primaryStep));
        emptyAlternative=ViewUi.Button("fleetAlternative","",()=>FollowStep(secondaryStep));
        tools.Controls.AddRange([emptyAction,emptyAlternative]);
        style.StyleButton(emptyAction,true);style.StyleButton(emptyAlternative);
        emptyPanel.Controls.Add(emptyTitle,0,0);
        emptyPanel.Controls.Add(blank,0,1);
        emptyPanel.Controls.Add(tools,0,2);
        return emptyPanel;
    }
    void FollowStep(Action? action)
    {
        if(busy||closing)return;
        try{action?.Invoke();}catch(Exception e){Message(e.Message,true);}
    }
    void ShowEmpty(bool visible)
    {
        emptyPanel.Visible=visible;
        if(!visible)return;
        void Suggest(string title,string hint,string label,Action next,string other="",Action? alternative=null)
        {
            emptyTitle.Text=title;blank.Text=hint;
            emptyAction.Text=emptyAction.AccessibleName=label;primaryStep=next;
            emptyAlternative.Text=emptyAlternative.AccessibleName=other;secondaryStep=alternative;
            emptyAlternative.Visible=alternative!=null;
        }
        void Inputs()=>Navigate(9);
        void Values()=>Navigate(1);
        void Traffic()=>Navigate(7);
        void WiderSearch()=>StartSearch(search.Text);
        if(search.TextLength>0)
        {
            bool all=page==14&&category==ResultGroup.All;
            Suggest("No matches",scope==null?"Try fewer words, another name or a PGN. Press Esc to clear.":
                "Only "+ScopeName()+" is included. Clear to see all sources.","Clear filters",ClearFilter,
                "Search everywhere",all?null:WiderSearch);
        }
        else if(scope!=null)
            Suggest(page==2?"No findings for this source":"No data for this source",
                "Only "+ScopeName()+" is included. Widen the view to check the other networks.",
                "All sources",ClearScope,"Back",history.Count==0?null:GoBack);
        else if(page==14)
            Suggest("No "+categoryNames[(int)category].ToLowerInvariant()+" yet",
                "Try another search category or connect equipment to collect observations.",
                "All results",WiderSearch,"Connections",Inputs);
        else if(page==11)
            Suggest("Build a chart","Open Signals, choose a reading and select Pin signal. Save the vessel setup to keep your pins.",
                "Browse signals",Values,"Connections",Inputs);
        else if(IdleSession && page is 1 or 2 or 3 or 4 or 5 or 6 or 7 or 12)
            Suggest("Choose a data source","Use Start for one bus, or manage several receivers in Connections.",
                "Single bus",()=>Navigate(0),"Open recordings…",OpenFiles);
        else if(page==7 && heldPackets!=null)
            Suggest("No packets in this snapshot","Resume the view to see packets received since you paused it.","Resume view",ToggleTraffic);
        else if(page is 1 or 7 && receivers.Count==1 && receivers[0] is {} live && (live.Finished || live.Count==0))
            Suggest(live.Finished?"Input offline":live.Status=="Opening"?"Opening connection…":"Connected · Waiting for incoming messages",
                live.Options.Network+"  ·  "+live.Channel+"  ·  "+live.Status,
                "Check connection",Inputs,page==1?"View traffic":"Signals",page==1?Traffic:Values);
        else if(page==1 && receivers.Any(r=>r.LastArrival!=default))
            Suggest("Packets received · No matching readings","Inspect raw traffic and verify the protocol, channel and decoder settings.","Inspect traffic",Traffic,"Connections",Inputs);
        else if(page==3)
            Suggest("Compare two readings",Help,"Pair signals…",Pair,"Browse signals",Values);
        else if(page==2)
            Suggest("No findings yet",Help,"Review rules…",EditRules,"View signals",Values);
        else if(page is 1 or 12)
            Suggest("No decoded readings yet","Check for incoming packets and confirm that the selected decoder matches the stream.",
                "View traffic",Traffic,"Connections",Inputs);
        else if(page is 4 or 5 or 6)
            Suggest(page==6?"No switch reports":"No electrical readings",Help,"View signals",Values,"View traffic",Traffic);
        else
            Suggest(page==7?"Waiting for traffic":"No entries yet",Help,"Connections",Inputs,"Networks",()=>Navigate(0));
    }
}
