using System;
using System.IO;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Collections.Generic;

class BoardBrand
{
    static byte[] Make(int n)
    {
        using(var bmp=new Bitmap(n,n,PixelFormat.Format32bppArgb))
        using(var graphics=Graphics.FromImage(bmp))
        using(var background=new SolidBrush(Color.FromArgb(0,126,114)))
        using(var pen=new Pen(Color.White,6))
        using(var path=new GraphicsPath())
        using(var stream=new MemoryStream())
        {
            graphics.SmoothingMode=SmoothingMode.AntiAlias;
            graphics.ScaleTransform(n/64f,n/64f);
            path.AddArc(1,1,26,26,180,90);path.AddArc(37,1,26,26,270,90);
            path.AddArc(37,37,26,26,0,90);path.AddArc(1,37,26,26,90,90);path.CloseFigure();
            graphics.FillPath(background,path);
            pen.LineJoin=LineJoin.Round;pen.StartCap=pen.EndCap=LineCap.Round;
            graphics.DrawLines(pen,new[]{new Point(17,17),new Point(17,47),new Point(37,47),new Point(47,37)});
            graphics.DrawLines(pen,new[]{new Point(17,31),new Point(33,31),new Point(46,18)});
            graphics.FillEllipse(Brushes.White,40,12,12,12);
            graphics.FillEllipse(Brushes.White,41,31,12,12);
            graphics.FillEllipse(Brushes.White,11,11,12,12);
            bmp.Save(stream,ImageFormat.Png);
            return stream.ToArray();
        }
    }
    static void Main()
    {
        var sizes=new byte[]{16,24,32,48,64,128,0};
        var imgs=new List<byte[]>();
        foreach(var dim in sizes)imgs.Add(Make(dim==0?256:dim));
        using(var w=new BinaryWriter(File.Create("build/BoardTrace.ico")))
        {
            w.Write((short)0);w.Write((short)1);w.Write((short)sizes.Length);
            int start=6+16*sizes.Length;
            for(int i=0;i<sizes.Length;i++){w.Write(sizes[i]);w.Write(sizes[i]);w.Write((short)0);w.Write((short)1);w.Write((short)32);w.Write(imgs[i].Length);w.Write(start);start+=imgs[i].Length;}
            foreach(var image in imgs)w.Write(image);
        }
    }
}