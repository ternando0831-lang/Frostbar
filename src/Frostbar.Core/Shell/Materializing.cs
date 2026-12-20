namespace Frostbar.Core.Shell;

/// <summary>
/// A panel of pieces of glass growing out of its menu bar item as it opens (macOS 27's materializing, the user's "B",
/// 2026-10-18): over <see cref="Ms"/>, its content scaled about the item from <see cref="From"/> on a spring of
/// <see cref="Damping"/>, its glass whole by <see cref="GlassBy"/> of the way (by its lens where it has one), and its
/// content faded in from <see cref="ContentFrom"/> to <see cref="ContentBy"/> of the way. The app's fades run it.
/// </summary>
public sealed record Materializing(double Ms, double From, double Damping, double GlassBy, double ContentFrom, double ContentBy)
{
    /// <summary>
    /// The Control Center's and the Notification Center's (2026-11-20, the user's "もっさり" and choice "C2", the Control
    /// Center "the same"): 250 ms from 0.7, its glass whole by a quarter of the way, its content coming with it (whole by
    /// 0.35). It was 380 ms from 0.6, its glass whole by 1/2.6 of the way and its content from 0.2 to 0.55 (76 to 209
    /// ms): filmed from a press on the clock (nc-appear, medians of five), nothing of the Notification Center showed for
    /// 82 ms, its words were in their places at 282 ms and it stood still at 433 ms; as tall as the screen lets it be,
    /// its bottom went some 230 DIPs on a spring from rest. With these: 75, 208 and 308 ms. The candidates filmed beside
    /// it: 250 ms from 0.85 (76, 193, 293) and 200 ms from 0.9 with its content by 0.3 (70, 172, 238).
    /// </summary>
    public static readonly Materializing Panel = new(MotionTable.MaterializeIn, 0.7, 0.72, 0.25, 0, 0.35);

    /// <summary>The content's scale <paramref name="t"/> of the way (0–1): <see cref="From"/>, a little past 1, exactly 1 at the end.</summary>
    public double Scale(double t) => From + (1 - From) * MotionTable.Spring(t, Damping);

    /// <summary>How much of its glass is in (0–1): faded in, or the share of its presence it comes by.</summary>
    public double Glass(double t) => t <= 0 ? 0 : GlassBy <= 0 || t >= GlassBy ? 1 : t / GlassBy;

    /// <summary>Its glass's presence by its lens (<see cref="LensPresence"/>): <see cref="Glass"/>, eased out.</summary>
    public double Presence(double t) => MotionTable.Out(Glass(t));

    /// <summary>Its content's opacity (0–1).</summary>
    public double Content(double t) => t <= ContentFrom ? 0 : t >= ContentBy ? 1 : (t - ContentFrom) / (ContentBy - ContentFrom);
}
