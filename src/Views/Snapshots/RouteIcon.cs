using System.Drawing;
using System.Drawing.Drawing2D;

namespace Nmea.Diagnostics;

internal static class RouteIcon
{
    internal static void Draw(Graphics g,Color color,string command)
    {
        g.SmoothingMode=SmoothingMode.AntiAlias;
        using var p=new Pen(color,1.8f){LineJoin=LineJoin.Round,StartCap=LineCap.Round,EndCap=LineCap.Round};
        void Path(params Point[] path)=>g.DrawLines(p,path);
        switch(command)
        {
            case "find":
                g.DrawEllipse(p,3,3,13,13);g.DrawLine(p,14,14,22,22);break;
            case "settings":
                g.DrawLine(p,3,7,21,7);g.DrawLine(p,3,17,21,17);
                g.DrawLine(p,8,3,8,11);g.DrawLine(p,16,13,16,21);break;
            case "job":
                g.DrawRectangle(p,4,4,16,18);g.DrawRectangle(p,8,2,8,4);
                Path(new(8,13),new(11,16),new(16,10));break;
            case "dashboard":
                foreach(int x in new[]{2,14}) foreach(int y in new[]{2,14})g.DrawRectangle(p,x,y,8,8);
                break;
            case "fault":
                Path(new(12,2),new(23,21),new(1,21),new(12,2));
                g.DrawLine(p,12,9,12,14);g.DrawEllipse(p,11.5f,17,.8f,.8f);break;
            case "signal":
                Path(new(1,12),new(5,12),new(9,4),new(14,20),new(18,12),new(23,12));break;
            case "adapter":
            case "equipment":
                g.DrawRectangle(p,2,3,20,14);g.DrawLine(p,12,17,12,21);g.DrawLine(p,6,21,18,21);
                g.DrawLine(p,6,8,10,8);g.DrawLine(p,6,12,17,12);break;
            case "energy":
                Path(new(14,1),new(4,14),new(11,14),new(9,23),new(20,9),new(13,9),new(14,1));break;
            case "switch":
                g.DrawArc(p,2,6,12,12,90,180);g.DrawArc(p,10,6,12,12,-90,180);
                g.DrawLine(p,8,6,16,6);g.DrawLine(p,8,18,16,18);g.DrawEllipse(p,13,10,4,4);break;
            case "history":
                g.DrawEllipse(p,2,2,20,20);Path(new(12,6),new(12,12),new(17,15));break;
            case "traffic":
                for(int y=5;y<=19;y+=7){g.DrawLine(p,2,y,4,y);g.DrawLine(p,9,y,22,y);}
                break;
            case "activity":
                Path(new(12,2),new(21,5),new(20,14),new(17,19),new(12,22),new(7,19),new(4,14),new(3,5),new(12,2));
                Path(new(8,12),new(11,15),new(16,9));break;
            case "marineDemo":
                Path(new(1,16),new(7,11),new(12,13),new(17,5),new(23,3));
                Path(new(12,13),new(17,21),new(23,18));break;
            case "demo":
                g.DrawEllipse(p,2,2,20,20);
                g.DrawPolygon(p,new Point[]{new(10,8),new(16,12),new(10,16)});break;
            case "open":
                Path(new(3,10),new(3,5),new(10,5),new(13,8),new(21,8),new(21,10));
                Path(new(3,10),new(23,10),new(21,20),new(3,20),new(3,10));break;
            case "connect":
                Path(new(5,9),new(19,9),new(19,14),new(15,18),new(9,18),new(5,14),new(5,9));
                g.DrawLine(p,8,3,8,9);g.DrawLine(p,16,3,16,9);g.DrawLine(p,12,18,12,22);break;
            case "marine":
                g.DrawEllipse(p,9,1,6,6);g.DrawEllipse(p,1,16,6,6);g.DrawEllipse(p,17,16,6,6);
                Path(new(4,16),new(4,11),new(20,11),new(20,16));g.DrawLine(p,12,7,12,11);break;
            case "vessel":
                Path(new(5,13),new(5,6),new(19,6),new(19,13));
                Path(new(6,21),new(2,14),new(12,10),new(22,14),new(18,21));
                g.DrawLine(p,12,10,12,20);g.DrawLine(p,12,3,12,6);break;
            case "recordings":
                Path(new(2,17),new(2,2),new(15,2));g.DrawRectangle(p,6,6,15,16);
                g.DrawLine(p,10,11,17,11);g.DrawLine(p,10,16,16,16);break;
            case "engines":
                g.DrawArc(p,2,3,20,20,150,240);g.DrawLine(p,12,14,18,8);g.DrawLine(p,7,19,17,19);break;
            case "battery":
                g.DrawRectangle(p,1,6,19,12);g.DrawLine(p,23,10,23,14);
                g.DrawLine(p,5,10,5,14);g.DrawLine(p,9,10,9,14);g.DrawLine(p,13,10,13,14);break;
            case "catalog":
                g.DrawRectangle(p,3,2,17,20);g.DrawLine(p,8,2,8,22);
                g.DrawLine(p,11,8,17,8);g.DrawLine(p,11,12,16,12);break;
        }
    }
}
