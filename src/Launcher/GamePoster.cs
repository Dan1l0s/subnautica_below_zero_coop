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
        int inset=Width/20;
        var footer=new Rectangle(inset,Height-bottom,Width-2*inset,bottom);
        var align=TextFormatFlags.SingleLine|TextFormatFlags.VerticalCenter|TextFormatFlags.NoPadding;
        TextRenderer.DrawText(e.Graphics,"Dive Link  /  "+global::ProductVersion.Current,Font,footer,ForeColor,align|TextFormatFlags.Left);
        TextRenderer.DrawText(e.Graphics,"by Dan1l0s",Font,footer,Color.FromArgb(151,203,216),align|TextFormatFlags.Right);
    }
    protected override void Dispose(bool disposing){if(disposing && poster!=null)poster.Dispose();base.Dispose(disposing);}
}
