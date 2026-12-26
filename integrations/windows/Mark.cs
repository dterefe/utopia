using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;

namespace Utopia.Folio;

internal enum Light { Offline, Ready, Working, Attention, Paused }
internal static class Mark
{
    [DllImport("user32.dll")]private static extern bool DestroyIcon(IntPtr h);
    internal static Icon Draw(Light? state)
    {
        using var bitmap=new Bitmap(64,64,System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g=Graphics.FromImage(bitmap);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
        using var border=new GraphicsPath();
        border.AddRoundedRectangle(new Rectangle(1,1,62,62),new Size(12,12));
        using var bg=new SolidBrush(Color.FromArgb(15,15,16));
        using var edge=new Pen(Color.FromArgb(144,144,148),2);
        g.FillPath(bg,border);g.DrawPath(edge,border);
        using var font=new Font("Georgia",41,FontStyle.Regular,GraphicsUnit.Pixel);
        using var sf=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center};
        g.DrawString("U",font,Brushes.WhiteSmoke,new RectangleF(0,0,64,64),sf);
        if(state!=null)
        {
            using var brush=new SolidBrush(state switch {
                Light.Ready=>Color.FromArgb(74,219,146), Light.Working=>Color.FromArgb(105,183,255),
                Light.Attention=>Color.FromArgb(255,198,66),Light.Paused=>Color.FromArgb(172,174,181),
                _=>Color.FromArgb(249,97,96)
            });
            g.FillEllipse(bg,37,37,27,27);g.FillEllipse(brush,40,40,21,21);
        }
        var handle=bitmap.GetHicon();
        try {using var temp=Icon.FromHandle(handle);return (Icon)temp.Clone();}
        finally{DestroyIcon(handle);}
    }
}
