using System.Numerics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using Frostbar.Platform.Interop;
using Windows.UI.Composition;

namespace Frostbar.Platform.Dwm;

/// <summary>A plate's shadow, in DIPs: blurred this much, this far down, black this dark.</summary>
public sealed record PlateShadow(float Blur, float Drop, float Alpha)
{
    /// <summary>Whether shadow depth transitions animate (synced with the shell's animation and Reduce Motion settings).</summary>
    public static Func<bool> Animate { get; set; } = () => true;
}

/// <summary>
/// The shadow under a glass plate (Liquid Glass, the user's choice "C" of 2026-10-18): a click-through window right under
/// the plate's own, larger by the shadow's reach, so that the panels' windows keep their size and place (menus are put
/// where their plate goes). It shows a nine-grid of one picture: a blurred rounded rectangle, moved down, with the
/// plate's own area cut out (the glass shows what is behind it, and a dark shape under it would darken the glass).
/// The picture is made once per radius and look (WPF draws it, the shared device holds it) and stretched to any size.
/// </summary>
internal sealed class ShadowLayer : IDisposable
{
    readonly CompositionWindow _window;
    readonly SpriteVisual _sprite;
    SurfaceFactory _f;
    (int r, int blur, int drop, int alpha) _key = (-1, 0, 0, 0);
    int _margin;
    bool _shown;

    static readonly Dictionary<(SurfaceFactory, (int, int, int, int)), CompositionSurfaceBrush> Pictures = new();
    static readonly Dictionary<SurfaceFactory, List<CompositionSurfaceBrush>> Retired = new();
    static readonly HashSet<SurfaceFactory> Watched = new();

    public IntPtr Handle => _window.Handle;
    /// <summary>Every shadow this layer draws (the plate's, or its pieces'): what fades with the plate.</summary>
    public Windows.UI.Composition.Visual Visual => _root;

    readonly Windows.UI.Composition.ContainerVisual _root;

    public ShadowLayer()
    {
        _f = SurfaceFactory.Shared(Shell.Monitors.Primary());
        Watch(_f);
        _window = new CompositionWindow(new RECT(0, 0, 1, 1), clickThrough: true);
        _sprite = Composition.Compositor.CreateSpriteVisual();
        _root = Composition.Compositor.CreateContainerVisual();
        _sprite.Opacity = Shown(_plateDepth);
        _root.Children.InsertAtTop(_sprite);
        _window.SetRoot(_root);
        _f.DeviceReplaced += Again;
    }

    static void Watch(SurfaceFactory f)
    {
        if (!Watched.Add(f)) return;
        f.DeviceReplaced += () => Forget(f);
        f.Disposed += () => { Forget(f); Watched.Remove(f); };
    }

    SurfaceFactory ActiveFactory()
    {
        if (!_f.IsDisposed) return _f;
        _f.DeviceReplaced -= Again;
        _f = SurfaceFactory.Shared(Shell.Monitors.Primary());
        Watch(_f);
        _f.DeviceReplaced += Again;
        return _f;
    }

    // ---- how deep each shadow is for what lies behind its glass (Core's ShadowDepth, 2026-11-10) -------------------------

    /// <summary>The deepest a shadow goes: its picture is made that dark, and shown at its depth's part of it.</summary>
    const float Deepest = (float)Frostbar.Core.Shell.ShadowDepth.Deepest;

    float _plateDepth = 1;
    float[] _depths = [];

    static float Shown(float depth) => Math.Clamp(depth, 0, Deepest) / Deepest;
    float DepthAt(int i) => i < _depths.Length ? _depths[i] : 1;

    /// <summary>The plate's shadow goes to this depth (1: as it was), over a moment.</summary>
    public void SetPlateDepth(float depth)
    {
        if (depth == _plateDepth) return;
        _plateDepth = depth;
        Glide(_sprite, Shown(depth));
    }

    /// <summary>The pieces' shadows go to these depths (as the pieces were last listed), over a moment.</summary>
    public void SetPieceDepths(IReadOnlyList<float> depths)
    {
        _depths = [.. depths];
        if (_last is not { } last) return;
        for (int i = 0; i < _pieces.Count && i < last.pieces.Count; i++)
            if (_pieces[i].Visible)
            {
                float to = last.pieces[i].Opacity * Shown(DepthAt(i));
                _pieces[i].Opacity = to;
                Glide(_pieces[i].Sprite, to);
            }
    }

    static void Glide(SpriteVisual s, float to)
    {
        if (!PlateShadow.Animate())
        {
            s.StopAnimation("Opacity");
            s.Opacity = to;
            return;
        }
        var a = Composition.Compositor.CreateScalarKeyFrameAnimation();
        a.InsertKeyFrame(1, to);
        a.Duration = TimeSpan.FromMilliseconds(Frostbar.Core.Shell.MotionTable.ShadowTurn);
        s.StartAnimation("Opacity", a);
    }

    // Quantize larger animated radii to 2 px steps (4 px during grow animations) so morphs do not proliferate shadow bitmaps.
    static int QuantizeRadius(float radius, bool growing = false) => growing
        ? Math.Max(0, radius > 12 ? (int)(Math.Round(radius / 4.0) * 4) : (int)(Math.Round(radius / 2.0) * 2))
        : Math.Max(0, radius > 12 ? (int)(Math.Round(radius / 2.0) * 2) : (int)Math.Round(radius));

    sealed class PieceState(SpriteVisual sprite)
    {
        public readonly SpriteVisual Sprite = sprite;
        public (int r, int blur, int drop, int alpha) Key = (-1, 0, 0, 0);
        public float X, Y, W, H, Opacity = -1;
        public bool HasClip, Visible;
        public float ClipL, ClipT, ClipR, ClipB;
    }

    // The pieces' shadows (macOS 27's Control Center, WindowBackdrop.SetPieces): one sprite each, cached property state.
    readonly List<PieceState> _pieces = new();
    (IReadOnlyList<GlassPiece> pieces, PlateShadow look, double scale, bool growing)? _last;

    /// <summary>
    /// Shadows under pieces of glass instead of the plate (null: the plate's again), at their rectangles in pixels of
    /// the plate's window, each clipped as its piece is (a card scrolled half out of its list). A piece's shadow is
    /// <paramref name="look"/>'s, lighter than a plate's; its picture fits in the window's margin (the plate's shadow
    /// reaches farther).
    /// </summary>
    public void SetPieces(IReadOnlyList<GlassPiece>? pieces, PlateShadow look, double scale, IReadOnlyList<float>? depths = null, bool growing = false)
    {
        _last = pieces == null ? null : (pieces, look, scale, growing);
        if (depths != null) _depths = [.. depths];
        _sprite.IsVisible = pieces == null;
        int n = pieces?.Count ?? 0;
        var c = Composition.Compositor;
        while (_pieces.Count < n)
        {
            var s = c.CreateSpriteVisual();
            s.IsVisible = false;
            _root.Children.InsertAtTop(s);
            _pieces.Add(new PieceState(s));
        }
        int blurPx = (int)Math.Round(look.Blur * scale);
        int dropPx = (int)Math.Round(look.Drop * scale);
        int alphaByte = (int)Math.Round(Math.Min(1, look.Alpha * Deepest) * 255);
        for (int i = 0; i < _pieces.Count; i++)
        {
            var st = _pieces[i];
            var s = st.Sprite;
            if (i >= n || !pieces![i].Shadow)
            {
                if (st.Visible) { s.IsVisible = false; st.Visible = false; }
                continue;
            }
            var p = pieces[i];
            var key = (QuantizeRadius(p.Radius, growing), blurPx, dropPx, alphaByte);
            if (key != st.Key)
            {
                s.Brush = Grid(key);
                st.Key = key;
            }
            int m = blurPx + 2 + dropPx, shift = _margin - m;
            float ox = p.L + shift, oy = p.T + shift, sw = p.W + 2 * m, sh = p.H + 2 * m;
            if (ox != st.X || oy != st.Y)
            {
                s.Offset = new Vector3(ox, oy, 0);
                st.X = ox; st.Y = oy;
            }
            if (sw != st.W || sh != st.H)
            {
                s.Size = new Vector2(sw, sh);
                st.W = sw; st.H = sh;
            }
            if (p.Clip is { } clip)
            {
                float left = p.L - m, top = p.T - m, right = p.L + p.W + m, bottom = p.T + p.H + m;
                float cl = Math.Max(0, clip.L - left), ct = Math.Max(0, clip.T - top), cr = Math.Max(0, right - clip.R), cb = Math.Max(0, bottom - clip.B);
                if (!st.HasClip || cl != st.ClipL || ct != st.ClipT || cr != st.ClipR || cb != st.ClipB)
                {
                    var inset = s.Clip as InsetClip ?? c.CreateInsetClip();
                    inset.LeftInset = cl;
                    inset.TopInset = ct;
                    inset.RightInset = cr;
                    inset.BottomInset = cb;
                    s.Clip = inset;
                    st.HasClip = true;
                    st.ClipL = cl; st.ClipT = ct; st.ClipR = cr; st.ClipB = cb;
                }
            }
            else if (st.HasClip)
            {
                s.Clip = null;
                st.HasClip = false;
            }
            float opacity = p.Opacity * Shown(DepthAt(i));
            if (opacity != st.Opacity)
            {
                s.StopAnimation("Opacity"); // a depth on its way: the piece is placed where it goes
                s.Opacity = opacity;
                st.Opacity = opacity;
            }
            if (!st.Visible) { s.IsVisible = true; st.Visible = true; }
        }
    }

    /// <summary>The device was lost: every picture goes (the next placing makes them again on the new one).</summary>
    static void Forget(SurfaceFactory f)
    {
        foreach (var k in Pictures.Keys.Where(k => k.Item1 == f).ToList())
            if (Pictures.Remove(k, out var b)) SurfaceFactory.Release(b);
        if (Retired.Remove(f, out var old))
            foreach (var b in old) SurfaceFactory.Release(b);
    }

    /// <summary>The device was replaced (the pictures were forgotten first): this shadow's picture made again on the new one.</summary>
    void Again()
    {
        if (_key.r >= 0) _sprite.Brush = Grid(_key);
        foreach (var st in _pieces) st.Key = (-1, 0, 0, 0);
        if (_last is { } last) SetPieces(last.pieces, last.look, last.scale, growing: last.growing);
    }

    /// <summary>
    /// Places the shadow for a plate (<paramref name="plate"/>: pixels in the plate's window <paramref name="window"/>),
    /// its window right under <paramref name="above"/> (the plate's window).
    /// </summary>
    public void Place(RECT window, (float l, float t, float w, float h) plate, float radius, PlateShadow look, double scale, IntPtr above)
    {
        Look(radius, look, scale, plate);
        int m = _margin;
        _window.MoveBelow(new RECT(window.Left - m, window.Top - m, window.Right + m, window.Bottom + m), above);
        Move(plate);
        if (_last is { } last) SetPieces(last.pieces, last.look, last.scale, growing: last.growing); // they sit in the window's margin
    }

    /// <summary>The plate moved inside its window (the Dock magnifying): only the picture moves (made again if its radius changed).</summary>
    public void SetPlate((float l, float t, float w, float h) plate, float radius, PlateShadow look, double scale)
    {
        int margin = _margin;
        Look(radius, look, scale, plate);
        if (_margin != margin) return; // the window has to grow: the next placing does it
        Move(plate);
    }

    void Look(float radius, PlateShadow look, double scale, (float l, float t, float w, float h) plate)
    {
        var key = (QuantizeRadius(radius), (int)Math.Round(look.Blur * scale), (int)Math.Round(look.Drop * scale), (int)Math.Round(Math.Min(1, look.Alpha * Deepest) * 255));
        _margin = key.Item2 + 2 + key.Item3;
        // No picture for an empty plate (the Dock before its first layout): one made for radius 0 cost 14–23 ms of the
        // UI thread at start for nothing (2026-10-18).
        if (key == _key || !(plate.w >= 1 && plate.h >= 1)) return;
        _key = key;
        _sprite.Brush = Grid(key);
    }

    void Move((float l, float t, float w, float h) plate)
    {
        int m = _margin;
        _sprite.Offset = new Vector3(plate.l, plate.t, 0);
        _sprite.Size = plate.w >= 1 && plate.h >= 1 ? new Vector2(plate.w + 2 * m, plate.h + 2 * m) : Vector2.Zero;
    }

    public void Show() { if (!_shown) { _shown = true; _window.Show(); } }
    public void Hide() { if (_shown) { _shown = false; _window.Hide(); } }

    CompositionNineGridBrush Grid((int r, int blur, int drop, int alpha) key)
    {
        var f = ActiveFactory();
        if (!Pictures.TryGetValue((f, key), out var picture))
        {
            if (Pictures.Count >= 64)
            {
                // Retire cached entries instead of releasing immediately (a live visual may still reference them),
                // so Forget(f) can release all of them on device loss or monitor disconnect.
                foreach (var (pk, pb) in Pictures)
                {
                    if (!Retired.TryGetValue(pk.Item1, out var list)) Retired[pk.Item1] = list = [];
                    list.Add(pb);
                }
                Pictures.Clear();
            }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            picture = f.Brush(Picture(key.r, key.blur, key.drop, key.alpha / 255.0));
            Pictures[(f, key)] = picture;
            Frostbar.Platform.Infrastructure.Log.Debug($"shadow: picture for radius {key.r}, blur {key.blur} px made in {sw.ElapsedMilliseconds} ms on the UI thread");
        }
        int a = key.blur + 2 + key.drop, r = key.r;
        var grid = Composition.Compositor.CreateNineGridBrush();
        grid.Source = picture;
        // The corners (and the shadow's corners, lower by the drop) stay as drawn; two pixels in the middle stretch.
        grid.SetInsets(a + r, a + key.drop + r, a + r, a + r);
        grid.IsCenterHollow = true;
        return grid;
    }

    /// <summary>
    /// The picture: the plate's place (a rounded rectangle at (A, A), 2r + 2 wide and 2r + drop + 2 high, so that the
    /// middle two pixels are straight in both it and the shadow below it) cut out of its two-layer blurred shadow
    /// (a broad ambient shadow combined with a tighter contact shadow for grounded elevation).
    /// </summary>
    static BitmapSource Picture(int r, int blur, int drop, double alpha)
    {
        int a = blur + 2 + drop;
        int w = 2 * r + 2, h = 2 * r + drop + 2;
        int width = 2 * a + w, height = 2 * a + h;
        var ambient = new DrawingVisual { Effect = blur > 0 ? new BlurEffect { Radius = blur, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance } : null };
        using (var dc = ambient.RenderOpen())
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb((byte)Math.Round(Math.Clamp(alpha * 0.72, 0, 1) * 255), 0, 0, 0)), null, new Rect(a, a + drop, w, h), r, r);
        int contactBlur = blur > 0 ? Math.Max(4, blur / 4) : 0;
        int contactDrop = drop > 0 ? Math.Max(1, drop / 3) : 0;
        var contact = new DrawingVisual { Effect = contactBlur > 0 ? new BlurEffect { Radius = contactBlur, KernelType = KernelType.Gaussian, RenderingBias = RenderingBias.Performance } : null };
        using (var dc = contact.RenderOpen())
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb((byte)Math.Round(Math.Clamp(alpha * 0.42, 0, 1) * 255), 0, 0, 0)), null, new Rect(a, a + contactDrop, w, h), r, r);
        var root = new System.Windows.Media.ContainerVisual
        {
            Clip = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(new Rect(0, 0, width, height)), new RectangleGeometry(new Rect(a, a, w, h), r, r)),
        };
        root.Children.Add(ambient);
        root.Children.Add(contact);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root);
        bitmap.Freeze();
        return bitmap;
    }

    public void Dispose()
    {
        _f.DeviceReplaced -= Again;
        _window.Dispose();
    }
}
