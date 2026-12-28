// The GPU side of the display-list executor (docs/formats/compositing.md 3-7; ARCHITECTURE 6.3),
// lifted from spike S3 Compositor.cs: the shader is chosen from the draw-mode word as SelectShader does,
// the backdrop is copied before every backdrop-reading quad (glBlitFramebuffer of the quad bounds, or
// of the whole target as the reference), UNORM8 blending follows the 14 records in the shader, the
// targets are RGBA8 with straight alpha and no sRGB, and there are 16 capture surfaces.
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Silk.NET.OpenGL;
using Tsuki.Engine.Contracts;
using Tsuki.Render.Gl;
using Tsuki.Render.Shaders;

namespace Tsuki.Render.Compositor;

/// <summary>How much of the target is copied into the backdrop before a backdrop-reading quad.</summary>
public enum BackdropBlit
{
    /// <summary>Only the quad's pixel bounds (the default; S3 measured a byte-identical frame).</summary>
    Bounds,

    /// <summary>The whole target (the S3 reference).</summary>
    Full,
}

/// <summary>Texture filter for the source texture of textured quads.</summary>
public enum SamplingFilter
{
    /// <summary>Bilinear, no mipmaps (the runtime default).</summary>
    Linear,

    /// <summary>Nearest texel (aligned test frames).</summary>
    Nearest,
}

/// <summary>An RGBA8 texture with its framebuffer. Row 0 of the texture is the top row of the frame.</summary>
public sealed class RenderTarget
{
    internal RenderTarget(uint texture, uint fbo, int width, int height)
    {
        Texture = texture;
        Fbo = fbo;
        Width = width;
        Height = height;
    }

    /// <summary>The GL texture.</summary>
    public uint Texture { get; }

    /// <summary>The GL framebuffer with the texture as colour attachment 0.</summary>
    public uint Fbo { get; }

    /// <summary>Width in pixels.</summary>
    public int Width { get; }

    /// <summary>Height in pixels.</summary>
    public int Height { get; }

    private bool? _unorm8;

    // Query the actual storage once, on first draw. Float targets must retain the unquantised export.
    internal bool IsUnorm8(GL gl)
    {
        if (_unorm8 is null)
        {
            gl.BindFramebuffer(FramebufferTarget.DrawFramebuffer, Fbo);
            gl.GetFramebufferAttachmentParameter(FramebufferTarget.DrawFramebuffer, FramebufferAttachment.ColorAttachment0,
                GLEnum.FramebufferAttachmentComponentType, out int type);
            gl.GetFramebufferAttachmentParameter(FramebufferTarget.DrawFramebuffer, FramebufferAttachment.ColorAttachment0,
                GLEnum.FramebufferAttachmentRedSize, out int bits);
            _unorm8 = type == (int)GLEnum.UnsignedNormalized && bits == 8;
        }
        return _unorm8.Value;
    }
}

/// <summary>The driver could not allocate a complete RGBA8 target at the requested size.</summary>
public sealed class RenderTargetAllocationException(string reason) : InvalidOperationException(reason);

/// <summary>Per-frame counters of the compositor.</summary>
public sealed class CompositorCounters
{
    /// <summary>Quads drawn.</summary>
    public int Draws { get; internal set; }

    /// <summary>Quads skipped because every vertex alpha is 0 (surface flag k = 4, 0xF0AE0).</summary>
    public int Culled { get; internal set; }

    /// <summary>Quads skipped because they lie outside the target.</summary>
    public int Offscreen { get; internal set; }

    /// <summary>Backdrop copies.</summary>
    public int Blits { get; internal set; }

    /// <summary>Pixels copied into the backdrop.</summary>
    public long BlitPixels { get; internal set; }

    /// <summary>Pixels copied to or from the interpolation surfaces since BeginFrame.</summary>
    public long MotionCopyPixels { get; internal set; }

    /// <summary>Capture copies (display-list record type 6).</summary>
    public int Captures { get; internal set; }

    /// <summary>Copies of the frame where its overlays began (<see cref="DrawKind.OverlaysBegin"/>; v0.1.9).</summary>
    public int CleanCopies { get; internal set; }

    /// <summary>Times that copy was put back into the frame at the head of the next list (v0.1.9).</summary>
    public int CleanRestores { get; internal set; }

    internal void Reset()
    {
        Draws = 0;
        Culled = 0;
        Offscreen = 0;
        Blits = 0;
        BlitPixels = 0;
        MotionCopyPixels = 0;
        Captures = 0;
        CleanCopies = 0;
        CleanRestores = 0;
    }
}

/// <summary>
/// Draws quads into RGBA8 targets the way the PS4 display-list executor does. Every call needs the GL
/// context current on the calling thread.
/// </summary>
public sealed unsafe class GpuCompositor : IDisposable
{
    /// <summary>Number of capture surfaces (nexl_Capture[0..15], compositing 6).</summary>
    public const int CaptureSurfaceCount = 16;

    private const int VboVertices = 16384;

    private readonly GL _gl;
    private readonly CompositorProgramSet _programs;
    private readonly Dictionary<byte, RenderTarget> _targets = [];
    private readonly RenderTarget?[] _captures = new RenderTarget?[CaptureSurfaceCount];
    private readonly uint _vao;
    private readonly uint _vbo;
    private readonly uint _samplerLinear;
    private readonly uint _samplerNearest;
    private int _vboCursor;
    private bool _disposed;

    // v0.1.9: target 0 as the last list left it where its overlays began (the toast, the achievement notice). Made on first use, the frame's size, no texture of
    // the cache; _cleanKept says that it still matches target 0 but for those overlays: everything a list draws after its mark is an overlay, and a new frame,
    // a clear of target 0 and a load of it forget the copy
    private RenderTarget? _cleanFrame;
    private RenderTarget? _motionBase;
    private RenderTarget? _motionFrame;
    private RenderTarget? _reduced;
    private RenderTarget? _reference;
    private RenderTarget? _behindPage;
    private readonly ShaderProgram _pageFade;
    private readonly int _pageOpacity;
    private readonly ShaderProgram _compare;
    private readonly int _compareRegion;
    private readonly uint _changeQuery;
    private readonly ShaderProgram _reduceProgram;
    private readonly ShaderProgram _fitProgram;
    private readonly int _fitWindow;
    private readonly int _reduceSize;
    private bool _samplingMotion;
    private PixelRect? _motionArea;
    private bool _seedMotion;
    private bool _cleanKept;
    private readonly bool _textureBarrier;

    /// <summary>Creates the frame target, the backdrop and the 27 programs.</summary>
    /// <param name="gl">Bindings of the current context.</param>
    /// <param name="width">Target width (1920 for the game frame).</param>
    /// <param name="height">Target height (1080).</param>
    /// <param name="dialect">GLSL dialect of the programs.</param>
    public GpuCompositor(GL gl, int width = 1920, int height = 1080, GlslDialect dialect = GlslDialect.Glsl330Core)
    {
        ArgumentNullException.ThrowIfNull(gl);
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        gl.GetInteger(GetPName.MaxTextureSize, out int maxTexture);
        int* viewport = stackalloc int[2];
        gl.GetInteger(GetPName.MaxViewportDims, viewport);
        if (width > Math.Min(maxTexture, viewport[0]) || height > Math.Min(maxTexture, viewport[1]))
        {
            throw new RenderTargetAllocationException($"target {width} x {height} exceeds the GPU texture or viewport limit");
        }

        _gl = gl;
        _textureBarrier = gl.IsExtensionPresent("GL_ARB_texture_barrier");
        Width = width;
        Height = height;
        _programs = new CompositorProgramSet(gl, dialect);
        _reduceProgram = ShaderCompiler.CompileProgram(gl, dialect, ReductionVertex, ReductionFragment);
        _fitProgram = ShaderCompiler.CompileProgram(gl, dialect, ReductionVertex, FitFragment);
        _fitWindow = gl.GetUniformLocation(_fitProgram.Handle, "u_window");
        _reduceSize = gl.GetUniformLocation(_reduceProgram.Handle, "u_size");
        _compare = ShaderCompiler.CompileProgram(gl, dialect, ReductionVertex, CompareFragment);
        _pageFade = ShaderCompiler.CompileProgram(gl, dialect, ReductionVertex, PageFadeFragment);
        _pageOpacity = gl.GetUniformLocation(_pageFade.Handle, "u_opacity");
        gl.UseProgram(_pageFade.Handle);
        gl.Uniform1(gl.GetUniformLocation(_pageFade.Handle, "u_lettering"), 1);
        _compareRegion = gl.GetUniformLocation(_compare.Handle, "u_region");
        _changeQuery = gl.GenQuery();
        gl.UseProgram(_compare.Handle);
        gl.Uniform1(gl.GetUniformLocation(_compare.Handle, "u_then"), 1);
        gl.UseProgram(0);
        try
        {
            Backdrop = CreateTarget(width, height);
            _targets[0] = CreateTarget(width, height);
        }
        catch (RenderTargetAllocationException)
        {
            // Release the shaders and any completed target before retrying at 1080p.
            Dispose();
            throw;
        }

        _vao = gl.GenVertexArray();
        gl.BindVertexArray(_vao);
        _vbo = gl.GenBuffer();
        gl.BindBuffer(BufferTargetARB.ArrayBuffer, _vbo);
        gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(VboVertices * sizeof(GpuVertex)), null, BufferUsageARB.StreamDraw);
        uint stride = (uint)sizeof(GpuVertex);
        gl.VertexAttribPointer(0, 2, VertexAttribPointerType.Float, false, stride, (void*)0);
        gl.VertexAttribPointer(1, 2, VertexAttribPointerType.Float, false, stride, (void*)8);
        gl.VertexAttribPointer(2, 4, VertexAttribPointerType.UnsignedByte, true, stride, (void*)16);
        gl.EnableVertexAttribArray(0);
        gl.EnableVertexAttribArray(1);
        gl.EnableVertexAttribArray(2);
        _samplerLinear = CreateSampler(TextureMinFilter.Linear, TextureMagFilter.Linear);
        _samplerNearest = CreateSampler(TextureMinFilter.Nearest, TextureMagFilter.Nearest);
        gl.Disable(EnableCap.DepthTest);
        gl.Disable(EnableCap.CullFace);
        gl.Disable(EnableCap.ScissorTest);
        gl.Disable(EnableCap.FramebufferSrgb);
        gl.PixelStore(PixelStoreParameter.UnpackAlignment, 4);
        gl.PixelStore(PixelStoreParameter.PackAlignment, 4);
        Bind(Frame);
    }

    /// <summary>Target width.</summary>
    public int Width { get; }

    /// <summary>Target height.</summary>
    public int Height { get; }

    /// <summary>Target 0, the frame.</summary>
    public RenderTarget Frame => _targets[0];

    /// <summary>
    /// The frame as it was where the last list's overlays began (<see cref="DrawKind.OverlaysBegin"/>: the toast, the achievement notice; v0.1.9), or null when
    /// that list drew none or target 0 has been cleared, loaded or begun again since. Target 0 itself holds the frame with them, as it is shown.
    /// </summary>
    public RenderTarget? CleanFrame => _cleanKept ? _cleanFrame : null;

    /// <summary>
    /// The frame as the player's pictures take it (the screenshot key, the save thumbnails): <see cref="CleanFrame"/> when the last list drew overlays, else
    /// <see cref="Frame"/> (which then has none in it).
    /// </summary>
    public RenderTarget Picture => CleanFrame ?? Frame;

    /// <summary>The backdrop copy D of the blend shaders.</summary>
    public RenderTarget Backdrop { get; }

    /// <summary>The compiled programs.</summary>
    public CompositorProgramSet Programs => _programs;

    /// <summary>Backdrop copy extent (default <see cref="BackdropBlit.Bounds"/>).</summary>
    public BackdropBlit Blit { get; set; } = BackdropBlit.Bounds;

    /// <summary>Source texture filter (default <see cref="SamplingFilter.Linear"/>).</summary>
    public SamplingFilter Filter { get; set; } = SamplingFilter.Linear;

    /// <summary>Copy volume of interpolation surfaces over their lifetime, in pixels.</summary>
    public long MotionPixels { get; private set; }

    /// <summary>Counters since the last <see cref="BeginFrame"/>.</summary>
    public CompositorCounters Counters { get; } = new();

    /// <summary>The GL bindings.</summary>
    public GL Gl => _gl;

    /// <summary>Render target <paramref name="id"/> (0 = the frame; others are offscreen surfaces, created on first use).</summary>
    public RenderTarget Target(byte id)
    {
        if (!_targets.TryGetValue(id, out RenderTarget? t))
        {
            t = CreateTarget(Width, Height);
            _targets[id] = t;
            ClearTarget(t, 0, 0, 0, 0);
        }

        return t;
    }

    /// <summary>Capture surface <paramref name="surface"/> (0..15), created on first use, cleared to 0.</summary>
    public RenderTarget CaptureSurface(int surface)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(surface);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(surface, CaptureSurfaceCount);
        if (_captures[surface] is not { } t)
        {
            t = CreateTarget(Width, Height);
            _captures[surface] = t;
            ClearTarget(t, 0, 0, 0, 0);
        }

        return t;
    }

    /// <summary>
    /// Starts a frame: resets the counters and the vertex stream. The copy of the previous frame without its overlays (<see cref="CleanFrame"/>) no longer
    /// matches target 0 once this frame draws: with <paramref name="restoreCleanFrame"/> it is first put back into target 0 (a list that reads the previous
    /// frame at its head, v0.1.9), and it is forgotten either way.
    /// </summary>
    public void BeginFrame(bool restoreCleanFrame = false)
    {
        Counters.Reset();
        _gl.BindVertexArray(_vao);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _vbo);
        _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(VboVertices * sizeof(GpuVertex)), null, BufferUsageARB.StreamDraw);
        _vboCursor = 0;
        if (restoreCleanFrame && CleanFrame is { } clean)
        {
            Copy(clean, Frame);
            Counters.CleanRestores++;
        }

        _cleanKept = false;
        Bind(Frame);
    }

    /// <summary>
    /// Copies target 0 into the clean-frame surface where the frame's overlays begin (<see cref="DrawKind.OverlaysBegin"/>; v0.1.9): until target 0 is
    /// cleared, loaded or a new frame begins, <see cref="CleanFrame"/> is the frame without them. The surface is made on first use (the frame's size, about
    /// 8 MB at 1920 x 1080) and is no texture of the cache. Only the first mark of a frame counts: a second one would copy the overlays drawn since.
    /// </summary>
    public void KeepCleanFrame()
    {
        if (_cleanKept)
        {
            return;
        }

        _cleanFrame ??= CreateTarget(Width, Height);
        Copy(Frame, _cleanFrame);
        _cleanKept = true;
        Counters.CleanCopies++;
        Bind(Frame);
    }

    private const string PageFadeFragment = """
        uniform sampler2D u_background;
        uniform sampler2D u_lettering;
        uniform float u_opacity;
        layout(location = 0) out vec4 result;
        void main()
        {
            ivec2 p = ivec2(gl_FragCoord.xy);
            vec4 composed = mix(texelFetch(u_background, p, 0), texelFetch(u_lettering, p, 0), u_opacity);
            result = roundEven(composed * 255.0) / 255.0;
        }
        """;

    /// <summary>
    /// Compile the managed entry points for the first fading and stationary pages.
    /// Safe on the loading worker. No compositor, driver calls or GL context required.
    /// </summary>
    public static void PreparePageMethods()
    {
        if (!RuntimeFeature.IsDynamicCodeCompiled)
        {
            return;
        }

        Prepare(nameof(KeepPageBackground));
        Prepare(nameof(FadePage));
        Prepare(nameof(KeepSmallReference));
        Prepare(nameof(CheckSmallRepeat));

        static void Prepare(string name)
        {
            const BindingFlags flags =
                BindingFlags.Instance | BindingFlags.NonPublic;
            if (typeof(GpuCompositor).GetMethod(name, flags) is { } method)
            {
                RuntimeHelpers.PrepareMethod(method.MethodHandle);
            }
        }
    }

    // Save exactly the area under the page. Backdrop is scratch for individual glyphs on GPUs without
    // texture barriers, and the clean frame and motion prefix must survive this pass unchanged.
    internal void KeepPageBackground(PixelRect area)
    {
        _behindPage ??= CreateTarget(Width, Height);
        RenderTarget frame = _samplingMotion ? _motionFrame! : Frame;
        _gl.BindFramebuffer(FramebufferTarget.ReadFramebuffer, frame.Fbo);
        _gl.BindFramebuffer(FramebufferTarget.DrawFramebuffer, _behindPage.Fbo);
        _gl.Disable(EnableCap.ScissorTest);
        int x = area.X, y = area.Y, r = x + area.Width, b = y + area.Height;
        _gl.BlitFramebuffer(x, y, r, b, x, y, r, b, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);
        Counters.Blits++;
        Counters.BlitPixels += (long)area.Width * area.Height;
        Bind(frame);
    }

    // Mix the completed lettering with the saved pixels once. Fading each pass separately would let
    // the expanded black outline show through the white fill, particularly on a light background.
    internal void FadePage(PixelRect area, byte opacity)
    {
        RenderTarget frame = _samplingMotion ? _motionFrame! : Frame;
        bool direct = _textureBarrier && Blit == BackdropBlit.Bounds;
        if (!direct)
        {
            CopyBackdrop(frame, area.X, area.Y, area.X + area.Width, area.Y + area.Height);
        }

        Bind(frame);
        _gl.BindVertexArray(_vao);
        _gl.UseProgram(_pageFade.Handle);
        _gl.Uniform1(_pageOpacity, opacity / 255f);
        _gl.ActiveTexture(TextureUnit.Texture0);
        _gl.BindTexture(TextureTarget.Texture2D, _behindPage!.Texture);
        _gl.BindSampler(0, _samplerNearest);
        _gl.ActiveTexture(TextureUnit.Texture1);
        _gl.BindTexture(TextureTarget.Texture2D, direct ? frame.Texture : Backdrop.Texture);
        _gl.BindSampler(1, _samplerNearest);
        _gl.ActiveTexture(TextureUnit.Texture0);
        _gl.Enable(EnableCap.ScissorTest);
        _gl.Scissor(area.X, area.Y, (uint)area.Width, (uint)area.Height);
        _gl.Disable(EnableCap.Blend);
        if (direct)
        {
            _gl.TextureBarrier();
        }

        _gl.DrawArrays(PrimitiveType.Triangles, 0, 3);
        _gl.Disable(EnableCap.ScissorTest);
        Counters.Draws++;
    }

    private const string CompareFragment = """
        uniform sampler2D u_now;
        uniform sampler2D u_then;
        uniform ivec4 u_region;
        layout(location = 0) out vec4 result;
        void main()
        {
            ivec2 p = ivec2(gl_FragCoord.xy);
            if (all(greaterThanEqual(p, u_region.xy)) && all(lessThan(p, u_region.zw))) discard;
            if (all(equal(texelFetch(u_now, p, 0), texelFetch(u_then, p, 0)))) discard;
            result = vec4(1.0);
        }
        """;

    // Stability probes and frozen menus are mutually exclusive: a blur has
    // capture passes, which never qualify for a pointwise redraw. Share the
    // reference surface and guard its contents against a different writer.
    internal long ReferenceVersion { get; private set; }

    internal void RestoreReference()
    {
        Copy(_reference!, Frame);
        Bind(Frame);
    }

    internal void KeepReference()
    {
        ReferenceVersion++;
        _reference ??= CreateTarget(Width, Height);
        Copy(Frame, _reference);
        Bind(Frame);
    }

    internal void KeepSmallReference(PixelRect area)
    {
        // A stable region already has a full-size reference texture. Only the
        // cursor's bounds need updating before checking a repeated logic tick.
        ReferenceVersion++;
        Copy(Frame, _reference!, area);
        Bind(Frame);
    }

    internal void CheckStability(PixelRect region, PixelRect? only = null)
    {
        Bind(Backdrop);
        _gl.BindVertexArray(_vao);
        _gl.UseProgram(_compare.Handle);
        _gl.Uniform4(_compareRegion, region.X, region.Y, region.X + region.Width, region.Y + region.Height);
        _gl.ActiveTexture(TextureUnit.Texture0);
        _gl.BindTexture(TextureTarget.Texture2D, Frame.Texture);
        _gl.BindSampler(0, _samplerNearest);
        _gl.ActiveTexture(TextureUnit.Texture1);
        _gl.BindTexture(TextureTarget.Texture2D, _reference!.Texture);
        _gl.BindSampler(1, _samplerNearest);
        _gl.ActiveTexture(TextureUnit.Texture0);
        _gl.Disable(EnableCap.ScissorTest);
        if (only is { } bounds)
        {
            _gl.Enable(EnableCap.ScissorTest);
            _gl.Scissor(bounds.X, bounds.Y, (uint)bounds.Width, (uint)bounds.Height);
        }

        _gl.ColorMask(false, false, false, false);
        _gl.BeginQuery(GLEnum.AnySamplesPassed, _changeQuery);
        _gl.DrawArrays(PrimitiveType.Triangles, 0, 3);
        _gl.EndQuery(GLEnum.AnySamplesPassed);
        _gl.Disable(EnableCap.ScissorTest);
        _gl.ColorMask(true, true, true, true);
        Bind(Frame);
    }

    internal bool CheckSmallRepeat(PixelRect area)
    {
        CheckStability(default, area);
        // The query is optional. Allow up to half a millisecond for the
        // tiny comparison and present normally if the GPU is still busy.
        nint fence = _gl.FenceSync(SyncCondition.SyncGpuCommandsComplete, 0u);
        if (fence == 0)
        {
            return false;
        }

        GLEnum state = _gl.ClientWaitSync(fence, SyncObjectMask.Bit, 500_000);
        _gl.DeleteSync(fence);
        if (state is not (GLEnum.AlreadySignaled or GLEnum.ConditionSatisfied))
        {
            return false;
        }

        // The fence follows EndQuery. Some drivers still report the cached
        // availability bit as false even when this fence has signalled.
        _gl.GetQueryObject(_changeQuery, GLEnum.QueryResult, out uint changed);
        return changed == 0;
    }

    internal bool? PollStability()
    {
        _gl.GetQueryObject(_changeQuery, GLEnum.QueryResultAvailable, out uint ready);
        if (ready == 0)
        {
            return null;
        }

        _gl.GetQueryObject(_changeQuery, GLEnum.QueryResult, out uint changed);
        return changed == 0;
    }

    private void CopyMotion(RenderTarget from, RenderTarget to, PixelRect? area)
    {
        Copy(from, to, area);
        long pixels = area is { } r ? (long)r.Width * r.Height : (long)Width * Height;
        Counters.MotionCopyPixels += pixels;
        MotionPixels += pixels;
    }

    internal void KeepMotionBase(PixelRect? area, bool stableOutside)
    {
        _motionBase ??= CreateTarget(Width, Height);
        _motionArea = area;
        _seedMotion = area.HasValue && !stableOutside;
        CopyMotion(Frame, _motionBase, area);
        Bind(Frame);
    }

    internal RenderTarget BeginMotion()
    {
        _motionFrame ??= CreateTarget(Width, Height);
        if (_seedMotion)
        {
            // Outside the suffix the completed simulation picture is also the
            // prefix. Seed it once, then restore just the affected rectangle.
            CopyMotion(Frame, _motionFrame, null);
            _seedMotion = false;
        }

        CopyMotion(_motionBase ?? throw new InvalidOperationException("no motion prefix"), _motionFrame, _motionArea);
        _gl.BindVertexArray(_vao);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _vbo);
        Bind(_motionFrame);
        _samplingMotion = true;
        return _motionFrame;
    }

    internal void EndMotion()
    {
        _samplingMotion = false;
        Bind(Frame);
    }

    /// <summary>Clears a target to a colour (bytes / 255).</summary>
    public void Clear(byte target, byte r, byte g, byte b, byte a)
    {
        if (target == 0)
        {
            _cleanKept = false;
        }

        ClearTarget(Target(target), r / 255f, g / 255f, b / 255f, a / 255f);
    }

    /// <summary>
    /// Draws one quad. <paramref name="texture"/> = 0 draws an untextured fill (PS #3). The shader comes from the
    /// draw-mode word (<see cref="DrawEffect.SelectShader"/>), the blend state is <paramref name="blendState"/>.
    /// </summary>
    /// <param name="target">Render target id.</param>
    /// <param name="texture">Source texture, or 0 for a fill.</param>
    /// <param name="quad">The four vertices (strip order TL, TR, BL, BR or cyclic order; both are accepted).</param>
    /// <param name="word">Draw-mode word (compositing 5.1).</param>
    /// <param name="blendState">Blend state 0..13 (ids outside use record 1).</param>
    /// <param name="transition">Transition parameters of the texture, which select PS #0 in mode 0.</param>
    /// <param name="clip">Scissor rectangle in target pixels, or null.</param>
    /// <param name="fx">The optional shader inputs (STRA haze, a per-quad rule mask, an offscreen alpha mask, nearest filtering; package K7).</param>
    /// <param name="atlasCell">Confine interpolation to this glyph or UI sprite when drawing at double density.</param>
    /// <param name="sampling">Double-density reconstruction for pictures (1), type (2) or other artwork (3). Zero keeps the original sampler.</param>
    public void DrawQuad(byte target, uint texture, ReadOnlySpan<Vertex> quad, int word, int blendState, TransitionParams? transition = null, PixelRect? clip = null, in QuadFx fx = default, bool atlasCell = false, int sampling = 0)
    {
        if (quad.Length != 4)
        {
            throw new ArgumentException("a quad has 4 vertices", nameof(quad));
        }

        Submit(target, texture, quad, word, blendState, transition, clip, fx, atlasCell, sampling);
    }

    // Only reached for disjoint axis-aligned fills in canonical vertex order.
    // A pixel sees at most one fragment, so a single backdrop copy or barrier
    // has exactly the same semantics as one per strip.
    internal void DrawDisjointFills(ReadOnlySpan<Vertex> strips, PixelRect? clip)
    {
        Submit(0, 0, strips, DrawEffect.Normal, 1, null, clip, default, false, 0);
    }

    private void Submit(byte target, uint texture, ReadOnlySpan<Vertex> quad, int word, int blendState,
        TransitionParams? transition, PixelRect? clip, in QuadFx fx, bool atlasCell, int sampling)
    {
        if ((quad[0].Rgba >> 24) == 0 && (quad[1].Rgba >> 24) == 0 && (quad[2].Rgba >> 24) == 0 && (quad[3].Rgba >> 24) == 0)
        {
            Counters.Culled++;                           // every vertex alpha <= 0: flag k = 4 (0xF0AE0)
            return;
        }

        if (fx.Mask != 0 && fx.Mask == target)
        {
            throw new InvalidOperationException($"a quad cannot be masked by its own target {target}");
        }

        if (fx.Pass == QuadPass.Rule)
        {
            transition = new TransitionParams(fx.A0, fx.A1, fx.A2);
        }

        RenderTarget rt = _samplingMotion && target == 0 ? _motionFrame! : Target(target);
        DrawEffect e = DrawEffect.Decode(word);
        int mode = DrawEffect.SelectShader(texture != 0, e.ShaderMode, transition.HasValue);
        float minX = MathF.Min(MathF.Min(quad[0].X, quad[1].X), MathF.Min(quad[2].X, quad[3].X));
        float maxX = MathF.Max(MathF.Max(quad[0].X, quad[1].X), MathF.Max(quad[2].X, quad[3].X));
        float minY = MathF.Min(MathF.Min(quad[0].Y, quad[1].Y), MathF.Min(quad[2].Y, quad[3].Y));
        float maxY = MathF.Max(MathF.Max(quad[0].Y, quad[1].Y), MathF.Max(quad[2].Y, quad[3].Y));
        for (int i = 4; i < quad.Length; i += 4)
        {
            minX = MathF.Min(minX, quad[i].X);
            minY = MathF.Min(minY, quad[i].Y);
            maxX = MathF.Max(maxX, quad[i + 3].X);
            maxY = MathF.Max(maxY, quad[i + 3].Y);
        }

        int x0 = Math.Clamp((int)MathF.Floor(minX), 0, rt.Width);
        int x1 = Math.Clamp((int)MathF.Ceiling(maxX), 0, rt.Width);
        int y0 = Math.Clamp((int)MathF.Floor(minY), 0, rt.Height);
        int y1 = Math.Clamp((int)MathF.Ceiling(maxY), 0, rt.Height);
        if (clip is { } c)
        {
            x0 = Math.Max(x0, c.X);
            y0 = Math.Max(y0, c.Y);
            x1 = Math.Min(x1, c.X + c.Width);
            y1 = Math.Min(y1, c.Y + c.Height);
        }

        if (x1 <= x0 || y1 <= y0)
        {
            Counters.Offscreen++;
            return;
        }

        bool unorm = rt.IsUnorm8(_gl);
        // Both triangles share an edge. A same-pixel backdrop fetch is safe only
        // when they are on opposite sides of that edge, so no fragment overlaps.
        // Folded or nearly flat geometry stays on the regular copy path.
        bool cyclic = MathF.Sign(Cross(quad[0], quad[1], quad[2])) == MathF.Sign(Cross(quad[0], quad[2], quad[3]));
        bool direct = _textureBarrier && unorm && Blit == BackdropBlit.Bounds
            && texture != rt.Texture && (blendState != 0 || CompositorShaders.ReadsBackdrop(mode))
            && (clip is null || !CompositorShaders.ReadsBackdrop(mode))
            && IsSingleCoverage(quad, cyclic);
        if (!direct && (CompositorShaders.ReadsBackdrop(mode) || (unorm && blendState != 0)))
        {
            CopyBackdrop(rt, x0, y0, x1, y1);
        }

        Bind(rt);
        bool batch = quad.Length > 4;
        int count = batch ? quad.Length / 4 * 6 : 4;
        if (_vboCursor + count > VboVertices)
        {
            _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(VboVertices * sizeof(GpuVertex)), null, BufferUsageARB.StreamDraw);
            _vboCursor = 0;
        }

        // Strip order needs v0-v3 and v1-v2 as the diagonals; a cyclic (fan) order is reordered.
        GpuVertex* v = stackalloc GpuVertex[count];
        if (batch)
        {
            for (int i = 0, j = 0; i < quad.Length; i += 4, j += 6)
            {
                v[j] = new GpuVertex(quad[i]);
                v[j + 1] = v[j + 4] = new GpuVertex(quad[i + 1]);
                v[j + 2] = v[j + 3] = new GpuVertex(quad[i + 2]);
                v[j + 5] = new GpuVertex(quad[i + 3]);
            }
        }
        else
        {
            v[0] = new GpuVertex(quad[0]);
            v[1] = new GpuVertex(quad[1]);
            v[2] = new GpuVertex(cyclic ? quad[3] : quad[2]);
            v[3] = new GpuVertex(cyclic ? quad[2] : quad[3]);
        }

        _gl.BufferSubData(BufferTargetARB.ArrayBuffer, _vboCursor * sizeof(GpuVertex), (nuint)(count * sizeof(GpuVertex)), v);

        CompositorProgram prog = _programs[mode];
        _gl.UseProgram(prog.Program.Handle);
        int state = blendState is >= 0 and < BlendStates.Count or BlendStates.MaskMultiply ? blendState : 1;
        _gl.Uniform1(prog.Blend, unorm ? state : -1);
        if (prog.Sampling >= 0)
        {
            _gl.Uniform1(prog.Sampling, sampling);
        }
        _gl.Uniform2(prog.Viewport, (float)rt.Width, (float)rt.Height);
        if (prog.Cell >= 0)
        {
            if (atlasCell)
            {
                // The UI can mirror a sprite or use either vertex ordering.
                float u0 = MathF.Min(MathF.Min(quad[0].U, quad[1].U), MathF.Min(quad[2].U, quad[3].U));
                float u1 = MathF.Max(MathF.Max(quad[0].U, quad[1].U), MathF.Max(quad[2].U, quad[3].U));
                float v0 = MathF.Min(MathF.Min(quad[0].V, quad[1].V), MathF.Min(quad[2].V, quad[3].V));
                float v1 = MathF.Max(MathF.Max(quad[0].V, quad[1].V), MathF.Max(quad[2].V, quad[3].V));
                _gl.Uniform4(prog.Cell, u0, v0, u1, v1);
            }
            else
            {
                _gl.Uniform4(prog.Cell, 0f, 0f, 0f, 0f);
            }
        }
        if (prog.Params >= 0)
        {
            if (mode == CompositorShaders.ModeTransition)
            {
                TransitionParams tp = transition!.Value;
                _gl.Uniform4(prog.Params, tp.Lo, tp.Hi, tp.Invert, 0f);
            }
            else
            {
                _gl.Uniform4(prog.Params, 1f - e.Strength, e.Strength, DrawEffect.P2For(e.ShaderMode, blendState), 0f);
            }
        }

        bool haze = fx.Pass == QuadPass.Haze;
        if (prog.Fx >= 0)
        {
            _gl.Uniform4(prog.Fx, haze ? 1f : 0f, fx.Mask != 0 ? 1f : 0f, fx.Pass == QuadPass.Blur ? 1f : 0f, fx.Held ? 1f : 0f);
        }

        if (fx.Pass == QuadPass.Blur && prog.Blur >= 0)
        {
            _gl.Uniform4(prog.Blur, fx.A0, fx.A1, fx.A2, fx.A3);
        }

        if (haze && prog.HazeA >= 0)
        {
            _gl.Uniform4(prog.HazeA, fx.A0, fx.A1, fx.A2, fx.A3);
            _gl.Uniform4(prog.HazeB, fx.B0, fx.B1, fx.B2, fx.B3);
        }

        _gl.ActiveTexture(TextureUnit.Texture0);
        _gl.BindTexture(TextureTarget.Texture2D, texture);
        _gl.BindSampler(0, Filter == SamplingFilter.Nearest || fx.Nearest ? _samplerNearest : _samplerLinear);
        _gl.ActiveTexture(TextureUnit.Texture1);
        _gl.BindTexture(TextureTarget.Texture2D, direct ? rt.Texture : Backdrop.Texture);
        _gl.BindSampler(1, _samplerNearest);
        if (fx.Mask != 0)
        {
            _gl.ActiveTexture(TextureUnit.Texture2);
            _gl.BindTexture(TextureTarget.Texture2D, Target(fx.Mask).Texture);
            _gl.BindSampler(2, _samplerNearest);
            _gl.ActiveTexture(TextureUnit.Texture0);
        }
        BlendStates.Apply(_gl, unorm ? 0 : blendState);
        if (clip is { } sc)
        {
            _gl.Enable(EnableCap.ScissorTest);
            _gl.Scissor(sc.X, sc.Y, (uint)Math.Max(0, sc.Width), (uint)Math.Max(0, sc.Height));   // frame row 0 = GL row 0
        }

        if (direct)
        {
            _gl.TextureBarrier();
        }
        _gl.DrawArrays(batch ? PrimitiveType.Triangles : PrimitiveType.TriangleStrip, _vboCursor, (uint)count);
        if (clip is not null)
        {
            _gl.Disable(EnableCap.ScissorTest);
        }

        _vboCursor += count;
        Counters.Draws++;
    }

    /// <summary>Copies target <paramref name="target"/> into capture surface <paramref name="surface"/> (record type 6); the target stays bound.</summary>
    public void Capture(byte target, int surface)
    {
        RenderTarget src = Target(target);
        RenderTarget dst = CaptureSurface(surface);
        _gl.BindFramebuffer(FramebufferTarget.ReadFramebuffer, src.Fbo);
        _gl.BindFramebuffer(FramebufferTarget.DrawFramebuffer, dst.Fbo);
        _gl.BlitFramebuffer(0, 0, src.Width, src.Height, 0, 0, dst.Width, dst.Height, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);
        Bind(src);
        Counters.Captures++;
    }

    /// <summary>
    /// Scales the frame (or <paramref name="source"/>, a target of the frame's size) into the window's default framebuffer with 16:9 letterboxing
    /// (ARCHITECTURE 6.2).
    /// </summary>
    public void Present(int windowWidth, int windowHeight, RenderTarget? source = null)
    {
        RenderTarget from = source ?? Frame;
        _gl.BindFramebuffer(FramebufferTarget.DrawFramebuffer, 0);
        _gl.Viewport(0, 0, (uint)Math.Max(1, windowWidth), (uint)Math.Max(1, windowHeight));
        _gl.Disable(EnableCap.ScissorTest);
        float s = MathF.Min(windowWidth / (float)from.Width, windowHeight / (float)from.Height);
        int w = (int)(from.Width * s), h = (int)(from.Height * s);
        int x = (windowWidth - w) / 2, y = (windowHeight - h) / 2;
        // A full-coverage presentation replaces every pixel. Only an aspect-ratio mismatch needs a
        // black surround. Do not clear a complete 4K back buffer just to overwrite it immediately.
        if (w != windowWidth || h != windowHeight)
        {
            _gl.ClearColor(0, 0, 0, 1);
            _gl.Clear(ClearBufferMask.ColorBufferBit);
        }

        if (s is >= 0.125f and < 1f && w > 0 && h > 0 && (w * 2 != from.Width || h * 2 != from.Height))
        {
            // A bilinear blit at 3:1 would discard eight of each nine input pixels.
            // Integrate the actual box footprint, including fractional window sizes.
            _gl.Viewport(x, y, (uint)w, (uint)h);
            _gl.Disable(EnableCap.Blend);
            _gl.BindVertexArray(_vao);
            _gl.UseProgram(_fitProgram.Handle);
            _gl.Uniform4(_fitWindow, x, y, w, h);
            _gl.ActiveTexture(TextureUnit.Texture0);
            _gl.BindTexture(TextureTarget.Texture2D, from.Texture);
            _gl.BindSampler(0, _samplerNearest);
            _gl.DrawArrays(PrimitiveType.Triangles, 0, 3);
        }
        else
        {
            _gl.BindFramebuffer(FramebufferTarget.ReadFramebuffer, from.Fbo);
            // Frame row 0 is the top, the window's GL row 0 the bottom: flip while scaling.
            _gl.BlitFramebuffer(0, 0, from.Width, from.Height, x, y + h, x + w, y, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Linear);
        }
        Bind(Frame);
    }

    /// <summary>
    /// The picture of the screenshot key (package K21): the window's back buffer as <see cref="ReadWindow"/> reads it, but of <see cref="Picture"/>, the frame
    /// without the overlays it drew last (v0.1.9: a list drawn before the key was pressed, which the loop held for its textures, still has the toast or the
    /// notice in it). Call it after <see cref="Present"/> and before the swap; the back buffer holds the frame with its overlays again afterwards.
    /// </summary>
    public byte[] ReadPicture(int windowWidth, int windowHeight)
    {
        (byte[] pixels, bool bottomUp) = ReadForScreenshot(windowWidth, windowHeight);
        return NormalizeWindow(pixels, windowWidth, windowHeight, bottomUp);
    }

    /// <summary>Read once on the GL thread. The PNG writer handles row order and opacity.</summary>
    public (byte[] Rgba, bool BottomUp) ReadForScreenshot(int windowWidth, int windowHeight)
    {
        if (windowWidth == Width && windowHeight == Height)
        {
            return (Read(Picture), false);
        }

        if (CleanFrame is not { } clean)
        {
            return (ReadWindowBuffer(windowWidth, windowHeight), true);
        }

        Present(windowWidth, windowHeight, clean);
        try
        {
            return (ReadWindowBuffer(windowWidth, windowHeight), true);
        }
        finally
        {
            Present(windowWidth, windowHeight);
        }
    }

    /// <summary>
    /// Reads the window's back buffer (what <see cref="Present"/> just drew: the letterboxed frame at the window's own size) as RGBA rows, top row first, with the
    /// alpha set to 255 (package K21: the screenshot key). Call it after <see cref="Present"/> and before the swap.
    /// </summary>
    public byte[] ReadWindow(int windowWidth, int windowHeight) =>
        NormalizeWindow(ReadWindowBuffer(windowWidth, windowHeight), windowWidth, windowHeight, true);

    private byte[] ReadWindowBuffer(int windowWidth, int windowHeight)
    {
        int w = Math.Max(1, windowWidth);
        int h = Math.Max(1, windowHeight);
        var buf = new byte[w * h * 4];
        _gl.BindFramebuffer(FramebufferTarget.ReadFramebuffer, 0);
        fixed (byte* p = buf)
        {
            _gl.ReadPixels(0, 0, (uint)w, (uint)h, PixelFormat.Rgba, PixelType.UnsignedByte, p);
        }

        Bind(Frame);
        return buf;
    }

    private static byte[] NormalizeWindow(byte[] buf, int width, int height, bool bottomUp)
    {
        int stride = Math.Max(1, width) * 4;
        int h = Math.Max(1, height);
        byte[] row = bottomUp ? new byte[stride] : [];
        for (int y = 0; bottomUp && y < h / 2; y++)
        {
            Span<byte> top = buf.AsSpan(y * stride, stride);
            Span<byte> bottom = buf.AsSpan((h - 1 - y) * stride, stride);
            top.CopyTo(row);
            bottom.CopyTo(top);
            row.CopyTo(bottom);
        }

        for (int a = 3; a < buf.Length; a += 4)
        {
            buf[a] = 255;
        }

        return buf;
    }

    /// <summary>Reads a target back as RGBA rows, top row first.</summary>
    public byte[] Read(RenderTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        var buf = new byte[target.Width * target.Height * 4];
        _gl.BindFramebuffer(FramebufferTarget.ReadFramebuffer, target.Fbo);
        fixed (byte* p = buf)
        {
            _gl.ReadPixels(0, 0, (uint)target.Width, (uint)target.Height, PixelFormat.Rgba, PixelType.UnsignedByte, p);
        }

        Bind(Frame);
        return buf;
    }

    // The save codec computes truncated, integer box averages of RGB and sets A to 255.
    // Reproduce that operation exactly before reading back 320x180 instead of 3840x2160.
    private const string ReductionVertex = """
        void main()
        {
            vec2 corner = vec2((gl_VertexID << 1) & 2, gl_VertexID & 2);
            gl_Position = vec4(corner * 2.0 - 1.0, 0.0, 1.0);
        }
        """;

    private const string FitFragment = """
        uniform sampler2D u_picture;
        uniform ivec4 u_window;
        layout(location = 0) out vec4 result;
        void main()
        {
            ivec2 p = ivec2(gl_FragCoord.xy) - u_window.xy;
            ivec2 dst = u_window.zw;
            p.y = dst.y - 1 - p.y;
            ivec2 src = textureSize(u_picture, 0);
            // Integer interval endpoints avoid half-texel drift along letterbox edges.
            ivec2 lo = p * src;
            ivec2 hi = lo + src;
            ivec2 a = lo / dst;
            ivec2 b = (hi + dst - 1) / dst;
            vec3 rgb = vec3(0.0);
            for (int y = a.y; y < b.y; ++y)
            for (int x = a.x; x < b.x; ++x)
            {
                ivec2 q = ivec2(x, y);
                ivec2 span = min(hi, (q + 1) * dst) - max(lo, q * dst);
                rgb += texelFetch(u_picture, q, 0).rgb * float(span.x * span.y);
            }
            result = vec4(rgb / float(src.x * src.y), 1.0);
        }
        """;

    private const string ReductionFragment = """
        uniform sampler2D u_picture;
        uniform ivec2 u_size;
        layout(location = 0) out vec4 result;
        void main()
        {
            ivec2 dims = textureSize(u_picture, 0);
            ivec2 p = ivec2(gl_FragCoord.xy);
            ivec2 a = p * dims / u_size;
            ivec2 b = (p + 1) * dims / u_size;
            uvec3 total = uvec3(0u);
            for (int y = a.y; y < b.y; y++)
            for (int x = a.x; x < b.x; x++)
                total += uvec3(texelFetch(u_picture, ivec2(x,y), 0).rgb * 255.0 + 0.5);
            uint count = uint((b.x - a.x) * (b.y - a.y));
            result = vec4(vec3(total / count) * (1.0 / 255.0), 1.0);
        }
        """;

    /// <summary>Read a box-filtered, opaque thumbnail without a full-resolution GPU readback.</summary>
    public byte[] ReadReduced(RenderTarget source, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfLessThan(width, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(height, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(width, source.Width);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(height, source.Height);
        if (_reduced is not { } small || small.Width != width || small.Height != height)
        {
            if (_reduced is { } old)
            {
                _gl.DeleteFramebuffer(old.Fbo);
                _gl.DeleteTexture(old.Texture);
                _reduced = null;
            }

            small = _reduced = CreateTarget(width, height);
        }

        Bind(small);
        _gl.BindVertexArray(_vao);
        _gl.Disable(EnableCap.ScissorTest);
        _gl.Disable(EnableCap.Blend);
        _gl.UseProgram(_reduceProgram.Handle);
        _gl.Uniform2(_reduceSize, width, height);
        _gl.ActiveTexture(TextureUnit.Texture0);
        _gl.BindTexture(TextureTarget.Texture2D, source.Texture);
        _gl.BindSampler(0, _samplerNearest);
        _gl.DrawArrays(PrimitiveType.Triangles, 0, 3);
        return Read(small);
    }

    /// <summary>Overwrites a target with RGBA rows, top row first (test setup and the old-frame restore).</summary>
    public void Load(RenderTarget target, ReadOnlySpan<byte> rgba)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (rgba.Length != target.Width * target.Height * 4)
        {
            throw new ArgumentException($"{rgba.Length} bytes for a {target.Width} x {target.Height} target", nameof(rgba));
        }

        if (ReferenceEquals(target, Frame))
        {
            _cleanKept = false;
        }

        _gl.BindTexture(TextureTarget.Texture2D, target.Texture);
        fixed (byte* p = rgba)
        {
            _gl.TexSubImage2D(TextureTarget.Texture2D, 0, 0, 0, (uint)target.Width, (uint)target.Height, PixelFormat.Rgba, PixelType.UnsignedByte, p);
        }
    }

    /// <summary>Creates an RGBA8 texture (rows top-down; first row = v 0) for tests and small sources.</summary>
    public uint CreateTexture(int width, int height, ReadOnlySpan<byte> rgba)
    {
        if (rgba.Length != width * height * 4)
        {
            throw new ArgumentException($"{rgba.Length} bytes for a {width} x {height} texture", nameof(rgba));
        }

        uint tex = NewTexture(_gl);
        fixed (byte* p = rgba)
        {
            _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba8, (uint)width, (uint)height, 0, PixelFormat.Rgba, PixelType.UnsignedByte, p);
        }

        return tex;
    }

    /// <summary>Deletes a texture made by <see cref="CreateTexture"/>.</summary>
    public void DeleteTexture(uint texture) => _gl.DeleteTexture(texture);

    /// <summary>A texture name with the compositor's parameters (clamp, no mipmaps), bound to unit 0's 2D target.</summary>
    internal static uint NewTexture(GL gl)
    {
        uint tex = gl.GenTexture();
        gl.ActiveTexture(TextureUnit.Texture0);
        gl.BindTexture(TextureTarget.Texture2D, tex);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)TextureWrapMode.ClampToEdge);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)TextureWrapMode.ClampToEdge);
        gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMaxLevel, 0);
        return tex;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _programs.Dispose();
        _reduceProgram.Delete(_gl);
        _fitProgram.Delete(_gl);
        _compare.Delete(_gl);
        _pageFade.Delete(_gl);
        _gl.DeleteQuery(_changeQuery);
        foreach (RenderTarget t in _targets.Values.Concat(_captures.OfType<RenderTarget>()).Append(Backdrop).Append(_cleanFrame)
                     .Append(_motionBase).Append(_motionFrame).Append(_reduced).Append(_reference).Append(_behindPage).OfType<RenderTarget>())
        {
            _gl.DeleteFramebuffer(t.Fbo);
            _gl.DeleteTexture(t.Texture);
        }

        _targets.Clear();
        Array.Clear(_captures);
        _cleanFrame = null;
        _motionBase = null;
        _motionFrame = null;
        _reduced = null;
        _reference = null;
        _behindPage = null;
        _cleanKept = false;
        _gl.DeleteBuffer(_vbo);
        _gl.DeleteVertexArray(_vao);
        _gl.DeleteSampler(_samplerLinear);
        _gl.DeleteSampler(_samplerNearest);
    }

    private static bool IsSingleCoverage(ReadOnlySpan<Vertex> q, bool cyclic)
    {
        ref readonly Vertex a = ref q[0];
        ref readonly Vertex b = ref q[1];
        ref readonly Vertex c = ref q[cyclic ? 3 : 2];
        ref readonly Vertex d = ref q[cyclic ? 2 : 3];
        if (a.Y == b.Y && a.X == c.X && c.Y == d.Y && b.X == d.X)
        {
            return true;
        }

        // Keep a margin for the rasterizer's subpixel rounding.
        float l = Cross(b, c, a), r = Cross(b, c, d);
        float tolerance = MathF.Abs(c.X - b.X) + MathF.Abs(c.Y - b.Y)
            + MathF.Abs(a.X - b.X) + MathF.Abs(a.Y - b.Y)
            + MathF.Abs(d.X - b.X) + MathF.Abs(d.Y - b.Y);
        return (l > tolerance && r < -tolerance) || (r > tolerance && l < -tolerance);
    }

    private static float Cross(in Vertex o, in Vertex a, in Vertex b) => ((a.X - o.X) * (b.Y - o.Y)) - ((a.Y - o.Y) * (b.X - o.X));

    private void Bind(RenderTarget t)
    {
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, t.Fbo);
        _gl.Viewport(0, 0, (uint)t.Width, (uint)t.Height);
    }

    private void ClearTarget(RenderTarget t, float r, float g, float b, float a)
    {
        Bind(t);
        _gl.Disable(EnableCap.ScissorTest);
        _gl.ClearColor(r, g, b, a);
        _gl.Clear(ClearBufferMask.ColorBufferBit);
    }

    // Same-size targets, in framebuffer coordinates.
    private void Copy(RenderTarget src, RenderTarget dst, PixelRect? area = null)
    {
        PixelRect r = area ?? new PixelRect(0, 0, src.Width, src.Height);
        _gl.BindFramebuffer(FramebufferTarget.ReadFramebuffer, src.Fbo);
        _gl.BindFramebuffer(FramebufferTarget.DrawFramebuffer, dst.Fbo);
        _gl.Disable(EnableCap.ScissorTest);
        int x1 = r.X + r.Width, y1 = r.Y + r.Height;
        _gl.BlitFramebuffer(r.X, r.Y, x1, y1, r.X, r.Y, x1, y1, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);
    }

    private void CopyBackdrop(RenderTarget rt, int x0, int y0, int x1, int y1)
    {
        if (Blit == BackdropBlit.Full)
        {
            x0 = 0;
            y0 = 0;
            x1 = rt.Width;
            y1 = rt.Height;
        }

        _gl.BindFramebuffer(FramebufferTarget.ReadFramebuffer, rt.Fbo);
        _gl.BindFramebuffer(FramebufferTarget.DrawFramebuffer, Backdrop.Fbo);
        _gl.BlitFramebuffer(x0, y0, x1, y1, x0, y0, x1, y1, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);
        Counters.Blits++;
        Counters.BlitPixels += (long)(x1 - x0) * (y1 - y0);
    }

    private uint CreateSampler(TextureMinFilter min, TextureMagFilter mag)
    {
        uint s = _gl.GenSampler();
        _gl.SamplerParameter(s, SamplerParameterI.MinFilter, (int)min);
        _gl.SamplerParameter(s, SamplerParameterI.MagFilter, (int)mag);
        _gl.SamplerParameter(s, SamplerParameterI.WrapS, (int)TextureWrapMode.ClampToEdge);
        _gl.SamplerParameter(s, SamplerParameterI.WrapT, (int)TextureWrapMode.ClampToEdge);
        return s;
    }

    private RenderTarget CreateTarget(int w, int h)
    {
        uint tex = NewTexture(_gl);
        _gl.TexImage2D(TextureTarget.Texture2D, 0, InternalFormat.Rgba8, (uint)w, (uint)h, 0, PixelFormat.Rgba, PixelType.UnsignedByte, null);
        uint fbo = _gl.GenFramebuffer();
        _gl.BindFramebuffer(FramebufferTarget.Framebuffer, fbo);
        _gl.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, tex, 0);
        GLEnum status = _gl.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
        if (tex == 0 || fbo == 0 || status != GLEnum.FramebufferComplete)
        {
            GLEnum error = _gl.GetError();
            _gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
            _gl.DeleteFramebuffer(fbo);
            _gl.DeleteTexture(tex);
            throw new RenderTargetAllocationException($"framebuffer {w} x {h} incomplete: {status} ({error})");
        }

        return new RenderTarget(tex, fbo, w, h);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct GpuVertex(in Vertex v)
    {
        public readonly float X = v.X;
        public readonly float Y = v.Y;
        public readonly float U = v.U;
        public readonly float V = v.V;
        public readonly uint Rgba = v.Rgba;
    }
}
