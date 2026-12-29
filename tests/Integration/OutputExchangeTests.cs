using System;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using static Nmea.Diagnostics.CaptureTests;

namespace Nmea.Diagnostics;

internal static class OutputExchangeTests
{
    sealed class Fake : IExchangePort
    {
        public int Opens,Sent,Closes;
        public OutputInbox? Inbox;
        public void Observe(OutputInbox inbox)=>Inbox=inbox;
        public bool Poll(CancellationToken cancel)=>false;
        public void Open(InputOptions target,CancellationToken cancel)=>Opens++;
        public void Send(MarinePacket packet,CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            Interlocked.Increment(ref Sent);
            Inbox!.Frame(new(0x09f20022,true,false,8,[0,0x80,0x0c,0xff,0xff,0xff,0xff,0xff]));
        }
        public void Dispose()=>Closes++;
    }
    static void CheckPermissions()
    {
        var client=new OutputClient(Guid.NewGuid().ToString("N"),Environment.ProcessId);
        var target=new InputOptions("Do not disclose","nmea2000","Waveshare","COM38",0,2000000);
        const string frame="x:09F2002A 00 C0 1C FF FF FF FF FF";
        var plan=OutputPlan.Build(target,[OutputPlan.CanMessage(target,frame)]);
        var peer=new AgentSession(new([]),new MarineRun(),control:true);
        var guest=new AgentSession(new([]),peer.Run);
        AgentCall Send(AgentSession s,string id,string? text=frame,int row=1)=>new("marine_output_send",
            JsonSerializer.SerializeToElement(new{runId=s.RunId,grantId=s.Exchange!.Id,requestId=id,row,message=text}))
            {Instance=client.Instance,Pid=client.Pid};
        var fake=new Fake();
        bool connected=true;
        var grant=new OutputExchange(new(plan,plan.Endpoint,true),client,new(30,2,200,true),()=>Volatile.Read(ref connected),_=>fake);
        try
        {
            guest.Exchange=peer.Exchange=grant;
            Check(SpinWait.SpinUntil(()=>grant.State=="ready",2000),"No active grant");
            var good=Send(peer,"one");
            Check(guest.Execute(Send(guest,"one"),default).Failed&&
                peer.Execute(good with{Pid=0},default).Failed&&
                peer.Execute(good with{Instance=Guid.NewGuid().ToString("N")},default).Failed,"Grant crossed clients");
            Check(AgentTools.Find(good.Name,false)==null&&AgentTools.Find("marine_output_receive",false)==null,"Offline authority");
            foreach(string text in new[]{"x:09F2002B 00 C0 1C FF FF FF FF FF","x:09F2002A 11","s:123 01","x:09F2002A ?8",frame+"\n"+frame})
                Check(peer.Execute(Send(peer,"one",text),default).Failed,"CAN scope changed");
            Check(peer.Execute(Send(peer,"one",frame,2),default).Failed&&fake.Sent==0,"Unknown row");
            Check(grant.Submit("one",1,frame).Receipt!=null&&SpinWait.SpinUntil(()=>grant.Submitted==1,2000),"Missing write");
            Check(grant.Submit("two",1,frame).Error=="rate_limit","Missing rate limit");
            Check(!peer.Execute(good,default).Failed&&peer.Execute(Send(peer,"one",frame.Replace("C0","C1")),default).Failed,"Retry conflict");
            var read=new AgentCall("marine_output_receive",JsonSerializer.SerializeToElement(new{runId=peer.RunId,grantId=grant.Id}))
                {Instance=client.Instance,Pid=client.Pid};
            var physical=peer.Execute(read,default).Body;
            Check(physical.GetProperty("source").GetString()=="physical_output","Confused response with simulation");
            var observation=physical.GetProperty("data");
            Check(observation.GetProperty("items")[0].GetProperty("rawHex").ValueKind==JsonValueKind.Null&&
                observation.GetProperty("signals").EnumerateArray().Any(s=>s.GetProperty("metric").GetString()=="engine.rpm"&&
                    s.GetProperty("value").GetDouble()==800),"Masked response decode");
            var response=observation.GetProperty("signals").EnumerateArray().First(s=>s.GetProperty("metric").GetString()=="engine.rpm");
            var evaluate=new AgentCall("marine_output_evaluate",JsonSerializer.SerializeToElement(new{runId=peer.RunId,grantId=grant.Id,
                requestId="one",signal=response.GetProperty("signal").GetString(),rule="value",expected=800,tolerance=1,windowMs=100}))
                {Instance=client.Instance,Pid=client.Pid};
            Check(peer.Execute(evaluate with {Pid=0},default).Failed,"Response verification crossed client boundary");
            grant.Pulse();
            Thread.Sleep(105);
            var evaluated=peer.Execute(evaluate,default);
            Check(!evaluated.Failed&&evaluated.Body.GetProperty("data").GetProperty("verdict").GetProperty("outcome").GetString()=="Pass"&&
                fake.Sent==1,"Output test must observe the reply without submitting anything else");
            Check(SpinWait.SpinUntil(()=>grant.State=="ready",1000),"Cooldown");
            Check(!peer.Execute(Send(peer,"two",frame.Replace("C0","C1")),default).Failed&&
                SpinWait.SpinUntil(()=>grant.Submitted==2,1000)&&peer.Execute(Send(peer,"three"),default).Failed,"Message budget");
            Volatile.Write(ref connected,false);
            Check(grant.Completion.Wait(1800)&&fake.Opens==1&&fake.Sent==2&&fake.Closes==1,"Grant outlived client");
        }
        finally{grant.Revoke("Cleanup");}
        var expiry=new OutputExchange(new(plan,plan.Endpoint,true),client,new(1,1,100,false),()=>true,_=>new Fake());
        try
        {
            peer.Exchange=expiry;
            Check(SpinWait.SpinUntil(()=>expiry.State=="ready",900),"Exact mode did not open");
            Check(peer.Execute(Send(peer,"replacement"),default).Failed,"Unexpected changes in exact mode");
            Check(expiry.Completion.Wait(2500)&&!expiry.Active&&expiry.EndReason=="Approval expired","Expiration");
            Check(peer.Execute(new("marine_output_send",JsonSerializer.SerializeToElement(new{runId=peer.RunId,grantId=expiry.Id,
                row=1,requestId="expired"})){Instance=client.Instance,Pid=client.Pid},default).Failed,"Expired grant sent");
        }
        finally{expiry.Revoke("Cleanup");}
    }
    internal static void Run()
    {
        CheckPermissions();
        using var form=MarineCentre.Desktop(false);
        form.ShowInTaskbar=false;form.StartPosition=FormStartPosition.Manual;form.Location=new Point(-27000,-27000);
        Exception? error=null;
        form.Shown+=(_,_)=>form.BeginInvoke(new Action(async()=>{
            try
            {
                form.ShareRun(true,false);
                string address=form.ShareAddress!,instance=Guid.NewGuid().ToString("N");
                async Task<JsonElement> Request(string name,object? args)
                {
                    var call=new AgentCall("marine_"+name,JsonSerializer.SerializeToElement(args??new{})){Instance=instance};
                    var reply=await AgentBridge.Send(address,call,default);
                    Check(!reply.Failed,name+" · "+reply.Body);
                    return reply.Body;
                }
                await Interactive(form,Request);
                await LocalStop(form);
            }
            catch(Exception e){error=e;}
            finally{form.Close();}
        }));
        Application.Run(form);
        if(error!=null)throw new Exception("Interactive output",error);
    }

    // Drive the real review button, type the endpoint, then revoke the share
    // locally while a second idle MCP host is connected.
    static async Task LocalStop(MarineCentre owner)
    {
        using var remote=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        var target=new InputOptions("Test","nmea0183","UDP","127.0.0.1",((IPEndPoint)remote.Client.LocalEndPoint!).Port,0);
        owner.Stage(target);
        owner.ShareRun(true,true);
        string address=owner.ShareAddress!;
        async Task<AgentReply> Call(string client,string name,object args)=>await AgentBridge.Send(address,
            new AgentCall("marine_"+name,JsonSerializer.SerializeToElement(args)){Instance=client},default);
        string first=Guid.NewGuid().ToString("N"),second=Guid.NewGuid().ToString("N");
        string runId=(await Call(first,"status",new{})).Body.GetProperty("runId").GetString()!;
        await Call(second,"status",new{});
        using var studio=new MarineCentre.OutputStudio(owner,false);
        studio.StartPosition=FormStartPosition.Manual;studio.Location=owner.Location;studio.Show(owner);
        T Find<T>(string name)where T:Control=>(T)studio.Controls.Find("output"+name,true).Single();
        Find<ComboBox>("Target").SelectedIndex=0;
        Find<TextBox>("Messages").Text="$IIHDT,112.3,T";
        Find<Button>("Review").PerformClick();
        for(int i=0;i<100&&!Find<Button>("Mcp").Visible;i++)await Task.Delay(20);
        Find<TextBox>("Confirm").Text=OutputRegistry.Destination(target);
        Find<CheckBox>("Isolated").Checked=true;
        VesselWorkspaceTests.Render(studio,"exchange52-entry");
        Exception? error=null;
        bool entered=false;
        studio.BeginInvoke(new Action(async()=>{
            var dialog=Application.OpenForms.OfType<MarineCentre.ExchangeDialog>().SingleOrDefault();
            if(dialog==null)return;
            try
            {
                entered=true;
                T Control<T>(string key)where T:System.Windows.Forms.Control=>(T)dialog.Controls.Find("mcp"+key,true).Single();
                var clients=Control<ComboBox>("Clients");
                clients.SelectedItem=clients.Items.Cast<OutputClient>().Single(c=>c.Instance==first);
                Control<CheckBox>("Consent").Checked=true;
                Control<Button>("Begin").PerformClick();
                var status=(await Call(first,"output_status",new{runId})).Body.GetProperty("data");
                string grantId=status.GetProperty("grantId").GetString()!;
                Check(status.GetProperty("rows")[0].GetProperty("message").GetString()!.Contains("$IIHDT"),"Private preview suppressed");
                Check((await Call(second,"output_send",new{runId,grantId,row=1,requestId="wrong"})).Failed,"Second client inherited approval");
                Check((await Call(first,"output_send",new{runId,grantId,row=1,requestId="different",message="$IIHDT,140.0,T"})).Failed,"Altered exact message");
                Check((await Call(first,"output_send",new{runId,grantId="old",row=1,requestId="old"})).Failed,"Stale grant");
                Check((await Call(first,"output_send",new{runId="other",grantId,row=1,requestId="run"})).Failed,"Stale run");
                Control<Button>("Disconnect").PerformClick();
                for(int i=0;i<70&&!Control<Button>("Close").Visible;i++)await Task.Delay(30);
                Check(owner.ShareAddress==null&&Control<Button>("Close").Visible&&remote.Available==0,"Local stop left active state");
            }
            catch(Exception e){error=e;}
            finally{dialog.Close();}
        }));
        Find<Button>("Mcp").PerformClick();
        Check(entered,"MCP review was not reached from output plan");
        if(error!=null)throw new Exception("Stop sharing",error);
        Check(!Find<Button>("Start").Enabled&&!Find<CheckBox>("Isolated").Checked,"Grant leaked to manual controls");
        studio.Close();
    }

    internal static async Task Interactive(MarineCentre owner,Func<string,object?,Task<JsonElement>> request)
    {
        using var timeout=new CancellationTokenSource(22000);
        using var device=new UdpClient(new IPEndPoint(IPAddress.Loopback,0));
        var target=new InputOptions("Loopback","nmea0183","UDP","127.0.0.1",((IPEndPoint)device.Client.LocalEndPoint!).Port,0);
        var initial=await request("status",null);
        string runId=initial.GetProperty("runId").GetString()!;
        string? code=initial.GetProperty("data").GetProperty("output").GetProperty("clientCode").GetString();
        Check(code!=null,"Missing MCP instance");
        var plan=OutputPlan.Build(target,OutputPlan.Manual(target,"$IIHDT,112.3,T",500));
        using var dialog=new MarineCentre.ExchangeDialog(owner,plan,plan.Endpoint);
        dialog.StartPosition=FormStartPosition.Manual;dialog.Location=owner.Location;dialog.ShowInTaskbar=false;
        T Find<T>(string name) where T:Control=>(T)dialog.Controls.Find("mcp"+name,true).Single();
        Exception? error=null;
        dialog.Shown+=(_,_)=>dialog.BeginInvoke(new Action(async()=>{
            try
            {
                dialog.Size=dialog.MinimumSize;
                var clients=Find<ComboBox>("Clients");
                clients.SelectedItem=clients.Items.Cast<OutputClient>().Single(p=>p.Code==code);
                var begin=Find<Button>("Begin");
                Check(!begin.Enabled&&device.Available==0,"Approval bypass");
                Find<CheckBox>("Changes").Checked=true;
                Find<CheckBox>("Consent").Checked=true;
                Check(begin.Visible&&begin.Enabled&&begin.Parent!.ClientRectangle.Contains(begin.Bounds),"Approval inaccessible");
                VesselWorkspaceTests.Render(dialog,"exchange52-review");
                begin.PerformClick();
                var stop=Find<Button>("Revoke");
                Check(stop.Visible&&stop.Enabled&&stop.Parent!.ClientRectangle.Contains(stop.Bounds),"Stop inaccessible · "+Find<Label>("Help").Text);
                async Task<JsonElement> Data(string tool,object args)=>(await request("output_"+tool,args)).GetProperty("data");
                async Task<JsonElement> Ready()
                {
                    for(int i=0;i<80;i++)
                    {
                        var status=await Data("status",new{runId});
                        if(status.GetProperty("state").GetString()=="ready")return status;
                        await Task.Delay(35,timeout.Token);
                    }
                    throw new Exception("Output not ready");
                }
                var approved=await Ready();
                string grantId=approved.GetProperty("grantId").GetString()!;
                Check(device.Available==0&&!approved.GetRawText().Contains("127.0.0.1"),"Approval sent data or exposed target");
                var first=new{runId,grantId,requestId="step-1",row=1};
                await Data("send",first);
                var packet=await device.ReceiveAsync(timeout.Token);
                Check(Encoding.ASCII.GetString(packet.Buffer).StartsWith("$IIHDT,112.3,T*"),"Unexpected first transmission");
                Check((await Data("send",first)).GetProperty("duplicate").GetBoolean(),"Retry was not deduplicated");
                byte[] response=Encoding.ASCII.GetBytes("$IIHDT,110.0,T*"+SentenceDecoder.Checksum("IIHDT,110.0,T")+"\r\n");
                await device.SendAsync(response,packet.RemoteEndPoint,timeout.Token);
                double? heading=null;
                for(int i=0;i<50&&heading==null;i++)
                {
                    var received=await Data("receive",new{runId,grantId,afterSequence=0,metric="navigation.heading"});
                    var signals=received.GetProperty("signals");
                    if(signals.GetArrayLength()>0)heading=signals[0].GetProperty("value").GetDouble();
                    else await Task.Delay(40,timeout.Token);
                }
                Check(heading==110,"Missing heading response");
                var next=await Ready();
                Check(next.GetProperty("receipt").GetProperty("state").GetString()=="submitted"&&
                    next.GetProperty("remaining").GetInt32()==29,"Submission receipt or budget");
                string message=FormattableString.Invariant($"$IIHDT,{heading+2:0.0},T");
                await Data("send",new{runId,grantId,requestId="step-2",row=1,message});
                var second=await device.ReceiveAsync(timeout.Token);
                Check(Encoding.ASCII.GetString(second.Buffer).StartsWith("$IIHDT,112.0,T*")&&
                    second.RemoteEndPoint.Equals(packet.RemoteEndPoint),"Second submission did not use reply and same channel");
                await Ready();
                VesselWorkspaceTests.Render(dialog,"exchange52-active");
                await Data("stop",new{runId,grantId});
                for(int i=0;i<60&&stop.Visible;i++)await Task.Delay(40);
                Check(!stop.Visible&&device.Available==0,"Failed to stop exchange");
                Console.WriteLine("PASS one local grant · send, receive, decode, adjust and resend on one socket · duplicate suppressed · stop");
            }
            catch(Exception e){error=e;}
            finally{dialog.Close();}
        }));
        dialog.ShowDialog(owner);
        if(error!=null)throw new Exception("Exchange dialog",error);
    }
}
