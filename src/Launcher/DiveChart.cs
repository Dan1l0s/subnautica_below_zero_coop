using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal sealed class DiveChart : Control {
    internal DiveChart(){DoubleBuffered=true;}
    protected override void OnPaint(PaintEventArgs e){
        var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
        g.ScaleTransform(Width/302f,Height/506f);
        using(var bg=new LinearGradientBrush(new Rectangle(0,0,302,506),Color.FromArgb(21,67,82),Color.FromArgb(6,24,40),75f))g.FillRectangle(bg,0,0,302,506);
        using(var contour=new Pen(Color.FromArgb(50,123,192,189),1)){
            for(int level=0;level<32;level++){
                var points=new PointF[81];
                for(int i=0;i<points.Length;i++){
                    double angle=i*Math.PI/40;double r=14+level*8+Math.Sin(angle*3+.5)*level*1.4+Math.Cos(angle*5+level*.12)*level*.8;
                    points[i]=new PointF((float)(62+Math.Cos(angle)*r*1.3),(float)(320+Math.Sin(angle)*r*.84));
                }g.DrawLines(contour,points);
            }
        }
        using(var grid=new Pen(Color.FromArgb(35,160,220,210))){for(int x=22;x<302;x+=36)g.DrawLine(grid,x,0,x,506);for(int y=16;y<506;y+=36)g.DrawLine(grid,0,y,302,y);}
        using(var pale=new SolidBrush(Color.FromArgb(170,229,221)))
        using(var strong=new Font("Segoe UI",34,FontStyle.Bold))
        using(var small=new Font("Consolas",10))
        using(var line=new Pen(Color.FromArgb(117,237,209),2)){
            g.DrawString("SUBNAUTICA",small,pale,24,29);g.DrawString("BELOW ZERO",small,pale,24,48);
            g.DrawString("Dive Link",strong,Brushes.White,19,84);
            g.DrawLine(line,26,154,81,154);
            var route=new[]{new PointF(49,350),new PointF(93,324),new PointF(132,333),new PointF(177,282),new PointF(220,265)};
            line.DashStyle=DashStyle.Dash;g.DrawLines(line,route);line.DashStyle=DashStyle.Solid;
            foreach(var point in new[]{route[0],route[4]}){g.DrawEllipse(line,point.X-10,point.Y-10,20,20);g.FillEllipse(pale,point.X-3,point.Y-3,6,6);}
            g.DrawString("DIVE LINK  /  0.22",small,pale,24,462);
        }
    }
}
