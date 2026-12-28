using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
class MakeIcon{
 static void Main(){
  int[] sizes={16,24,32,48,64,128,256};
  using(var writer=new BinaryWriter(File.Create("meter.ico"))){
    writer.Write((ushort)0);writer.Write((ushort)1);writer.Write((ushort)sizes.Length);
    byte[][] data=new byte[sizes.Length][];int at=6+16*sizes.Length;
    for(int i=0;i<sizes.Length;i++){
      int sz=sizes[i];
      using(var b=new Bitmap(sz,sz))using(var g=Graphics.FromImage(b))using(var ms=new MemoryStream()){
       g.SmoothingMode=SmoothingMode.AntiAlias;g.Clear(Color.Transparent);g.ScaleTransform(sz/64f,sz/64f);
       using(var p=new GraphicsPath()){
        p.AddArc(2,2,25,25,180,90);p.AddArc(37,2,25,25,270,90);p.AddArc(37,37,25,25,0,90);p.AddArc(2,37,25,25,90,90);p.CloseFigure();
        using(var br=new SolidBrush(Color.FromArgb(0,101,89)))g.FillPath(br,p);
       }
       for(int j=0;j<3;j++)g.FillRectangle(Brushes.White,15+13*j,36-j*10,8,12+10*j);
       b.Save(ms,ImageFormat.Png);data[i]=ms.ToArray();
      }
      writer.Write((byte)sz);writer.Write((byte)sz);writer.Write((ushort)0);writer.Write((ushort)1);writer.Write((ushort)32);writer.Write(data[i].Length);writer.Write(at);at+=data[i].Length;
    }
    foreach(var d in data)writer.Write(d);
  }
 }
}
