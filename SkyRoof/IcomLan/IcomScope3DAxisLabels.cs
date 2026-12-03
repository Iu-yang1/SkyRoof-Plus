using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using SharpGL;

namespace SkyRoof
{
  internal sealed record IcomScope3DRenderOptions(IcomScope3DCamera Camera, double Lag,
    IcomScope3DOverlay[] Guides, IcomScopeFrequencyAxis Axis, float Alpha)
  { internal bool Standalone { get; init; } }

  internal sealed class IcomScope3DAxisLabels : IDisposable
  {
    private readonly OpenGL gl;
    private readonly uint[] texture = new uint[1];
    private const int LabelWidth = 100, LabelHeight = 18;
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

    internal void Bind(IcomScopeFrequencyAxis axis, int intervals)
    {
      BindTexture();
      var values = Enumerable.Range(0, intervals+1)
        .Select(i => (axis.Frequency(i/(float)intervals)/1e6).ToString("0.000000",CultureInfo.InvariantCulture)).ToArray();
      if (current.SequenceEqual(values)) return;
      using var image = new Bitmap(LabelWidth, LabelHeight * values.Length, PixelFormat.Format32bppArgb);
      using (var graphics = Graphics.FromImage(image))
      using (var font = new Font("Segoe UI", 8f))
      using (var background = new SolidBrush(Color.FromArgb(195,5,8,14)))
      using (var text = new SolidBrush(Color.FromArgb(218,233,240)))
      using (var format = new StringFormat { Alignment = StringAlignment.Center })
      {
        graphics.Clear(Color.Transparent);
        for (int i=0; i<values.Length; i++)
        {
          var rect = new Rectangle(0,i*LabelHeight,LabelWidth,LabelHeight);
          graphics.FillRectangle(background,rect);
          graphics.DrawString(values[i],font,text,rect,format);
        }
      }
      var data=image.LockBits(new Rectangle(Point.Empty,image.Size),ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
      try
      {
        var pixels=new int[image.Width*image.Height];
        for(int y=0;y<image.Height;y++) Marshal.Copy(data.Scan0+y*data.Stride,pixels,y*image.Width,image.Width);
        gl.TexImage2D(OpenGL.GL_TEXTURE_2D,0,OpenGL.GL_RGBA8,image.Width,image.Height,0,
          OpenGL.GL_BGRA,OpenGL.GL_UNSIGNED_BYTE,pixels);
        current=values;
      }
      finally { image.UnlockBits(data); }
    }

    internal IEnumerable<(RectangleF Box,int Row)> Layout(Rectangle rect,IcomScope3DCamera camera,int intervals)
    {
      var occupied = new List<RectangleF>();
      float aspect=rect.Width/(float)rect.Height;
      for(int i=0;i<=intervals;i++)
      {
        var p=camera.Project(i/(float)intervals,0,0,aspect);
        if (Math.Abs(p.X)>1.01f || Math.Abs(p.Y)>1.01f) continue;
        float w=Math.Min(2,2f*LabelWidth/rect.Width), h=Math.Min(2,2f*LabelHeight/rect.Height);
        var box=new RectangleF(Math.Clamp(p.X-w/2,-1,1-w),Math.Clamp(p.Y-h,-1,1-h),w,h);
        if (occupied.Any(b=>b.IntersectsWith(box))) continue;
        occupied.Add(box);
        yield return (box,i);
      }
    }

    public void Dispose() => gl.DeleteTextures(1,texture);
  }
}
