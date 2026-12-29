using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.Globalization;
using System.Linq;

namespace Nmea.Diagnostics;

internal static partial class InstrumentReader
{
    static bool Contrast(Pixels p,ref Estimate value)
    {
        if(p.High-p.Low>=42)return true;
        value=Unclear("Insufficient contrast. Check lighting, polarity and the selected area.");
        return false;
    }

    // Search all directions so an out-of-scale pointer cannot snap to the
    // closest calibrated tick. Ignore both the center cap and perimeter text.
    static void Dial(Pixels p,InstrumentRegion r,ref Estimate estimate)
    {
        if(!Contrast(p,ref estimate))return;
        double radius=Math.Min(p.W,p.H)*.5;
        if(radius<22){estimate=Unclear("Center a larger square on the pointer pivot.");return;}
        const int steps=720;
        var scores=new double[steps];
        double best=0;
        int direction=0;
        for(int i=0;i<steps;i++)
        {
            double theta=i*Math.PI/360;
            double dx=radius*Math.Sin(theta),dy=-radius*Math.Cos(theta),sum=0;
            int hits=0;
            for(int j=0;j<40;j++)
            {
                double d=.26+.55*j/39;
                int x=(int)Math.Round(p.W*.5+d*dx),y=(int)Math.Round(p.H*.5+d*dy);
                double l=Unit((p.Light[y*p.W+x]-p.Low)/(p.High-p.Low));
                if(l>=r.Threshold)hits++;
                sum+=l;
            }
            scores[i]=(sum+hits)/80;
            if(scores[i]>best){best=scores[i];direction=i;}
        }
        double second=0,offset=0,total=0;
        for(int i=0;i<steps;i++)
        {
            int diff=(i-direction+steps*3/2)%steps-steps/2;
            if(Math.Abs(diff)>28)second=Math.Max(second,scores[i]);
            if(Math.Abs(diff)>16)continue;
            double weight=Math.Max(0,scores[i]-best*.48);
            offset+=diff*weight;
            total+=weight;
        }
        if(best<.7||second>best*.72||total<.01)
        {
            estimate=Unclear("No single high-contrast pointer. Center the pivot and exclude labels or reflections.");
            return;
        }
        double angle=(direction+offset/total)*.5;
        double sweep=r.AngleTo-r.AngleFrom;
        double distance=((angle-r.AngleFrom)*Math.Sign(sweep)+720)%360;
        if(distance>359)distance-=360;
        if(distance< -1||distance>Math.Abs(sweep)+1||
            Math.Abs(sweep)>358&&(distance<1||distance>358))
        {
            estimate=Unclear("The pointer lies outside the calibrated scale or at an ambiguous wrap.");
            return;
        }
        double fraction=Unit(distance/Math.Abs(sweep));
        double result=r.Minimum+fraction*(r.Maximum-r.Minimum);
        estimate=new(Math.Round(result,6),null,Unit(.5*best+.5*(1-second/best)),
            "Linear scale. Verify pivot, endpoints, direction and parallax.");
    }

    static Estimate Number(int[] digits,InstrumentRegion region,double confidence,string note)
    {
        double n=0;
        foreach(int digit in digits)n=n*10+digit;
        string text=string.Concat(digits.Select(d=>d.ToString(CultureInfo.InvariantCulture)));
        if(region.Decimals>0)text=text.Insert(text.Length-region.Decimals,".");
        if(region.Decimals==digits.Length)text="0"+text;
        return new(n/Math.Pow(10,region.Decimals),text,confidence,note);
    }

    static readonly int[] masks=[63,6,91,79,102,109,125,7,127,111];
    static void Digits(Pixels p,InstrumentRegion r,ref Estimate estimate)
    {
        if(!Contrast(p,ref estimate))return;
        double width=p.W/(double)r.Digits;
        if(width<12||p.H<19)
        {
            estimate=Unclear("Select at least 12 × 19 pixels per digit.");
            return;
        }
        int[] digits=new int[r.Digits];
        double margin=1;
        for(int i=0;i<digits.Length;i++)
        {
            // Search small strips around the seven expected bars. A valid
            // segment must span most of the strip, not just one bright spot.
            double Strip(bool vertical,double x,double y)
            {
                double best=0;
                for(int off=-4;off<=4;off++)
                {
                    double total=0;
                    for(int j=-5;j<=5;j++)
                    {
                        int u=Math.Clamp((int)(width*(i+x+(vertical?off*.022:j*.03))),0,p.W-1);
                        int v=Math.Clamp((int)(p.H*(y+(vertical?j*.018:off*.013))),0,p.H-1);
                        total+=Unit((p.Light[v*p.W+u]-p.Low)/(p.High-p.Low));
                    }
                    best=Math.Max(best,total/11);
                }
                return best;
            }
            double[] bars=[Strip(false,.5,.075),Strip(true,.85,.27),Strip(true,.85,.73),Strip(false,.5,.925),
                Strip(true,.15,.73),Strip(true,.15,.27),Strip(false,.5,.5)];
            int mask=0;
            for(int b=0;b<bars.Length;b++)
            {
                if(bars[b]>=r.Threshold)mask|=1<<b;
                margin=Math.Min(margin,Math.Abs(bars[b]-r.Threshold));
            }
            digits[i]=Array.IndexOf(masks,mask);
            if(digits[i]<0||margin<.085)
            {
                estimate=Unclear("Ambiguous segment pattern. Align equal-width cells and check contrast.");
                return;
            }
        }
        estimate=Number(digits,r,Unit(.56+margin),"Seven-segment match. Decimal placement comes from calibration.");
    }

    // Offline printed numeric OCR. Normalize isolated, upright glyphs to
    // occupancy grids. A close runner-up or a poor shape fit yields no value.
    sealed record Glyph(int Digit,double Aspect,float[] Coverage);
    static readonly Lazy<Glyph[]> templates=new(BuildTemplates);
    static Glyph Normalize(Pixels p,double threshold,int left,int top,int width,int height,int digit=-1)
    {
        const int w=16,h=24;
        var grid=new float[w*h];
        for(int y=0;y<h*3;y++)
        {
            int row=(top+y*height/(h*3))*p.W;
            for(int x=0;x<w*3;x++)
                if(p.Light[row+left+x*width/(w*3)]>=threshold)grid[(y/3)*w+x/3]+=1/9f;
        }
        return new(digit,width/(double)height,grid);
    }
    static List<Rectangle> Columns(Pixels p,double threshold)
    {
        var list=new List<Rectangle>();
        int left=-1,top=p.H,bottom=-1;
        for(int x=0;x<=p.W;x++)
        {
            bool ink=false;
            if(x<p.W)
                for(int y=0;y<p.H;y++)
                    if(p.Light[y*p.W+x]>=threshold)
                    {
                        ink=true;
                        if(left<0)left=x;
                        top=Math.Min(top,y);bottom=Math.Max(bottom,y);
                    }
            if(ink||left<0)continue;
            if(bottom>top)list.Add(Rectangle.FromLTRB(left,top,x,bottom+1));
            left=-1;top=p.H;bottom=-1;
        }
        return list;
    }
    static Glyph[] BuildTemplates()
    {
        var bank=new List<Glyph>();
        using var bitmap=new Bitmap(96,112);
        using var center=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center};
        foreach(var family in new[]{"Segoe UI","Arial","Consolas","Tahoma","Verdana","Courier New"})
        foreach(var style in new[]{FontStyle.Regular,FontStyle.Bold})
        {
            using var font=new Font(family,78,style,GraphicsUnit.Pixel);
            for(int digit=0;digit<10;digit++)
            {
                using(var g=Graphics.FromImage(bitmap))
                {
                    g.Clear(Color.Black);
                    g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
                    g.DrawString(digit.ToString(CultureInfo.InvariantCulture),font,Brushes.White,48,56,center);
                }
                var p=new Pixels(bitmap,new("ocr",0,0,96,112));
                var rects=Columns(p,125);
                if(rects.Count!=1)continue;
                var b=rects[0];
                bank.Add(Normalize(p,125,b.X,b.Y,b.Width,b.Height,digit));
            }
        }
        return bank.ToArray();
    }
    static double Difference(Glyph a,Glyph b)
    {
        double error=0;
        for(int i=0;i<a.Coverage.Length;i++)error+=Math.Abs(a.Coverage[i]-b.Coverage[i]);
        return error/a.Coverage.Length+.12*Math.Abs(a.Aspect-b.Aspect);
    }
    static void Print(Pixels p,InstrumentRegion r,ref Estimate estimate)
    {
        if(!Contrast(p,ref estimate))return;
        double cutoff=p.Low+r.Threshold*(p.High-p.Low);
        var all=Columns(p,cutoff);
        int height=all.Select(v=>v.Height).DefaultIfEmpty().Max();
        var boxes=all.Where(b=>b.Height>=.7*height).ToArray();
        if(height<18||boxes.Length!=r.Digits||boxes.Any(b=>b.Width<4||b.Width>b.Height*1.05)||
            boxes.Max(b=>b.Y)-boxes.Min(b=>b.Y)>height*.21)
        {
            estimate=Unclear("Select upright, separate digits on a uniform background. Check the digit count.");
            return;
        }
        // Reject signs, unexpected punctuation and conflicting decimal points.
        var marks=all.Where(b=>b.Height<.7*height&&b.Width>1).ToArray();
        if(marks.Length>1||marks.Length==1&&(r.Decimals==0||marks[0].Height>.35*height||
           marks[0].Y<boxes[0].Y+.6*height||marks[0].Width>.35*height||
           marks[0].Width<.55*marks[0].Height||marks[0].Width>1.55*marks[0].Height||
           boxes.Count(b=>b.X<marks[0].X)!=r.Digits-r.Decimals))
        {
            estimate=Unclear("Unexpected marks or decimal position. Check the numeric area.");
            return;
        }
        int[] digits=new int[r.Digits];
        double confidence=1;
        for(int i=0;i<digits.Length;i++)
        {
            var b=boxes[i];
            var glyph=Normalize(p,cutoff,b.X,b.Y,b.Width,b.Height);
            var errors=Enumerable.Repeat(double.MaxValue,10).ToArray();
            foreach(var template in templates.Value)errors[template.Digit]=Math.Min(errors[template.Digit],Difference(glyph,template));
            int best=Array.IndexOf(errors,errors.Min());
            double score=errors[best];
            errors[best]=double.MaxValue;
            double margin=errors.Min()-score;
            if(score>.17||margin<.022)
            {
                estimate=Unclear("Printed character is ambiguous. Adjust the crop or verify manually.");
                return;
            }
            digits[i]=best;
            confidence=Math.Min(confidence,Unit(1-score*1.7-Math.Max(0,.1-margin)));
        }
        estimate=Number(digits,r,confidence,"Numeric template match. Verify digit style and calibrated decimal places.");
    }
}
