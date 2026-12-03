using System.Drawing.Imaging;
using System.Drawing.Text;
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

  internal readonly record struct IcomScope3DLabel(string Text,Color Color,float Frequency,float Age,float Level);

  internal sealed class IcomScope3DAxisLabels : IDisposable
  {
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
      using (var background = new SolidBrush(Color.FromArgb(12,19,28)))
      using (var format = new StringFormat { Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center })
      {
        graphics.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
        graphics.Clear(Color.Transparent);
        for(int i=0;i<values.Length;i++)
        {
          var rect=new Rectangle(0,i*labelHeight,labelWidth,labelHeight);
          graphics.FillRectangle(background,rect);
          using var ink=new SolidBrush(colors[i]);
          graphics.DrawString(values[i],font,ink,rect,format);
        }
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

    internal static IcomScope3DLabel[] Entries(IcomScope3DRenderOptions options,int intervals)
    {
      var entries=new List<IcomScope3DLabel>();
      // RF labels first so they win collisions with ordinary tick labels.
      foreach(var guide in options.Guides)
        if(guide.Label is { } caption)
          entries.Add(new(caption,guide.Tint,guide.StartX,0,160));
      if(options.Guides.Any(x=>x.EndAge<0))
        entries.Add(new("Orekit +10 s",Color.LightSkyBlue,0.5f,-IcomScope3DOverlay.FutureDepth,0));
      for(int i=0;i<=intervals;i++)
        entries.Add(new((options.Axis.Frequency(i/(float)intervals)/1e6).ToString("0.000000",CultureInfo.InvariantCulture),
          Color.FromArgb(240,246,252),i/(float)intervals,0,0));
      return entries.ToArray();
    }

    internal IEnumerable<(RectangleF Box,int Row,float WidthFraction)> Layout(Rectangle rect,IcomScope3DCamera camera,IReadOnlyList<IcomScope3DLabel> entries)
    {
      var occupied=new List<Rectangle>();
      float aspect=rect.Width/(float)rect.Height;
      for(int i=0;i<entries.Count;i++)
      {
        var entry=entries[i];
        var p=camera.Project(entry.Frequency,entry.Age,entry.Level,aspect);
        if(Math.Abs(p.X)>1.01f || Math.Abs(p.Y)>1.01f) continue;
        int w=Math.Min(rect.Width,widths[i]),h=Math.Min(rect.Height,labelHeight);
        int left=Math.Clamp((int)Math.Round((p.X+1)*rect.Width/2-w/2.0),0,rect.Width-w);
        int top=Math.Clamp((int)Math.Round((1-p.Y)*rect.Height/2),0,rect.Height-h);
        var box=new Rectangle(left,top,w,h);
        while(entry.Level>0 && occupied.Any(b=>b.IntersectsWith(box)) && box.Top>=h) box.Offset(0,-h);
        if(occupied.Any(b=>b.IntersectsWith(box))) continue;
        occupied.Add(box);
        yield return (new RectangleF(2f*box.Left/rect.Width-1,1-2f*box.Bottom/rect.Height,
          2f*box.Width/rect.Width,2f*box.Height/rect.Height),i,w/(float)labelWidth);
      }
    }

    public void Dispose() => gl.DeleteTextures(1,texture);
  }
}
