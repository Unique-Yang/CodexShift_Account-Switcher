using System;
using System.IO;
using System.Drawing;
using System.Drawing.Imaging;
namespace Switcher {
    static class IconBuilder {
        static void Main() {
            var sizes=new[]{16,24,32,48,64,128,256};
            using (var file = new BinaryWriter(File.Create(@"src\Switcher.ico"))) {
                file.Write((ushort)0); file.Write((ushort)1); file.Write((ushort)sizes.Length);
                int offset=6+sizes.Length*16;
                foreach (var size in sizes) {
                    using(var image=new Bitmap(size,size))
                    using(var graphics=Graphics.FromImage(image))
                    using(var data=new MemoryStream()) {
                        graphics.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                        graphics.ScaleTransform(size/32f,size/32f);
                        using(var box=new System.Drawing.Drawing2D.GraphicsPath())
                        using(var brush=new SolidBrush(Color.FromArgb(25,28,42)))
                        using(var pen=new Pen(Color.White,2.3f)) {
                            box.AddArc(1,1,15,15,180,90); box.AddArc(16,1,15,15,270,90);
                            box.AddArc(16,16,15,15,0,90); box.AddArc(1,16,15,15,90,90);
                            box.CloseFigure(); graphics.FillPath(brush,box);
                            pen.StartCap=pen.EndCap=System.Drawing.Drawing2D.LineCap.Round;
                            pen.LineJoin=System.Drawing.Drawing2D.LineJoin.Round;
                            graphics.DrawLines(pen,new[]{new Point(8,11),new Point(13,16),new Point(8,21)});
                            pen.Color=Color.FromArgb(138,233,218); graphics.DrawLine(pen,16,21,23,21);
                        }
                        image.Save(data,ImageFormat.Png);
                        file.Write((byte)size); file.Write((byte)size); file.Write((ushort)0);
                        file.Write((ushort)1); file.Write((ushort)32);
                        file.Write((int)data.Length); file.Write(offset);
                        long position=file.BaseStream.Position;
                        file.BaseStream.Position=offset; file.Write(data.ToArray()); offset+=(int)data.Length;
                        file.BaseStream.Position=position;
                    }
                }
            }
        }
    }
}
