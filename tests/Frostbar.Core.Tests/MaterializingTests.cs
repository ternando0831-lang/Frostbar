using Frostbar.Core.Dock;
using Frostbar.Core.Shell;

namespace Frostbar.Core.Tests;

public class MaterializingTests
{
    /// <summary>The Control Center and the Notification Center grew on this until 2026-11-20 (the user's "もっさり").</summary>
    static readonly Materializing Before = new(380, 0.6, 0.72, 1 / 2.6, 0.2, 0.55);

    /// <summary>The first moment (ms) from which the content is whole and the panel within 2% of its size for good.</summary>
    static double InPlace(Materializing g)
    {
        double at = double.NaN;
        for (int i = 0; i <= 1000; i++)
        {
            double t = i / 1000.0;
            bool ok = g.Content(t) >= 1 && Math.Abs(g.Scale(t) - 1) <= 0.02;
            if (!ok) at = double.NaN;
            else if (double.IsNaN(at)) at = t * g.Ms;
        }
        return at;
    }

    [Fact]
    public void A_panel_grows_from_its_start_with_nothing_shown_to_all_of_it_at_its_size()
    {
        foreach (var g in new[] { Materializing.Panel, Before })
        {
            Assert.Equal(g.From, g.Scale(0), 9);
            Assert.Equal(0, g.Glass(0));
            Assert.Equal(0, g.Content(0));
            Assert.Equal(1, g.Scale(1), 9);
            Assert.Equal(1, g.Glass(1));
            Assert.Equal(1, g.Presence(1), 9);
            Assert.Equal(1, g.Content(1));
            // Its glass ahead of its content all the way.
            for (int i = 0; i <= 100; i++) Assert.True(g.Glass(i / 100.0) >= g.Content(i / 100.0));
        }
    }

    [Fact]
    public void The_curve_before_is_the_one_the_fades_ran()
    {
        for (int i = 0; i <= 100; i++)
        {
            double t = i / 100.0;
            Assert.Equal(0.6 + 0.4 * DockMotion.Spring(t, 0.72), Before.Scale(t), 9);
            Assert.Equal(Math.Min(1, t * 2.6), Before.Glass(t), 9);
            Assert.Equal(Math.Clamp((t - 0.2) / 0.35, 0, 1), Before.Content(t), 9);
        }
    }

    [Fact]
    public void A_panels_words_are_whole_and_near_their_places_in_little_over_a_tenth_of_a_second()
    {
        // Before: 209 ms (its words faded in from 76 ms). Filmed on the Notification Center from the clock's press
        // (2026-11-20): its words in their places at 282 ms, still at 433.
        Assert.InRange(InPlace(Before), 200, 220);
        Assert.True(InPlace(Materializing.Panel) <= 120, $"{InPlace(Materializing.Panel):0} ms");
        // Seen from its first frame: some of its words already.
        Assert.True(Materializing.Panel.Content(17 / Materializing.Panel.Ms) > 0.15);
    }
}
