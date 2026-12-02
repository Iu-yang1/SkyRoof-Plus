using SharpGL;
using SharpGL.Shaders;
using SharpGL.VertexBuffers;

namespace SkyRoof
{
  // No per-sweep mesh construction. Vertices fetch the same R8 and
  // fractional-offset textures as the 2D waterfall.
  internal sealed class IcomScopeGpuSurface3DRenderer : IDisposable
  {
    private readonly OpenGL gl;
    private readonly ShaderProgram shader = new();
    private readonly VertexBufferArray vao = new();
    private readonly Dictionary<string, int> locations = new();
    private readonly uint[] timingTexture = new uint[1];
    private IcomScopeWaterfallRow[]? timedRows;

    internal IcomScopeGpuSurface3DRenderer(OpenGL gl)
    {
      this.gl = gl;
      int[] depth = new int[1];
      gl.GetInteger(OpenGL.GL_DEPTH_BITS, depth);
      if (depth[0] == 0) throw new InvalidOperationException("Native scope surface has no depth buffer.");
      shader.Create(gl, VertexShader, FragmentShader, null);
      shader.AssertValid(gl);
      shader.Bind(gl);
      foreach (string name in new[] { "uRaw", "uMeta", "uColors", "uTime", "uRows", "uHead", "uRange",
        "uRotation", "uCamera", "uScale", "uStyle", "uGrid" })
        locations[name] = shader.GetUniformLocation(gl, name);
      gl.Uniform1(locations["uRaw"], 0);
      gl.Uniform1(locations["uMeta"], 1);
      gl.Uniform1(locations["uColors"], 2);
      gl.Uniform1(locations["uTime"], 3);
      gl.GenTextures(1, timingTexture);
      gl.ActiveTexture(OpenGL.GL_TEXTURE0 + 3);
      gl.BindTexture(OpenGL.GL_TEXTURE_2D, timingTexture[0]);
      gl.TexParameter(OpenGL.GL_TEXTURE_2D, OpenGL.GL_TEXTURE_MIN_FILTER, OpenGL.GL_NEAREST);
      gl.TexParameter(OpenGL.GL_TEXTURE_2D, OpenGL.GL_TEXTURE_MAG_FILTER, OpenGL.GL_NEAREST);
      vao.Create(gl);
      shader.Unbind(gl);
    }

    internal void Draw(IcomScopeWaterfallSnapshot history, Rectangle rect, int height,
      IcomScopeGpuPlotState state, IcomScope3DCamera camera)
    {
      if (rect.Width < 2 || rect.Height < 2 || history.Head < 0 || history.Rows.Length < 2) return;
      UploadTiming(history);
      var r = camera.Rotation;
      float aspect = rect.Width / (float)rect.Height;
      gl.Viewport(rect.X, height - rect.Bottom, rect.Width, rect.Height);
      gl.Enable(OpenGL.GL_DEPTH_TEST);
      gl.DepthFunc(OpenGL.GL_LEQUAL);
      gl.Clear(OpenGL.GL_DEPTH_BUFFER_BIT);
      shader.Bind(gl);
      vao.Bind(gl);
      try
      {
        gl.Uniform1(locations["uRows"], history.Rows.Length);
        gl.Uniform1(locations["uHead"], history.Head);
        gl.Uniform2(locations["uRange"], state.Start, state.End);
        gl.Uniform4(locations["uRotation"], r.X, r.Y, r.Z, r.W);
        gl.Uniform4(locations["uCamera"], camera.Zoom, camera.Height, camera.Pan.X, camera.Pan.Y);
        gl.Uniform2(locations["uScale"], Math.Min(0.76f, 1.5f / aspect), Math.Min(0.9f, 0.76f * aspect));
        gl.Uniform1(locations["uStyle"], (int)camera.Style);
        gl.Uniform1(locations["uGrid"], 1);
        gl.DrawArrays(OpenGL.GL_LINES, 0, 44);
        gl.Uniform1(locations["uGrid"], 0);
        if (camera.Style == IcomScopeSurfaceStyle.Ridges)
          gl.DrawArrays(OpenGL.GL_LINES, 0, 474 * history.Rows.Length * 2);
        else
        {
          if (camera.Style == IcomScopeSurfaceStyle.Wireframe)
            gl.PolygonMode(OpenGL.GL_FRONT_AND_BACK, OpenGL.GL_LINE);
          gl.DrawArrays(OpenGL.GL_TRIANGLES, 0, 474 * (history.Rows.Length - 1) * 6);
        }
      }
      finally
      {
        gl.PolygonMode(OpenGL.GL_FRONT_AND_BACK, OpenGL.GL_FILL);
        vao.Unbind(gl);
        shader.Unbind(gl);
        gl.Disable(OpenGL.GL_DEPTH_TEST);
      }
    }

    private void UploadTiming(IcomScopeWaterfallSnapshot history)
    {
      gl.ActiveTexture(OpenGL.GL_TEXTURE0 + 3);
      gl.BindTexture(OpenGL.GL_TEXTURE_2D, timingTexture[0]);
      if (ReferenceEquals(timedRows, history.Rows)) return;
      var timing = IcomScope3DHistoryTimeline.Build(history);
      var values = new int[history.Rows.Length * 2];
      for (int i = 0; i < history.Rows.Length; i++)
      {
        values[2 * i] = BitConverter.SingleToInt32Bits(timing.Ages[i]);
        values[2 * i + 1] = BitConverter.SingleToInt32Bits(timing.ConnectToOlder[i] ? 1f : 0f);
      }
      gl.TexImage2D(OpenGL.GL_TEXTURE_2D, 0, 0x8230, history.Rows.Length, 1, 0,
        0x8227, OpenGL.GL_FLOAT, values);
      timedRows = history.Rows;
    }

    public void Dispose()
    {
      gl.DeleteTextures(1, timingTexture);
      vao.Delete(gl);
      shader.Delete(gl);
    }

    private const string VertexShader = """
      #version 330 core
      uniform sampler2D uRaw,uMeta,uColors,uTime;
      uniform int uRows,uHead,uStyle,uGrid;
      uniform vec2 uRange,uScale;
      uniform vec4 uRotation,uCamera;
      out vec3 vColor;
      flat out int vValid;
      out vec3 vPosition;
      vec3 project(vec3 p) {
        float across=uRotation.x*p.x-uRotation.y*p.y;
        float away=uRotation.y*p.x+uRotation.x*p.y;
        return vec3(across*uScale.x*uCamera.x+uCamera.z,
          (uRotation.z*p.z+uRotation.w*away)*uScale.y*uCamera.x+uCamera.w,
          (uRotation.z*away-uRotation.w*p.z)*0.4);
      }
      bool validAt(int row,int column) {
        vec4 meta=texelFetch(uMeta,ivec2(0,(uHead+row)%uRows),0);
        float source=mix(uRange.x,uRange.y,float(column)/474.0)*474.0-meta.x;
        return meta.z>meta.y && source>=meta.y && source<=meta.z-1.0;
      }
      void main() {
        int id=gl_VertexID;
        float x,age,level;
        if(uGrid!=0) {
          int line=id/2;
          float end=float(id%2);
          if(line<11) { x=float(line)/10.0; age=end; }
          else { x=end; age=float(line-11)/10.0; }
          vPosition=vec3(x*2.0-1.0,(age-0.5)*1.35,-0.304);
          vColor=vec3(0.19,0.29,0.39); vValid=1;
          gl_Position=vec4(project(vPosition),1);
          return;
        }
        int column,row;
        if(uStyle==2) {
          int segment=id/2;
          int left=segment%474;
          column=left+id%2; row=segment/474;
          vValid=validAt(row,left)&&validAt(row,left+1)?1:0;
        } else {
          int cell=id/6, corner=id%6;
          int left=cell%474, recent=cell/474;
          column=left+((corner==1||corner==4||corner==5)?1:0);
          row=recent+((corner==2||corner==3||corner==5)?1:0);
          bool connected=texelFetch(uTime,ivec2(recent,0),0).g>0.5;
          bool sharedValid=validAt(recent,left+1)&&validAt(recent+1,left);
          bool third=corner<3?validAt(recent,left):validAt(recent+1,left+1);
          vValid=connected&&sharedValid&&third?1:0;
        }
        x=float(column)/474.0;
        age=texelFetch(uTime,ivec2(row,0),0).r;
        int sourceRow=(uHead+row)%uRows;
        vec4 meta=texelFetch(uMeta,ivec2(0,sourceRow),0);
        float source=mix(uRange.x,uRange.y,x)*474.0-meta.x;
        int lo=clamp(int(floor(source)),0,474), hi=min(lo+1,clamp(int(meta.z)-1,0,474));
        float aRaw=texelFetch(uRaw,ivec2(lo,sourceRow),0).r*255.0;
        float bRaw=texelFetch(uRaw,ivec2(hi,sourceRow),0).r*255.0;
        float raw=mix(aRaw,bRaw,fract(source));
        float aLevel=clamp(meta.w<=0.0?aRaw:62.0+(aRaw-meta.w)*2.25,0.0,160.0);
        float bLevel=clamp(meta.w<=0.0?bRaw:62.0+(bRaw-meta.w)*2.25,0.0,160.0);
        level=mix(aLevel,bLevel,fract(source));
        int a=clamp(int(floor(raw)),0,160),b=min(a+1,160),floorLevel=clamp(int(meta.w),0,160);
        vColor=mix(texelFetch(uColors,ivec2(a,floorLevel),0).rgb,
          texelFetch(uColors,ivec2(b,floorLevel),0).rgb,fract(raw));
        vPosition=vec3(x*2.0-1.0,(age-0.5)*1.35,level/160.0*uCamera.y-0.3);
        gl_Position=vec4(project(vPosition),1);
      }
      """;

    private const string FragmentShader = """
      #version 330 core
      in vec3 vColor,vPosition;
      flat in int vValid;
      uniform int uGrid,uStyle;
      out vec4 color;
      void main() {
        if(vValid==0) discard;
        float light=1.0;
        if(uGrid==0 && uStyle==0) {
          vec3 n=cross(dFdx(vPosition),dFdy(vPosition));
          float len=length(n);
          if(len>0.000001) light=0.62+0.38*abs(dot(n/len,normalize(vec3(-0.3,-0.4,1.0))));
        }
        color=vec4(vColor*light,1);
      }
      """;
  }
}
