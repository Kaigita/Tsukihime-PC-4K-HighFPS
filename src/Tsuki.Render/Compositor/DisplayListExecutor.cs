// The display-list executor (ARCHITECTURE 3.2, 6.1, 6.3; docs/formats/compositing.md 6): runs the
// commands of one DisplayList in order on the GPU compositor. Textured quads resolve their TextureRef
// through an ITextureSource (the texture cache) or, for TextureKind.Capture, to a capture surface.
using Tsuki.Engine.Contracts;

namespace Tsuki.Render.Compositor;

/// <summary>Resolves the textures a display list names.</summary>
public interface ITextureSource
{
    /// <summary>
    /// The GL texture of <paramref name="key"/> and its transition parameters (texture +0xF0..+0xFC,
    /// compositing 2.2), or false when it is not resident.
    /// </summary>
    bool TryGetTexture(in TextureRef key, out uint texture, out TransitionParams? transition);
}

/// <summary>What one <see cref="DisplayListExecutor.Execute(DisplayList)"/> did.</summary>
/// <param name="Commands">Commands read.</param>
/// <param name="Draws">Quads drawn.</param>
/// <param name="Culled">Quads skipped for vertex alpha 0.</param>
/// <param name="Captures">Capture copies.</param>
/// <param name="MissingTextures">Textured quads skipped because the texture was not resident.</param>
/// <param name="Blits">Backdrop copies.</param>
/// <param name="BlitPixels">Pixels copied into the backdrop.</param>
public readonly record struct ExecuteStats(int Commands, int Draws, int Culled, int Captures, int MissingTextures, int Blits, long BlitPixels);

/// <summary>Executes <see cref="DisplayList"/>s on a <see cref="GpuCompositor"/>.</summary>
/// <param name="compositor">The GPU compositor.</param>
/// <param name="textures">Texture resolver (normally the texture cache).</param>
public sealed class DisplayListExecutor(GpuCompositor compositor, ITextureSource textures)
{
    private readonly Vertex[] _quad = new Vertex[4];
    private readonly Vertex[] _strips = new Vertex[64 * 4];
    private readonly int _scale = 1;
    private PixelRect? _motionDamage;
    private FrameMotion? _stableSample;
    private FrameMotion? _menuPlan;
    private int _menuEnd;
    private long _menuScene;
    private bool _menuFull;
    private long _menuVersion;

    /// <summary>Frozen backgrounds restored before drawing fresh menu widgets.</summary>
    public long FrozenBackgrounds { get; private set; }

    /// <summary>Number of simulation frames with a GPU-verified stable region.</summary>
    public long PartialFrames { get; private set; }

    /// <summary>An unchanged reading tick can leave the last whole image displayed.</summary>
    public bool SamePixels { get; private set; }

    /// <summary>Draw logical coordinates into a matching physical target, including all intermediate passes.</summary>
    public DisplayListExecutor(GpuCompositor compositor, ITextureSource textures, int scale) : this(compositor, textures)
    {
        if (scale is not (1 or 2))
        {
            throw new ArgumentOutOfRangeException(nameof(scale));
        }

        _scale = scale;
    }

    /// <summary>The compositor.</summary>
    public GpuCompositor Compositor { get; } = compositor ?? throw new ArgumentNullException(nameof(compositor));

    /// <summary>The texture resolver.</summary>
    public ITextureSource Textures { get; } = textures ?? throw new ArgumentNullException(nameof(textures));

    /// <summary>
    /// Conservative DrawQuad bounds in logical coordinates. Leave commands in place to
    /// preserve the previous-frame read barrier and stable indices for presentation.
    /// </summary>
    public static bool SkipTile(in DrawCmd c, int width, int height)
    {
        if (c.Kind != DrawKind.TexturedQuad || c.Texture.Kind != TextureKind.PictureTile)
        {
            return false;
        }

        if (((c.V0.Rgba | c.V1.Rgba | c.V2.Rgba | c.V3.Rgba) >> 24) == 0)
        {
            return true;
        }

        int left = 0, top = 0;
        if (c.Clip is { } clip)
        {
            left = Math.Max(left, clip.X);
            top = Math.Max(top, clip.Y);
            width = Math.Min(width, clip.X + clip.Width);
            height = Math.Min(height, clip.Y + clip.Height);
        }

        return left >= width || top >= height
            || (c.V0.X <= left && c.V1.X <= left && c.V2.X <= left && c.V3.X <= left)
            || (c.V0.X >= width && c.V1.X >= width && c.V2.X >= width && c.V3.X >= width)
            || (c.V0.Y <= top && c.V1.Y <= top && c.V2.Y <= top && c.V3.Y <= top)
            || (c.V0.Y >= height && c.V1.Y >= height && c.V2.Y >= height && c.V3.Y >= height);
    }

    /// <summary>
    /// Runs every command of <paramref name="list"/> in order. The targets are not cleared first: the frame
    /// still holds the previous frame, which a transition start captures (compositing 14 open question 2).
    /// The port's overlays are no part of that frame (v0.1.9): where a list's overlays begin (<see cref="DrawKind.OverlaysBegin"/>) the frame is copied
    /// aside, and when the next list reads the previous frame at its head (<see cref="ReadsPreviousFrame"/>) that copy is put back first, so that its alpha
    /// fill and captures see the frame they would have seen had the toast or the notice never been drawn. A list after one without overlays runs as it
    /// always did.
    /// </summary>
    public ExecuteStats Execute(DisplayList list) => Execute(list, null);

    /// <summary>Render a simulation frame, optionally retaining the prefix for fractional presentation.</summary>
    public ExecuteStats Execute(DisplayList list, FrameMotion? motion) => Execute(list, motion, 0, -1);

    /// <summary>
    /// The host marks an immutable story with the frame it was frozen on and
    /// the end of its blur. Widgets and overlays always run after that prefix.
    /// </summary>
    public ExecuteStats Execute(DisplayList list, FrameMotion? motion, int frozenBackdropEnd, long frozenSceneFrame)
    {
        ArgumentNullException.ThrowIfNull(list);
        Compositor.BeginFrame(restoreCleanFrame: Compositor.CleanFrame is not null && ReadsPreviousFrame(list.Commands));
        int missing = 0;
        PixelRect? check = null;
        PixelRect? damage = motion?.PlanRedraw(Compositor, _scale, out check);
        _motionDamage = damage;
        // The validated region only grows between full draws. An earlier
        // partial sample already has the right background outside it.
        if (damage is null || !ReferenceEquals(_stableSample, motion))
        {
            _stableSample = null;
        }

        SamePixels = false;
        bool compare = motion?.RepeatingPage == true && damage is { Width: > 0 } a && (long)a.Width * a.Height <= 32768;
        if (compare)
        {
            Compositor.KeepSmallReference(damage!.Value);
        }

        if (damage.HasValue)
        {
            PartialFrames++;
        }

        int first = motion?.First ?? -1;
        int start = 0, keepAt = -1;
        if (frozenSceneFrame >= 0 && frozenBackdropEnd > 0 && frozenBackdropEnd < list.Count && motion is not null
            && damage is null && check is null && (first < 0 || first >= frozenBackdropEnd)
            && CanFreeze(list.Commands[..frozenBackdropEnd], out bool full))
        {
            // Hold the unblurred scene through the original fade, including the
            // alpha reset used during wipes. The horizontal pass is already in
            // its dedicated capture. Only the vertical pass changes opacity.
            bool cached = ReferenceEquals(motion, _menuPlan) && _menuScene == frozenSceneFrame
                && _menuEnd == frozenBackdropEnd && _menuVersion == Compositor.ReferenceVersion
                && (!_menuFull || full);
            if (cached)
            {
                start = _menuFull ? frozenBackdropEnd : frozenBackdropEnd - 1;
                Compositor.RestoreReference();
                FrozenBackgrounds++;
            }

            if (!cached || full != _menuFull)
            {
                keepAt = full ? frozenBackdropEnd : frozenBackdropEnd - 1;
            }

            _menuFull = full;
            _menuEnd = frozenBackdropEnd;
            _menuScene = frozenSceneFrame;
            _menuPlan = motion;
        }
        else
        {
            _menuPlan = null;
        }

        for (int index = start; index < list.Count; index++)
        {
            if (index == keepAt)
            {
                if (missing == 0)
                {
                    Compositor.KeepReference();
                    _menuVersion = Compositor.ReferenceVersion;
                }
                else
                {
                    _menuPlan = null;
                }
            }

            ref readonly DrawCmd cmd = ref list.Commands[index];
            if (index == first)
            {
                Compositor.KeepMotionBase(damage ?? motion!.SampleBounds(Compositor, _scale), _stableSample is not null);
            }

            switch (cmd.Kind)
            {
                case DrawKind.TexturedQuad:
                    if (cmd.PageOpacity is < 255 and { } opacity)
                    {
                        missing += DrawPage(list.Commands, ref index, opacity, damage);
                        break;
                    }

                    if (SkipTile(cmd, Compositor.Width / _scale, Compositor.Height / _scale))
                    {
                        Compositor.Counters.Culled++;
                        break;
                    }

                    if (!Resolve(cmd.Texture, out uint tex, out TransitionParams? tp))
                    {
                        missing++;
                        break;
                    }

                    Draw(cmd, tex, tp, damage);
                    break;
                case DrawKind.FillQuad:
                    int end = index < first ? first : list.Count;
                    int n = damage.HasValue ? 0 : BatchFills(list.Commands[..end], index);
                    if (n > 0)
                    {
                        index += n - 1;
                    }
                    else
                    {
                        Draw(cmd, 0, null, damage);
                    }

                    break;
                case DrawKind.Capture:
                    Compositor.Capture(cmd.Target, cmd.Texture.A);
                    break;
                case DrawKind.Clear:
                {
                    uint fill = cmd.V0.Rgba;
                    Compositor.Clear(cmd.Target, (byte)fill, (byte)(fill >> 8), (byte)(fill >> 16), (byte)(fill >> 24));
                    break;
                }

                case DrawKind.OverlaysBegin:
                    Compositor.KeepCleanFrame();
                    break;
                default:
                    throw new InvalidOperationException($"unknown display-list command kind {cmd.Kind}");
            }
        }

        if (check is { } region)
        {
            Compositor.CheckStability(region);
        }
        else if (compare && missing == 0)
        {
            SamePixels = Compositor.CheckSmallRepeat(damage!.Value);
        }
        else if (damage is { Width: 0 } && missing == 0)
        {
            SamePixels = true;
        }

        motion?.NoteRepeat(SamePixels);
        CompositorCounters c = Compositor.Counters;
        return new ExecuteStats(list.Count, c.Draws, c.Culled, c.Captures, missing, c.Blits, c.BlitPixels);
    }

    private static bool CanFreeze(ReadOnlySpan<DrawCmd> prefix, out bool full)
    {
        full = false;
        // The only variable part of this host-provided prefix is the alpha of
        // the final blur. Never cache a live feed or an external capture.
        if (prefix.Length <= 5 || prefix[^4].Kind != DrawKind.Capture
            || prefix[^3].Fx.Pass != QuadPass.Blur || prefix[^3].Texture != prefix[^4].Texture
            || prefix[^2].Kind != DrawKind.Capture || prefix[^2].Target != prefix[^3].Target
            || prefix[^1].Target != 0 || prefix[^1].Fx.Pass != QuadPass.Blur || prefix[^1].Texture != prefix[^2].Texture)
        {
            return false;
        }

        foreach (ref readonly DrawCmd c in prefix[..^4])
        {
            if (c.Kind is not (DrawKind.TexturedQuad or DrawKind.FillQuad) || c.Target != 0
                || c.Texture.Kind is not (TextureKind.None or TextureKind.PictureTile or TextureKind.UiTile or TextureKind.GlyphPage)
                || c.Fx.Mask != 0)
            {
                return false;
            }
        }

        ref readonly DrawCmd last = ref prefix[^1];
        full = (last.V0.Rgba & last.V1.Rgba & last.V2.Rgba & last.V3.Rgba) >> 24 == 255;
        return true;
    }

    /// <summary>
    /// True when <paramref name="commands"/> copy target 0 into a capture surface before they draw a picture into it or clear it: the list reads the frame the
    /// previous list left (the transition start of the stage: the alpha fill of effect 56, then the captures into surfaces 0 and 15). Fills before the capture
    /// do not end the head (that alpha fill is one); commands on the other targets are not looked at.
    /// </summary>
    public static bool ReadsPreviousFrame(ReadOnlySpan<DrawCmd> commands)
    {
        foreach (ref readonly DrawCmd c in commands)
        {
            if (c.Target != 0)
            {
                continue;
            }

            switch (c.Kind)
            {
                case DrawKind.Capture:
                    return true;
                case DrawKind.FillQuad:
                    continue;
                default:
                    return false;
            }
        }

        return false;
    }

    /// <summary>
    /// Draw a fractional refresh on an isolated surface. Captures, the pre-overlay image,
    /// screen reads, thumbnails and the next tick still see the exact simulation result.
    /// </summary>
    public RenderTarget Sample(FrameMotion motion, float t)
    {
        ArgumentNullException.ThrowIfNull(motion);
        if (!motion.Active || !(t >= 0f && t < 1f))
        {
            return Compositor.Frame;
        }

        RenderTarget sample = Compositor.BeginMotion();
        try
        {
            for (int i = motion.First; i < motion.Commands.Length; i++)
            {
                DrawCmd c = motion.Sample(i, t);
                if (c.Kind == DrawKind.OverlaysBegin || SkipTile(c, Compositor.Width / _scale, Compositor.Height / _scale))
                {
                    continue;
                }

                if (c.Target != 0 || c.Kind is not (DrawKind.TexturedQuad or DrawKind.FillQuad))
                {
                    return Compositor.Frame;
                }

                if (c.PageOpacity is { } opacity)
                {
                    if (DrawPage(motion.Commands, ref i, opacity, _motionDamage, motion, t) != 0)
                    {
                        return Compositor.Frame;
                    }
                }
                else if (c.Kind == DrawKind.FillQuad)
                {
                    int n = _motionDamage.HasValue ? 0 : BatchFills(motion.Commands, i, motion, t);
                    if (n > 0)
                    {
                        i += n - 1;
                    }
                    else
                    {
                        Draw(c, 0, null, _motionDamage);
                    }
                }
                else if (Resolve(c.Texture, out uint texture, out TransitionParams? transition))
                {
                    Draw(c, texture, transition, _motionDamage);
                }
                else
                {
                    // A tile may have just left the viewport and been evicted.
                    return Compositor.Frame;
                }
            }

            _stableSample = _motionDamage.HasValue ? motion : null;
            return sample;
        }
        finally
        {
            Compositor.EndMotion();
        }
    }

    // Rounded button borders are stacks of disjoint, integer-aligned strips.
    // Flush before a new layer, a change of scissor, or the motion snapshot.
    private int BatchFills(ReadOnlySpan<DrawCmd> commands, int start, FrameMotion? motion = null, float t = 1f)
    {
        if (start + 1 >= commands.Length || commands[start + 1].Kind != DrawKind.FillQuad)
        {
            return 0;
        }

        PixelRect? clip = commands[start].Clip;
        int used = 0;
        for (int i = start; i < commands.Length && used < _strips.Length; i++)
        {
            DrawCmd c = motion is null ? commands[i] : motion.Sample(i, t);
            if (c.Kind != DrawKind.FillQuad || c.Target != 0 || c.Clip != clip || c.Fx != default
                || c.EffectWord != DrawEffect.Normal || c.BlendState != 1 || c.V0.Rgba >> 24 == 0
                || c.V0.Rgba != c.V1.Rgba || c.V0.Rgba != c.V2.Rgba || c.V0.Rgba != c.V3.Rgba
                || c.V0.X != c.V2.X || c.V1.X != c.V3.X || c.V0.Y != c.V1.Y || c.V2.Y != c.V3.Y
                || c.V0.X >= c.V3.X || c.V0.Y >= c.V3.Y
                || !float.IsInteger(c.V0.X) || !float.IsInteger(c.V0.Y) || !float.IsInteger(c.V3.X) || !float.IsInteger(c.V3.Y))
            {
                break;
            }

            Vertex lo = Physical(c.V0), hi = Physical(c.V3);
            if (Intersects(_strips.AsSpan(0, used), lo, hi))
            {
                break;
            }

            _strips[used++] = lo;
            _strips[used++] = Physical(c.V1);
            _strips[used++] = Physical(c.V2);
            _strips[used++] = hi;
        }

        if (used <= 4)
        {
            return 0;
        }

        Compositor.DrawDisjointFills(_strips.AsSpan(0, used), PhysicalClip(clip));
        return used / 4;
    }

    private static bool Intersects(ReadOnlySpan<Vertex> previous, in Vertex lo, in Vertex hi)
    {
        for (int j = 0; j < previous.Length; j += 4)
        {
            if (lo.X < previous[j + 3].X && hi.X > previous[j].X
                && lo.Y < previous[j + 3].Y && hi.Y > previous[j].Y)
            {
                return true;
            }
        }

        return false;
    }

    // A contiguous run includes the name plate and all lines, and ends before the click icon or UI.
    // Glyphs only interpolate alpha at fixed positions. Bounds from the canonical frame also cover the sample.
    private int DrawPage(ReadOnlySpan<DrawCmd> commands, ref int index, byte opacity, PixelRect? damage, FrameMotion? motion = null, float t = 1f)
    {
        int start = index;
        while (index + 1 < commands.Length && commands[index + 1].PageOpacity == commands[start].PageOpacity)
        {
            index++;
        }

        if (opacity == 0)
        {
            return 0;
        }

        PixelRect area = default;
        if (opacity < 255)
        {
            PixelRect clip = damage ?? new PixelRect(0, 0, Compositor.Width, Compositor.Height);
            int left = clip.X + clip.Width, right = clip.X, top = clip.Y + clip.Height, bottom = clip.Y;
            for (int i = start; i <= index; i++)
            {
                // Story glyphs are axis-aligned, including mirrored and scaled characters.
                ref readonly DrawCmd c = ref commands[i];
                left = Math.Min(left, (int)MathF.Floor(MathF.Min(c.V0.X, c.V3.X) * _scale));
                top = Math.Min(top, (int)MathF.Floor(MathF.Min(c.V0.Y, c.V3.Y) * _scale));
                right = Math.Max(right, (int)MathF.Ceiling(MathF.Max(c.V0.X, c.V3.X) * _scale));
                bottom = Math.Max(bottom, (int)MathF.Ceiling(MathF.Max(c.V0.Y, c.V3.Y) * _scale));
            }

            left = Math.Max(left, clip.X);
            top = Math.Max(top, clip.Y);
            right = Math.Min(right, clip.X + clip.Width);
            bottom = Math.Min(bottom, clip.Y + clip.Height);
            if (right <= left || bottom <= top)
            {
                return 0;
            }

            area = new PixelRect(left, top, right - left, bottom - top);
            Compositor.KeepPageBackground(area);
        }

        int missing = 0;
        for (int i = start; i <= index; i++)
        {
            DrawCmd c = motion is null ? commands[i] : motion.Sample(i, t);
            if (Resolve(c.Texture, out uint texture, out TransitionParams? transition))
            {
                Draw(c, texture, transition, damage);
            }
            else
            {
                missing++;
            }
        }

        if (opacity < 255)
        {
            Compositor.FadePage(area, opacity);
        }

        return missing;
    }

    private bool Resolve(in TextureRef key, out uint texture, out TransitionParams? transition)
    {
        if (key.Kind == TextureKind.Capture)
        {
            texture = Compositor.CaptureSurface(key.A).Texture;
            transition = null;
            return true;
        }

        return Textures.TryGetTexture(key, out texture, out transition) && texture != 0;
    }

    private void Draw(in DrawCmd cmd, uint texture, TransitionParams? transition, PixelRect? damage = null)
    {
        _quad[0] = Physical(cmd.V0);
        _quad[1] = Physical(cmd.V1);
        _quad[2] = Physical(cmd.V2);
        _quad[3] = Physical(cmd.V3);
        PixelRect? clip = PhysicalClip(cmd.Clip);
        QuadFx fx = cmd.Fx;
        if (_scale != 1)
        {
            // Keep normalized UVs, rule thresholds and haze amplitudes intact. Blur is specified
            // in source pixels: visit every physical texel while keeping its apparent radius.
            if (fx.Pass == QuadPass.Blur)
            {
                fx = fx with { A0 = fx.A0 / _scale, A1 = fx.A1 / _scale, A2 = fx.A2 * _scale, A3 = fx.A3 * _scale };
            }
        }

        // Picture tiles have authored borders. Keep those and continuous UVs for movies and captures.
        bool atlasCell = _scale > 1 && cmd.Texture.Kind is TextureKind.GlyphPage or TextureKind.UiTile or TextureKind.UiComposed;
        int sampling = 0;
        if (_scale > 1 && cmd.EffectWord == DrawEffect.Normal && cmd.BlendState <= 1
            && fx == default && transition is null && Compositor.Filter != SamplingFilter.Nearest)
        {
            sampling = cmd.Texture.Kind switch
            {
                TextureKind.PictureTile => 1,
                TextureKind.GlyphPage when cmd.Texture.B is >= 1 and <= 60 => 2,
                TextureKind.UiTile or TextureKind.UiComposed or TextureKind.Thumbnail or TextureKind.MovieFrame => 3,
                _ => 0,
            };
        }

        // PlanRedraw only admits unscissored screen quads. Its rectangle is already in physical pixels.
        Compositor.DrawQuad(cmd.Target, texture, _quad, cmd.EffectWord, cmd.BlendState, transition, damage ?? clip, fx, atlasCell, sampling);
    }

    // Scale before bounds, backdrop copies and scissoring. Vertices stay fractional for motion and rotation.
    private PixelRect? PhysicalClip(PixelRect? clip) => _scale > 1 && clip is { } c
        ? new PixelRect(c.X * _scale, c.Y * _scale, c.Width * _scale, c.Height * _scale) : clip;

    private Vertex Physical(Vertex v) => _scale == 1 ? v : v with { X = v.X * _scale, Y = v.Y * _scale };
}
