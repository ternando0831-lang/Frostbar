using Frostbar.Core.Settings;
using Frostbar.Core.Shell;

namespace Frostbar.Core.Tests;

public sealed class LensTests
{
    static ScreenRect R(int l, int t, int r, int b) => new(l, t, r, b);

    // The Dock's plate (its window is far larger: the whole bottom), what its lens reads around it, and a menu's.
    static readonly ScreenRect DockPlate = R(600, 990, 1320, 1065);
    static readonly ScreenRect DockRead = LensDamage.Grow(DockPlate, 40);
    static readonly ScreenRect MenuPlate = R(100, 30, 400, 330);
    static readonly ScreenRect MenuRead = LensDamage.Grow(MenuPlate, 30);

    [Fact]
    public void The_plates_own_drawing_reaches_nothing()
    {
        // S31: the lens drawn again on its plate came back as a change there, 60 times a second without end.
        var reached = LensDamage.Reached([DockPlate, R(120, 60, 380, 82)], [DockPlate, MenuPlate], [DockRead, MenuRead]);
        Assert.Equal([false, false], reached);
    }

    [Fact]
    public void A_change_beside_a_plate_reaches_it_and_no_other()
    {
        // Behind the Dock's window but beside its plate: inside the window, outside the plate.
        var reached = LensDamage.Reached([R(500, 960, 580, 990)], [DockPlate, MenuPlate], [DockRead, MenuRead]);
        Assert.Equal([true, false], reached);
    }

    [Fact]
    public void An_icon_bouncing_above_the_plate_reaches_it()
    {
        // The shell drawing beside its plate: one drawing for each frame of it (its echo is inside the plate).
        var reached = LensDamage.Reached([R(700, 940, 760, 1010)], [DockPlate], [DockRead]);
        Assert.Equal([true], reached);
    }

    [Fact]
    public void A_window_behind_that_reaches_out_from_under_the_plate_counts()
    {
        // A video under the menu: its change is the video's rectangle, larger than the menu.
        var reached = LensDamage.Reached([R(80, 100, 700, 500)], [MenuPlate, DockPlate], [DockRead, MenuRead]);
        Assert.Equal([false, true], reached);
    }

    [Fact]
    public void A_change_far_away_reaches_no_plate() =>
        Assert.Equal([false, false], LensDamage.Reached([R(1500, 300, 1700, 500)], [], [DockRead, MenuRead]));

    [Fact]
    public void A_change_only_just_touching_the_read_area_counts_and_one_only_beside_it_does_not()
    {
        var read = R(100, 100, 200, 200);
        Assert.Equal([true], LensDamage.Reached([R(199, 150, 260, 160)], [], [read]));
        Assert.Equal([false], LensDamage.Reached([R(200, 150, 260, 160)], [], [read]));
    }

    [Fact]
    public void Empty_changes_are_skipped() =>
        Assert.Equal([false], LensDamage.Reached([R(150, 150, 150, 170)], [], [R(100, 100, 200, 200)]));

    [Fact]
    public void A_change_over_two_plates_is_not_inside_either()
    {
        // The change spans both, so it is new to whatever reads there.
        var reached = LensDamage.Reached([R(100, 30, 1320, 1065)], [MenuPlate, DockPlate], [DockRead]);
        Assert.Equal([true], reached);
    }

    [Theory]
    [InlineData(1, 64)]
    [InlineData(64, 64)]
    [InlineData(65, 128)]
    [InlineData(900, 960)]
    public void Surfaces_are_rounded_up_to_64(int px, int want) => Assert.Equal(want, LensSurfaceSize.Round(px));

    [Theory]
    [InlineData(960, 900, false)]  // the Dock magnifying within its surface
    [InlineData(960, 961, true)]   // outgrown
    [InlineData(960, 480, true)]   // under half: a smaller one
    [InlineData(960, 481, false)]
    [InlineData(64, 20, false)]    // a notification's ×: the smallest surface is its own (it was made anew at each drawing)
    [InlineData(64, 32, false)]
    [InlineData(128, 20, true)]    // it was a larger plate's: a smaller one
    public void A_new_surface_only_when_outgrown_or_much_too_large(int have, int want, bool remake) =>
        Assert.Equal(remake, LensSurfaceSize.Remake(have, want));

    // ---- the look: Liquid Glass as Apple's own pictures show it (the user's "B4", 2026-10-18) ----

    [Fact]
    public void The_Docks_lens_frosts_less_than_the_menus()
    {
        var clear = LensLook.For(LensStyle.Clear, 1.25).Fit(80);
        var frosted = LensLook.For(LensStyle.Frosted, 1.25).Fit(300);
        Assert.True(clear.Frost < frosted.Frost);
        Assert.True(clear.Lod < frosted.Lod);
    }

    [Theory]
    [InlineData(LensStyle.Clear)]
    [InlineData(LensStyle.Frosted)]
    public void Every_lens_gathers_light_and_is_a_dome(LensStyle style)
    {
        var look = LensLook.For(style, 1.25);
        Assert.True(look.Gain >= 1f);         // keeps optical brightness without clipping
        Assert.True(look.Saturation > 1.05f); // slightly vivid crystal colour
        Assert.True(look.Magnify > 1f);       // convex lens magnification
        Assert.True(look.Dispersion > 0f);    // delicate prism chromatic dispersion
        Assert.True(look.RimBend > 0f && look.RimWidth > 0f && look.Squeeze > 2f); // high-order bevel fold
        Assert.True(look.Fresnel > 0f && look.FresnelWidth > 0f);
        Assert.True(look.Specular > 0f);
        Assert.Equal(0f, look.Contact);       // no hard dark outline
        Assert.Equal(0f, look.Smear);         // crisp isotropic bevel without directional smear
    }

    [Fact]
    public void Looks_are_in_DIPs()
    {
        Assert.Equal(LensLook.For(LensStyle.Clear, 1).Bezel * 2, LensLook.For(LensStyle.Clear, 2).Bezel, 3);
        Assert.Equal(LensLook.For(LensStyle.Frosted, 1).Frost * 2, LensLook.For(LensStyle.Frosted, 2).Frost, 3);
        Assert.Equal(LensLook.For(LensStyle.Frosted, 1).RimWidth * 2, LensLook.For(LensStyle.Frosted, 2).RimWidth, 3);
        Assert.Equal(LensLook.For(LensStyle.Frosted, 1).RimBend * 2, LensLook.For(LensStyle.Frosted, 2).RimBend, 3);
        Assert.Equal(LensLook.For(LensStyle.Frosted, 1).LinePx * 2, LensLook.For(LensStyle.Frosted, 2).LinePx, 3);
        Assert.Equal(default, LensLook.For(LensStyle.None, 1.25));
        Assert.Equal(0, default(LensLook).Reach);
    }

    [Fact]
    public void Dark_glass_holds_down_the_bright_and_light_glass_raises_the_dark()
    {
        var dark = LensLook.For(LensStyle.Frosted, 1.25, dark: true);
        var light = LensLook.For(LensStyle.Frosted, 1.25, dark: false);
        Assert.True(dark.Dark && !light.Dark);
        Assert.True(dark.Knee < 0.5f && light.Knee > 0.5f); // white text over dark glass, black over light
        Assert.InRange(dark.Slope, 0.05f, 0.6f);
    }

    static float Luma((float r, float g, float b) c) => 0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b;

    [Theory]
    [InlineData(75.0)]          // a piece of the Control Center
    [InlineData(296 * 1.25)]    // a view, a menu
    public void Light_glass_over_white_stays_a_little_under_white_and_has_no_dark_outline(double side)
    {
        // Light glass over pure white keeps optical headroom below 1.0 so the pure-white specular rim sparkles cleanly,
        // without drawing a dark pencil outline on the outer edge (2026-12-13 Liquid Glass redesign).
        var light = LensLook.For(LensStyle.Frosted, 1.25, dark: false).Fit(side);
        var white = light.Tone(1, 1, 1);
        Assert.InRange(Luma(white), 0.87f, 0.94f);
        // No dark outline at the edge pixel (previously 0.4–0.65); cool contour stays airy and luminous.
        var outerEdge = light.AtRim(white, (1, 1, 1), 0.5f, 0);
        Assert.True(Luma(outerEdge) > 0.85f, $"unexpected dark outline over white: luma {Luma(outerEdge):0.000}");
        // Diagonal key-light specular crest gleams crisply above the glass body over white.
        float crestDepth = 1.18f + 0.28f * Math.Max(light.LinePx, 0.5f);
        var keyCrest = light.AtRim(white, (1, 1, 1), crestDepth, LensLook.KeyLightX, LensLook.KeyLightY);
        Assert.True(Luma(keyCrest) > Luma(white) + 0.05f, $"specular crest should sparkle over white: body {Luma(white):0.000}, crest {Luma(keyCrest):0.000}");
        // Non-lit flank has a delicate cool crystal contour (blue > red, never a grey/black line).
        var shadowFlank = light.AtRim(white, (1, 1, 1), crestDepth, -LensLook.KeyLightY, LensLook.KeyLightX);
        Assert.True(shadowFlank.b > shadowFlank.r, "shadow flank should stay cool-tinted over white");
        Assert.True(Luma(shadowFlank) > 0.78f, $"shadow flank too dark over white: {Luma(shadowFlank):0.000}");
        // Dark glass holds the bright down so white text stays legible over a white window.
        var dark = LensLook.For(LensStyle.Frosted, 1.25, dark: true).Fit(side);
        Assert.True(Luma(dark.Tone(1, 1, 1)) < 0.6f, $"dark glass over white {Luma(dark.Tone(1, 1, 1))}");
    }

    [Theory]
    [InlineData(LensStyle.Frosted, true, 75.0)]
    [InlineData(LensStyle.Frosted, false, 75.0)]
    [InlineData(LensStyle.Frosted, true, 296 * 1.25)]
    [InlineData(LensStyle.Clear, true, 70.0)]
    public void The_rim_is_a_feathered_diagonal_specular_without_a_dark_outline(LensStyle style, bool dark, double side)
    {
        // Optical diagonal two-pole rim (Amir Mushich + VaneAILab, 2026-12-13): no opaque dark contact line at the edge,
        // sharp specular peaks concentrated on opposite diagonal corners (top-left key light + bottom-right bounce),
        // and quiet neutral flanks so dark glass never gets a uniform chalky white border.
        var look = LensLook.For(style, 1.25, dark).Fit(side);
        Assert.Equal(0f, look.Contact);
        float inside = 27 / 255f, outside = 12 / 255f;
        (float, float, float) In = (inside, inside, inside), Out = (outside, outside, outside);
        float Peak(float nx, float ny) => Enumerable.Range(0, 8).Max(i => look.AtRim(In, Out, i + 0.5f, nx, ny).Item1) * 255;

        float key = Peak(LensLook.KeyLightX, LensLook.KeyLightY);
        float bounce = Peak(-LensLook.KeyLightX, -LensLook.KeyLightY);
        float flank = Peak(-LensLook.KeyLightY, LensLook.KeyLightX);
        Assert.InRange(key, 140, 240);                    // crisp top-left key specular
        Assert.InRange(bounce, key * 0.55f, key * 0.90f); // opposite bottom-right bounce
        Assert.True(flank < key * 0.30f, $"neutral flank {flank:0.0} should fade well below key {key:0.0}");

        // Outer edge is never darkened below the glass interior (no dark contact ring).
        float edge = look.AtRim(In, Out, 0.5f, LensLook.KeyLightX, LensLook.KeyLightY).Item1;
        Assert.True(edge >= inside - 1e-4f, $"outer edge darkened: {edge:0.000} < {inside:0.000}");
        Assert.Equal(inside, look.AtRim(In, Out, 8.5f, LensLook.KeyLightX, LensLook.KeyLightY).Item1, 3);
        // Razor-crisp ribbon: well under half its peak 2.5 pixels inward from the crest.
        Assert.True(look.AtRim(In, Out, 4.0f, LensLook.KeyLightX, LensLook.KeyLightY).Item1 - inside < (key / 255 - inside) / 2);
    }

    /// <summary>
    /// The rim's lines are taken at four points across a pixel (<see cref="LensLook.RimSamples"/>): on a straight rim the
    /// brightest pixel agrees closely with single-point sampling; on a 45° rim, a pixel the bright line passes beside
    /// takes part of it through 4-sample RGSS antialiasing so rounded corners never step a pixel at a time.
    /// </summary>
    [Theory]
    [InlineData(LensStyle.Frosted, true, 75.0)]
    [InlineData(LensStyle.Clear, true, 70.0)]
    [InlineData(LensStyle.Frosted, false, 296 * 1.25)]
    public void The_rims_lines_are_taken_across_the_pixel(LensStyle style, bool dark, double side)
    {
        var look = LensLook.For(style, 1.25, dark).Fit(side);
        // A straight top rim (its normal (0, -1)): a point y below the middle is y deeper.
        float[] Straight(float depth) => LensLook.RimSamples.Select(s => depth + s.y).ToArray();
        float Most(Func<float, float> at) => Enumerable.Range(0, 8).Max(i => at(i + 0.5f));
        Assert.InRange(Most(d => look.Rim(Straight(d), -1).lift) - Most(d => look.Rim(d, -1).lift), -0.05f, 0.05f);
        Assert.Equal(0f, look.Rim(Straight(0.5f), -1).contact);
        // A 45° rim (its normal (-0.71, -0.71)): a point (x, y) from the middle is (x + y) × 0.71 deeper.
        float w = Math.Max(look.LinePx, 0.5f), c0 = 1.18f + 0.28f * w, beside = c0 - 0.9f;
        float one = look.Rim(beside, -0.7071f).lift;
        float across = look.Rim(LensLook.RimSamples.Select(s => beside + (s.x + s.y) * 0.7071f).ToArray(), -0.7071f).lift;
        Assert.True(across > 1.5f * one, $"across the pixel {across:0.000}, at its middle {one:0.000}");
    }

    [Fact]
    public void Light_glass_over_black_is_light_and_lighter_on_a_large_plate()
    {
        // A light menu over a dark wallpaper came out a dull mid grey (2026-10-19): Apple's light menus stay light.
        var look = LensLook.For(LensStyle.Frosted, 1.25, dark: false);
        float piece = Luma(look.Fit(75).Tone(0, 0, 0)), menu = Luma(look.Fit(296 * 1.25).Tone(0, 0, 0));
        Assert.True(piece >= 0.45f, $"a piece over black {piece}");
        Assert.True(menu >= 0.6f, $"a menu over black {menu}");
    }

    [Fact]
    public void The_reach_covers_the_pull_the_light_around_the_frost_and_its_smear()
    {
        foreach (double side in new[] { 75.0, 400.0 })
        {
            var l = LensLook.For(LensStyle.Frosted, 1.25).Fit(side);
            // The pull, two sigmas of the frost and a texel of the coarsest level it reads; the light around and its level's texel.
            Assert.True(l.Reach >= l.Strength * (1 + l.Dispersion) + 2 * LensLook.SigmaPerFrost * l.Frost + (1 << LensLook.FrostLevel(l.Frost)), $"{side}: {l.Reach}");
            Assert.True(l.Reach >= l.EnvOffset + (1 << ((int)l.Lod + 1)), $"{side}: {l.Reach}");
        }
    }

    [Theory]
    // A plate is drawn again for every change within its reach (and the capture kept fast for 3 s after each): no
    // farther than the 13-point frost reached (25, 43 and 44 px at 125%: the Dock, a piece, a menu). Clear glass reaches
    // even less (~7 px) since outward Strength pull and Smear were removed in the 2026-12-13 optical bevel redesign.
    [InlineData(LensStyle.Clear, 85.0, 25)]
    [InlineData(LensStyle.Frosted, 75.0, 43)]
    [InlineData(LensStyle.Frosted, 300.0, 44)]
    public void The_reach_is_no_more_than_it_was(LensStyle style, double side, int was) =>
        Assert.InRange(LensLook.For(style, 1.25).Fit(side).Reach, 4, was);

    [Theory]
    // The spread a level of the smooth pyramid gives through the spline: 7/12 × 4^level − 1/4 px² (0.58, 1.44, 3.0, 6.1
    // and 12.2 px). A frost reads the two levels either side of its own (0.6 × its pixels, squared).
    [InlineData(0f, 0)]      // none: the picture as it is
    [InlineData(0.9f, 0)]    // 0.54 px: between the picture and level 0
    [InlineData(1.5f, 1)]    // 0.9 px: levels 0 and 1
    [InlineData(5f, 2)]      // the Dock at 125%: 3.0 px, levels 1 and 2
    [InlineData(11.25f, 4)]  // a piece of the Control Center: 6.75 px, levels 3 and 4
    [InlineData(17.5f, 4)]   // a menu: 10.5 px, levels 3 and 4
    [InlineData(28f, 5)]     // a menu at 200%: 16.8 px, levels 4 and 5
    [InlineData(400f, 5)]    // no level past the fifth
    public void A_frost_reads_the_two_levels_either_side_of_its_spread(float frost, int coarsest) =>
        Assert.Equal(coarsest, LensLook.FrostLevel(frost));

    [Theory]
    // High-order optical bevel fold (Amir Mushich 0.727 bend/width ratio, BevelExponent = 3.8): 16 DIP bend within
    // 22 DIP width on large plates, capped to 0.76 of half-side on smaller plates while preserving the 0.727 ratio so
    // refraction stays inside the plate's centre and never double-folds small text.
    [InlineData(75.0, 20f, 27.5f)]                    // a piece of the Control Center at 125%: 16 and 22 DIPs
    [InlineData(300.0, 20f, 27.5f)]                   // a menu
    [InlineData(32.5, 12.35f * 16f / 22f, 12.35f)]    // a 26-DIP capsule ("Clear All")
    [InlineData(25.0, 9.5f * 16f / 22f, 9.5f)]        // a notification's ×
    public void The_rims_bend_follows_the_high_order_bevel_fold_ratio(double side, float bend, float width)
    {
        var l = LensLook.For(LensStyle.Frosted, 1.25).Fit(side);
        Assert.Equal(bend, l.RimBend, 3);
        Assert.Equal(width, l.RimWidth, 3);
        Assert.Equal(bend, l.RimBendAt(0), 3);
        Assert.Equal(bend * MathF.Pow(0.5f, LensLook.BevelExponent), l.RimBendAt(width / 2), 3);
        Assert.Equal(0, l.RimBendAt(width));
        for (float depth = 0; depth <= l.RimWidth; depth += 0.5f)
            Assert.True(depth + l.RimBendAt(depth) <= side / 2 + 1e-3, $"{depth} px in, the rim reads this side of the plate's middle");
        Assert.Equal(0, l.At(0).RimBend);
    }

    [Fact]
    public void A_plate_coming_by_its_lens_has_its_light_travel_round_its_rim()
    {
        var look = LensLook.For(LensStyle.Frosted, 1.25).Fit(75);
        // At rest: lit from above (the top rim's normal is (0, -1)).
        Assert.Equal(0, look.LightTurn);
        Assert.Equal(-1, look.TurnedY(0, -1));
        // Beginning to come: the light is 100° round, nearest the left rim; half way, between; there, at the top.
        var coming = look.At(0);
        Assert.Equal(LensLook.MaterializeTurn, coming.LightTurn, 3);
        Assert.True(coming.TurnedY(-1, 0) < -0.95f, "the left rim is lit first");
        Assert.True(coming.TurnedY(0, -1) > -0.3f, "not the top yet");
        float half = look.At(0.5).TurnedY(0, -1);
        Assert.InRange(half, -0.8f, -0.5f);
        Assert.Equal(0, look.At(1).LightTurn);
    }

    [Fact]
    public void The_noise_that_keeps_gradients_from_stepping_comes_with_the_plate()
    {
        var look = LensLook.For(LensStyle.Frosted, 1.25);
        Assert.Equal(1, look.Dither);
        Assert.Equal(0, look.At(0).Dither);
        Assert.Equal(0.5f, look.At(0.5).Dither, 3);
        Assert.Equal(0, default(LensLook).Dither);
    }

    [Fact]
    public void The_lens_is_on_by_default() => Assert.True(new AppearanceSettings().Lens);

    [Fact]
    public void A_small_piece_is_all_dome()
    {
        // Control Center: a 60-DIP circle at 125% is 75 px, all of it dome, with crisp zero-blur bevel chamfer.
        var look = LensLook.For(LensStyle.Frosted, 1.25);
        var fit = look.Fit(75);
        Assert.Equal(75 / 2f, fit.Bezel, 3);
        Assert.Equal(0f, fit.Strength, 3);
        Assert.Equal(5f * 1.25f, fit.Frost, 3);
        Assert.Equal(0f, fit.EdgeFrost, 3);
        Assert.Equal(1.06f, fit.Magnify, 3);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_large_plate_gathers_less_light_than_a_small_piece(bool dark)
    {
        // A large panel stays calmer than small Control Center pieces so text rows stay effortless to read.
        var look = LensLook.For(LensStyle.Frosted, 1.25, dark);
        var piece = look.Fit(75);
        var view = look.Fit(296 * 1.25);
        Assert.True(view.Gain < piece.Gain, $"gain {piece.Gain} → {view.Gain}");
        Assert.True(view.Saturation < piece.Saturation - 0.1f, $"saturation {piece.Saturation} → {view.Saturation}");
        Assert.True(view.Magnify < piece.Magnify, $"magnify {piece.Magnify} → {view.Magnify}");
        Assert.True(view.Frost > piece.Frost, $"frost {piece.Frost} → {view.Frost}");
        if (dark) Assert.True(view.Knee < piece.Knee); // the bright held down more
        else Assert.True(view.Knee > piece.Knee);      // the dark raised more
        // The Control Center's modules (82 DIP high) keep nearly the pieces' look.
        Assert.True(look.Fit(82 * 1.25).Gain > piece.Gain - 0.02f);
    }

    [Fact]
    public void A_large_plate_has_a_rounded_rim_more_frost_and_a_flatter_dome()
    {
        var look = LensLook.For(LensStyle.Frosted, 1.25);
        var menu = look.Fit(240 * 1.25);
        Assert.Equal(30 * 1.25f, menu.Bezel, 3); // the rim, not half its side
        Assert.Equal(9.5f * 1.25f, menu.Frost, 3);
        Assert.Equal(0f, menu.EdgeFrost, 3);
        Assert.Equal(1.02f, menu.Magnify, 3);
        Assert.Equal(2, menu.Lod);
        // Between the two, by its size.
        var mid = look.Fit(125 * 1.25);
        Assert.InRange(mid.Frost, 5f * 1.25f + 0.1f, 9.5f * 1.25f - 0.1f);
        Assert.Equal(default, default(LensLook).Fit(40));
    }

    [Fact]
    public void Clear_glass_stays_optically_clearer_than_frosted_glass()
    {
        var clearDark = LensLook.For(LensStyle.Clear, 1.25, dark: true).Fit(240 * 1.25);
        var frostedDark = LensLook.For(LensStyle.Frosted, 1.25, dark: true).Fit(240 * 1.25);
        Assert.True(clearDark.Frost < 1f);
        Assert.Equal(0f, clearDark.EdgeFrost);
        Assert.True(clearDark.Knee > frostedDark.Knee);
        Assert.True(clearDark.Slope > frostedDark.Slope);
        Assert.True(clearDark.Dispersion > frostedDark.Dispersion);
    }

    [Theory]
    // What moves on and on behind a plate is followed at the display's pace (twice the cost): the fourth change to
    // reach a plate within a quarter of a second says so.
    [InlineData(16.7, true)]    // a bar sweeping at every frame
    [InlineData(33.3, true)]    // followed at 30 a second
    [InlineData(41.7, true)]    // a film at 24 frames a second
    [InlineData(100.0, false)]  // a test target drawn every 100 ms
    [InlineData(421.0, false)]  // a desktop pet's idle animation (2026-11-10)
    [InlineData(1000.0, false)] // a clock's seconds
    public void Changes_that_go_on_and_on_are_told_from_ones_now_and_then(double every, bool onAndOn)
    {
        var follow = new LensFollow();
        bool told = false;
        for (int i = 0; i < 12; i++) told |= follow.Reached(1000 + i * every);
        Assert.Equal(onAndOn, told);
    }

    [Fact]
    public void Glass_near_glass_runs_together_and_glass_far_apart_does_not()
    {
        // Two 60-px circles side by side, the point half way between them (px from the first's middle: 30 + gap / 2).
        static double Between(double gap, double blend) =>
            LiquidJoin.Smin(LiquidJoin.Box(30 + gap / 2, 0, 0, 0, 30, 30, 30), LiquidJoin.Box(30 + gap / 2, 0, 60 + gap, 0, 30, 30, 30), blend);
        // 8 px apart within 26: bridged (the point between them is inside the joined shape); 20 px apart: not.
        Assert.True(Between(8, 26) < 0);
        Assert.True(Between(20, 26) > 0);
        // No blend: each its own shape.
        Assert.Equal(4, Between(8, 0), 6);
        // Away from the other, a shape is its own (the smooth minimum is the nearer one where they differ by the blend).
        Assert.Equal(LiquidJoin.Box(-40, 0, 0, 0, 30, 30, 30), LiquidJoin.Smin(LiquidJoin.Box(-40, 0, 0, 0, 30, 30, 30), LiquidJoin.Box(-40, 0, 68, 0, 30, 30, 30), 26), 6);
        // The joined shape reaches at most a quarter of the blend beyond a plate: the margin covers it and the edge's pixel.
        Assert.Equal(0, LiquidJoin.Margin(0));
        Assert.Equal(9, LiquidJoin.Margin(26));
        Assert.True(LiquidJoin.Margin(32.5) >= 32.5 / 4 + 1);
    }

    [Fact]
    public void A_panels_pieces_come_as_one_drop_and_part_and_run_together_again_as_they_go()
    {
        Assert.Equal(LiquidJoin.Most, LiquidJoin.Coming(0));
        Assert.Equal(LiquidJoin.Most, LiquidJoin.Coming(0.3), 6);
        Assert.Equal(0, LiquidJoin.Coming(1));
        Assert.Equal(0, LiquidJoin.Going(0));
        Assert.Equal(LiquidJoin.Most, LiquidJoin.Going(0.65), 6);
        Assert.Equal(LiquidJoin.Most, LiquidJoin.Going(1));
        double before = LiquidJoin.Most;
        for (double t = 0; t <= 1; t += 0.05)
        {
            Assert.True(LiquidJoin.Coming(t) <= before + 1e-9, "letting go only");
            before = LiquidJoin.Coming(t);
        }
        // Coming out at 0.6 of their size, the Control Center's pieces are 7 DIPs apart: under half the blend, one drop.
        Assert.True(12 * 0.6 < LiquidJoin.Most / 2);
    }

    [Fact]
    public void Three_changes_at_once_and_then_a_pause_are_not_going_on_and_on()
    {
        var follow = new LensFollow();
        Assert.False(follow.Reached(0));
        Assert.False(follow.Reached(10));
        Assert.False(follow.Reached(20));
        Assert.False(follow.Reached(400)); // the fourth, but 400 ms after the first
        Assert.False(follow.Reached(410));
        Assert.False(follow.Reached(420));
        Assert.True(follow.Reached(430)); // the fourth of a new run: 400, 410, 420, 430
    }

    [Fact]
    public void Independent_light_turn_sweeps_rim_light_without_altering_resting_optics()
    {
        var look = LensLook.For(LensStyle.Frosted, 1.25).Fit(75);
        var swept = look with { LightTurn = LensLook.MaterializeTurn * 0.5f };
        Assert.Equal(look.Frost, swept.Frost);
        Assert.Equal(look.Specular, swept.Specular);
        Assert.Equal(look.Contact, swept.Contact);
        Assert.True(swept.TurnedY(0, -1) > look.TurnedY(0, -1));
        Assert.Equal(0, (swept with { LightTurn = 0 }).LightTurn);
    }

    [Fact]
    public void Motion_table_timings_for_morph_island_close_and_glass_lights_are_set()
    {
        Assert.Equal(310, MotionTable.Morph);
        Assert.Equal(320, MotionTable.IslandMorphClose);
        Assert.Equal(0.80, MotionTable.IslandSpringClose, 6);
        Assert.True(MotionTable.PointLightIn > 0 && MotionTable.PointLightOut > MotionTable.PointLightIn);
        Assert.Equal(150, MotionTable.LensAppear);
    }

    [Fact]
    public void Copy_tracker_merges_nearby_reads_and_skips_covered_reads_on_same_frame()
    {
        var tracker = new LensCopyTracker();

        // Two notification cards 12 px apart (< MergeGap = 24) merge into one GPU copy.
        var first = tracker.Uncovered(frameId: 10, [R(100, 100, 300, 180), R(100, 192, 300, 272)]);
        Assert.Single(first);
        Assert.Equal(R(100, 100, 300, 272), first[0]);

        // Subsequent reads inside the merged region on the same frame need no copy.
        Assert.Empty(tracker.Uncovered(frameId: 10, [R(110, 110, 290, 260)]));

        // A new distant region on the same frame copies only itself; the covered one is skipped.
        var second = tracker.Uncovered(frameId: 10, [R(110, 110, 290, 260), R(800, 100, 1000, 200)]);
        Assert.Single(second);
        Assert.Equal(R(800, 100, 1000, 200), second[0]);

        // New frame resets coverage.
        var nextFrame = tracker.Uncovered(frameId: 11, [R(110, 110, 290, 260)]);
        Assert.Single(nextFrame);
        Assert.Equal(R(110, 110, 290, 260), nextFrame[0]);

        // Reset allows re-copying even on the same frame.
        tracker.Reset();
        Assert.Single(tracker.Uncovered(frameId: 11, [R(110, 110, 290, 260)]));
    }

    [Fact]
    public void Copy_tracker_suppresses_reads_after_whole_frame_and_caps_batches()
    {
        var tracker = new LensCopyTracker();
        tracker.MarkWhole(frameId: 5);
        Assert.Empty(tracker.Uncovered(frameId: 5, [R(100, 100, 400, 400)]));

        // New frame clears whole-frame mark; 12 distant rects (> MaxBatched = 8) compact to <= 8 rects.
        var inputs = Enumerable.Range(0, 12)
            .Select(i => R(i * 100, 0, i * 100 + 40, 40))
            .ToArray();
        var batched = tracker.Uncovered(frameId: 6, inputs);
        Assert.InRange(batched.Count, 1, 8);
        foreach (var src in inputs)
            Assert.Contains(batched, dst => LensDamage.Inside(src, dst));
    }

    [Fact]
    public void Tone_sampling_waits_immediately_on_first_open_and_skips_measured_resampling_while_growing()
    {
        // Unmeasured adapting tone while growing: sample and read immediately so frame 1 opens in adapted tone.
        Assert.True(LensToneSampling.ShouldSample(hasTone: true, toneUnmeasured: true, hasBehind: true, growing: true, sameFrame: true, sameRect: true));
        Assert.True(LensToneSampling.NeedsImmediateRead(hasTone: true, toneUnmeasured: true));

        // Measured adapting tone while growing (scaling frame by frame): skip per-frame staging writes.
        Assert.False(LensToneSampling.ShouldSample(hasTone: true, toneUnmeasured: false, hasBehind: true, growing: true, sameFrame: false, sameRect: false));
        Assert.False(LensToneSampling.NeedsImmediateRead(hasTone: true, toneUnmeasured: false));

        // Settled with moved rect (0.7x -> 1.0x) or new frame: sample once asynchronously.
        Assert.True(LensToneSampling.ShouldSample(hasTone: true, toneUnmeasured: false, hasBehind: true, growing: false, sameFrame: true, sameRect: false));
        Assert.True(LensToneSampling.ShouldSample(hasTone: true, toneUnmeasured: false, hasBehind: true, growing: false, sameFrame: false, sameRect: true));
        Assert.False(LensToneSampling.ShouldSample(hasTone: true, toneUnmeasured: false, hasBehind: true, growing: false, sameFrame: true, sameRect: true));

        // Non-adapting (light appearance, hasBehind only): skip while growing, sample once settled asynchronously.
        Assert.False(LensToneSampling.ShouldSample(hasTone: false, toneUnmeasured: false, hasBehind: true, growing: true, sameFrame: false, sameRect: false));
        Assert.True(LensToneSampling.ShouldSample(hasTone: false, toneUnmeasured: false, hasBehind: true, growing: false, sameFrame: true, sameRect: false));
        Assert.False(LensToneSampling.NeedsImmediateRead(hasTone: false, toneUnmeasured: true));
    }

    [Fact]
    public void Dda_copy_plan_requires_full_copy_on_first_frame_moves_coalesced_or_large_updates()
    {
        // First frame (no base yet) always does a full copy.
        Assert.True(DdaCopyPlan.Decide(hasBase: false, rectsCoalesced: false, moveRectCount: 0, [R(0, 0, 10, 10)], 1920, 1080).FullCopy);
        // Coalesced rects, move rects, or empty dirty metadata fall back to full copy.
        Assert.True(DdaCopyPlan.Decide(hasBase: true, rectsCoalesced: true, moveRectCount: 0, [R(0, 0, 10, 10)], 1920, 1080).FullCopy);
        Assert.True(DdaCopyPlan.Decide(hasBase: true, rectsCoalesced: false, moveRectCount: 1, [R(0, 0, 10, 10)], 1920, 1080).FullCopy);
        Assert.True(DdaCopyPlan.Decide(hasBase: true, rectsCoalesced: false, moveRectCount: 0, [], 1920, 1080).FullCopy);
        // Dirty regions covering >= half the screen promote to a single full copy.
        Assert.True(DdaCopyPlan.Decide(hasBase: true, rectsCoalesced: false, moveRectCount: 0, [R(0, 0, 1920, 540)], 1920, 1080).FullCopy);
        // More than MaxDirtyRects promotes to a single full copy.
        var many = Enumerable.Range(0, DdaCopyPlan.MaxDirtyRects + 1).Select(i => R(i * 10, 0, i * 10 + 4, 4)).ToArray();
        Assert.True(DdaCopyPlan.Decide(hasBase: true, rectsCoalesced: false, moveRectCount: 0, many, 1920, 1080).FullCopy);
        // Degenerate screen size does nothing.
        var empty = DdaCopyPlan.Decide(hasBase: false, rectsCoalesced: false, moveRectCount: 0, [], 0, 0);
        Assert.False(empty.FullCopy);
        Assert.Empty(empty.DirtyRegions);
    }

    [Fact]
    public void Dda_copy_plan_clamps_small_dirty_rects_and_drops_empty_ones()
    {
        var decision = DdaCopyPlan.Decide(
            hasBase: true,
            rectsCoalesced: false,
            moveRectCount: 0,
            [R(-10, 5, 100, 50), R(2000, 0, 2100, 100), R(50, 50, 50, 80), R(1850, 1050, 1950, 1100)],
            1920,
            1080);

        Assert.False(decision.FullCopy);
        Assert.Equal([R(0, 5, 100, 50), R(1850, 1050, 1920, 1080)], decision.DirtyRegions);

        // If every provided dirty rect clips away to empty, fall back safely to full copy.
        Assert.True(DdaCopyPlan.Decide(hasBase: true, rectsCoalesced: false, moveRectCount: 0, [R(2000, 0, 2100, 10)], 1920, 1080).FullCopy);
    }

    [Fact]
    public void Dda_backoff_scales_and_caps_and_hybrid_gpu_mismatch_is_detected()
    {
        Assert.Equal(100, DdaCopyPlan.BackoffMs(0));
        Assert.Equal(250, DdaCopyPlan.BackoffMs(1));
        Assert.Equal(500, DdaCopyPlan.BackoffMs(2));
        Assert.Equal(1000, DdaCopyPlan.BackoffMs(3));
        Assert.Equal(1000, DdaCopyPlan.BackoffMs(10));

        // Optimus: GDI display on Intel (8086) while DXGI primary output redirected onto NVIDIA (10DE).
        Assert.True(DdaCopyPlan.NeedsPowerSavingGpuPreference(0x8086, 0xA7A8, 0x10DE, 0x28A1));
        // Same adapter (desktop dGPU direct or single iGPU): no override needed.
        Assert.False(DdaCopyPlan.NeedsPowerSavingGpuPreference(0x10DE, 0x28A1, 0x10DE, 0x28A1));
        Assert.False(DdaCopyPlan.NeedsPowerSavingGpuPreference(0x8086, 0xA7A8, 0x8086, 0xA7A8));
        // Unknown PCI IDs: never guess.
        Assert.False(DdaCopyPlan.NeedsPowerSavingGpuPreference(0, 0, 0x10DE, 0x28A1));
        Assert.False(DdaCopyPlan.NeedsPowerSavingGpuPreference(0x8086, 0xA7A8, 0, 0));
    }

    [Fact]
    public void Dda_open_failure_classification_distinguishes_device_loss_transient_and_unsupported()
    {
        // GPU removal/reset keeps DDA and triggers device recovery.
        Assert.Equal(DdaFailureKind.DeviceLost, DdaCopyPlan.ClassifyOpenFailure(unchecked((int)0x887A0005), false));
        Assert.Equal(DdaFailureKind.DeviceLost, DdaCopyPlan.ClassifyOpenFailure(unchecked((int)0x887A0006), false));
        Assert.Equal(DdaFailureKind.DeviceLost, DdaCopyPlan.ClassifyOpenFailure(unchecked((int)0x887A0007), false));
        Assert.Equal(DdaFailureKind.DeviceLost, DdaCopyPlan.ClassifyOpenFailure(unchecked((int)0x887A0020), false));

        // Lock screen / UAC / sleep / session disconnect / temporary output absence retry without downgrading to WGC.
        Assert.Equal(DdaFailureKind.TransientRetry, DdaCopyPlan.ClassifyOpenFailure(unchecked((int)0x80070005), false));
        Assert.Equal(DdaFailureKind.TransientRetry, DdaCopyPlan.ClassifyOpenFailure(unchecked((int)0x887A0026), false));
        Assert.Equal(DdaFailureKind.TransientRetry, DdaCopyPlan.ClassifyOpenFailure(unchecked((int)0x887A0022), false));
        Assert.Equal(DdaFailureKind.TransientRetry, DdaCopyPlan.ClassifyOpenFailure(unchecked((int)0x887A0028), false));
        Assert.Equal(DdaFailureKind.TransientRetry, DdaCopyPlan.ClassifyOpenFailure(unchecked((int)0x887A0002), false));

        // Permanent incompatibility or WARP software device falls back to WGC.
        Assert.Equal(DdaFailureKind.UnsupportedFallback, DdaCopyPlan.ClassifyOpenFailure(unchecked((int)0x887A0004), false));
        Assert.Equal(DdaFailureKind.UnsupportedFallback, DdaCopyPlan.ClassifyOpenFailure(unchecked((int)0x80004005), false));
        Assert.Equal(DdaFailureKind.UnsupportedFallback, DdaCopyPlan.ClassifyOpenFailure(unchecked((int)0x80070005), isSoftwareDevice: true));
        Assert.Equal(DdaFailureKind.UnsupportedFallback, DdaCopyPlan.ClassifyOpenFailure(unchecked((int)0x887A0002), isSoftwareDevice: true));
    }

    [Fact]
    public void Qpc_to_ticks_scales_non_10mhz_frequencies_without_overflow()
    {
        Assert.Equal(0, Frostbar.Core.Wm.SpaceTransitionPlan.QpcToTicks(0, 10_000_000));
        Assert.Equal(0, Frostbar.Core.Wm.SpaceTransitionPlan.QpcToTicks(-5, 10_000_000));
        Assert.Equal(0, Frostbar.Core.Wm.SpaceTransitionPlan.QpcToTicks(100, 0));
        // Standard 10 MHz QPC is 1:1 with 100 ns ticks.
        Assert.Equal(123_456_789L, Frostbar.Core.Wm.SpaceTransitionPlan.QpcToTicks(123_456_789L, 10_000_000));
        // 24 MHz clock: 24,000,000 counts = 1 second = 10,000,000 ticks.
        Assert.Equal(10_000_000L, Frostbar.Core.Wm.SpaceTransitionPlan.QpcToTicks(24_000_000L, 24_000_000));
        // Legacy HPET 3.579545 MHz clock: 10 seconds -> 100,000,000 ticks.
        Assert.Equal(100_000_000L, Frostbar.Core.Wm.SpaceTransitionPlan.QpcToTicks(35_795_450L, 3_579_545));
        // Large uptime (30 days at 24 MHz): raw * 10^7 exceeds Int64.MaxValue, so Int128 avoids overflow.
        long thirtyDaysAt24Mhz = 30L * 86_400 * 24_000_000;
        Assert.Equal(30L * 86_400 * TimeSpan.TicksPerSecond, Frostbar.Core.Wm.SpaceTransitionPlan.QpcToTicks(thirtyDaysAt24Mhz, 24_000_000));
    }

    [Fact]
    public void Dda_desktop_update_and_rotation_guards_reject_uninitialized_frames_and_rotated_outputs()
    {
        Assert.False(DdaCopyPlan.HasDesktopUpdate(0));
        Assert.False(DdaCopyPlan.HasDesktopUpdate(-1));
        Assert.True(DdaCopyPlan.HasDesktopUpdate(1));

        Assert.True(DdaCopyPlan.IsSupportedRotation(0)); // DXGI_MODE_ROTATION_UNSPECIFIED
        Assert.True(DdaCopyPlan.IsSupportedRotation(1)); // DXGI_MODE_ROTATION_IDENTITY
        Assert.False(DdaCopyPlan.IsSupportedRotation(2)); // ROTATE90
        Assert.False(DdaCopyPlan.IsSupportedRotation(3)); // ROTATE180
        Assert.False(DdaCopyPlan.IsSupportedRotation(4)); // ROTATE270
    }

    [Fact]
    public void Dda_reopen_failure_and_adapter_luid_matching_separate_absent_output_from_cross_gpu()
    {
        int notFound = unchecked((int)0x887A0002);
        // Monitor powered off / DP reconnect while primary HMONITOR unchanged stays in TransientRetry (1 s backoff).
        Assert.Equal(DdaFailureKind.TransientRetry, DdaCopyPlan.ClassifyReopenFailure(notFound, primaryMonitorChanged: false));
        // Primary HMONITOR changed restarts immediately on the current primary monitor.
        Assert.Equal(DdaFailureKind.RestartMonitor, DdaCopyPlan.ClassifyReopenFailure(notFound, primaryMonitorChanged: true));
        // Device loss and genuine unsupported still classify accurately.
        Assert.Equal(DdaFailureKind.DeviceLost, DdaCopyPlan.ClassifyReopenFailure(unchecked((int)0x887A0005), false));
        Assert.Equal(DdaFailureKind.UnsupportedFallback, DdaCopyPlan.ClassifyReopenFailure(unchecked((int)0x887A0004), false));

        // Fresh factory LUID matching separates cross-GPU (unsupported) from temporary output absence (not found).
        Assert.Equal(DdaAdapterMatch.Matched, DdaCopyPlan.MatchOutputAdapter(deviceLuid: 0x1001, outputAdapterLuid: 0x1001, outputFound: true));
        Assert.Equal(DdaAdapterMatch.DifferentAdapter, DdaCopyPlan.MatchOutputAdapter(deviceLuid: 0x1001, outputAdapterLuid: 0x2002, outputFound: true));
        Assert.Equal(DdaAdapterMatch.OutputNotFound, DdaCopyPlan.MatchOutputAdapter(deviceLuid: 0x1001, outputAdapterLuid: 0, outputFound: false));
    }
}
