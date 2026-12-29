using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class FlightTriggerTests
{
    static DateTime At(int ms)=>new DateTime(2026,1,1,0,0,0,DateTimeKind.Utc).AddMilliseconds(ms);
    static MarinePacket Packet(int ms,string net="House")=>new(net,"nmea2000",ms+1,At(ms),[0,92,61,255,127,255,127,252]){CanId=0x09F11228};
    static MarineValue Value(MarinePacket p,double n,string metric="battery.voltage",string unit="V")=>
        MarineInput.Scope(p.Network,MarineInput.Reading(p,VesselSystem.Batteries,"Sensor",metric,metric,unit,n));
    static bool Send(FlightTriggers engine,int ms,double n,string net="House")
    {
        var p=Packet(ms,net);return engine.Offer(p,[Value(p,n)],p.Utc);
    }
    static void Reject(Action action)
    {
        try{action();}catch(ArgumentException){return;}
        throw new Exception("Invalid rule accepted.");
    }
    internal static void Run()
    {
        var low=new FlightCondition("below",Metric:"battery.voltage",Unit:"V",Limit:11.5,Hysteresis:.5,HoldMs:100);
        var fall=low with {Kind="fall",WindowMs=200,HoldMs=0,Hysteresis=0,Limit=2};
        var missing=new FlightCondition("missing",Pgn:127250,WindowMs:500,Address:40);
        var rule=new FlightRule("sequence",[fall,missing],SequenceMs:900);
        Check(rule.ToJson()==FlightRule.Parse(rule.ToJson()).ToJson(),"Rule serialization");
        Reject(()=>FlightRule.Parse("{\"join\":\"any\",\"join\":\"all\",\"conditions\":[]}"));
        Reject(()=>FlightRule.Parse(rule.ToJson().Replace("\"version\"","\"runCommand\"")));
        Reject(()=>FlightRule.Parse(new string('x',FlightRule.MaxBytes+1)));
        Reject(()=>new FlightRule("any",Enumerable.Repeat(low,9).ToArray()).Validate());
        Reject(()=>new FlightRule("sequence",[low]).Validate());
        Reject(()=>(low with {Limit=double.NaN}).Validate());
        Reject(()=>(low with {Metric="bad\nname"}).Validate());
        Reject(()=>(low with {Kind="difference"}).Validate());
        Reject(()=>(missing with {Pgn=-1}).Validate());
        Reject(()=>new IncidentSettings(Rule:new("any",[new("tone",Limit:.5)])).Validate());
        var debounce=new FlightTriggers(new("any",[low]),At(0));
        Check(!Send(debounce,0,11)&&!Send(debounce,90,11)&&Send(debounce,100,11)&&!Send(debounce,200,11.75)&&
            !Send(debounce,250,10.3)&&!Send(debounce,300,12)&&!Send(debounce,350,10)&&Send(debounce,450,10),"Hold and hysteresis");
        var sequence=new FlightTriggers(rule,At(0));
        Check(!sequence.Tick(At(0))&&!Send(sequence,0,12.5)&&!Send(sequence,200,10)&&!sequence.Tick(At(699))&&
            sequence.Tick(At(700))&&!sequence.Tick(At(950)),"Timed falling voltage and missing message");
        var late=new FlightTriggers(rule with {SequenceMs=499},At(0));
        Check(!Send(late,0,13)&&!Send(late,50,10)&&!late.Tick(At(550)),"Sequence expires");
        var missingSource=new FlightTriggers(new("any",[missing]),At(0));
        var unrelated=Packet(0) with {CanId=0x09F11229};
        Check(!missingSource.Offer(unrelated,[],At(0))&&!missingSource.Tick(At(1000)),"Missing without an established source");
        var rise=new FlightTriggers(new("any",[fall with {Kind="rise"}]),At(0));
        Check(!Send(rise,0,10)&&!Send(rise,250,13)&&!Send(rise,300,10)&&Send(rise,351,12),"Rise window");
        var reset=new FlightTriggers(new("any",[fall]),At(0));
        Check(!Send(reset,1,13)&&!reset.Offer(Packet(10) with {Gap="loss"},[],At(10))&&!Send(reset,12,10),"Gap reset");
        var other=new FlightTriggers(new("any",[fall]),At(0));
        Check(!Send(other,1,13)&&!Send(other,12,10,"Engine"),"Mixed two sources into a rate");
        var join=new FlightTriggers(new("all",[low with {HoldMs=0,Network="House"},
            low with {Kind="above",HoldMs=0,Network="Start",Limit=12}]),At(0));
        Check(!Send(join,0,10)&&!Send(join,3000,13,"Start")&&Send(join,3200,10),"AND freshness");
        var any=new FlightTriggers(new("any",[low with {HoldMs=0,Network="House"},
            low with {Kind="above",HoldMs=0,Network="Start",Limit=12}]),At(0));
        Check(Send(any,0,10)&&Send(any,100,13,"Start")&&!Send(any,101,13,"Start"),"Persistent condition masked another OR edge");
        var angle=new FlightTriggers(new("any",[new("difference","A","navigation.heading","°",5,WindowMs:100,Peer:"B")]),At(0));
        bool Heading(int ms,string net,double n)
        {
            var p=Packet(ms,net);return angle.Offer(p,[Value(p,n,"navigation.heading","°")],p.Utc);
        }
        Check(!Heading(1,"A",359)&&!Heading(2,"B",1)&&!Heading(150,"B",45)&&Heading(160,"A",35),"Angular difference or skew");
        var repeat=new FlightTriggers(new("any",[new("claim")]),At(0));
        var first=Packet(0) with {CanId=0x18EEFF28};
        Check(!repeat.Offer(first,[],At(0))&&repeat.Offer(first with {Sequence=2},[],At(10)),"Repeated NAME");
        var cool=new FlightTriggers(new("any",[low with {HoldMs=0}],CooldownMs:1200),At(0));
        Check(Send(cool,0,10)&&!Send(cool,1,13)&&!Send(cool,2,10)&&!Send(cool,10,13)&&Send(cool,1200,10),"Cooldown");
        Media();
        var rows=new[]{Packet(0),Packet(150)};
        var demo=new FlightRule("any",[new("above",Metric:"navigation.heading",Unit:"°",Limit:5)]);
        Check(FlightRuleEditor.Preview(demo,rows).StartsWith("1 match in"),"Dry run");
        using var form=new FlightRuleEditor(rule,[Value(rows[0],13)],rows);
        form.StartPosition=FormStartPosition.Manual;form.Location=new Point(-27000,-27000);
        form.Show();Application.DoEvents();
        VesselWorkspaceTests.Render(form,"preview62-trigger");
        var steps=(ListBox)form.Controls.Find("triggerSteps",true).Single();
        steps.SelectedIndex=1;Application.DoEvents();
        Check(((TextBox)form.Controls.Find("triggerPgn",true).Single()).Visible,"Missing PGN fields");
        ((Button)form.Controls.Find("triggerApply",true).Single()).PerformClick();
        Check(form.DialogResult==DialogResult.OK&&form.Rule?.ToJson()==rule.ToJson(),"Rule editor round trip");
        form.Close();
    }
    static void Media()
    {
        var gate=new FlightTriggers(new("sequence",[new("tone",Limit:.1,FrequencyHz:880),new("light",Limit:.2)]),At(0));
        static byte[] Frame(Color color)
        {
            using var image=new Bitmap(320,180);
            using(var g=Graphics.FromImage(image))g.Clear(color);
            using var bytes=new MemoryStream();image.Save(bytes,ImageFormat.Jpeg);
            return bytes.ToArray();
        }
        byte[] pcm=new byte[3200];
        for(int i=0;i<1600;i++)BitConverter.TryWriteBytes(pcm.AsSpan(i*2),(short)(8000*Math.Sin(i*Math.PI*880/8000)));
        Check(!gate.Media(new(MediaKind.Video,1,At(0),100,Frame(Color.Black)))&&
            !gate.Media(new(MediaKind.Audio,1,At(50),100,pcm))&&!gate.Tick(At(25))&&
            gate.Media(new(MediaKind.Video,2,At(100),100,Frame(Color.White))),"Media trigger");
        var wrong=new FlightTriggers(new("any",[new("tone",Limit:.1,FrequencyHz:1800)]),At(0));
        Check(!wrong.Media(new(MediaKind.Audio,1,At(1),100,pcm)),"Frequency gating");
    }
}
