using System;
using System.Drawing;
using System.Windows.Forms;

internal sealed class GamePoster : Control {
    readonly Image poster;
    internal GamePoster(){
        DoubleBuffered=true;
        using(var stream=typeof(GamePoster).Assembly.GetManifestResourceStream("below-zero-poster"))
        using(var image=Image.FromStream(stream))poster=new Bitmap(image);
    }
    protected override void OnPaint(PaintEventArgs e){
        base.OnPaint(e);
        int bottom=Height*55/506;
        e.Graphics.DrawImage(poster,new Rectangle(0,0,Width,Height-bottom));
        TextRenderer.DrawText(e.Graphics,"Dive Link   /   0.23",Font,new Rectangle(0,Height-bottom,Width,bottom),ForeColor);
    }
    protected override void Dispose(bool disposing){if(disposing && poster!=null)poster.Dispose();base.Dispose(disposing);}
}
