using SharpGL;
using SharpGL.Shaders;
using SharpGL.VertexBuffers;

namespace SkyRoof
{
  // One texel per unique mesh vertex; the 60 Hz projection, slice and
  // triangle validity reuse this result without repeating the peak search.
  internal sealed class IcomScopeGpuReduction : IDisposable
  {
    private readonly OpenGL gl;
    private readonly ShaderProgram shader=new();
    private readonly VertexBufferArray vao=new();
    private readonly uint[] framebuffer=new uint[1],texture=new uint[1];
    private readonly Dictionary<string,int> uniforms=new();
    private Size size;

    internal IcomScopeGpuReduction(OpenGL gl)
    {
      this.gl=gl;
      shader.Create(gl,VertexShader,FragmentShader,null);
      shader.AssertValid(gl);
      shader.Bind(gl);
      foreach(string name in new[]{"uRaw","uMeta","uTime","uRows","uHead","uColumns","uRange"})
        uniforms[name]=shader.GetUniformLocation(gl,name);
      gl.Uniform1(uniforms["uRaw"],0);
      gl.Uniform1(uniforms["uMeta"],1);
      gl.Uniform1(uniforms["uTime"],3);
      shader.Unbind(gl);
      vao.Create(gl);
      gl.GenFramebuffersEXT(1,framebuffer);
      gl.GenTextures(1,texture);
      Bind();
      gl.TexParameter(OpenGL.GL_TEXTURE_2D,OpenGL.GL_TEXTURE_MIN_FILTER,OpenGL.GL_NEAREST);
      gl.TexParameter(OpenGL.GL_TEXTURE_2D,OpenGL.GL_TEXTURE_MAG_FILTER,OpenGL.GL_NEAREST);
      gl.TexParameter(OpenGL.GL_TEXTURE_2D,OpenGL.GL_TEXTURE_WRAP_S,OpenGL.GL_CLAMP_TO_EDGE);
      gl.TexParameter(OpenGL.GL_TEXTURE_2D,OpenGL.GL_TEXTURE_WRAP_T,OpenGL.GL_CLAMP_TO_EDGE);
    }

    internal void Bind()
    {
      gl.ActiveTexture(OpenGL.GL_TEXTURE0+6);
      gl.BindTexture(OpenGL.GL_TEXTURE_2D,texture[0]);
    }

    internal void Reduce(IcomScopeWaterfallSnapshot history,IcomScope3DMesh mesh,(float Start,float End) range)
    {
      gl.BindFramebufferEXT(OpenGL.GL_FRAMEBUFFER_EXT,framebuffer[0]);
      try
      {
        var required=new Size(mesh.Columns,history.Rows.Length);
        var capacity=IcomScopeGpuCapacity.Grow(size,required);
        if(size!=capacity) Resize(capacity);
        gl.DrawBuffer(OpenGL.GL_COLOR_ATTACHMENT0_EXT);
        gl.Disable(OpenGL.GL_DEPTH_TEST);
        gl.Disable(OpenGL.GL_BLEND);
        gl.Viewport(0,0,mesh.Columns,mesh.Groups.Length);
        shader.Bind(gl);
        vao.Bind(gl);
        gl.Uniform1(uniforms["uRows"],history.Rows.Length);
        gl.Uniform1(uniforms["uHead"],history.Head);
        gl.Uniform1(uniforms["uColumns"],mesh.Columns);
        gl.Uniform2(uniforms["uRange"],range.Start,range.End);
        gl.DrawArrays(OpenGL.GL_TRIANGLE_STRIP,0,4);
      }
      finally
      {
        vao.Unbind(gl);
        shader.Unbind(gl);
        gl.BindFramebufferEXT(OpenGL.GL_FRAMEBUFFER_EXT,0);
        gl.DrawBuffer(OpenGL.GL_BACK);
      }
    }

    private void Resize(Size required)
    {
      Bind();
      gl.TexImage2D(OpenGL.GL_TEXTURE_2D,0,0x8814,required.Width,required.Height,0,
        OpenGL.GL_RGBA,OpenGL.GL_FLOAT,IntPtr.Zero);
      gl.FramebufferTexture2DEXT(OpenGL.GL_FRAMEBUFFER_EXT,OpenGL.GL_COLOR_ATTACHMENT0_EXT,
        OpenGL.GL_TEXTURE_2D,texture[0],0);
      gl.DrawBuffer(OpenGL.GL_COLOR_ATTACHMENT0_EXT);
      uint status=gl.CheckFramebufferStatusEXT(OpenGL.GL_FRAMEBUFFER_EXT);
      if(status!=OpenGL.GL_FRAMEBUFFER_COMPLETE_EXT)
        throw new InvalidOperationException($"3D peak reduction framebuffer incomplete: 0x{status:X}");
      size=required;
    }

    public void Dispose()
    {
      vao.Delete(gl);
      shader.Delete(gl);
      gl.DeleteFramebuffersEXT(1,framebuffer);
      gl.DeleteTextures(1,texture);
    }

    private const string VertexShader = """
      #version 330 core
      void main() {
        vec2 uv=vec2(float(gl_VertexID/2),float(gl_VertexID%2));
        gl_Position=vec4(uv*2.0-1.0,0,1);
      }
      """;

    private const string FragmentShader = """
      #version 330 core
      uniform sampler2D uRaw,uMeta,uTime;
      uniform int uRows,uHead,uColumns;
      uniform vec2 uRange;
      out vec4 color;
      float display(float raw,float floorLevel) {
        if(floorLevel<=0.0) return clamp(raw,0.0,160.0);
        float headroom=max(1.0,160.0-floorLevel);
        float knee=min(6.0,headroom*0.25);
        float delta=raw-floorLevel;
        const float baseline=24.0;
        if(delta<=knee) return clamp(baseline+delta*0.35,0.0,160.0);
        float atKnee=baseline+knee*0.35;
        float relative=clamp((delta-knee)/(headroom-knee),0.0,1.0);
        return atKnee+(160.0-atKnee)*pow(relative,0.7);
      }
      float slope(float a,float b) { return a*b>0.0?2.0*a*b/(a+b):0.0; }
      float interpolate(float p,float a,float b,float q,float t) {
        float d=b-a,m0=slope(a-p,d),m1=slope(d,q-b),t2=t*t,t3=t2*t;
        return clamp(a+(3.0*t2-2.0*t3)*d+(t3-2.0*t2+t)*m0+(t3-t2)*m1,min(a,b),max(a,b));
      }
      float rawAt(int i,int row,vec4 meta) {
        return texelFetch(uRaw,ivec2(clamp(i,int(meta.y),int(meta.z)-1),row),0).r*255.0;
      }
      void accept(float raw,float level,float floorLevel,inout vec4 best) {
        if(best.w>0.5 && level<=best.y) return;
        best=vec4(raw,level,floorLevel,1.0);
      }
      vec4 sampleAt(int row,int column) {
        vec4 group=texelFetch(uTime,ivec2(row,0),0);
        float bin=mix(uRange.x,uRange.y,float(column)/float(uColumns-1))*474.0;
        float width=(uRange.y-uRange.x)*474.0/float(uColumns-1);
        vec4 best=vec4(0);
        for(int j=0;j<int(group.w);j++) {
          int srcRow=(uHead+int(group.z)+j)%uRows;
          vec4 meta=texelFetch(uMeta,ivec2(0,srcRow),0);
          float source=bin-meta.x;
          if(meta.z<=meta.y) continue;
          if(source>=meta.y && source<=meta.z-1.0) {
            int lo=int(floor(source)),hi=min(lo+1,int(meta.z)-1);
            float p=rawAt(lo-1,srcRow,meta),a=rawAt(lo,srcRow,meta);
            float b=rawAt(hi,srcRow,meta),q=rawAt(hi+1,srcRow,meta);
            float t=fract(source);
            accept(interpolate(p,a,b,q,t),
              interpolate(display(p,meta.w),display(a,meta.w),display(b,meta.w),display(q,meta.w),t),meta.w,best);
          }
          {
            int first=max(int(meta.y),int(ceil(source-width*0.5)));
            int last=min(int(meta.z)-1,int(floor(source+width*0.5)));
            for(int i=first;i<=last;i++) {
              float raw=texelFetch(uRaw,ivec2(i,srcRow),0).r*255.0;
              accept(raw,display(raw,meta.w),meta.w,best);
            }
          }
        }
        return best;
      }
      void main() {
        color=sampleAt(int(gl_FragCoord.y),int(gl_FragCoord.x));
      }
      """;
  }
}
