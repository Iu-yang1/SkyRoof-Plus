using SharpGL;
using SharpGL.Shaders;
using SharpGL.VertexBuffers;

namespace SkyRoof
{
  // The native WGL window may have zero depth bits. A dedicated color
  // texture and depth renderbuffer guarantee depth testing independently
  // of its pixel format; only the 3D viewport is composited to GL_BACK.
  internal sealed class IcomScopeGpuDepthTarget : IDisposable
  {
    private readonly OpenGL gl;
    private readonly uint[] framebuffer = new uint[1], color = new uint[1], depth = new uint[1];
    private readonly ShaderProgram composite = new();
    private readonly VertexBufferArray vao = new();
    private Size capacity, size;
    private readonly int sourceSizeUniform;
    private readonly bool useDepth;

    internal IcomScopeGpuDepthTarget(OpenGL gl,bool useDepth=true)
    {
      this.gl = gl;
      this.useDepth=useDepth;
      gl.GenFramebuffersEXT(1, framebuffer);
      gl.GenTextures(1, color);
      if(useDepth) gl.GenRenderbuffersEXT(1, depth);
      composite.Create(gl, VertexShader, FragmentShader, null);
      composite.AssertValid(gl);
      composite.Bind(gl);
      gl.Uniform1(composite.GetUniformLocation(gl, "uColor"), 4);
      sourceSizeUniform = composite.GetUniformLocation(gl, "uSourceSize");
      composite.Unbind(gl);
      vao.Create(gl);
    }

    internal void Begin(Size requested)
    {
      gl.BindFramebufferEXT(OpenGL.GL_FRAMEBUFFER_EXT, framebuffer[0]);
      Size next = IcomScopeGpuCapacity.Grow(capacity, requested);
      if (next != capacity) Resize(next);
      size = requested;
      gl.DrawBuffer(OpenGL.GL_COLOR_ATTACHMENT0_EXT);
      gl.Viewport(0, 0, size.Width, size.Height);
      gl.Disable(OpenGL.GL_SCISSOR_TEST);
      gl.Disable(OpenGL.GL_BLEND);
      gl.Disable(OpenGL.GL_DEPTH_TEST);
      gl.ClearColor(5f / 255, 8f / 255, 14f / 255, 1);
      if(useDepth) gl.ClearDepth(1);
      gl.Clear(useDepth ? OpenGL.GL_COLOR_BUFFER_BIT | OpenGL.GL_DEPTH_BUFFER_BIT : OpenGL.GL_COLOR_BUFFER_BIT);
    }

    private void Resize(Size requested)
    {
      Serilog.Log.Debug("Allocating scope framebuffer {Width}x{Height}, depth={Depth}",requested.Width,requested.Height,useDepth?24:0);
      gl.ActiveTexture(OpenGL.GL_TEXTURE0 + 4);
      gl.BindTexture(OpenGL.GL_TEXTURE_2D, color[0]);
      gl.TexParameter(OpenGL.GL_TEXTURE_2D, OpenGL.GL_TEXTURE_MIN_FILTER, OpenGL.GL_NEAREST);
      gl.TexParameter(OpenGL.GL_TEXTURE_2D, OpenGL.GL_TEXTURE_MAG_FILTER, OpenGL.GL_NEAREST);
      gl.TexParameter(OpenGL.GL_TEXTURE_2D, OpenGL.GL_TEXTURE_WRAP_S, OpenGL.GL_CLAMP_TO_EDGE);
      gl.TexParameter(OpenGL.GL_TEXTURE_2D, OpenGL.GL_TEXTURE_WRAP_T, OpenGL.GL_CLAMP_TO_EDGE);
      gl.TexImage2D(OpenGL.GL_TEXTURE_2D, 0, OpenGL.GL_RGBA8, requested.Width, requested.Height, 0,
        OpenGL.GL_RGBA, OpenGL.GL_UNSIGNED_BYTE, IntPtr.Zero);
      gl.FramebufferTexture2DEXT(OpenGL.GL_FRAMEBUFFER_EXT, OpenGL.GL_COLOR_ATTACHMENT0_EXT,
        OpenGL.GL_TEXTURE_2D, color[0], 0);
      if(useDepth)
      {
        gl.BindRenderbufferEXT(OpenGL.GL_RENDERBUFFER_EXT, depth[0]);
        gl.RenderbufferStorageEXT(OpenGL.GL_RENDERBUFFER_EXT, OpenGL.GL_DEPTH_COMPONENT24,
          requested.Width, requested.Height);
        gl.FramebufferRenderbufferEXT(OpenGL.GL_FRAMEBUFFER_EXT, OpenGL.GL_DEPTH_ATTACHMENT_EXT,
          OpenGL.GL_RENDERBUFFER_EXT, depth[0]);
        gl.BindRenderbufferEXT(OpenGL.GL_RENDERBUFFER_EXT, 0);
      }
      gl.DrawBuffer(OpenGL.GL_COLOR_ATTACHMENT0_EXT);
      uint status = gl.CheckFramebufferStatusEXT(OpenGL.GL_FRAMEBUFFER_EXT);
      if (status != OpenGL.GL_FRAMEBUFFER_COMPLETE_EXT)
        throw new InvalidOperationException($"3D scope framebuffer incomplete: 0x{status:X}");
      capacity = requested;
      Serilog.Log.Information("Icom Scope framebuffer capacity ready: {Width}x{Height}, depth={Depth}",capacity.Width,capacity.Height,useDepth?24:0);
    }

    internal void End()
    {
      gl.BindFramebufferEXT(OpenGL.GL_FRAMEBUFFER_EXT, 0);
      gl.DrawBuffer(OpenGL.GL_BACK);
    }

    internal void Present(Rectangle rect, int surfaceHeight)
    {
      gl.Disable(OpenGL.GL_DEPTH_TEST);
      gl.Disable(OpenGL.GL_BLEND);
      gl.Disable(OpenGL.GL_SCISSOR_TEST);
      gl.Viewport(rect.X, surfaceHeight - rect.Bottom, rect.Width, rect.Height);
      gl.ActiveTexture(OpenGL.GL_TEXTURE0 + 4);
      gl.BindTexture(OpenGL.GL_TEXTURE_2D, color[0]);
      composite.Bind(gl);
      gl.Uniform2(sourceSizeUniform, (float)size.Width, (float)size.Height);
      vao.Bind(gl);
      gl.DrawArrays(OpenGL.GL_TRIANGLE_STRIP, 0, 4);
      vao.Unbind(gl);
      composite.Unbind(gl);
    }

    public void Dispose()
    {
      End();
      vao.Delete(gl);
      composite.Delete(gl);
      gl.DeleteFramebuffersEXT(1, framebuffer);
      if(useDepth) gl.DeleteRenderbuffersEXT(1, depth);
      gl.DeleteTextures(1, color);
    }

    private const string VertexShader = """
      #version 330 core
      out vec2 uv;
      void main() {
        uv=vec2(float(gl_VertexID/2),float(gl_VertexID%2));
        gl_Position=vec4(uv*2.0-1.0,0,1);
      }
      """;

    private const string FragmentShader = """
      #version 330 core
      in vec2 uv;
      uniform sampler2D uColor;
      out vec4 color;
      uniform vec2 uSourceSize;
      void main() {
        ivec2 pixel=clamp(ivec2(uv*uSourceSize),ivec2(0),ivec2(uSourceSize)-1);
        color=texelFetch(uColor,pixel,0);
      }
      """;
  }
}
