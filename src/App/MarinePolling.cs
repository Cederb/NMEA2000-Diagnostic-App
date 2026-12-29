using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineEditor
{
    internal static string PollingPlan(InputOptions options)
    {
        options.Validate();
        if(options.Register is not {MonitorOnly:false} meter)
            throw new InvalidOperationException("Choose a polling configuration to review.");
        var blocks=ModbusMeter.Plan(meter).Blocks;
        string protocol=meter.SerialRtu?$"Modbus RTU · {options.Baud} baud · {options.LineFormat}":
            meter.RtuOverTcp?"Modbus RTU over TCP":"Modbus TCP";
        return $"{options.Network} · {new LiveConnection(options).Channel}\r\n{protocol}\r\n"+
            $"One read at a time · wait 1 s after each reply · 4 s response timeout\r\n\r\n"+
            $"Requests ({blocks.Count}) · zero-based addresses\r\n"+
            string.Join("\r\n",blocks.Select(block=>block.ToString()));
    }

    // Only the operator's final, explicit action grants this specific start.
    // Enter or Escape while reviewing the request list leaves the input stopped.
    internal static bool ConfirmPolling(Form owner,ViewStyle style,InputOptions options)
    {
        using var e=new MarineEditor(style,"Review Modbus polling",
            "This sends repeating read requests. Check every unit and address and confirm there is no other controller polling the bus. No register writes.",
            "Start polling");
        e.Name="marinePollingReview";
        var plan=e.Line("Request plan",PollingPlan(options),true);
        plan.ReadOnly=true;plan.Height=e.P(220);plan.SelectionStart=0;plan.SelectionLength=0;
        e.head.ForeColor=e.ok.ForeColor=e.ok.FlatAppearance.BorderColor=style.Warn;
        e.AcceptButton=null;
        e.Shown+=(_,_)=>plan.Focus();
        return e.Edit(owner,()=>{});
    }
}

internal sealed partial class MarineCentre
{
    PollingGuard? pollingGuard;
    bool disabledForDialog;
    protected override void WndProc(ref System.Windows.Forms.Message m)
    {
        base.WndProc(ref m);
        // Native file pickers as well as ShowDialog disable their owner. A managed
        // EnabledChanged handler alone misses some of those windows.
        if(m.Msg!=0x000A || IsDisposed || Disposing)return; // WM_ENABLE
        disabledForDialog=m.WParam==IntPtr.Zero;
        UpdatePollingGuard();
    }
    void UpdatePollingGuard()
    {
        if(!IsHandleCreated || Disposing || IsDisposed || closing || !disabledForDialog&&!busy)
        {
            DisposePollingGuard();
            return;
        }
        var workers=connections.Select(input=>input.PollingWorker).OfType<MarineReceiver>().ToArray();
        if(workers.Length==0){DisposePollingGuard();return;}
        if(pollingGuard!=null){pollingGuard.Targets=workers;return;}
        pollingGuard=new PollingGuard(workers,Screen.FromControl(this).WorkingArea,Location,style,stopped=>{
            try{BeginInvoke(new Action(()=>{if(!closing&&!IsDisposed)StopGuardedPolling(stopped);}));}
            catch(InvalidOperationException){/* Window closed after cancellation. */}
        });
    }
    void DisposePollingGuard()
    {
        pollingGuard?.Dispose();
        pollingGuard=null;
    }
}

// A modal message loop can disable every top-level window on its UI thread.
// The stop action must also work if the owner is waiting on a slow operation.
// This independent window knows only the exact workers that were presented.
internal sealed class PollingGuard : IDisposable
{
    internal volatile MarineReceiver[] Targets;
    volatile bool disposed;
    internal PollingGuard(MarineReceiver[] workers,Rectangle screen,Point owner,ViewStyle style,Action<MarineReceiver[]> stopped)
    {
        Targets=workers;
        var thread=new Thread(()=>Run(screen,owner,style,stopped)){IsBackground=true,Name="Polling stop"};
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }
    sealed class GuardWindow:Form
    {
        protected override bool ShowWithoutActivation=>true;
    }
    void Run(Rectangle screen,Point owner,ViewStyle style,Action<MarineReceiver[]> stopped)
    {
        if(disposed)return;
        using var window=new GuardWindow{Name="pollingGuard",Text="Marine diagnostics · Active polling",
            FormBorderStyle=FormBorderStyle.FixedToolWindow,MaximizeBox=false,MinimizeBox=false,
            AutoScaleMode=AutoScaleMode.Dpi,StartPosition=FormStartPosition.Manual,
            AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,BackColor=style.Surface,
            TopMost=true,Font=new Font("Segoe UI",10)};
        using var refresh=new System.Windows.Forms.Timer{Interval=80};
        MarineReceiver[] shown=[];
        bool requested=false;
        var panel=new FlowLayoutPanel{AutoSize=true,AutoSizeMode=AutoSizeMode.GrowAndShrink,
            Dock=DockStyle.Fill,Padding=new Padding(8),WrapContents=false};
        var label=ViewUi.Caption("");
        label.ForeColor=style.Warn;
        label.MaximumSize=new(window.Px(320),0);
        label.UseMnemonic=false;
        Button stop=null!;
        stop=ViewUi.Button("stopPolling","Stop polling",Stop);
        style.StyleButton(stop,true);
        panel.Controls.AddRange([label,stop]);
        window.Controls.Add(panel);
        void Stop()
        {
            if(disposed||requested)return;
            requested=true;
            foreach(var receiver in shown)receiver.RequestStop();
            stopped(shown);
            label.Text="Stopping requests…";
            stop.Enabled=false;
        }
        void Update()
        {
            if(disposed){window.Close();return;}
            var targets=Targets;
            if(requested || shown.SequenceEqual(targets))return;
            shown=targets;
            label.Text=shown.Length>1?$"Polling {shown.Length} Modbus inputs":"Polling · "+shown[0].Options.Network;
            stop.Text=stop.AccessibleName=shown.Length>1?"Stop all polling":"Stop polling";
            Place();
        }
        void Place()
        {
            // The final auto-sized width is known only after initial DPI scaling.
            var corner=new Point(Math.Max(screen.Left,screen.Right-window.Width-12),screen.Top+10);
            var position=screen.Contains(owner)||screen.IntersectsWith(new Rectangle(owner,window.Size))?corner:owner;
            if(window.Location!=position)window.Location=position;
        }
        window.Shown+=(_,_)=>Place();
        window.SizeChanged+=(_,_)=>Place();
        window.FormClosing+=(_,e)=>{if(!disposed && e.CloseReason==CloseReason.UserClosing){e.Cancel=true;Stop();}};
        refresh.Tick+=(_,_)=>Update();
        Update();
        if(disposed)return;
        refresh.Start();
        Application.Run(window);
    }
    public void Dispose()=>disposed=true;
}
