namespace Frostbar.Core.Shell;

/// <summary>How Liquid Glass's lens bends what is behind a plate (ADR-016): not at all, clear (the Dock), or frosted (menus and panels).</summary>
public enum LensStyle { None, Clear, Frosted }

/// <summary>
/// What the lens does to what is behind a plate, in pixels: Liquid Glass as Apple's own pictures show it (the HIG's
/// Materials and macOS Tahoe's Control Center, enlarged; the user's "B4", 2026-10-18; <c>Lab mock liquid</c>). Within
/// <see cref="Bezel"/> of the rim the plate is a dome: what is behind shows <see cref="Magnify"/> times larger in its
/// middle and squeezed towards the rim (sharper by <see cref="Squeeze"/>), and in the rim's last pixels it reads up to
/// <see cref="Strength"/> beyond the rim; the colours split there by <see cref="Dispersion"/>. It frosts by
/// <see cref="Frost"/> (a round spread of <see cref="SigmaPerFrost"/> of it; <see cref="Lod"/> is the pyramid's level
/// the light around the rim is read on, less one), longer along the rim near it (<see cref="Smear"/>), keeps
/// <see cref="Contrast"/> of what is behind and saturates it by <see cref="Saturation"/>, and gathers light: brighter by
/// <see cref="Gain"/>, its colour kept (not lifted towards white). Dark glass keeps what passes <see cref="Knee"/> to
/// <see cref="Slope"/> of it (white text stays readable over a white window); light glass raises what is under the knee.
/// The band inside the rim (<see cref="FresnelWidth"/>) is lit by what is around it, read <see cref="EnvOffset"/> outside
/// the rim, by <see cref="Fresnel"/>. Before (S31, until 2026-10-18) it only read farther out within a 12–18 DIP rim, cut
/// to a sixth of a small piece's side and frosted over: the user's "全然Liquid Glassの再現ができてない".
/// </summary>
public readonly record struct LensLook(float Bezel, float Strength, float Dispersion, float Frost, float Lod, float Saturation)
{
    public float Magnify { get; init; }
    public float Squeeze { get; init; }
    public float Gain { get; init; }
    public float Knee { get; init; }
    public float Slope { get; init; }
    public bool Dark { get; init; }
    public float Fresnel { get; init; }
    public float FresnelWidth { get; init; }
    public float Smear { get; init; }
    public float Contrast { get; init; }
    public float EnvOffset { get; init; }

    /// <summary>
    /// Light glass: what passes <see cref="Top"/> kept to <see cref="TopSlope"/> of it (white comes out about 0.93). Over
    /// a white window light glass was white itself, its rim lit white too: the Control Center's pieces and the cards
    /// vanished into it (2026-10-19, the user's "ライトの見え方もしっかり検証して"). 1 and 1 on dark glass.
    /// </summary>
    public float Top { get; init; }
    public float TopSlope { get; init; }

    /// <summary>
    /// Optical bevel &amp; diagonal specular rim (Amir Mushich high-order bevel fold + VaneAILab convex dome and
    /// dual-direction Fresnel, redesigned 2026-12-13): no opaque dark border line (<see cref="Contact"/> = 0 by default)
    /// and no uniform chalky white ring. A feathered specular highlight concentrates on opposite diagonal corners
    /// (top-left key light and bottom-right bounce) and fades smoothly along flat edges.
    /// </summary>
    public float Specular { get; init; }
    public float Contact { get; init; }
    public float LinePx { get; init; }

    /// <summary>Fraction of centre <see cref="Frost"/> retained at the outermost bevel edge (0–1): keeps bevel fold refraction crisp.</summary>
    public float EdgeFrost { get; init; }

    /// <summary>Presence weight (0–1) for the glass body's subtle crystalline veil, thickness absorption, dome sheen, and bright-bg whisper.</summary>
    public float BodyPresence { get; init; }

    /// <summary>Legacy multiplier when <see cref="Contact"/> is explicitly overridden above 0.</summary>
    public const float ContactKeeps = 0.58f;

    /// <summary>Base key-light normal direction at rest (top-left, screen Y down).</summary>
    public const float KeyLightX = -0.622f, KeyLightY = -0.783f;

    /// <summary>Key-light direction rotated by <see cref="LightTurn"/>.</summary>
    public (float x, float y) KeyLightDir()
    {
        if (LightTurn == 0) return (KeyLightX, KeyLightY);
        float s = MathF.Sin(LightTurn), c = MathF.Cos(LightTurn);
        return (KeyLightX * c - KeyLightY * s, KeyLightX * s + KeyLightY * c);
    }

    /// <summary>
    /// Diagonal two-pole rim weighting for a rim normal (<paramref name="nx"/>, <paramref name="ny"/>) and optional
    /// standalone corner weight <paramref name="cornerBias"/> (0.28–1): sharp razor peaks on top-left and bottom-right
    /// corners while fading smoothly to a whisper-thin 0.09 hairline along flat sides.
    /// </summary>
    public float RimWeight(float nx, float ny, float cornerBias = 1f)
    {
        var (lx, ly) = KeyLightDir();
        float ndA = Math.Clamp(nx * lx + ny * ly, 0f, 1f);
        float ndB = Math.Clamp(-(nx * lx + ny * ly), 0f, 1f);
        float ang = MathF.Pow(ndA, 3.0f) + 0.70f * MathF.Pow(ndB, 3.4f);
        return 0.09f + 0.91f * ang * cornerBias;
    }

    /// <summary>
    /// Feathered specular lift and (optional legacy) contact weight at <paramref name="depth"/> pixels from the edge.
    /// Accepts scalar <paramref name="ny"/> (projected onto vertical normal (0, ny)) for compatibility.
    /// </summary>
    public (float lift, float contact) Rim(float depth, float ny) =>
        Rim(depth, MathF.Sqrt(Math.Max(0, 1 - ny * ny)) * (ny < 0 ? -1f : 1f), ny);

    /// <summary>Feathered specular lift and contact weight for full normal (<paramref name="nx"/>, <paramref name="ny"/>).</summary>
    public (float lift, float contact) Rim(float depth, float nx, float ny, float cornerBias = 1f)
    {
        if (Specular <= 0 && Contact <= 0) return (0, 0);
        return (Specular * RimWeight(nx, ny, cornerBias) * LineAt(depth), Contact * DarkAt(depth));
    }

    /// <summary>
    /// Four points across a pixel (a rotated grid, in pixels from its middle) the rim's lines are taken at
    /// (<see cref="Rim(ReadOnlySpan{float}, float)"/>). Prevents single-pixel stepping on rounded corners.
    /// </summary>
    public static readonly (float x, float y)[] RimSamples = [(0.125f, 0.375f), (-0.375f, 0.125f), (-0.125f, -0.375f), (0.375f, -0.125f)];

    /// <summary>4-sample pixel-antialiased rim mask (0–1) for <paramref name="depths"/>.</summary>
    public (float rimMask, float edgeMask) RimMasks(ReadOnlySpan<float> depths)
    {
        float line = 0, dark = 0, lineStraight = 0, darkStraight = 0;
        float w = Math.Max(LinePx, 0.50f), c0 = 1.18f + 0.28f * w;
        foreach (float d in depths) { line += LineAt(d); dark += DarkAt(d); }
        foreach (var s in RimSamples) { lineStraight += LineAt(c0 + s.y); darkStraight += DarkAt(0.5f + s.y); }
        return (Math.Min(1f, line / Math.Max(lineStraight, 1e-4f)), Math.Min(1f, dark / Math.Max(darkStraight, 1e-4f)));
    }

    /// <summary><see cref="Rim(float, float)"/> averaged across <see cref="RimSamples"/>.</summary>
    public (float lift, float contact) Rim(ReadOnlySpan<float> depths, float ny) =>
        Rim(depths, MathF.Sqrt(Math.Max(0, 1 - ny * ny)) * (ny < 0 ? -1f : 1f), ny);

    /// <summary>Full-normal 4-sample specular lift and optional contact weight.</summary>
    public (float lift, float contact) Rim(ReadOnlySpan<float> depths, float nx, float ny, float cornerBias = 1f)
    {
        if (Specular <= 0 && Contact <= 0) return (0, 0);
        var (rimMask, edgeMask) = RimMasks(depths);
        return (Specular * RimWeight(nx, ny, cornerBias) * rimMask, Contact * edgeMask);
    }

    /// <summary>Razor-crisp ~1px crystalline specular ribbon centred ~1.4px inside the outer AA edge to prevent arc stair-stepping.</summary>
    float LineAt(float depth)
    {
        float w = Math.Max(LinePx, 0.50f), c0 = 1.18f + 0.28f * w;
        float q = (depth - c0) / (0.58f * w);
        return depth < c0 ? MathF.Exp(-q * q) : MathF.Exp(-(depth - c0) / (0.82f * w));
    }

    /// <summary>Outer 1-pixel edge mask (used for bright-background cool whisper and optional legacy contact).</summary>
    static float DarkAt(float depth) => Math.Clamp((1.25f - depth) / 0.75f, 0, 1);

    /// <summary>
    /// Applies the feathered diagonal specular edge (adaptive to backdrop luminance so dark glass never gets a
    /// chalky white border) and bright-background cool glass whisper (no hard black outline). Matches LensGpu's ps.
    /// </summary>
    public (float r, float g, float b) AtRim((float r, float g, float b) col, (float r, float g, float b) outside, float depth, float ny) =>
        AtRim(col, outside, depth, MathF.Sqrt(Math.Max(0, 1 - ny * ny)) * (ny < 0 ? -1f : 1f), ny, 1f);

    public (float r, float g, float b) AtRim((float r, float g, float b) col, (float r, float g, float b) outside, float depth, float nx, float ny, float cornerBias = 1f) =>
        WithRim(col, outside, LineAt(depth), DarkAt(depth), nx, ny, cornerBias);

    public (float r, float g, float b) AtRim((float r, float g, float b) col, (float r, float g, float b) outside, ReadOnlySpan<float> depths, float ny) =>
        AtRim(col, outside, depths, MathF.Sqrt(Math.Max(0, 1 - ny * ny)) * (ny < 0 ? -1f : 1f), ny, 1f);

    public (float r, float g, float b) AtRim((float r, float g, float b) col, (float r, float g, float b) outside, ReadOnlySpan<float> depths, float nx, float ny, float cornerBias = 1f)
    {
        var (rimMask, edgeMask) = RimMasks(depths);
        return WithRim(col, outside, rimMask, edgeMask, nx, ny, cornerBias);
    }

    (float r, float g, float b) WithRim((float r, float g, float b) col, (float r, float g, float b) outside, float rimMask, float edgeMask, float nx, float ny, float cornerBias)
    {
        static float SmoothStep(float e0, float e1, float x) { float t = Math.Clamp((x - e0) / (e1 - e0), 0, 1); return t * t * (3 - 2 * t); }
        float r = col.r, g = col.g, b = col.b;
        float colLuma = 0.2126f * r + 0.7152f * g + 0.0722f * b;
        float envLuma = 0.2126f * outside.r + 0.7152f * outside.g + 0.0722f * outside.b;
        float envMax = Math.Max(outside.r, Math.Max(outside.g, outside.b));
        if (!Dark && BodyPresence > 0)
        {
            var (lx, ly) = KeyLightDir();
            float ndA = Math.Clamp(nx * lx + ny * ly, 0f, 1f);
            float ndB = Math.Clamp(-(nx * lx + ny * ly), 0f, 1f);
            float brightBg = SmoothStep(0.65f, 0.94f, envLuma);
            float shadowSide = 1f - Math.Clamp(ndA * 1.15f + ndB * 0.65f, 0f, 1f);
            float whisper = brightBg * (0.04f + 0.16f * shadowSide) * rimMask * BodyPresence;
            r += (r * 0.82f - r) * whisper;
            g += (g * 0.88f - g) * whisper;
            b += (b * 0.96f - b) * whisper;
        }
        if (Specular > 0)
        {
            float lit = RimWeight(nx, ny, cornerBias);
            float localBright = Math.Max(colLuma, envLuma);
            float adapt = Dark ? 0.74f + 0.26f * SmoothStep(0.04f, 0.45f, localBright) : 1f;
            float specAmt = Math.Clamp(Specular * lit * adapt * rimMask, 0f, 1f);
            float er = envMax > 0.04f ? outside.r / envMax : 0.94f;
            float eg = envMax > 0.04f ? outside.g / envMax : 0.97f;
            float eb = envMax > 0.04f ? outside.b / envMax : 1.00f;
            float sr = 1f + (er - 1f) * 0.10f, sg = 1f + (eg - 1f) * 0.10f, sb = 1f + (eb - 1f) * 0.10f;
            r += (sr - r) * specAmt;
            g += (sg - g) * specAmt;
            b += (sb - b) * specAmt;
        }
        if (Contact > 0)
        {
            float c = Contact * edgeMask;
            r += (Math.Min(r, outside.r) * ContactKeeps - r) * c;
            g += (Math.Min(g, outside.g) * ContactKeeps - g) * c;
            b += (Math.Min(b, outside.b) * ContactKeeps - b) * c;
        }
        return (r, g, b);
    }

    /// <summary>
    /// How much the gathered light is rolled off above 0.8 (1: as it gathers, 0: not at all). Only a glass part of the
    /// way in (<see cref="At"/>) has less: the roll-off alone would change what is behind a plate that is not there yet.
    /// </summary>
    public float Roll { get; init; }

    /// <summary>
    /// The frost's spread, a Gaussian's sigma in pixels, for a pixel of <see cref="Frost"/> (2026-11-10). The frost is
    /// read from a smooth pyramid of what is behind (each level the one above through a [1 3 3 1] tent, 16 bits a
    /// channel) through a cubic B-spline, between the two levels whose spreads are either side of the sigma: a point of
    /// light behind the glass spreads round and keeps its shape as it moves. Before, 13 points on a box mip: a blocky
    /// star 1.3–3.6 times as bright one way as another at its radius, whose shape changed by 39–71% as the point moved
    /// a pixel at a time (<c>Lab mock frost</c>, computed as the shader does; the new one 1.2–1.3 and 11–14%; that the
    /// GPU draws what is computed: <c>Lab mock gpu</c>, within one 8-bit level). 0.6 keeps the spread the 13 points
    /// had (their root mean square radius: 2.8, 6.3 and 10.4 px for a frost of 5, 11.3 and 17.5).
    /// </summary>
    public const float SigmaPerFrost = 0.6f;

    /// <summary>
    /// Noise of half an 8-bit level either way over the drawn glass (1: all of it): the frost's slow gradients do not
    /// step on dark glass. With the plate's presence (<see cref="At"/>): none on a plate that is not there yet.
    /// </summary>
    public float Dither { get; init; }

    /// <summary>
    /// The rim's own bend (2026-11-10; 0: none, as until then): within <see cref="RimWidth"/> pixels of the edge what is
    /// behind is read up to <see cref="RimBend"/> pixels farther in, most at the edge and falling off inwards by the
    /// square: a thick glass's edge, what is behind squeezed into it (turned over where the bend is more than the
    /// width). Apple's glass has it (macOS 26's own layers, read by others: a refraction of 40 within 12.5 pt of the
    /// edge; a renderer fitted to captures: 60 within 20 pt, "mirrored" past 1:1); the dome alone bends by 2 px.
    /// 24 DIPs within 12 (the user's "B 中", chosen on photos of none, 12, 24 and 40), on a plate large enough: no more
    /// than 0.4 of its shorter side within 0.2 of it (<see cref="Fit"/>: the bend stays this side of the plate's
    /// middle). Its colours do not split (the shader keeps <see cref="Dispersion"/> to the dome's bend).
    /// </summary>
    public float RimBend { get; init; }
    public float RimWidth { get; init; }

    /// <summary><see cref="RimBend"/> and <see cref="RimWidth"/> on a large plate, DIPs (Amir Mushich 0.727 bend/width fold ratio).</summary>
    public const float RimBendMost = 16, RimWidthMost = 22;
    /// <summary>High-order falloff exponent matching Amir Mushich's crisp optical bevel fold without double-folding small text.</summary>
    public const float BevelExponent = 3.8f;

    /// <summary>
    /// Where the light falls from, radians (0: at rest, top-left diagonal key light): the diagonal specular edge and
    /// caustic rim band rotate by this as a plate materializes.
    /// </summary>
    public float LightTurn { get; init; }

    /// <summary>How far round the rim the light is when a plate begins to come (radians: 100°).</summary>
    public const float MaterializeTurn = 1.75f;

    /// <summary>The y of a rim's normal as the light sees it: the normal turned by <see cref="LightTurn"/>.</summary>
    public float TurnedY(float nx, float ny) => LightTurn == 0 ? ny : nx * MathF.Sin(LightTurn) + ny * MathF.Cos(LightTurn);

    /// <summary>How far in the rim reads <paramref name="depth"/> pixels from the edge. As the shader does.</summary>
    public float RimBendAt(float depth)
    {
        if (RimBend <= 0 || RimWidth <= 0) return 0;
        float k = Math.Clamp(1 - depth / RimWidth, 0, 1);
        return RimBend * MathF.Pow(k, Math.Max(Squeeze, 1f));
    }

    /// <summary>The coarsest level of the smooth pyramid a frost of <paramref name="frost"/> pixels reads (0: the picture itself). As the shader chooses.</summary>
    public static int FrostLevel(float frost)
    {
        double want = SigmaPerFrost * frost * (double)SigmaPerFrost * frost;
        if (want <= 1e-6) return 0;
        if (want <= 1 / 3.0) return 0;
        return (int)Math.Clamp(Math.Floor(0.5 * Math.Log2((want + 0.25) / (7 / 12.0))), 0, 4) + 1;
    }

    /// <summary>Pixels per DIP (a plate is fitted by its size in DIPs).</summary>
    public float Scale { get; init; }

    // What Fit chooses between: the bezel's most (DIPs), the frost (DIPs) and the magnification of a small plate (70 DIPs
    // and under: the Control Center's pieces, the Dock) and of a large one (180 and over: a menu, a panel).
    float BezelMost { get; init; }
    float FrostSmall { get; init; }
    float FrostLarge { get; init; }
    float MagnifySmall { get; init; }
    float MagnifyLarge { get; init; }

    // And the light it gathers: a small plate brighter and more vivid; a large one calmer (less gain and saturation, the
    // bright held down more, a shorter smear along its rim). A view the Control Center's width with the small plates'
    // look showed what was behind it as a vivid smear of colour under its rows (the user's "bluetoothとかの個々の画面
    // すごい滲み方する", 2026-10-18); Apple's large glass scatters softly and stays calm.
    (float small, float large) GainBy { get; init; }
    (float small, float large) SaturationBy { get; init; }
    (float small, float large) KneeBy { get; init; }
    (float small, float large) SlopeBy { get; init; }
    (float small, float large) SmearBy { get; init; }
    (float small, float large) EdgeFrostBy { get; init; }

    /// <summary>The look of a style at a scale (1.25 at 125%) in dark or light glass; the values below are in DIPs.</summary>
    public static LensLook For(LensStyle style, double scale, bool dark = true) => style switch
    {
        // Clear glass (Dock / crystal cards): near-zero frost, minimal tone compression so colours stay crystal clear.
        LensStyle.Clear => Gathering(scale, dark, clear: true, frostSmall: 0.35f, frostLarge: 0.35f, magnifySmall: 1.05f, magnifyLarge: 1.03f, dispersion: 0.052f, edgeFrost: (0.0f, 0.0f)),
        // Frosted glass (Control Center pieces & menus): calm legible core clarifying sharply in the outer 3–5px optical crystal bevel.
        LensStyle.Frosted => Gathering(scale, dark, clear: false, frostSmall: 5.0f, frostLarge: 9.5f, magnifySmall: 1.06f, magnifyLarge: 1.02f, dispersion: 0.044f, edgeFrost: (0.0f, 0.0f)),
        _ => default,
    };

    static LensLook Gathering(double scale, bool dark, bool clear, float frostSmall, float frostLarge, float magnifySmall, float magnifyLarge, float dispersion, (float small, float large) edgeFrost)
    {
        float bezel = Px(30, scale), frost = Px(frostSmall, scale);
        var gain = clear ? (1.03f, 1.01f) : (dark ? (1.08f, 1.01f) : (1.04f, 1.00f));
        var sat = clear ? (1.16f, 1.10f) : (1.24f, 1.10f);
        var knee = clear
            ? (dark ? (0.64f, 0.56f) : (0.26f, 0.30f))
            : (dark ? (0.36f, 0.26f) : (0.74f, 0.85f));
        var slope = clear
            ? (0.58f, 0.50f)
            : (0.28f, 0.22f);
        return new LensLook(bezel, 0f, dispersion, frost, LodFor(frost), sat.Item1)
        {
            Magnify = magnifySmall, Squeeze = BevelExponent, Gain = gain.Item1, Roll = 1, Dither = 1,
            RimBend = Px(RimBendMost, scale), RimWidth = Px(RimWidthMost, scale),
            EdgeFrost = edgeFrost.small, BodyPresence = 1f,
            Knee = knee.Item1, Slope = slope.Item1, Dark = dark,
            Top = dark ? 1 : (clear ? 0.885f : 0.875f), TopSlope = dark ? 1 : 0.28f,
            Specular = 0.84f, Contact = 0f, LinePx = Px(0.74, scale),
            Fresnel = dark ? 0.26f : 0.30f, FresnelWidth = Px(2.8, scale), Smear = 0f, Contrast = clear ? 0.99f : 0.97f, EnvOffset = Px(2.0, scale),
            Scale = (float)scale, BezelMost = 30, FrostSmall = frostSmall, FrostLarge = frostLarge, MagnifySmall = magnifySmall, MagnifyLarge = magnifyLarge,
            GainBy = gain, SaturationBy = sat, KneeBy = knee, SlopeBy = slope, SmearBy = (0, 0), EdgeFrostBy = edgeFrost,
        };
    }

    static float Between((float small, float large) v, float k) => v.small + (v.large - v.small) * k;

    static float Px(double dip, double scale) => (float)(dip * scale);

    /// <summary>The mip level to read outer environment light on.</summary>
    static float LodFor(float frostPx) => frostPx <= 0 ? 0 : Math.Clamp(MathF.Round(MathF.Log2(Math.Max(frostPx, 3f) / 3f)), 0, 3);

    /// <summary>
    /// Fits the optical look to a plate whose shorter side is <paramref name="side"/> pixels: caps bevel width inside
    /// half the plate and preserves the 0.727 bend/width ratio so fold refraction stays clean without double-folding text.
    /// </summary>
    public LensLook Fit(double side)
    {
        if (Bezel <= 0 || !(side > 0) || Scale <= 0) return this;
        float k = (float)Math.Clamp((side / Scale - 70) / 110, 0, 1);
        float bezel = (float)Math.Min(BezelMost * Scale, side / 2);
        float frost = (FrostSmall + (FrostLarge - FrostSmall) * k) * Scale;
        float halfSide = (float)(side * 0.5);
        float rimWidth = RimBend <= 0 ? 0 : Math.Min(Px(RimWidthMost, Scale), halfSide * 0.76f);
        float rimBend = RimBend <= 0 ? 0 : Math.Min(Px(RimBendMost, Scale), rimWidth * (RimBendMost / RimWidthMost));
        return this with
        {
            Bezel = bezel, Strength = 0f, Frost = frost, Lod = LodFor(frost),
            Magnify = MagnifySmall + (MagnifyLarge - MagnifySmall) * k,
            Gain = Between(GainBy, k), Saturation = Between(SaturationBy, k), Knee = Between(KneeBy, k), Slope = Between(SlopeBy, k),
            Smear = Between(SmearBy, k) * Scale,
            EdgeFrost = Between(EdgeFrostBy, k),
            RimBend = rimBend,
            RimWidth = rimWidth,
        };
    }

    /// <summary>
    /// The look part of the way in, <paramref name="presence"/> 0–1: at 0 every term is identity so the backdrop passes
    /// through untouched; at 1 it is this full Liquid Glass look.
    /// </summary>
    public LensLook At(double presence)
    {
        float p = (float)Math.Clamp(presence, 0, 1);
        if (p >= 1) return this;
        float Toward1(float v) => 1 + (v - 1) * p;
        return this with
        {
            Strength = Strength * p, Dispersion = Dispersion * p, Frost = Frost * p, Lod = Lod * p, Smear = Smear * p, RimBend = RimBend * p,
            Saturation = Toward1(Saturation), Contrast = Toward1(Contrast), Gain = Toward1(Gain), Magnify = Toward1(Magnify),
            Slope = Toward1(Slope), TopSlope = Toward1(TopSlope), Roll = Roll * p, Dither = Dither * p, BodyPresence = BodyPresence * p,
            Fresnel = Fresnel * p, Specular = Specular * p, Contact = Contact * p,
            LightTurn = LightTurn + MaterializeTurn * (1 - p),
        };
    }

    /// <summary>
    /// What the glass makes of a colour behind it (after the frost), as the shader does (LensGpu's ps, which must agree):
    /// saturation, contrast, the gain rolled off above 0.8 (by <see cref="Roll"/>), then dark glass's knee, or light
    /// glass's floor and top.
    /// </summary>
    public (float r, float g, float b) Tone(float r, float g, float b)
    {
        static float L(float r, float g, float b) => 0.2126f * r + 0.7152f * g + 0.0722f * b;
        static float Rolled(float v) => v <= 0.8f ? v : 0.8f + 0.2f * (1 - MathF.Exp(-(v - 0.8f) / 0.2f));
        float l = L(r, g, b), s = Saturation > 0 ? Saturation : 1, c = Contrast > 0 ? Contrast : 1, gain = Gain > 0 ? Gain : 1, roll = Roll;
        float RollOff(float v) => v + (Rolled(v) - v) * roll;
        (r, g, b) = (Math.Max(0, l + (r - l) * s), Math.Max(0, l + (g - l) * s), Math.Max(0, l + (b - l) * s));
        (r, g, b) = (0.5f + (r - 0.5f) * c, 0.5f + (g - 0.5f) * c, 0.5f + (b - 0.5f) * c);
        (r, g, b) = (RollOff(Math.Max(0, r) * gain), RollOff(Math.Max(0, g) * gain), RollOff(Math.Max(0, b) * gain));
        float lc = Math.Max(L(r, g, b), 1e-3f);
        if (Dark)
        {
            if (lc > Knee) { float k = (Knee + (lc - Knee) * Slope) / lc; (r, g, b) = (r * k, g * k, b * k); }
        }
        else
        {
            if (lc < Knee) { float add = Knee - (Knee - lc) * Slope - lc; (r, g, b) = (r + add, g + add, b + add); }
            float lt = Math.Max(L(r, g, b), 1e-3f), top = Top > 0 ? Top : 1, ts = TopSlope > 0 ? TopSlope : 1;
            if (lt > top) { float k = (top + (lt - top) * ts) / lt; (r, g, b) = (r * k, g * k, b * k); }
        }
        return (Math.Clamp(r, 0, 1), Math.Clamp(g, 0, 1), Math.Clamp(b, 0, 1));
    }

    /// <summary>
    /// How far beyond its plate the lens reads (pixels), whichever reaches farther: the rim's pull and its split, the
    /// frost about it (two sigmas: what lies farther weighs under a twentieth; a texel of the coarsest level it reads)
    /// and a quarter of the smear (it runs along the rim, and leaves it only round a corner); or the light read around
    /// the rim and a texel of its level. No more than is read: a plate is drawn again for every change within its
    /// reach, and the capture kept fast for 3 s after each. With the smear whole and a texel and a half (the first
    /// version of this frost, 2026-11-10) the Dock reached 28 px where it had reached 25, and on a screen with a
    /// desktop pet's window moving just above the Dock the lens was drawn 137 times a minute for 13, the idle shell
    /// taking 1.5% of a core for 0.36% (idle-cpu lens, the version before beside it; 13 and 0.40% with this reach).
    /// </summary>
    public int Reach => Strength <= 0 && Frost <= 0 && RimBend <= 0 ? 0
        : (int)Math.Ceiling(Math.Max(Strength * (1 + Dispersion) + 2 * SigmaPerFrost * Frost + (1 << FrostLevel(Frost)) + Smear / 4,
            EnvOffset + (1 << ((int)Lod + 1))) + 2);
}

/// <summary>
/// Which plates a captured frame's changes reach (ADR-016). The shell's glass is left out of the capture, so a change
/// wholly inside a plate was the shell itself drawing there (the plate's own lens among them: drawing it again on that
/// would never stop, S31) or something small wholly hidden under the plate (missed until a change reaches out from
/// under it). Not the shell's whole windows: the Dock's is far larger than its plate, and every change behind the
/// plate would have been inside it. Any other change reaches each plate whose surroundings (the plate and the lens's
/// reach) it touches; the shell drawing beside a plate (an icon bouncing above the Dock) reaches it too, a drawing
/// each time, and its echo is inside the plate.
/// </summary>
/// <summary>
/// Tracks which monitor screen rectangles have already been copied into <see cref="LensGpu"/>'s screen texture and
/// pyramid for a captured frame (<see cref="_frameId"/>), merging nearby reads into a small batch so multi-piece
/// panels (Control Center, Notification Center) copy once per frame instead of once per piece.
/// </summary>
public sealed class LensCopyTracker
{
    const int MergeGap = 24, MaxBatched = 8;

    long _frameId = -1;
    bool _whole;
    readonly List<ScreenRect> _copied = new();

    public void Reset()
    {
        _frameId = -1;
        _whole = false;
        _copied.Clear();
    }

    public void MarkWhole(long frameId)
    {
        _frameId = frameId;
        _whole = true;
        _copied.Clear();
    }

    public IReadOnlyList<ScreenRect> Uncovered(long frameId, IReadOnlyList<ScreenRect> reads)
    {
        if (frameId != _frameId)
        {
            _frameId = frameId;
            _whole = false;
            _copied.Clear();
        }
        if (_whole || reads.Count == 0) return [];

        var missing = new List<ScreenRect>();
        foreach (var r in reads)
        {
            if (LensDamage.Empty(r)) continue;
            bool covered = false;
            foreach (var c in _copied)
                if (LensDamage.Inside(r, c)) { covered = true; break; }
            if (!covered) missing.Add(r);
        }
        if (missing.Count == 0) return [];

        var merged = new List<ScreenRect>(missing.Count);
        foreach (var r in missing)
        {
            var cur = r;
            bool combined;
            do
            {
                combined = false;
                for (int i = merged.Count - 1; i >= 0; i--)
                {
                    var m = merged[i];
                    if (LensDamage.Meet(LensDamage.Grow(m, MergeGap), cur))
                    {
                        cur = Union(m, cur);
                        merged.RemoveAt(i);
                        combined = true;
                    }
                }
            } while (combined);
            merged.Add(cur);
        }

        while (merged.Count > MaxBatched)
        {
            int bestI = 0, bestJ = 1;
            long bestWaste = long.MaxValue;
            for (int i = 0; i < merged.Count; i++)
                for (int j = i + 1; j < merged.Count; j++)
                {
                    var u = Union(merged[i], merged[j]);
                    long waste = Area(u) - Area(merged[i]) - Area(merged[j]);
                    if (waste < bestWaste) { bestWaste = waste; bestI = i; bestJ = j; }
                }
            merged[bestI] = Union(merged[bestI], merged[bestJ]);
            merged.RemoveAt(bestJ);
        }

        _copied.AddRange(merged);
        return merged;
    }

    static ScreenRect Union(ScreenRect a, ScreenRect b) =>
        new(Math.Min(a.Left, b.Left), Math.Min(a.Top, b.Top), Math.Max(a.Right, b.Right), Math.Max(a.Bottom, b.Bottom));

    static long Area(ScreenRect r) => Math.Max(0L, r.Right - r.Left) * Math.Max(0L, r.Bottom - r.Top);
}

/// <summary>
/// Controls when a plate samples its backdrop luminance/deviation and whether readback should wait immediately
/// (so panels and menus open in their adapted Dark/Light tone on frame 1 without contending with scaling animations).
/// </summary>
public static class LensToneSampling
{
    public static bool ShouldSample(bool hasTone, bool toneUnmeasured, bool hasBehind, bool growing, bool sameFrame, bool sameRect)
    {
        if (!hasTone && !hasBehind) return false;
        if (hasTone && toneUnmeasured) return true;
        if (growing) return false;
        return !sameFrame || !sameRect;
    }

    public static bool NeedsImmediateRead(bool hasTone, bool toneUnmeasured) => hasTone && toneUnmeasured;
}

public static class LensDamage
{
    /// <param name="changed">The frame's dirty rectangles.</param>
    /// <param name="own">The plates the lens draws on (the shell's glass, left out of the capture).</param>
    /// <param name="read">What each plate's lens reads (the plate grown by its reach).</param>
    /// <returns>For each plate (as <paramref name="read"/>), whether the frame reached it.</returns>
    public static bool[] Reached(IReadOnlyList<ScreenRect> changed, IReadOnlyList<ScreenRect> own, IReadOnlyList<ScreenRect> read)
    {
        var reached = new bool[read.Count];
        foreach (var c in changed)
        {
            if (Empty(c) || own.Any(o => Inside(c, o))) continue;
            for (int i = 0; i < read.Count; i++)
                if (!reached[i] && Meet(c, read[i])) reached[i] = true;
        }
        return reached;
    }

    public static bool Empty(ScreenRect r) => r.Right <= r.Left || r.Bottom <= r.Top;

    public static bool Inside(ScreenRect inner, ScreenRect outer) =>
        inner.Left >= outer.Left && inner.Top >= outer.Top && inner.Right <= outer.Right && inner.Bottom <= outer.Bottom;

    public static bool Meet(ScreenRect a, ScreenRect b) =>
        !Empty(a) && !Empty(b) && a.Left < b.Right && b.Left < a.Right && a.Top < b.Bottom && b.Top < a.Bottom;

    public static ScreenRect Grow(ScreenRect r, int by) => new(r.Left - by, r.Top - by, r.Right + by, r.Bottom + by);
}

/// <summary>
/// The size of a lens's drawing surface for a plate (pixels): rounded up to 64 so that a plate growing frame by frame
/// (the Dock as it magnifies) does not make a new surface every frame; a new one only when the plate outgrows it or
/// is under half of it, and a smaller one would be smaller. A plate of 32 px or less (a notification's ×, "Clear All")
/// was always under half of the smallest surface, 64: it was made anew at each of its drawings, up to 30 a second
/// (2026-11-06).
/// </summary>
public static class LensSurfaceSize
{
    public static int Round(int px) => Math.Max(64, (px + 63) / 64 * 64);

    public static bool Remake(int have, int want) => want > have || want * 2 <= have && Round(want) < have;
}

/// <summary>
/// Whether what is behind a plate moves on and on (a video, a page scrolling): then the lens follows it at the
/// display's pace (LensCapture's third pace, 2026-11-10), which costs twice the usual following (`lens-pace`: 8% of a
/// core for 4%, a bar sweeping beside the Dock). The fourth change to reach a plate within <see cref="WithinMs"/> says
/// so: a change every 100 ms or slower (a clock's seconds, a caret, a desktop pet's idle animation every 0.4 s) never
/// does, a video at 24 frames a second does at once.
/// </summary>
public sealed class LensFollow
{
    public const double WithinMs = 250;

    /// <summary>With no change reaching a plate for this long, it no longer moves on and on.</summary>
    public const double CalmMs = 250;

    readonly double[] _at = [double.NaN, double.NaN, double.NaN];
    int _next;

    /// <summary>A change reached a plate at <paramref name="now"/> (ms): whether changes go on and on.</summary>
    public bool Reached(double now)
    {
        double fourthLast = _at[_next];
        _at[_next] = now;
        _next = (_next + 1) % _at.Length;
        return !double.IsNaN(fourthLast) && now - fourthLast <= WithinMs;
    }
}

/// <summary>A neighbour's rounded rectangle in the pixels a joined lens is drawn in: its centre, half its size, its radius.</summary>
public readonly record struct JoinBox(float X, float Y, float HalfW, float HalfH, float Radius);

/// <summary>
/// A plate's lens drawn joined with its neighbours' (<see cref="LiquidJoin"/>): <see cref="Margin"/> pixels more all
/// round the plate (the joined shape reaches beyond it), the shapes run together within <see cref="Blend"/> pixels, the
/// neighbours' boxes (at most <see cref="Most"/>, in the drawn area's pixels), and the plate's tint (not premultiplied),
/// which the lens draws itself then (the plate has no clip of its own while it is joined).
/// </summary>
public sealed record LensJoin(int Margin, float Blend, IReadOnlyList<JoinBox> Others, (float R, float G, float B, float A) Tint)
{
    public const int Most = 8;
}

/// <summary>
/// Glass near glass runs together like drops of water (2026-11-10, the user's "アニメーションも足りないものすべて追加";
/// Apple's glass in a container: shapes "start merging like small droplets of water" when nearer than its spacing, and
/// part again as they move apart): a smooth minimum of the plates' rounded rectangles' distances. As the Control
/// Center's pieces come out of their item (0.6 of their size and place, 7 DIPs apart) they are one drop, and part as
/// they reach their places; going back they run together again. The shader draws it (LensGpu's shape, which must agree).
/// </summary>
public static class LiquidJoin
{
    /// <summary>How far apart shapes still run together at the most (DIPs): two edges nearer than half of it are bridged.</summary>
    public const double Most = 26;

    /// <summary>The blend (DIPs) as glass comes, <paramref name="progress"/> 0–1 of its coming: whole until a third of it, then letting go.</summary>
    public static double Coming(double progress) => Most * (1 - Smooth(0.3, 0.95, progress));

    /// <summary>The blend as glass goes: running together over the first two thirds.</summary>
    public static double Going(double progress) => Most * Smooth(0, 0.65, progress);

    /// <summary>The smooth minimum of two distances within <paramref name="blend"/>: under both by up to a quarter of it where they are equal.</summary>
    public static double Smin(double a, double b, double blend)
    {
        if (blend <= 0) return Math.Min(a, b);
        double h = Math.Max(blend - Math.Abs(a - b), 0) / blend;
        return Math.Min(a, b) - h * h * blend * 0.25;
    }

    /// <summary>The distance to a rounded rectangle (under 0 inside), as the shader's.</summary>
    public static double Box(double x, double y, double cx, double cy, double halfW, double halfH, double radius)
    {
        double r = Math.Min(radius, Math.Min(halfW, halfH));
        double qx = Math.Abs(x - cx) - halfW + r, qy = Math.Abs(y - cy) - halfH + r;
        double ox = Math.Max(qx, 0), oy = Math.Max(qy, 0);
        return Math.Sqrt(ox * ox + oy * oy) + Math.Min(Math.Max(qx, qy), 0) - r;
    }

    /// <summary>How far beyond a plate its joined shape can reach (pixels): a quarter of the blend, and the edge's own pixel.</summary>
    public static int Margin(double blendPx) => blendPx <= 0 ? 0 : (int)Math.Ceiling(blendPx / 4) + 2;

    static double Smooth(double from, double to, double x)
    {
        double t = Math.Clamp((x - from) / (to - from), 0, 1);
        return t * t * (3 - 2 * t);
    }
}

/// <summary>
/// Screen capture backend powering Liquid Glass's lens.
/// <see cref="Dda"/> uses DXGI Desktop Duplication with <c>WCA_EXCLUDED_FROM_DDA</c> so the shell's glass stays visible
/// in screenshots and WGC screen sharing; <see cref="Wgc"/> falls back to Windows.Graphics.Capture with
/// <c>WDA_EXCLUDEFROMCAPTURE</c>.
/// </summary>
public enum LensBackend { None, Dda, Wgc }

/// <summary>Copy plan for updating the persistent DDA desktop texture from the latest acquired frame.</summary>
public readonly record struct DdaCopyDecision(bool FullCopy, IReadOnlyList<ScreenRect> DirtyRegions);

/// <summary>Result of matching a freshly enumerated DXGI output adapter against the D3D11 device's adapter LUID.</summary>
public enum DdaAdapterMatch { Matched, DifferentAdapter, OutputNotFound }

/// <summary>Classification of a DXGI Desktop Duplication open/acquire failure HRESULT.</summary>
public enum DdaFailureKind
{
    /// <summary>The D3D11 device was removed/reset; request device check and keep DDA for the rebuilt device.</summary>
    DeviceLost,
    /// <summary>Temporary desktop unavailability (Win+L lock, UAC, sleep resume, session disconnect); retry with backoff.</summary>
    TransientRetry,
    /// <summary>The primary monitor handle/topology changed or output stayed absent during reopen; restart on the current primary monitor.</summary>
    RestartMonitor,
    /// <summary>Permanent incompatibility on this adapter/mode (e.g. DXGI_ERROR_UNSUPPORTED or WARP software device); fall back to WGC.</summary>
    UnsupportedFallback,
}

/// <summary>
/// Pure decisions for the DXGI Desktop Duplication lens backend: whether to copy the whole desktop or only clamped dirty
/// rectangles, access-lost retry backoff, and detecting Hybrid GPU (Optimus) output redirection where a power-saving
/// GPU preference is required so DDA binds to the display-driving adapter.
/// </summary>
public static class DdaCopyPlan
{
    public const int MaxDirtyRects = 24;

    public static DdaCopyDecision Decide(bool hasBase, bool rectsCoalesced, int moveRectCount, IReadOnlyList<ScreenRect> dirtyRects, int width, int height)
    {
        if (width <= 0 || height <= 0) return new(false, []);
        if (!hasBase || rectsCoalesced || moveRectCount > 0 || dirtyRects.Count == 0) return new(true, []);

        var clamped = new List<ScreenRect>(dirtyRects.Count);
        long area = 0;
        long halfScreen = (long)width * height / 2;
        for (int i = 0; i < dirtyRects.Count; i++)
        {
            var r = dirtyRects[i];
            int l = Math.Clamp(r.Left, 0, width);
            int t = Math.Clamp(r.Top, 0, height);
            int ri = Math.Clamp(r.Right, 0, width);
            int b = Math.Clamp(r.Bottom, 0, height);
            if (ri <= l || b <= t) continue;
            clamped.Add(new ScreenRect(l, t, ri, b));
            if (clamped.Count > MaxDirtyRects) return new(true, []);
            area += (long)(ri - l) * (b - t);
            if (area >= halfScreen) return new(true, []);
        }
        return clamped.Count == 0 ? new(true, []) : new(false, clamped);
    }

    public static int BackoffMs(int consecutiveFailures) => consecutiveFailures switch
    {
        <= 0 => 100,
        1 => 250,
        2 => 500,
        _ => 1000,
    };

    /// <summary>
    /// Classifies an <c>IDXGIOutput1::DuplicateOutput</c> or acquisition failure so transient states (screen lock,
    /// UAC secure desktop, sleep resume, monitor power-off / DisplayPort re-enumeration) and device loss never
    /// permanently downgrade the lens to WGC.
    /// </summary>
    public static DdaFailureKind ClassifyOpenFailure(int hr, bool isSoftwareDevice)
    {
        if (isSoftwareDevice) return DdaFailureKind.UnsupportedFallback;
        if (DeviceRecovery.IsLost(hr)) return DdaFailureKind.DeviceLost;
        return unchecked((uint)hr) switch
        {
            0x80070005u /* E_ACCESSDENIED */
            or 0x887A0026u /* DXGI_ERROR_ACCESS_LOST */
            or 0x887A0022u /* DXGI_ERROR_NOT_CURRENTLY_AVAILABLE */
            or 0x887A0028u /* DXGI_ERROR_SESSION_DISCONNECTED */
            or 0x887A0002u /* DXGI_ERROR_NOT_FOUND: output temporarily absent during DP reconnect/power-off */ => DdaFailureKind.TransientRetry,
            _ => DdaFailureKind.UnsupportedFallback,
        };
    }

    /// <summary>
    /// Classifies an <c>OpenDdaOnDevice</c> failure while reopening an already-running DDA session (after sleep,
    /// DisplayPort reconnect, or monitor hot-plug). <c>DXGI_ERROR_NOT_FOUND</c> restarts immediately when the primary
    /// HMONITOR changed, and otherwise stays in <see cref="DdaFailureKind.TransientRetry"/> (1 s backoff) for as long
    /// as the monitor remains powered off or re-enumerating.
    /// </summary>
    public static DdaFailureKind ClassifyReopenFailure(int hr, bool primaryMonitorChanged)
    {
        if (DeviceRecovery.IsLost(hr)) return DdaFailureKind.DeviceLost;
        if (unchecked((uint)hr) == 0x887A0002u /* DXGI_ERROR_NOT_FOUND */)
            return primaryMonitorChanged ? DdaFailureKind.RestartMonitor : DdaFailureKind.TransientRetry;
        return ClassifyOpenFailure(hr, isSoftwareDevice: false);
    }

    /// <summary>
    /// Matches a freshly enumerated DXGI output's adapter LUID against the D3D11 device's adapter LUID so cross-GPU
    /// mismatches report <see cref="DdaAdapterMatch.DifferentAdapter"/> (unsupported) separately from temporary output
    /// absence (<see cref="DdaAdapterMatch.OutputNotFound"/>).
    /// </summary>
    public static DdaAdapterMatch MatchOutputAdapter(long deviceLuid, long outputAdapterLuid, bool outputFound)
    {
        if (!outputFound) return DdaAdapterMatch.OutputNotFound;
        return deviceLuid == outputAdapterLuid ? DdaAdapterMatch.Matched : DdaAdapterMatch.DifferentAdapter;
    }

    /// <summary>
    /// True when the GDI primary display device's PCI vendor/device differs from the DXGI adapter that enumerates the
    /// primary output (Optimus / Hybrid Graphics redirecting outputs onto the discrete GPU, causing DuplicateOutput to
    /// fail with DXGI_ERROR_UNSUPPORTED).
    /// </summary>
    public static bool NeedsPowerSavingGpuPreference(uint gdiVendor, uint gdiDevice, uint dxgiVendor, uint dxgiDevice) =>
        gdiVendor != 0 && dxgiVendor != 0 && (gdiVendor != dxgiVendor || gdiDevice != dxgiDevice);

    /// <summary>
    /// True when an acquired DDA frame carries an actual desktop image present (<c>LastPresentTime &gt; 0</c>).
    /// Frames with <c>LastPresentTime == 0</c> are pointer-only or uninitialized notifications whose texture must not be
    /// copied into the persistent desktop buffer.
    /// </summary>
    public static bool HasDesktopUpdate(long lastPresentTime) => lastPresentTime > 0;

    /// <summary>
    /// True when <c>DXGI_OUTPUT_DESC.Rotation</c> is unrotated (<c>DXGI_MODE_ROTATION_UNSPECIFIED = 0</c> or
    /// <c>DXGI_MODE_ROTATION_IDENTITY = 1</c>). Rotated outputs (90°/180°/270°) emit unrotated DDA textures whose
    /// dimensions/orientation differ from desktop coordinates, so the lens safely falls back to WGC there.
    /// </summary>
    public static bool IsSupportedRotation(int dxgiModeRotation) => dxgiModeRotation is 0 or 1;
}
