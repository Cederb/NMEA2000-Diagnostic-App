using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal sealed partial class MarineCentre
{
    static readonly string[] symbols=["vessel","signal","fault","marineDemo","energy","history","switch",
        "traffic","job","connect","marine","dashboard","equipment","activity","find"];
    sealed class RouteTile(MarineCentre owner,string icon,string label,string hint) : Button
    {
        bool over;
        protected override void OnMouseEnter(EventArgs e){over=true;base.OnMouseEnter(e);Invalidate();}
        protected override void OnMouseLeave(EventArgs e){over=false;base.OnMouseLeave(e);Invalidate();}
        protected override void OnPaint(PaintEventArgs e)
        {
            var p=owner.style;
            var g=e.Graphics;
            int P(int n)=>this.Px(n);
            bool rail=Parent==owner.rail;
            bool selected=rail&&this==owner.navigation[owner.page];
            var back=selected||over?p.Tint:p.Surface;
            var ink=!Enabled?p.Muted:selected?p.Accent:p.Ink;
            if(SystemInformation.HighContrast && (selected||over))
            {back=SystemColors.Highlight;ink=SystemColors.HighlightText;}
            g.Clear(back);
            if(!rail)
            {
                using var edge=new Pen(selected||over?p.Accent:p.Line);
                g.DrawRectangle(edge,0,0,Width-1,Height-1);
            }
            if(selected)
            {
                using var accent=new SolidBrush(p.Accent);
                g.FillRectangle(accent,0,0,P(3),Height);
            }
            bool compact=Height<P(70);
            int size=P(rail?16:compact?21:26);
            bool iconOnly=rail&&Width<P(70);
            int margin=iconOnly?Math.Max(0,(Width-size)/2):P(rail?9:compact?13:18);
            var old=g.Save();
            g.TranslateTransform(margin,(Height-size)/2);
            g.ScaleTransform(size/24f,size/24f);
            RouteIcon.Draw(g,SystemInformation.HighContrast?ink:rail&&!selected?p.Muted:p.Accent,icon);
            g.Restore(old);
            int x=margin+size+P(rail?9:13);
            const TextFormatFlags flags=TextFormatFlags.NoPadding|TextFormatFlags.NoPrefix|TextFormatFlags.EndEllipsis;
            const TextFormatFlags single=flags|TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter;
            if(rail)
            {
                if(!iconOnly)TextRenderer.DrawText(g,Text,Font,new Rectangle(x,0,Math.Max(1,Width-x-P(3)),Height),ink,single);
                if(icon=="find" && Width>=P(138))
                    TextRenderer.DrawText(g,"Ctrl+K",Font,new Rectangle(Width-P(58),0,P(50),Height),p.Muted,single|TextFormatFlags.Right);
            }
            else
            {
                int room=Math.Max(1,Width-x-P(34));
                using var bold=new Font(Font.FontFamily,compact?10:11,FontStyle.Bold);
                int title=bold.Height+P(3);
                int desc=Height>=P(70)?Font.Height*2+P(4):Height>=P(53)?Font.Height+P(3):0;
                string description=Width<P(365) && Parent==owner.landing ? icon switch
                {
                    "connect"=>"USB, CAN, Ethernet or serial",
                    "vessel"=>"Restore stopped inputs",
                    "open"=>"Replay a file",
                    "history"=>"Review saved sessions",
                    "engines"=>"Simulate marine instruments",
                    "job"=>"Inspect and report",
                    "catalog"=>"Definitions and registers",
                    _=>hint
                }:hint;
                if(TextRenderer.MeasureText(g,description,Font,new Size(room,Height),flags|TextFormatFlags.WordBreak).Height<=Font.Height+P(2))
                    desc=Math.Min(desc,Font.Height+P(3));
                int y=Math.Max(0,(Height-title-desc)/2);
                TextRenderer.DrawText(g,label,bold,new Rectangle(x,y,room,title),ink,single);
                if(desc>0)TextRenderer.DrawText(g,description,Font,new Rectangle(x,y+title,room,desc),SystemInformation.HighContrast?ink:p.Muted,
                    desc>Font.Height+P(3)?flags|TextFormatFlags.WordBreak:single);
                TextRenderer.DrawText(g,"→",bold,new Rectangle(Width-P(31),0,P(26),Height),SystemInformation.HighContrast?ink:p.Accent,single);
            }
            if(Focused&&ShowFocusCues)
            {
                using var ring=new Pen(SystemInformation.HighContrast?ink:p.Accent,P(2));
                g.DrawRectangle(ring,Rectangle.Inflate(ClientRectangle,-P(3),-P(3)));
            }
        }
    }

    TableLayoutPanel Landing()
    {
        var panel=new TableLayoutPanel{Name="fleetLanding",Dock=DockStyle.Fill,Margin=Padding.Empty,
            ColumnCount=2,RowCount=7,Padding=new(0,P(4),0,0),BackColor=style.Background,Visible=false};
        for(int i=0;i<2;i++)panel.ColumnStyles.Add(new(SizeType.Percent,50));
        foreach(int n in new[]{164,16,70,70,42,42})panel.RowStyles.Add(new(SizeType.Absolute,P(n)));
        panel.RowStyles.Add(new(SizeType.Percent,100));
        BuildSingleBus();
        panel.Controls.Add(singleBus,0,0);panel.SetColumnSpan(singleBus,2);
        void Route(int i,string name,string icon,string label,string hint,Action go)
        {
            var tile=new RouteTile(this,icon,label,hint)
            {
                Name="fleetStart"+name,Text=label,AccessibleName=label,AccessibleDescription=hint,
                Dock=DockStyle.Fill,FlatStyle=FlatStyle.Flat,UseMnemonic=false,Cursor=Cursors.Hand,
                Margin=new(P(i%2==1?6:0),0,P(i%2==1?0:6),P(8)),TabIndex=i+1
            };
            tile.Click+=(_,_)=>{
                if(busy||closing)return;
                try{go();}catch(Exception ex){Message(ex.GetBaseException().Message,true);}
            };
            tips.SetToolTip(tile,hint);
            panel.Controls.Add(tile,i%2,2+i/2);
        }
        Route(0,"Open","open","Open recording…","Replay a capture from disk.",OpenFiles);
        Route(1,"Live","connect","Connections","Choose hardware or manage several inputs.",()=>Navigate(9));
        Route(2,"Library","history","Recordings","Find saved sessions and review interruptions.",OpenLibrary);
        Route(3,"Setup","vessel","Open vessel setup…","Restore input settings and dashboards stopped.",LoadSetup);
        var recent=Line("fleetLandingSectionInput");
        var restore=ViewUi.Button("fleetUseRecent","Use settings",UseLastConnection);
        var forget=ViewUi.Button("fleetForgetInput","Forget",ForgetQuickConnection);
        var replayLabel=Line("fleetLandingSectionRecording");
        var resume=ViewUi.Button("fleetResumeRecording","Replay",OpenRecentRecording);
        TableLayoutPanel RecentRow(int row,Label title,params Button[] commands)
        {
            var line=new TableLayoutPanel{Name="fleetRecent"+row,ColumnCount=commands.Length+1,
                RowCount=1,Margin=Padding.Empty,TabIndex=row+1,Dock=DockStyle.Fill,Visible=false};
            line.ColumnStyles.Add(new(SizeType.Percent,100));
            title.ForeColor=style.Muted;
            title.Padding=new(P(4),0,P(10),0);
            line.Controls.Add(title,0,0);
            int i=0;
            foreach(var button in commands)
            {
                style.StyleButton(button);button.Anchor=AnchorStyles.Right;
                line.ColumnStyles.Add(new(SizeType.AutoSize));
                line.Controls.Add(button,++i,0);
            }
            panel.Controls.Add(line,0,row);panel.SetColumnSpan(line,2);
            return line;
        }
        var inputRow=RecentRow(4,recent,restore,forget);
        var fileRow=RecentRow(5,replayLabel,resume);
        bool hasInput=false,hasFile=false;
        void Fit()
        {
            int room=panel.ClientSize.Height-P(4+164+42*((hasInput?1:0)+(hasFile?1:0)));
            int spacing=room>=P(156)?P(16):P(8);
            int row=Math.Clamp((room-spacing)/2,P(42),P(70));
            panel.RowStyles[1].Height=spacing;
            panel.RowStyles[2].Height=panel.RowStyles[3].Height=row;
            panel.RowStyles[4].Height=hasInput?P(42):0;
            panel.RowStyles[5].Height=hasFile?P(42):0;
            panel.AutoScroll=room<spacing+2*row;
        }
        refreshRecent=()=>{
            var lastInput=recentInput?.Options;
            string file=RecentRecordingLabel;
            hasInput=lastInput!=null;
            hasFile=!string.IsNullOrEmpty(file);
            inputRow.Visible=hasInput;
            fileRow.Visible=hasFile;
            recent.Text=lastInput==null?"":"Last input   ·   "+lastInput.Network+"   ·   "+new LiveConnection(lastInput).Channel;
            replayLabel.Text=hasFile?"Recent recording   ·   "+file:"";
            tips.SetToolTip(recent,recent.Text);
            tips.SetToolTip(replayLabel,replayLabel.Text);
            Fit();
        };
        panel.SizeChanged+=(_,_)=>Fit();
        panel.VisibleChanged+=(_,_)=>{if(panel.Visible)refreshRecent();};
        return panel;
    }

    readonly TableLayoutPanel setupRoutes=new(){Name="fleetInputRoutes",Dock=DockStyle.Fill,Margin=Padding.Empty,
        ColumnCount=2,RowCount=4,Visible=false};
    void BuildSetupRoutes(Panel parent)
    {
        for(int i=0;i<2;i++)setupRoutes.ColumnStyles.Add(new(SizeType.Percent,50));
        for(int i=0;i<4;i++)setupRoutes.RowStyles.Add(new(SizeType.Percent,25));
        int position=0;
        void Add(int index,string icon,string label,string hint)
        {
            var tile=new RouteTile(this,icon,label,hint)
            {
                Name="fleetFamily"+index,Text=label,AccessibleName=label,AccessibleDescription=hint,
                Dock=DockStyle.Fill,FlatStyle=FlatStyle.Flat,UseMnemonic=false,Cursor=Cursors.Hand,
                Margin=new(P(position%2==1?6:0),0,P(position%2==1?0:6),P(10)),TabIndex=position
            };
            tips.SetToolTip(tile,hint);
            tile.Click+=(_,_)=>{
                if(busy||closing)return;
                try
                {
                    ConfigureInput(null,guided:true,family:index);
                }
                catch(Exception e){Message(e.Message,true);}
            };
            setupRoutes.Controls.Add(tile,position%2,position/2);
            position++;
        }
        Add(0,"connect","USB CAN","UCAN, CANable, PCAN and more");
        Add(1,"marine","CAN over Ethernet","Classic CAN and CAN FD gateways");
        Add(7,"signal","USB-RS422","NMEA 0183, AIS and wind sensors");
        Add(6,"marine","Yacht Devices","Wi-Fi and Ethernet · NMEA 2000 RAW");
        Add(5,"connect","USB-RS485","Modbus RTU, batteries and instruments");
        Add(2,"traffic","RS485 over Ethernet","Serial servers and Modbus reads");
        Add(3,"signal","Serial instrument","Raw bytes, VE.Direct and MK3-USB");
        Add(4,"equipment","TCP or UDP instrument","Network streams and Modbus TCP");
        parent.Controls.Add(setupRoutes);
    }

}
