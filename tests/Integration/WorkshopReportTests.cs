using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace Nmea.Diagnostics;

internal static class WorkshopReportTests
{
    static void Check(bool ok,string reason)
    {
        if(!ok)throw new InvalidOperationException(reason);
    }
    static void Reject(Action action)
    {
        try{action();}catch(Exception e) when(e is IOException or InvalidDataException){return;}
        throw new InvalidOperationException("Unsafe report export accepted");
    }
    static T Find<T>(Control parent,string name) where T:Control=>(T)parent.Controls.Find(name,true).Single();
    static byte[] Frame()
    {
        using var bitmap=new Bitmap(640,360);
        using var g=Graphics.FromImage(bitmap);
        g.Clear(Color.FromArgb(21,51,77));
        using var font=new Font("Segoe UI",39,FontStyle.Bold,GraphicsUnit.Pixel);
        g.DrawString("TEST COMPASS",font,Brushes.White,165,85);
        using var reading=new Font("Segoe UI",75,FontStyle.Bold,GraphicsUnit.Pixel);
        g.DrawString("088°",reading,Brushes.Turquoise,222,145);
        using var buffer=new MemoryStream();bitmap.Save(buffer,ImageFormat.Jpeg);
        return buffer.ToArray();
    }
    internal static void Run()
    {
        var now=new DateTime(2026,1,7,9,10,0,DateTimeKind.Utc);
        string secret="Sensitive47";
        var job=new ServiceJob(secret+" Åland","Karin Öberg",secret+" <script>private</script>","Observation "+secret);
        job.Checks[0]=new(job.Checks[0].Name,"Pass",secret+" complete",now);
        var run=new MarineRun();
        for(int i=0;i<32;i++)
        {
            string body="IIHDT,"+(i<17?20+i:88)+",T";
            var time=now.AddMilliseconds(i*200);
            run.Accept(new MarinePacket(secret,"nmea0183",i+1,time,Encoding.ASCII.GetBytes("$"+body+"*"+SentenceDecoder.Checksum(body))));
            run.Publish(time);
        }
        var checks=new[]{new WorkshopCheck(secret+" forecast","Pass",secret+" 59.22345°",now,true),
            new WorkshopCheck("Compass comparison","Fail","Observed 88°, expected 90° ±1°",now,false),
            new WorkshopCheck("Private label",secret,secret,now,true)};
        var snapshot=WorkshopReport.Capture(run,job,WorkshopSource.Simulation,checks);
        Check(snapshot.Traces.Length>0&&snapshot.Inputs.Length==1,"Missing plot evidence");
        snapshot=snapshot with {Equipment=[new(secret,"Address 28","Compass XL","v2.17","S-7711")],
            Issues=[new(now,Severity.Warning,"Heading difference","Active",secret+" inspect the reference setting")],IssueCount=1};
        var draft=WorkshopDraft.From(job) with {Annotation="Heading step "+secret,Recommendations="Check alignment "+secret};
        var still=new MediaSample(MediaKind.Video,1,run.Now,100,Frame());
        var redacted=WorkshopReport.Compose(snapshot,draft,false,[0],still);
        var full=WorkshopReport.Compose(snapshot,draft,true,[0],still);
        Check(redacted.Blocks.All(b=>b.Figure==null)&&full.Blocks.Count(b=>b.Figure!=null)==2,"Explicit private media");
        Reject(()=>WorkshopReport.Compose(snapshot,draft,true,[0],still with {Utc=run.Now.AddMilliseconds(-250)}));
        var safe=WorkshopReport.Html(redacted);
        var html=WorkshopReport.Html(full);
        Check(!safe.Contains(secret)&&!safe.Contains("59.22345")&&!safe.Contains("v2.17")&&!safe.Contains("Karin")&&
            !safe.Contains("<img")&&safe.Contains("Unclassified")&&safe.Contains("Observation")&&safe.Contains("Simulation"),
            "Unsafe redacted HTML");
        Check(html.Contains(secret)&&html.Contains("v2.17")&&html.Contains("S-7711")&&html.Contains("data:image/jpeg;base64,")&&
            html.Contains("&lt;script&gt;")&&!html.Contains("<script>"),"Private HTML evidence");
        var appended=WorkshopReport.AppendChecks("<html><body>Checks</body></html>",checks);
        Check(!appended.Contains(secret)&&appended.Contains("Sequence results")&&appended.Contains("Fail")&&
            appended.Contains("Simulated")&&appended.EndsWith("</table></body></html>"),"MCP check rows");
        foreach(var doc in new[]{redacted,full})
        {
            string file=Path.Combine(Runner.OutputDirectory,"workshop-"+doc.Scope);
            var pages=WorkshopPage.Layout(doc);
            Check(pages.Length>=1&&pages.All(p=>p.Texts.Count>3&&p.Texts.All(t=>t.X>=0&&t.Y+t.Size<WorkshopPage.Height)
                &&p.Photos.All(x=>x.Y+x.H<795)),"Page content out of bounds");
            WorkshopReportEditor.SaveNew(file+".html",false,doc,pages);
            WorkshopReportEditor.SaveNew(file+".pdf",true,doc,pages);
            Reject(()=>WorkshopReportEditor.SaveNew(file+".pdf",true,doc,pages));
            Reject(()=>WorkshopReportEditor.SaveNew(file+".exe",false,doc,pages));
            string pdf=Encoding.Latin1.GetString(File.ReadAllBytes(file+".pdf"));
            Check(pdf.StartsWith("%PDF-1.4")&&pdf.EndsWith("%%EOF\n")&&pdf.Contains("/Count "+pages.Length+" "),
                "Invalid PDF envelope");
            string text=string.Join("\n",pages.SelectMany(p=>p.Texts).Select(t=>t.Text));
            Check(text.Contains(secret)==doc.Private&&pdf.Contains("/DCTDecode")==doc.Private,"PDF privacy");
            Check(pdf.Contains(Convert.ToHexString(Encoding.Latin1.GetBytes("Sequence results"))),"PDF text layer");
            int table=int.Parse(pdf.Split("startxref\n")[^1].Split('\n')[0]);
            var lines=pdf[table..].Split('\n');
            Check(lines[0]=="xref","Missing cross-reference table");
            int objects=int.Parse(lines[1].Split(' ')[1]);
            for(int i=1;i<objects;i++)
            {
                int pos=int.Parse(lines[i+2][..10]);
                Check(pdf.AsSpan(pos).StartsWith(i+" 0 obj\n"),"Invalid object offset");
            }
        }
        var longReport=WorkshopReport.Compose(snapshot,draft with {Observations=string.Concat(Enumerable.Repeat("Pressure Δ测量\n",100))},true);
        Check(WorkshopPage.Layout(longReport).Length>=3,"Long text must paginate");
        int reads=0;
        using var dialog=new WorkshopReportEditor(ViewStyle.For(false),snapshot,()=>{reads++;return still;});
        dialog.ShowInTaskbar=false;dialog.StartPosition=FormStartPosition.Manual;dialog.Location=new(-26000,-26000);
        dialog.Show();Application.DoEvents();
        var scope=Find<ComboBox>(dialog,"reportScope");
        var photo=Find<CheckBox>(dialog,"reportPhoto");
        Check(scope.SelectedIndex==0&&!photo.Enabled&&reads==0&&Find<PictureBox>(dialog,"reportPreview").Image!=null&&
            !Find<TextBox>(dialog,"reportVessel").Visible,"Private first preview");
        Find<Button>(dialog,"reportEditPrivate").PerformClick();
        Check(reads==0&&photo.Enabled&&Find<TextBox>(dialog,"reportVessel").Visible,"Implicit camera read");
        photo.Checked=true;Check(reads==1,"Missing explicit still");
        scope.SelectedIndex=0;
        Check(!photo.Checked&&!photo.Enabled&&reads==1&&!Find<TextBox>(dialog,"reportVessel").Visible,"Stale photo selection");
        VesselWorkspaceTests.Render(dialog,"workshop-60-editor");
        dialog.Close();
    }
}
