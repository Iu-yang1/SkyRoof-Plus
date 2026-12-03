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
    private Size timedSize;
    private (float Start, float End) timedRange;
    private IcomScope3DMesh? timedMesh;

    internal IcomScopeGpuSurface3DRenderer(OpenGL gl)
    {
      this.gl = gl;
      shader.Create(gl, VertexShader, FragmentShader, null);
      shader.AssertValid(gl);
      shader.Bind(gl);
      foreach (string name in new[] { "uRaw", "uMeta", "uColors", "uTime", "uRows", "uHead", "uRange",
        "uRotation", "uCamera", "uScale", "uStyle", "uGrid", "uColumns", "uLag", "uOverlay", "uOverlayColor", "uOverlayEndHeight", "uGridIntervals" })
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
      IcomScopeGpuPlotState state, IcomScope3DCamera camera, double lag, IcomScope3DOverlay[] overlays)
    {
      if (rect.Width < 2 || rect.Height < 2 || history.Head < 0 || history.Rows.Length < 2) return;
      var mesh = UploadTiming(history, rect, (state.Start,state.End));
      if (mesh.Groups.Length == 0) return;
      var timeline = IcomScope3DHistoryTimeline.Build(history);
      float shift = (float)(timeline.LagSeconds(lag)/timeline.Seconds);
      var r = camera.Rotation;
      float aspect = rect.Width / (float)rect.Height;
      gl.Viewport(rect.X, height - rect.Bottom, rect.Width, rect.Height);
      gl.Enable(OpenGL.GL_DEPTH_TEST);
      gl.DepthFunc(OpenGL.GL_LEQUAL);
      shader.Bind(gl);
      vao.Bind(gl);
      try
      {
        gl.Uniform1(locations["uRows"], history.Rows.Length);
        gl.Uniform1(locations["uHead"], history.Head);
        gl.Uniform2(locations["uRange"], state.Start, state.End);
        gl.Uniform4(locations["uRotation"], r.X, r.Y, r.Z, r.W);
        gl.Uniform4(locations["uCamera"], camera.Zoom, camera.Height, camera.Pan.X, camera.Pan.Y);
        var (sx,sy) = camera.Scale(aspect);
        gl.Uniform2(locations["uScale"], sx, sy);
        gl.Uniform1(locations["uColumns"], mesh.Columns);
        gl.Uniform1(locations["uLag"], shift);
        gl.Uniform1(locations["uStyle"], (int)camera.Style);
        int intervals = rect.Width>=900 ? 5 : rect.Width>=600 ? 4 : 3;
        gl.Uniform1(locations["uGridIntervals"], intervals);
        gl.Uniform1(locations["uGrid"], 1);
        gl.DrawArrays(OpenGL.GL_LINES, 0, 2*(intervals+1+11));
        gl.Uniform1(locations["uGrid"], 0);
        if (camera.Style == IcomScopeSurfaceStyle.Ridges)
          gl.DrawArrays(OpenGL.GL_LINES, 0, (mesh.Columns-1) * mesh.Groups.Length * 2);
        else
        {
          if (camera.Style == IcomScopeSurfaceStyle.Wireframe)
            gl.PolygonMode(OpenGL.GL_FRONT_AND_BACK, OpenGL.GL_LINE);
          gl.DrawArrays(OpenGL.GL_TRIANGLES, 0, (mesh.Columns-1) * (mesh.Groups.Length - 1) * 6);
        }
        gl.PolygonMode(OpenGL.GL_FRONT_AND_BACK, OpenGL.GL_FILL);
        // Overlay guides are not RF samples. Draw over the surface.
        gl.Disable(OpenGL.GL_DEPTH_TEST);
        gl.Uniform1(locations["uGrid"], 2);
        foreach (var line in overlays)
        {
          gl.Uniform4(locations["uOverlay"], line.StartX, line.StartAge, line.EndX, line.EndAge);
          gl.Uniform4(locations["uOverlayColor"], line.Tint.R/255f, line.Tint.G/255f, line.Tint.B/255f, line.Height);
          gl.Uniform1(locations["uOverlayEndHeight"],line.EndHeight??line.Height);
          gl.DrawArrays(OpenGL.GL_LINES, 0, 2);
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

    private IcomScope3DMesh UploadTiming(IcomScopeWaterfallSnapshot history, Rectangle rect,
      (float Start, float End) range)
    {
      gl.ActiveTexture(OpenGL.GL_TEXTURE0 + 3);
      gl.BindTexture(OpenGL.GL_TEXTURE_2D, timingTexture[0]);
      if (ReferenceEquals(timedRows, history.Rows) && timedSize == rect.Size && timedRange == range && timedMesh != null)
        return timedMesh;
      var mesh = IcomScope3DMesh.Build(history,rect,range);
      if (mesh.Groups.Length > 0)
      {
        var values = new int[mesh.Groups.Length * 4];
        for (int i=0;i<mesh.Groups.Length;i++)
        {
          var g=mesh.Groups[i];
          values[4*i]=BitConverter.SingleToInt32Bits(g.Age);
          values[4*i+1]=BitConverter.SingleToInt32Bits(g.ConnectToOlder?1f:0f);
          values[4*i+2]=BitConverter.SingleToInt32Bits(g.First);
          values[4*i+3]=BitConverter.SingleToInt32Bits(g.Count);
        }
        gl.TexImage2D(OpenGL.GL_TEXTURE_2D,0,0x8814,mesh.Groups.Length,1,0,
          OpenGL.GL_RGBA,OpenGL.GL_FLOAT,values);
      }
      timedRows=history.Rows; timedSize=rect.Size; timedRange=range; timedMesh=mesh;
      return mesh;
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
      uniform int uRows,uHead,uStyle,uGrid,uColumns,uGridIntervals;
      uniform float uLag,uOverlayEndHeight;
      uniform vec4 uOverlay,uOverlayColor;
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
      float display(float raw,float floorLevel) {
        return clamp(floorLevel<=0.0?raw:62.0+(raw-floorLevel)*2.25,0.0,160.0);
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
            float a=texelFetch(uRaw,ivec2(lo,srcRow),0).r*255.0;
            float b=texelFetch(uRaw,ivec2(hi,srcRow),0).r*255.0;
            accept(mix(a,b,fract(source)),mix(display(a,meta.w),display(b,meta.w),fract(source)),meta.w,best);
          }
          if(width>1.001) {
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
      bool validAt(int row,int column) {
        vec4 group=texelFetch(uTime,ivec2(row,0),0);
        float bin=mix(uRange.x,uRange.y,float(column)/float(uColumns-1))*474.0;
        float width=(uRange.y-uRange.x)*474.0/float(uColumns-1);
        for(int j=0;j<int(group.w);j++) {
          vec4 m=texelFetch(uMeta,ivec2(0,(uHead+int(group.z)+j)%uRows),0);
          float source=bin-m.x;
          if(m.z<=m.y) continue;
          if(source>=m.y && source<=m.z-1.0) return true;
          if(width>1.001 && max(m.y,ceil(source-width*0.5))<=min(m.z-1.0,floor(source+width*0.5))) return true;
        }
        return false;
      }
      void main() {
        int id=gl_VertexID;
        float x,age,level;
        if(uGrid==2) {
          vec2 p=id%2==0?uOverlay.xy:uOverlay.zw;
          vPosition=vec3(p.x*2.0-1.0,(p.y-0.5)*1.35,id%2==0?uOverlayColor.w:uOverlayEndHeight);
          vColor=uOverlayColor.rgb; vValid=1;
          gl_Position=vec4(project(vPosition),1);
          return;
        }
        if(uGrid!=0) {
          int line=id/2;
          float end=float(id%2);
          if(line<=uGridIntervals) { x=float(line)/float(uGridIntervals); age=end; }
          else { x=end; age=float(line-uGridIntervals-1)/10.0; }
          vPosition=vec3(x*2.0-1.0,(age-0.5)*1.35,-0.304);
          vColor=vec3(0.19,0.29,0.39); vValid=1;
          gl_Position=vec4(project(vPosition),1);
          return;
        }
        int column,row;
        if(uStyle==2) {
          int segment=id/2;
          int left=segment%(uColumns-1);
          column=left+id%2; row=segment/(uColumns-1);
          vValid=validAt(row,left)&&validAt(row,left+1)?1:0;
        } else {
          int cell=id/6, corner=id%6;
          int left=cell%(uColumns-1), recent=cell/(uColumns-1);
          column=left+((corner==1||corner==4||corner==5)?1:0);
          row=recent+((corner==2||corner==3||corner==5)?1:0);
          bool connected=texelFetch(uTime,ivec2(recent,0),0).g>0.5;
          bool sharedValid=validAt(recent,left+1)&&validAt(recent+1,left);
          bool third=corner<3?validAt(recent,left):validAt(recent+1,left+1);
          vValid=connected&&sharedValid&&third?1:0;
        }
        x=float(column)/float(uColumns-1);
        age=texelFetch(uTime,ivec2(row,0),0).r-uLag;
        vec4 value=sampleAt(row,column);
        float raw=value.x;
        level=value.y;
        int a=clamp(int(floor(raw)),0,160),b=min(a+1,160),floorLevel=clamp(int(value.z),0,160);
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
        if(vValid==0 || (uGrid==0 && (vPosition.y < -0.675 || vPosition.y > 0.675))) discard;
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
