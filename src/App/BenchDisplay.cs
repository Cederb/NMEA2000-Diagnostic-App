using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class BenchForm
{
    void RefreshBench()
    {
        if(IsDisposed)return;
        var current=workspace.Status();
        bool active=current.State is "Running" or "Stopping";
        bool done=current.State=="Completed";
        delegateRun.Enabled=workspace.CanDelegate;
        if(!workspace.CanDelegate)delegateRun.Checked=false;
        var plan=workspace.Plan;
        var trace=workspace.Trace;
        if(plan!=null && shown!=plan)
        {
            shown=plan;Fill(plan.Spec);dirty=false;
            if(workspace.Execution!=null)tabs.SelectedIndex=1;
        }
        state.Text=state.AccessibleName=$"{(workspace.Physical?"PHYSICAL":current.Approved?"APPROVED":"Simulation · No hardware output")}    {current.State}"+
            (active?$"   {current.ElapsedMs/1000.0:N1} / {current.DurationMs/1000.0:N1} s":"");
        state.BackColor=workspace.Physical||current.Approved?style.Error:style.Tint;
        state.ForeColor=workspace.Physical||current.Approved?Color.White:style.Accent;
        if(SystemInformation.HighContrast){state.ForeColor=SystemColors.HighlightText;state.BackColor=SystemColors.Highlight;}
        stop.Text=stop.AccessibleName=workspace.Physical?"Stop output":current.Approved?"Revoke approval":"Stop simulation";
        stop.Enabled=active||current.Approved;
        stop.ForeColor=stop.Enabled?style.Error:style.Muted;
        stop.FlatAppearance.BorderColor=stop.Enabled?style.Error:style.Line;
        foreach(string name in new[]{"benchOpen","benchLoad","benchShare","benchCustom"})
            Controls.Find(name,true)[0].Enabled=!active;
        preview.Enabled=configuration.Enabled=options.Enabled=edit.Enabled=steps.Enabled=run.Enabled=!active;
        signals.Enabled=signalBar.Enabled=!active;
        results.Columns[1].HeaderText=plan?.Spec.Channels==null?"Instance":"Inst. / SA";
        Controls.Find("benchNav",true)[0].Enabled=!active;
        approve.Enabled=!dirty && current.State=="Previewed" && BenchStation.Qualified.Length==1 && plan?.Spec.Channels==null;
        save.Enabled=inspect.Enabled=done&&!dirty;
        panelTools.Visible=target.SelectedIndex==1 && mode.SelectedIndex!=3;
        recordValue.Enabled=done&&!dirty;
        var checks=workspace.Results();
        if(active || revision!=workspace.Revision)graph.Invalidate();
        if(active && workspace.Physical && current.Fault==null)
            Tell($"Submitted {current.Submitted}   ·   Monitor confirmed {current.Confirmed}   ·   Dropped {current.Dropped}");
        if(revision==workspace.Revision && resultCount==checks.Length)return;
        revision=workspace.Revision;resultCount=checks.Length;
        results.Rows.Clear();
        foreach(var c in checks)
        {
            int index=results.Rows.Add(c.Step,c.Instance,c.Unit==""?c.Check:c.Check+" ("+c.Unit+")",c.Expected?.ToString("0.####")??"—",c.Observed?.ToString("0.####")??"—",
                c.MaxError?.ToString("0.####")??"—",c.Samples,c.Channel,c.Outcome);
            var row=results.Rows[index];row.Tag=c;
            row.Cells[8].Style.ForeColor=c.Outcome switch {"Pass"=>style.Accent,"Fail"=>style.Error,_=>style.Warn};
            row.Cells[7].ToolTipText=$"Input #{c.SourcePacket}   ·   Response #{c.TargetPacket}   ·   {c.DelayMs} ms";
        }
        tabs.TabPages[1].Text=checks.Length==0?"Results":$"Results   {checks.Length}";
        if(current.Fault!=null){Tell(current.Fault,true);return;}
        if(dirty||plan==null)return;
        if(trace==null){Tell("Scenario prepared. Preview to calculate traffic and check responses.");return;}
        string summary=$"{plan.DurationMs/1000} s + 0.5 s setup   ·   {trace.OutputFrames} output frames   ·   "+
            $"Estimated load {trace.AveragePercent:0.00}% average / {trace.PeakPercent:0.0}% peak   ·   "+
            $"{plan.Excluded} excluded   ·   {plan.Incomplete} incomplete";
        if(workspace.Physical)summary=$"Submitted {current.Submitted}   ·   Monitor confirmed {current.Confirmed}   ·   Dropped {current.Dropped}";
        if(done)
        {
            int failed=checks.Count(c=>c.Outcome=="Fail");
            Tell($"{checks.Count(c=>c.Outcome=="Pass")} passed   ·   {failed} failed   ·   {checks.Count(c=>c.Outcome is not ("Pass" or "Fail"))} pending   ·   "+summary,failed>0);
        }
        else Tell(summary+"   ·   PGNs "+string.Join(", ",trace.Pgns));
    }
    void Draw(object? sender,PaintEventArgs e)
    {
        var g=e.Graphics;var status=workspace.Status();
        var area=graph.ClientRectangle;
        if(area.Width<P(150)||area.Height<P(30))return;
        void Label(string s,int x,int y,Color color)=>TextRenderer.DrawText(g,s,Font,new Point(x,y),color,TextFormatFlags.NoPadding);
        if(dirty||shown==null){Label("Preview the scenario to update the chart.",P(16),P(16),style.Muted);return;}
        if(shown.Spec.Mode=="discovery")
        {
            Label("Discovery    ·    Test node 200    ↔    Simulated display 82",P(16),P(12),style.Accent);
            Label("Address claim     →     Heartbeat     →     ISO requests     →     Product and PGN list replies",P(16),P(39),style.Ink);
            return;
        }
        if(shown.Spec.Channels is {Length:>0}&&(shown.Spec.Mode=="signals"||tabs.SelectedTab==instruments))
        {DrawSignals(g,shown,area.Width,area.Height);return;}
        var entries=shown.Messages;
        double max=Math.Max(1000,entries.Max(m=>m.Rpm)??0);
        int x0=P(88),x1=area.Width-P(165),y0=area.Height-P(18),y1=P(16);
        int X(int t)=>x0+(x1-x0)*t/shown.DurationMs;
        int Y(double rpm)=>y0-(int)((y0-y1)*rpm/max);
        using var grid=new Pen(style.Line);
        using var primary=new Pen(style.Accent,P(2));
        using var secondary=new Pen(style.Warn,P(2));
        using var marker=new Pen(style.Ink,P(2));
        Label($"{max:0} rpm",P(8),y1-P(8),style.Muted);
        Label("0",P(8),y0-P(9),style.Muted);
        g.DrawLine(grid,x0,y0,x1,y0);
        int duration=0;
        foreach(var s in shown.Spec.Steps)
        {
            g.DrawLine(grid,X(duration),y1,X(duration),y0);
            duration+=s.Seconds*1000;
        }
        g.SmoothingMode=SmoothingMode.AntiAlias;
        int line=0;
        foreach(int instance in new[]{0,1})
        {
            var samples=entries.Where(m=>m.Instance==instance && m.Pgn==127488).ToArray();
            if(samples.Length==0)continue;
            var pen=instance==0?primary:secondary;
            Label(instance==0?"Port · instance 0":"Starboard · instance 1",x1+P(14),y1-P(8)+P(21)*line++,pen.Color);
            BenchMessage? previous=null;
            foreach(var m in samples)
            {
                if(m.Rpm is double rpm)
                {
                    if(previous?.Rpm is double prior && m.Ms-previous.Ms<=1000)
                    {
                        g.DrawLine(pen,X(previous.Ms),Y(prior),X(m.Ms),Y(prior));
                        g.DrawLine(pen,X(m.Ms),Y(prior),X(m.Ms),Y(rpm));
                    }
                    g.DrawLine(pen,X(m.Ms),Y(rpm),X(Math.Min(shown.DurationMs,m.Ms+100)),Y(rpm));
                }
                previous=m;
            }
        }
        Label($"{shown.DurationMs/1000} s",x1+P(14),y0-P(8),style.Muted);
        if(status.State=="Running")
        {
            int at=X(Math.Max(0,status.ElapsedMs-500));
            g.DrawLine(marker,at,y1,at,y0);
        }
    }
}
