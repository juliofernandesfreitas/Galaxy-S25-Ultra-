using System.Runtime.InteropServices;
using Android.Opengl;
using ControleVentoinhas;
using Java.Nio;
using GL = Android.Opengl.GLES30;

namespace ControleVentoinhasMobile;

/// <summary>
/// O ar do Gabinete 3D montado pela placa de vídeo (OpenGL ES 3, Adreno no S25 Ultra), na linha do ar.
/// Cada lufada/rastro vira um retângulo desenhado de uma vez (instâncias), somado em ponto flutuante de 16 bits
/// (mesma soma do processador), com o z-buffer das peças testado pixel a pixel. Uma segunda passada aplica a
/// mesma "cobertura" da fumaça (alfa = 1 − e^(−ganho·D) e o estouro para branco) e a imagem volta pronta.
/// Qualquer erro marca Failed e o app volta a montar o ar no processador.
/// </summary>
sealed class GpuAir : IAirGpu
{
    public bool Enabled { get; set; }
    public bool Failed { get; private set; }
    public string? Error { get; private set; }
    public bool Active => Enabled && !Failed && OperatingSystem.IsAndroidVersionAtLeast(29);

    EGLDisplay? _dpy;
    EGLContext? _ctx;
    EGLSurface? _surf;
    int _progSplat, _progResolve, _vao, _vaoFull, _quadVbo, _instVbo;
    int _accTex, _accFbo, _outRb, _outFbo, _depthTex;
    int _w, _h, _dw, _dh;
    ByteBuffer? _inst, _depthBuf, _read;
    int _uSize, _uUseDepth, _uDepthSize, _uDepth, _uAcc, _uGain, _uWhite;

    const string VS = @"#version 300 es
layout(location=0) in vec2 corner;
layout(location=1) in vec3 a0;      // x0 y0 w0
layout(location=2) in vec3 a1;      // x1 y1 w1
layout(location=3) in vec4 a2;      // sigma r g b
layout(location=4) in vec2 a3;      // quantidade cabeça
uniform vec2 uSize;
out vec2 vPos;
flat out vec4 vSeg;
flat out vec4 vWs;
flat out vec4 vCol;
void main() {
  vec2 p0 = a0.xy, p1 = a1.xy, d = p1 - p0;
  float len = length(d);
  vec2 dir = len > 1e-4 ? d / len : vec2(1.0, 0.0);
  vec2 n = vec2(-dir.y, dir.x);
  float rad = a2.x * 2.6 + 1.0;
  vec2 pos = (corner.x < 0.0 ? p0 : p1) + dir * corner.x * rad + n * corner.y * rad;
  vPos = pos;
  vSeg = vec4(p0, p1);
  vWs = vec4(a0.z, a1.z, a2.x, a3.x);
  vCol = vec4(a2.yzw, a3.y);
  gl_Position = vec4((pos + 0.5) / uSize * 2.0 - 1.0, 0.0, 1.0);
}";

    const string FS = @"#version 300 es
precision highp float;
in vec2 vPos;
flat in vec4 vSeg;
flat in vec4 vWs;
flat in vec4 vCol;
uniform highp sampler2D uDepth;
uniform int uUseDepth;
uniform ivec2 uDepthSize;
out vec4 o;
void main() {
  vec2 p0 = vSeg.xy, d = vSeg.zw - p0, rel = vPos - p0;
  float len2 = dot(d, d);
  float t = len2 < 0.04 ? 1.0 : clamp(dot(rel, d) / len2, 0.0, 1.0);
  vec2 e = rel - t * d;
  float d2 = dot(e, e), sig = vWs.z, rad = sig * 2.6;
  if (d2 > rad * rad) discard;
  if (uUseDepth != 0) {
    float wv = mix(vWs.x, vWs.y, t);
    ivec2 dc = clamp(ivec2(floor(vPos + 0.5)) / 2, ivec2(0), uDepthSize - 1);
    if (texelFetch(uDepth, dc, 0).r > wv * 1.0015) discard;
  }
  float k = exp(-d2 / (2.0 * sig * sig)) * vWs.w * (1.0 - vCol.a + vCol.a * t);
  o = vec4(vCol.rgb * k, k);
}";

    const string VSFull = @"#version 300 es
void main() {
  vec2 p = vec2(gl_VertexID == 1 ? 3.0 : -1.0, gl_VertexID == 2 ? 3.0 : -1.0);
  gl_Position = vec4(p, 0.0, 1.0);
}";

    const string FSResolve = @"#version 300 es
precision highp float;
uniform highp sampler2D uAcc;
uniform float uGain;
uniform float uWhite;
out vec4 o;
void main() {
  vec4 v = texelFetch(uAcc, ivec2(gl_FragCoord.xy), 0);
  float d = v.a;
  if (d < 0.002) { o = vec4(0.0); return; }
  float a = 1.0 - exp(-d * uGain);
  if (a < 0.004) { o = vec4(0.0); return; }
  vec3 c = v.rgb / d;
  if (uWhite > 0.0) c += (1.0 - c) * (1.0 - exp(-d * uWhite));
  c = min(c, vec3(1.0));
  o = vec4(c * a, a);
}";

    public bool Render(AirGpuFrame f, AirImage img)
    {
        if (!Active) return false;
        if (!img.Premultiplied || !img.SwapRB) return false;   // só o formato do Bitmap do Android
        try
        {
            if (_ctx == null || EGL14.EglGetCurrentContext() != _ctx)
            {
                Release();
                Init();
            }
            Resize(f.W, f.H, f.DepthW, f.DepthH);

            // Primitivas → instâncias
            int bytes = f.Count * 48;
            if (_inst == null || _inst.Capacity() < bytes)
            {
                _inst?.Dispose();
                _inst = ByteBuffer.AllocateDirect(Math.Max(bytes, 48 * 4096)).Order(ByteOrder.NativeOrder()!)!;
            }
            Marshal.Copy(f.Prims, 0, _inst.GetDirectBufferAddress(), f.Count * 12);
            _inst.Position(0);
            GL.GlBindBuffer(GL.GlArrayBuffer, _instVbo);
            GL.GlBufferData(GL.GlArrayBuffer, bytes, _inst, GL.GlStreamDraw);

            if (f.AnyDepth)
            {
                Marshal.Copy(f.Depth, 0, _depthBuf!.GetDirectBufferAddress(), _dw * _dh);
                _depthBuf.Position(0);
                GL.GlActiveTexture(GL.GlTexture1);
                GL.GlBindTexture(GL.GlTexture2d, _depthTex);
                GL.GlTexSubImage2D(GL.GlTexture2d, 0, 0, 0, _dw, _dh, GL.GlRed, GL.GlFloat, _depthBuf);
            }

            // 1) Soma (meia precisão, aditiva)
            GL.GlBindFramebuffer(GL.GlFramebuffer, _accFbo);
            GL.GlViewport(0, 0, _w, _h);
            GL.GlClearColor(0, 0, 0, 0);
            GL.GlClear(GL.GlColorBufferBit);
            GL.GlEnable(GL.GlBlend);
            GL.GlBlendFunc(GL.GlOne, GL.GlOne);
            GL.GlUseProgram(_progSplat);
            GL.GlUniform2f(_uSize, _w, _h);
            GL.GlUniform1i(_uUseDepth, f.AnyDepth ? 1 : 0);
            GL.GlUniform2i(_uDepthSize, _dw, _dh);
            GL.GlUniform1i(_uDepth, 1);
            GL.GlActiveTexture(GL.GlTexture1);
            GL.GlBindTexture(GL.GlTexture2d, _depthTex);
            GL.GlBindVertexArray(_vao);
            GL.GlDrawArraysInstanced(GL.GlTriangleStrip, 0, 4, f.Count);
            GL.GlDisable(GL.GlBlend);

            // 2) Cobertura e cor final
            GL.GlBindFramebuffer(GL.GlFramebuffer, _outFbo);
            GL.GlUseProgram(_progResolve);
            GL.GlActiveTexture(GL.GlTexture0);
            GL.GlBindTexture(GL.GlTexture2d, _accTex);
            GL.GlUniform1i(_uAcc, 0);
            GL.GlUniform1f(_uGain, f.Gain);
            GL.GlUniform1f(_uWhite, f.White);
            GL.GlBindVertexArray(_vaoFull);
            GL.GlDrawArrays(GL.GlTriangles, 0, 3);

            // 3) De volta para a imagem (linha 0 do OpenGL = linha 0 da cena, pelo jeito que a projeção foi montada)
            _read!.Position(0);
            GL.GlReadPixels(0, 0, _w, _h, GL.GlRgba, GL.GlUnsignedByte, _read);
            int err = GL.GlGetError();
            if (err != GL.GlNoError) throw new InvalidOperationException("OpenGL erro 0x" + err.ToString("X"));

            if (img.W != _w || img.H != _h || img.Px.Length != _w * _h) { img.W = _w; img.H = _h; img.Px = new int[_w * _h]; }
            Marshal.Copy(_read.GetDirectBufferAddress(), img.Px, 0, _w * _h);
            img.TileW = -1;      // se voltar para o processador, ele recomeça a imagem do zero
            img.NTiles = 0;
            img.Version++;
            img.Scale = f.Scale;
            img.DX0 = img.DY0 = img.CX0 = img.CY0 = 0;
            img.DX1 = img.CX1 = _w; img.DY1 = img.CY1 = _h;
            return true;
        }
        catch (Exception ex)
        {
            Failed = true;
            Error = ex.Message;
            System.Diagnostics.Debug.WriteLine("GpuAir: " + ex);
            try { Release(); } catch { }
            return false;
        }
    }

    void Init()
    {
        _dpy = EGL14.EglGetDisplay(EGL14.EglDefaultDisplay);
        var ver = new int[2];
        if (_dpy == null || !EGL14.EglInitialize(_dpy, ver, 0, ver, 1)) throw new InvalidOperationException("EGL sem tela");
        int[] attr =
        {
            EGL14.EglRenderableType, 0x40 /* EGL_OPENGL_ES3_BIT */, EGL14.EglSurfaceType, EGL14.EglPbufferBit,
            EGL14.EglRedSize, 8, EGL14.EglGreenSize, 8, EGL14.EglBlueSize, 8, EGL14.EglAlphaSize, 8, EGL14.EglNone,
        };
        var cfgs = new EGLConfig[1];
        var n = new int[1];
        if (!EGL14.EglChooseConfig(_dpy, attr, 0, cfgs, 0, 1, n, 0) || n[0] == 0) throw new InvalidOperationException("sem OpenGL ES 3");
        _ctx = EGL14.EglCreateContext(_dpy, cfgs[0], EGL14.EglNoContext, new[] { EGL14.EglContextClientVersion, 3, EGL14.EglNone }, 0);
        if (_ctx == null || _ctx == EGL14.EglNoContext) throw new InvalidOperationException("sem contexto OpenGL");
        _surf = EGL14.EglCreatePbufferSurface(_dpy, cfgs[0], new[] { EGL14.EglWidth, 1, EGL14.EglHeight, 1, EGL14.EglNone }, 0);
        if (!EGL14.EglMakeCurrent(_dpy, _surf, _surf, _ctx)) throw new InvalidOperationException("OpenGL não ativou");

        string ext = GL.GlGetString(GL.GlExtensions) ?? "";
        if (!ext.Contains("GL_EXT_color_buffer_half_float") && !ext.Contains("GL_EXT_color_buffer_float"))
            throw new InvalidOperationException("a placa de vídeo não soma em ponto flutuante");

        _progSplat = Program(VS, FS);
        _progResolve = Program(VSFull, FSResolve);
        _uSize = GL.GlGetUniformLocation(_progSplat, "uSize");
        _uUseDepth = GL.GlGetUniformLocation(_progSplat, "uUseDepth");
        _uDepthSize = GL.GlGetUniformLocation(_progSplat, "uDepthSize");
        _uDepth = GL.GlGetUniformLocation(_progSplat, "uDepth");
        _uAcc = GL.GlGetUniformLocation(_progResolve, "uAcc");
        _uGain = GL.GlGetUniformLocation(_progResolve, "uGain");
        _uWhite = GL.GlGetUniformLocation(_progResolve, "uWhite");

        var ids = new int[2];
        GL.GlGenBuffers(2, ids, 0);
        _quadVbo = ids[0]; _instVbo = ids[1];
        GL.GlGenVertexArrays(2, ids, 0);
        _vao = ids[0]; _vaoFull = ids[1];

        var quad = ByteBuffer.AllocateDirect(8 * 4).Order(ByteOrder.NativeOrder()!)!;
        Marshal.Copy(new float[] { -1, -1, 1, -1, -1, 1, 1, 1 }, 0, quad.GetDirectBufferAddress(), 8);
        GL.GlBindVertexArray(_vao);
        GL.GlBindBuffer(GL.GlArrayBuffer, _quadVbo);
        GL.GlBufferData(GL.GlArrayBuffer, 32, quad, GL.GlStaticDraw);
        GL.GlEnableVertexAttribArray(0);
        GL.GlVertexAttribPointer(0, 2, GL.GlFloat, false, 8, 0);
        GL.GlBindBuffer(GL.GlArrayBuffer, _instVbo);
        GL.GlBufferData(GL.GlArrayBuffer, 48, null, GL.GlStreamDraw);
        Attr(1, 3, 0); Attr(2, 3, 12); Attr(3, 4, 24); Attr(4, 2, 40);
        GL.GlBindVertexArray(0);
        quad.Dispose();

        CheckGl("início");
    }

    static void Attr(int loc, int size, int offset)
    {
        GL.GlEnableVertexAttribArray(loc);
        GL.GlVertexAttribPointer(loc, size, GL.GlFloat, false, 48, offset);
        GL.GlVertexAttribDivisor(loc, 1);
    }

    void Resize(int w, int h, int dw, int dh)
    {
        if (w == _w && h == _h && dw == _dw && dh == _dh) return;
        DeleteTargets();
        _w = w; _h = h; _dw = dw; _dh = dh;
        var ids = new int[1];

        GL.GlGenTextures(1, ids, 0); _accTex = ids[0];
        GL.GlBindTexture(GL.GlTexture2d, _accTex);
        GL.GlTexImage2D(GL.GlTexture2d, 0, GL.GlRgba16f, w, h, 0, GL.GlRgba, GL.GlHalfFloat, null);
        Nearest();
        GL.GlGenFramebuffers(1, ids, 0); _accFbo = ids[0];
        GL.GlBindFramebuffer(GL.GlFramebuffer, _accFbo);
        GL.GlFramebufferTexture2D(GL.GlFramebuffer, GL.GlColorAttachment0, GL.GlTexture2d, _accTex, 0);
        if (GL.GlCheckFramebufferStatus(GL.GlFramebuffer) != GL.GlFramebufferComplete) throw new InvalidOperationException("soma em meia precisão recusada");

        GL.GlGenRenderbuffers(1, ids, 0); _outRb = ids[0];
        GL.GlBindRenderbuffer(GL.GlRenderbuffer, _outRb);
        GL.GlRenderbufferStorage(GL.GlRenderbuffer, GL.GlRgba8, w, h);
        GL.GlGenFramebuffers(1, ids, 0); _outFbo = ids[0];
        GL.GlBindFramebuffer(GL.GlFramebuffer, _outFbo);
        GL.GlFramebufferRenderbuffer(GL.GlFramebuffer, GL.GlColorAttachment0, GL.GlRenderbuffer, _outRb);
        if (GL.GlCheckFramebufferStatus(GL.GlFramebuffer) != GL.GlFramebufferComplete) throw new InvalidOperationException("imagem final recusada");

        GL.GlGenTextures(1, ids, 0); _depthTex = ids[0];
        GL.GlActiveTexture(GL.GlTexture1);
        GL.GlBindTexture(GL.GlTexture2d, _depthTex);
        GL.GlTexImage2D(GL.GlTexture2d, 0, GL.GlR32f, dw, dh, 0, GL.GlRed, GL.GlFloat, null);
        Nearest();
        GL.GlActiveTexture(GL.GlTexture0);

        _depthBuf?.Dispose();
        _depthBuf = ByteBuffer.AllocateDirect(dw * dh * 4).Order(ByteOrder.NativeOrder()!)!;
        _read?.Dispose();
        _read = ByteBuffer.AllocateDirect(w * h * 4).Order(ByteOrder.NativeOrder()!)!;
        CheckGl("tamanho");
    }

    static void Nearest()
    {
        GL.GlTexParameteri(GL.GlTexture2d, GL.GlTextureMinFilter, GL.GlNearest);
        GL.GlTexParameteri(GL.GlTexture2d, GL.GlTextureMagFilter, GL.GlNearest);
        GL.GlTexParameteri(GL.GlTexture2d, GL.GlTextureWrapS, GL.GlClampToEdge);
        GL.GlTexParameteri(GL.GlTexture2d, GL.GlTextureWrapT, GL.GlClampToEdge);
    }

    static int Program(string vs, string fs)
    {
        int v = Shader(GL.GlVertexShader, vs), f = Shader(GL.GlFragmentShader, fs);
        int p = GL.GlCreateProgram();
        GL.GlAttachShader(p, v);
        GL.GlAttachShader(p, f);
        GL.GlLinkProgram(p);
        var ok = new int[1];
        GL.GlGetProgramiv(p, GL.GlLinkStatus, ok, 0);
        if (ok[0] == 0) throw new InvalidOperationException("programa: " + GL.GlGetProgramInfoLog(p));
        GL.GlDeleteShader(v);
        GL.GlDeleteShader(f);
        return p;
    }

    static int Shader(int type, string src)
    {
        int s = GL.GlCreateShader(type);
        GL.GlShaderSource(s, src);
        GL.GlCompileShader(s);
        var ok = new int[1];
        GL.GlGetShaderiv(s, GL.GlCompileStatus, ok, 0);
        if (ok[0] == 0) throw new InvalidOperationException("shader: " + GL.GlGetShaderInfoLog(s));
        return s;
    }

    static void CheckGl(string where)
    {
        int e = GL.GlGetError();
        if (e != GL.GlNoError) throw new InvalidOperationException($"OpenGL erro 0x{e:X} ({where})");
    }

    void DeleteTargets()
    {
        if (_accFbo != 0) GL.GlDeleteFramebuffers(2, new[] { _accFbo, _outFbo }, 0);
        if (_accTex != 0) GL.GlDeleteTextures(2, new[] { _accTex, _depthTex }, 0);
        if (_outRb != 0) GL.GlDeleteRenderbuffers(1, new[] { _outRb }, 0);
        _accFbo = _outFbo = _accTex = _depthTex = _outRb = 0;
        _w = _h = _dw = _dh = 0;
    }

    public void Release()
    {
        if (_dpy == null) return;
        try
        {
            if (_ctx != null && EGL14.EglGetCurrentContext() == _ctx) DeleteTargets();
            EGL14.EglMakeCurrent(_dpy, EGL14.EglNoSurface, EGL14.EglNoSurface, EGL14.EglNoContext);
            if (_surf != null) EGL14.EglDestroySurface(_dpy, _surf);
            if (_ctx != null) EGL14.EglDestroyContext(_dpy, _ctx);
        }
        catch { }
        _ctx = null; _surf = null; _dpy = null;
        _w = _h = _dw = _dh = 0;
        _accFbo = _outFbo = _accTex = _depthTex = _outRb = 0;
    }
}
