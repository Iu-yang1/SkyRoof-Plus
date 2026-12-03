using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using SharpGL;

namespace SkyRoof
{
  internal sealed record IcomScope3DRenderOptions(IcomScope3DCamera Camera, double Lag,
    IcomScope3DOverlay[] Guides, IcomScopeFrequencyAxis Axis, float Alpha)
  {
    internal bool Standalone { get; init; }
    internal int Dpi { get; init; } = 96;
  }

  internal readonly record struct IcomScope3DLabel(string Text,Color Color,float Frequency,float Age,float Level,int Priority=0);

  internal sealed class IcomScope3DAxisLabels : IDisposable
  {
    private const int TuningPriority=100,PredictionPriority=80,TickPriority=10;
    private readonly OpenGL gl;
    private readonly uint[] texture = new uint[1];
    private int labelWidth=132,labelHeight=22;
    private int[] widths=[];
    private int cachedDpi;
    private Color[] currentColors=[];
    private string[] current = [];

    internal IcomScope3DAxisLabels(OpenGL gl)
    {
      this.gl = gl;
      gl.GenTextures(1, texture);
      BindTexture();
      gl.TexParameter(OpenGL.GL_TEXTURE_2D, OpenGL.GL_TEXTURE_MIN_FILTER, OpenGL.GL_NEAREST);
      gl.TexParameter(OpenGL.GL_TEXTURE_2D, OpenGL.GL_TEXTURE_MAG_FILTER, OpenGL.GL_NEAREST);
      gl.TexParameter(OpenGL.GL_TEXTURE_2D, OpenGL.GL_TEXTURE_WRAP_S, OpenGL.GL_CLAMP_TO_EDGE);
      gl.TexParameter(OpenGL.GL_TEXTURE_2D, OpenGL.GL_TEXTURE_WRAP_T, OpenGL.GL_CLAMP_TO_EDGE);
    }

    private void BindTexture()
    {
      gl.ActiveTexture(OpenGL.GL_TEXTURE0 + 5);
      gl.BindTexture(OpenGL.GL_TEXTURE_2D, texture[0]);
    }

    internal void Bind(IReadOnlyList<IcomScope3DLabel> entries,int dpi)
    {
      BindTexture();
      dpi=Math.Max(96,dpi);
      var values=entries.Select(x=>x.Text).ToArray();
      var colors=entries.Select(x=>x.Color).ToArray();
      if(cachedDpi==dpi && current.SequenceEqual(values) && currentColors.SequenceEqual(colors)) return;
      labelHeight=(int)Math.Ceiling(23.0*dpi/96);
      using var font = new Font("Segoe UI",14f*dpi/96,FontStyle.Regular,GraphicsUnit.Pixel);
      using(var measure=new Bitmap(1,1))
      using(var graphics=Graphics.FromImage(measure))
        widths=values.Select(value=>2*(int)Math.Ceiling((graphics.MeasureString(value,font).Width+8*dpi/96)/2)).ToArray();
      labelWidth=widths.Max();
      using var image = new Bitmap(labelWidth,labelHeight*values.Length,PixelFormat.Format32bppArgb);
      using (var graphics = Graphics.FromImage(image))
      {
        graphics.Clear(Color.Transparent);
        for(int i=0;i<values.Length;i++)
          DrawOutlinedText(graphics,values[i],font,new Rectangle(0,i*labelHeight,labelWidth,labelHeight),colors[i],dpi);
      }
      var data=image.LockBits(new Rectangle(Point.Empty,image.Size),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
      try
      {
        var pixels=new int[image.Width*image.Height];
        for(int y=0;y<image.Height;y++) Marshal.Copy(data.Scan0+y*data.Stride,pixels,y*image.Width,image.Width);
        gl.TexImage2D(OpenGL.GL_TEXTURE_2D,0,OpenGL.GL_RGBA8,image.Width,image.Height,0,
          OpenGL.GL_BGRA,OpenGL.GL_UNSIGNED_BYTE,pixels);
        current=values; currentColors=colors; cachedDpi=dpi;
      }
      finally { image.UnlockBits(data); }
    }

    internal static void DrawOutlinedText(Graphics graphics,string text,Font font,Rectangle rect,Color color,int dpi)
    {
      if(string.IsNullOrEmpty(text)) return;
      using var path=new GraphicsPath();
      using var format=new StringFormat { Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center };
      float emSize=font.Unit==GraphicsUnit.Pixel?font.Size:graphics.DpiY*font.SizeInPoints/72f;
      path.AddString(text,font.FontFamily,(int)font.Style,emSize,rect,format);
      graphics.SmoothingMode=SmoothingMode.AntiAlias;
      using var outline=new Pen(Color.FromArgb(232,8,12,18),2f*Math.Max(96,dpi)/96) { LineJoin=LineJoin.Round };
      using var ink=new SolidBrush(color);
      graphics.DrawPath(outline,path);
      graphics.FillPath(ink,path);
    }

    internal static IcomScope3DLabel[] Entries(IcomScope3DRenderOptions options,int intervals)
    {
      var entries=new List<IcomScope3DLabel>();
      // Coincident tuning roles share a frequency readout; distinct RF
      // frequencies retain independent guides even inside the tick tolerance.
      foreach(var group in options.Guides.Where(g=>g.Label!=null).GroupBy(g=>options.Axis.Frequency(g.StartX)))
      {
        var guide=group.First();
        var captions=group.Select(g=>g.Label).OfType<string>().Distinct().ToArray();
        string caption=captions.Length==1?captions[0]:
          string.Join("/",captions.Select(c=>c[..c.LastIndexOf(' ')]))+" "+
          (group.Key/1e6).ToString("0.000000",CultureInfo.InvariantCulture);
        entries.Add(new(caption,guide.Tint,guide.StartX,0,160,TuningPriority));
      }
      var prediction=options.Guides.Where(x=>x.EndAge<0).OrderBy(x=>x.EndAge).FirstOrDefault();
      if(prediction.EndAge<0)
      {
        float level=(prediction.Height+0.3f)*160/options.Camera.Height;
        float seconds=-prediction.EndAge/IcomScope3DOverlay.FutureDepth*IcomScopeOrbitForecast.HorizonSeconds;
        entries.Add(new($"Orekit +{seconds:0.#} s",Color.LightSkyBlue,prediction.EndX,prediction.EndAge,level,PredictionPriority));
      }
      double spanHz=Math.Abs(options.Axis.Frequency(1)-options.Axis.Frequency(0));
      double toleranceHz=Math.Min(150,spanHz/(4*intervals));
      for(int i=0;i<=intervals;i++)
      {
        float fraction=i/(float)intervals;
        long hz=options.Axis.Frequency(fraction);
        if(entries.Any(x=>x.Age==0 && Math.Abs(options.Axis.Frequency(x.Frequency)-hz)<=toleranceHz))
          continue;
        entries.Add(new((hz/1e6).ToString("0.000000",CultureInfo.InvariantCulture),
          Color.FromArgb(240,246,252),fraction,0,0,TickPriority));
      }
      return entries.ToArray();
    }

    internal IEnumerable<(RectangleF Box,int Row,float WidthFraction)> Layout(Rectangle rect,IcomScope3DCamera camera,IReadOnlyList<IcomScope3DLabel> entries) =>
      Layout(rect,camera,entries,widths,labelHeight,labelWidth);

    internal static IEnumerable<(RectangleF Box,int Row,float WidthFraction)> Layout(Rectangle rect,IcomScope3DCamera camera,
      IReadOnlyList<IcomScope3DLabel> entries,IReadOnlyList<int> widths,int labelHeight,int labelWidth)
    {
      var occupied=new List<Rectangle>();
      int padding=Math.Max(1,labelHeight/12);
      bool Collides(Rectangle box)
      {
        var padded=Rectangle.Inflate(box,padding,padding);
        return occupied.Any(b=>b.IntersectsWith(padded));
      }
      float aspect=rect.Width/(float)rect.Height;
      // Sort row indices, not the atlas entries: UV rows remain unchanged.
      foreach(int i in Enumerable.Range(0,entries.Count).OrderByDescending(i=>entries[i].Priority))
      {
        var entry=entries[i];
        var p=camera.Project(entry.Frequency,entry.Age,entry.Level,aspect);
        if(Math.Abs(p.X)>1.01f || Math.Abs(p.Y)>1.01f) continue;
        int w=Math.Min(rect.Width,widths[i]),h=Math.Min(rect.Height,labelHeight);
        int left=Math.Clamp((int)Math.Round((p.X+1)*rect.Width/2-w/2.0),0,rect.Width-w);
        int top=Math.Clamp((int)Math.Round((1-p.Y)*rect.Height/2),0,rect.Height-h);
        var box=new Rectangle(left,top,w,h);
        while(entry.Priority==TuningPriority && Collides(box) && box.Top>=h+padding)
          box.Offset(0,-h-padding);
        if(Collides(box)) continue;
        occupied.Add(box);
        yield return (new RectangleF(2f*box.Left/rect.Width-1,1-2f*box.Bottom/rect.Height,
          2f*box.Width/rect.Width,2f*box.Height/rect.Height),i,w/(float)labelWidth);
      }
    }

    public void Dispose() => gl.DeleteTextures(1,texture);
  }
}
