using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace Nmea.Diagnostics;

// PDF points on A4. Printing and the desktop preview use the same laid-out
// rows and page boundaries. User text never enters the PDF command stream.
internal sealed class WorkshopPage
{
    internal const int Width=595,Height=842;
    internal sealed record Line(int X,int Y,int Size,bool Bold,string Text,Color Ink);
    internal sealed record Rule(int X,int Y,int W,int H,Color Ink);
    internal sealed record Photo(int X,int Y,int W,int H,WorkshopFigure Figure);
    internal readonly List<Line> Texts=[];
    internal readonly List<Rule> Rules=[];
    internal readonly List<Photo> Photos=[];
    static readonly Color Ink=Color.FromArgb(21,51,77),Sea=Color.FromArgb(0,105,109),Muted=Color.FromArgb(66,91,112),
        Light=Color.FromArgb(218,229,236);
    static Font Typeface(int size,bool bold)=>new("Arial",size,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel);

    internal static WorkshopPage[] Layout(WorkshopDocument document)
    {
        const int left=38,right=557,column=207,body=778,step=14;
        using var bitmap=new Bitmap(1,1);
        using var metrics=Graphics.FromImage(bitmap);
        using var normal=Typeface(10,false);
        using var strong=Typeface(10,true);
        using var format=new StringFormat(StringFormat.GenericTypographic);
        metrics.TextRenderingHint=TextRenderingHint.AntiAlias;
        string[] Wrap(string text,int width,Font font)
        {
            if(text=="")return [];
            List<string> lines=[];
            foreach(var part in text.ReplaceLineEndings("\n").Split('\n'))
            {
                string rest=part.Replace('\t',' ').Trim();
                if(rest==""){lines.Add("");continue;}
                while(rest.Length>0)
                {
                    metrics.MeasureString(rest,font,new SizeF(width-10,18),format,out int take,out _);
                    take=Math.Clamp(take,1,rest.Length);
                    if(take<rest.Length&&char.IsHighSurrogate(rest[take-1]))take++;
                    lines.Add(rest[..take].TrimEnd());
                    rest=rest[take..].TrimStart();
                }
            }
            return lines.ToArray();
        }
        List<WorkshopPage> pages=[];
        int y=0;
        WorkshopPage page=null!;
        void NewPage()
        {
            if(pages.Count>=128)throw new IOException("Report exceeds 128 pages. Shorten the observations or select fewer plots.");
            pages.Add(page=new());
            page.Rules.Add(new(left,28,right-left,4,Sea));
            page.Texts.Add(new(left,42,9,true,"MARINE DIAGNOSTICS   /   SERVICE",Sea));
            page.Texts.Add(new(454,42,9,true,document.Private?"PRIVATE COPY":"REDACTED",document.Private?Color.Maroon:Sea));
            if(pages.Count==1)
            {
                page.Texts.Add(new(left,64,23,true,"Service report",Ink));
                page.Texts.Add(new(left,100,10,false,$"{document.Source}   /   Prepared {document.Created:yyyy-MM-dd HH:mm} UTC",Muted));
                y=126;
            }
            else y=68;
        }
        NewPage();
        for(int i=0;i<document.Blocks.Length;i++)
        {
            var block=document.Blocks[i];
            if(block.Heading)
            {
                int need=63;
                if(i+1<document.Blocks.Length&&document.Blocks[i+1].Figure is {} image)
                    need+=image.Width==1320?160:255;
                if(y+need>body)NewPage();
                page.Texts.Add(new(left,y+5,14,true,block.Label,Sea));
                page.Rules.Add(new(left,y+26,right-left,1,Sea));y+=34;continue;
            }
            if(block.Figure is {} fig)
            {
                var caption=Wrap(block.Label,right-left,strong);
                var detail=Wrap(block.Detail,right-left,normal);
                int width=Math.Min(right-left,fig.Width==1320?519:414);
                int height=fig.Height*width/fig.Width;
                if(y+height+(caption.Length+detail.Length)*step+24>body)NewPage();
                foreach(var line in caption){page.Texts.Add(new(left,y,10,true,line,Ink));y+=step;}
                foreach(var line in detail){page.Texts.Add(new(left,y,10,false,line,Muted));y+=step;}
                page.Photos.Add(new((Width-width)/2,y+5,width,height,fig));y+=height+22;
                continue;
            }
            int valueX=block.Label==""?left:column;
            var keys=Wrap(block.Label,column-left-8,strong);
            var values=Wrap(block.Detail,right-valueX,normal);
            int count=Math.Max(keys.Length,values.Length);
            if(y+Math.Min(count,7)*step+11>body)NewPage();
            y+=4;
            for(int j=0;j<count;j++)
            {
                if(y+step>body)NewPage();
                if(j<keys.Length)page.Texts.Add(new(left,y,10,true,keys[j],Ink));
                if(j<values.Length)page.Texts.Add(new(valueX,y,10,false,values[j],Ink));
                y+=step;
            }
            y+=4;
            if(block.Label!="")page.Rules.Add(new(left,y,right-left,1,Light));
            y+=3;
        }
        for(int i=0;i<pages.Count;i++)
        {
            pages[i].Rules.Add(new(left,795,right-left,1,Light));
            pages[i].Texts.Add(new(left,804,9,false,$"{document.Source}   /   {document.Scope}   /   {document.Created:yyyy-MM-dd}",Muted));
            pages[i].Texts.Add(new(480,804,9,true,$"Page {i+1} of {pages.Count}",Ink));
        }
        return pages.ToArray();
    }

    internal Bitmap Preview()
    {
        var bitmap=new Bitmap(2*Width,2*Height);
        using var g=Graphics.FromImage(bitmap);
        g.Clear(Color.White);g.ScaleTransform(2,2);
        g.TextRenderingHint=TextRenderingHint.AntiAlias;g.InterpolationMode=InterpolationMode.HighQualityBicubic;
        foreach(var r in Rules){using var fill=new SolidBrush(r.Ink);g.FillRectangle(fill,r.X,r.Y,r.W,r.H);}
        foreach(var t in Texts)
        {
            using var brush=new SolidBrush(t.Ink);using var font=Typeface(t.Size,t.Bold);
            g.DrawString(t.Text,font,brush,t.X,t.Y,StringFormat.GenericTypographic);
        }
        foreach(var img in Photos)
        {
            using var stream=new MemoryStream(img.Figure.Jpeg,false);
            using var picture=Image.FromStream(stream);
            g.DrawImage(picture,img.X,img.Y,img.W,img.H);
        }
        return bitmap;
    }

    // Standard PDF fonts cover Latin-1. For additional scripts rasterize
    // just the affected line with Windows font fallback and preserve Unicode
    // logical text in ActualText. No installed font files are redistributed.
    internal static Photo UnicodeLine(Line t)
    {
        const int scale=4;
        int w=Width-t.X-28,h=t.Size+4;
        using var bitmap=new Bitmap(w*scale,h*scale);
        using(var g=Graphics.FromImage(bitmap))
        {
            g.Clear(Color.White);g.TextRenderingHint=TextRenderingHint.AntiAlias;
            using var font=Typeface(t.Size*scale,t.Bold);using var ink=new SolidBrush(t.Ink);
            g.DrawString(t.Text,font,ink,0,0,StringFormat.GenericTypographic);
        }
        using var buffer=new MemoryStream();bitmap.Save(buffer,ImageFormat.Jpeg);
        return new(t.X,t.Y,w,h,new(buffer.ToArray(),bitmap.Width,bitmap.Height));
    }
}

// Small, self-contained PDF 1.4 writer for the fixed set of drawing operations
// above. All references and cross-reference offsets are generated locally.
internal static class WorkshopPdf
{
    internal static void Write(Stream output,WorkshopPage[] pages)
    {
        if(pages.Length is <1 or >128)throw new InvalidDataException("A report needs 1 to 128 pages.");
        var offsets=new List<long>{0};
        void Write(string text)=>output.Write(Encoding.Latin1.GetBytes(text));
        void Begin()
        {
            offsets.Add(output.Position);
            Write(offsets.Count-1+" 0 obj\n");
        }
        void Object(string obj){Begin();Write(obj+"\nendobj\n");}
        void StreamObject(string attrs,byte[] bytes)
        {
            Begin();Write($"<<{attrs} /Length {bytes.Length}>>\nstream\n");
            output.Write(bytes);Write("\nendstream\nendobj\n");
        }
        static string Rgb(Color c)=>FormattableString.Invariant($"{c.R/255d:0.000} {c.G/255d:0.000} {c.B/255d:0.000} rg ");
        Write("%PDF-1.4\n%âãÏÓ\n");
        Object("<< /Type /Catalog /Pages 2 0 R >>");
        // Reserve the page directory object until the image object count is known.
        offsets.Add(0);
        Object("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        Object("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>");
        var kids=new StringBuilder();
        foreach(var page in pages)
        {
            var command=new StringBuilder();
            var objects=new StringBuilder();
            int number=0;
            void Photo(WorkshopPage.Photo img)
            {
                var f=img.Figure;
                StreamObject($" /Type /XObject /Subtype /Image /Width {f.Width} /Height {f.Height} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode",f.Jpeg);
                string key="/I"+(++number);
                objects.Append($"{key} {offsets.Count-1} 0 R ");
                command.Append($"q {img.W} 0 0 {img.H} {img.X} {WorkshopPage.Height-img.Y-img.H} cm {key} Do Q\n");
            }
            foreach(var r in page.Rules)command.Append($"{Rgb(r.Ink)}{r.X} {WorkshopPage.Height-r.Y-r.H} {r.W} {r.H} re f\n");
            foreach(var t in page.Texts)
            {
                if(t.Text=="")continue;
                if(t.Text.Any(c=>c>255||c is >=(char)127 and <(char)160))
                {
                    string actual=Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(t.Text));
                    command.Append($"/Span << /ActualText <FEFF{actual}> >> BDC\n");
                    Photo(WorkshopPage.UnicodeLine(t));
                    command.Append("EMC\n");
                    continue;
                }
                string hex=Convert.ToHexString(Encoding.Latin1.GetBytes(t.Text));
                command.Append($"{Rgb(t.Ink)}BT /F{(t.Bold?2:1)} {t.Size} Tf {t.X} {WorkshopPage.Height-t.Y-t.Size} Td <{hex}> Tj ET\n");
            }
            foreach(var img in page.Photos)Photo(img);
            StreamObject("",Encoding.ASCII.GetBytes(command.ToString()));
            int content=offsets.Count-1;
            Object($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 3 0 R /F2 4 0 R >> /XObject << {objects} >> >> /Contents {content} 0 R >>");
            kids.Append($"{offsets.Count-1} 0 R ");
        }
        offsets[2]=output.Position;
        Write($"2 0 obj\n<< /Type /Pages /Count {pages.Length} /Kids [{kids}] >>\nendobj\n");
        long table=output.Position;
        Write($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");
        foreach(long pos in offsets.Skip(1))Write(pos.ToString("D10",CultureInfo.InvariantCulture)+" 00000 n \n");
        Write($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{table}\n%%EOF\n");
    }
}
