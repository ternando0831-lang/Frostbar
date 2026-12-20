using Frostbar.Core.AppGrid;
using Frostbar.Core.Dock;

namespace Frostbar.Core.Wm;

/// <summary>
/// One band of a window drawn in the genie effect: the part of the window from <paramref name="From"/> to
/// <paramref name="To"/> across its depth (0 at its side away from the Dock, 1 at its side nearest it) drawn at
/// <paramref name="Dest"/> (screen pixels).
/// </summary>
public readonly record struct GenieStrip(double From, double To, Box Dest)
{
    /// <summary>
    /// The band's part of a <paramref name="width"/> × <paramref name="height"/> picture of the window (pixels in the
    /// picture): rows at the bottom Dock, columns on a side (its far side the right one for the left Dock).
    /// </summary>
    public Box Source(double width, double height, DockEdge edge) => edge switch
    {
        DockEdge.Left => new Box((1 - To) * width, 0, (To - From) * width, height),
        DockEdge.Right => new Box(From * width, 0, (To - From) * width, height),
        _ => new Box(0, From * height, width, (To - From) * height),
    };
}

/// <summary>
/// macOS's genie effect (2026-11-28, the user's "A ジニー" for both ways): a window minimized into the Dock is drawn as
/// bands across its depth; its sides bend into a funnel down to its Dock item's width, and it pours into the item
/// along it, its side nearest the Dock first. Brought back, the same run backwards. Worked out in the Dock's own frame
/// (along its row, and towards it), so the three edges share one shape. <c>m</c>: 0 the window as it is, 1 all of it
/// in the item. The shell draws each band as a DWM thumbnail of that part of the window (no warping: the funnel's
/// edges are steps one band high, <see cref="Strips"/> of them).
/// </summary>
public static class GenieMotion
{
    /// <summary>Bands: enough that the steps of the funnel's edges are a few pixels on a maximized window.</summary>
    public const int Strips = 64;

    /// <summary>The sides bend over this first share of the run (and stay bent).</summary>
    public const double BendEnd = 0.45;

    /// <summary>The pour into the item starts here: it overlaps the bending, as the bottom is pulled down while the sides still bend.</summary>
    public const double PourStart = 0.18;

    /// <summary>How far the side away from the Dock lags behind the side nearest it in the pour (a share of the pour).</summary>
    public const double Lag = 0.55;

    /// <summary>Rows of the mesh the shell draws: enough that its curved sides are smooth on a maximized window.</summary>
    public const int Rows = 128;

    /// <summary>The bands at <paramref name="m"/> (0–1). Bands thinner than a twentieth of a pixel are left out.</summary>
    public static List<GenieStrip> At(Box window, Box item, DockEdge edge, double m, int strips = Strips)
    {
        var shape = new Shape(window, item, edge, m);
        var list = new List<GenieStrip>(strips);
        double top = shape.Depth(0);
        for (int i = 0; i < strips; i++)
        {
            double v0 = (double)i / strips, v1 = (double)(i + 1) / strips, bottom = shape.Depth(v1);
            if (bottom - top >= 0.05)
            {
                var (l, r) = shape.Across((top + bottom) / 2);
                list.Add(new GenieStrip(v0, v1, Screen(l, r, top, bottom, edge)));
            }
            top = bottom;
        }
        return list;
    }

    /// <summary>
    /// The mesh's outline at <paramref name="m"/>: for each of <paramref name="rows"/> + 1 lines across the window, at
    /// depth i / rows from its side away from the Dock, the line's two ends on the screen. The first end lies at the
    /// start of the Dock's row (left at the bottom, the top on a side), the second at its end. A mesh between these
    /// lines, each drawn straight, gives the funnel smooth sides.
    /// </summary>
    public static (double X0, double Y0, double X1, double Y1)[] Outline(Box window, Box item, DockEdge edge, double m, int rows = Rows)
    {
        var shape = new Shape(window, item, edge, m);
        var ends = new (double, double, double, double)[rows + 1];
        for (int i = 0; i <= rows; i++)
        {
            double w = shape.Depth((double)i / rows);
            var (a, b) = shape.Across(w);
            var (x0, y0) = Point(a, w, edge);
            var (x1, y1) = Point(b, w, edge);
            ends[i] = (x0, y0, x1, y1);
        }
        return ends;
    }

    /// <summary>
    /// Where a point of the window's picture (<paramref name="across"/> 0–1 along the Dock's row, <paramref name="depth"/>
    /// 0–1 from its side away from the Dock) lies in the picture (0–1 across, 0–1 down).
    /// </summary>
    public static (double U, double V) Picture(double across, double depth, DockEdge edge) => edge switch
    {
        DockEdge.Left => (1 - depth, across),
        DockEdge.Right => (depth, across),
        _ => (across, depth),
    };

    readonly struct Shape
    {
        readonly double _u0, _u1, _w0, _w1, _su0, _su1, _sw0, _sw1, _bend, _pour, _span, _tail;

        public Shape(Box window, Box item, DockEdge edge, double m)
        {
            m = Math.Clamp(m, 0, 1);
            (_u0, _u1, _w0, _w1) = Canonical(window, edge);
            (_su0, _su1, _sw0, _sw1) = Canonical(item, edge);
            _bend = Smooth(m / BendEnd);
            _pour = Math.Clamp((m - PourStart) / (1 - PourStart), 0, 1);
            // From the window's far side to the item's, at least the window's own depth (no 1 px kink when overlapping).
            _span = Math.Max(Math.Max(1, _w1 - _w0), _sw0 - _w0);
            _tail = Smooth((_pour - Lag) / (1 - Lag));
        }

        /// <summary>The depth (towards the Dock) of the window's line at <paramref name="v"/> from its far side.</summary>
        public double Depth(double v) => Lerp(_w0 + v * (_w1 - _w0), _sw0 + v * (_sw1 - _sw0), Smooth((_pour - (1 - v) * Lag) / (1 - Lag)));

        /// <summary>The funnel's two sides along the Dock's row at depth <paramref name="w"/>.</summary>
        public (double from, double to) Across(double w)
        {
            double u = Math.Clamp(Math.Max((w - _w0) / _span, _tail), 0, 1);
            // Inflection shifted slightly towards the Dock (vase-like funnel, fuller near the window's far side).
            double f = Smooth(Math.Pow(u, 1.25));
            return (Lerp(_u0, Lerp(_u0, _su0, f), _bend), Lerp(_u1, Lerp(_u1, _su1, f), _bend));
        }
    }

    static (double X, double Y) Point(double u, double w, DockEdge edge) => edge switch
    {
        DockEdge.Left => (-w, u),
        DockEdge.Right => (w, u),
        _ => (u, w),
    };

    /// <summary>A box as (along from, along to, depth far, depth near): depth grows towards the Dock.</summary>
    static (double u0, double u1, double w0, double w1) Canonical(Box b, DockEdge edge) => edge switch
    {
        DockEdge.Left => (b.Y, b.Bottom, -b.Right, -b.X),
        DockEdge.Right => (b.Y, b.Bottom, b.X, b.Right),
        _ => (b.X, b.Right, b.Y, b.Bottom),
    };

    static Box Screen(double u0, double u1, double w0, double w1, DockEdge edge) => edge switch
    {
        DockEdge.Left => new Box(-w1, u0, w1 - w0, u1 - u0),
        DockEdge.Right => new Box(w0, u0, w1 - w0, u1 - u0),
        _ => new Box(u0, w0, u1 - u0, w1 - w0),
    };

    static double Lerp(double a, double b, double t) => a + (b - a) * t;
    static double Smooth(double t) { t = Math.Clamp(t, 0, 1); return t * t * (3 - 2 * t); }
}
