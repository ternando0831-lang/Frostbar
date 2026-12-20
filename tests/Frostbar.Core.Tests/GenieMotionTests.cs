using Frostbar.Core.AppGrid;
using Frostbar.Core.Dock;
using Frostbar.Core.Wm;
using Xunit;

namespace Frostbar.Core.Tests;

public class GenieMotionTests
{
    // A maximized window over a bottom Dock's item, and one on each side.
    static readonly Box Window = new(0, 30, 1600, 790), Item = new(1100, 834, 40, 26);
    static readonly Box SideWindow = new(100, 40, 900, 700), LeftItem = new(10, 400, 26, 40), RightItem = new(1564, 400, 26, 40);

    static void Covers(List<GenieStrip> strips, Box box, double tol = 0.01)
    {
        Assert.NotEmpty(strips);
        double minX = strips.Min(s => s.Dest.X), minY = strips.Min(s => s.Dest.Y), maxX = strips.Max(s => s.Dest.Right), maxY = strips.Max(s => s.Dest.Bottom);
        Assert.Equal(box.X, minX, tol);
        Assert.Equal(box.Y, minY, tol);
        Assert.Equal(box.Right, maxX, tol);
        Assert.Equal(box.Bottom, maxY, tol);
    }

    [Fact]
    public void At_the_start_the_bands_are_the_window()
    {
        var strips = GenieMotion.At(Window, Item, DockEdge.Bottom, 0);
        Assert.Equal(GenieMotion.Strips, strips.Count);
        Covers(strips, Window);
        Assert.All(strips, s => { Assert.Equal(Window.X, s.Dest.X, 6); Assert.Equal(Window.Width, s.Dest.Width, 6); });
        Assert.Equal(0, strips[0].From);
        Assert.Equal(1, strips[^1].To);
    }

    [Fact]
    public void At_the_end_all_of_it_is_in_the_item()
    {
        var strips = GenieMotion.At(Window, Item, DockEdge.Bottom, 1);
        Covers(strips, Item);
        Assert.All(strips, s => Assert.True(s.Dest.X >= Item.X - 1e-6 && s.Dest.Right <= Item.Right + 1e-6 && s.Dest.Y >= Item.Y - 1e-6 && s.Dest.Bottom <= Item.Bottom + 1e-6));
    }

    [Theory]
    [InlineData(0.1)]
    [InlineData(0.3)]
    [InlineData(0.5)]
    [InlineData(0.7)]
    [InlineData(0.9)]
    public void On_the_way_the_bands_follow_one_another_and_stay_between_the_window_and_the_item(double m)
    {
        var strips = GenieMotion.At(Window, Item, DockEdge.Bottom, m);
        for (int i = 1; i < strips.Count; i++)
        {
            Assert.True(strips[i].Dest.Y >= strips[i - 1].Dest.Bottom - 1e-6, $"band {i} over band {i - 1}");
            Assert.True(strips[i].From >= strips[i - 1].To - 1e-9);
        }
        double left = Math.Min(Window.X, Item.X), right = Math.Max(Window.Right, Item.Right);
        Assert.All(strips, s => Assert.True(s.Dest.X >= left - 1e-6 && s.Dest.Right <= right + 1e-6 && s.Dest.Y >= Window.Y - 1e-6 && s.Dest.Bottom <= Item.Bottom + 1e-6));
    }

    [Fact]
    public void The_side_nearest_the_Dock_reaches_the_item_first()
    {
        var strips = GenieMotion.At(Window, Item, DockEdge.Bottom, 0.5);
        var last = strips[^1].Dest;
        // Narrowed towards the item's width, and further down than the window's own bottom.
        Assert.True(last.Width < Window.Width * 0.5, $"near band {last.Width} wide");
        Assert.True(last.Bottom > Window.Bottom, $"near band ends at {last.Bottom}");
        // The far side has barely moved: the window pours in from its bottom.
        Assert.True(strips[0].Dest.Y - Window.Y < (Item.Y - Window.Y) * 0.25, $"far band at {strips[0].Dest.Y}");
    }

    [Fact]
    public void The_sides_bend_before_the_pour_has_gone_far()
    {
        var bent = GenieMotion.At(Window, Item, DockEdge.Bottom, GenieMotion.BendEnd);
        var top = bent[0].Dest;
        var near = bent[^1].Dest;
        Assert.Equal(Window.Width, top.Width, 0); // the top stays as wide
        Assert.True(near.Width < Window.Width - 100, $"near band {near.Width} wide");
    }

    [Theory]
    [InlineData(DockEdge.Left)]
    [InlineData(DockEdge.Right)]
    public void A_side_Dock_pours_sideways(DockEdge edge)
    {
        var item = edge == DockEdge.Left ? LeftItem : RightItem;
        Covers(GenieMotion.At(SideWindow, item, edge, 0), SideWindow);
        Covers(GenieMotion.At(SideWindow, item, edge, 1), item);
        var mid = GenieMotion.At(SideWindow, item, edge, 0.5);
        var near = mid[^1].Dest;
        // The band nearest the Dock is a column on the Dock's side, narrowed along the column (the height).
        Assert.True(near.Height < SideWindow.Height * 0.5, $"near band {near.Height} high");
        if (edge == DockEdge.Left) Assert.True(near.X < SideWindow.X, $"near band at {near.X}");
        else Assert.True(near.Right > SideWindow.Right, $"near band to {near.Right}");
    }

    [Fact]
    public void The_mesh_outline_starts_as_the_window_and_ends_in_the_item()
    {
        var start = GenieMotion.Outline(Window, Item, DockEdge.Bottom, 0, 8);
        Assert.Equal(9, start.Length);
        Assert.Equal((Window.X, Window.Y, Window.Right, Window.Y), start[0]);
        Assert.Equal((Window.X, Window.Bottom, Window.Right, Window.Bottom), start[^1]);
        Assert.Equal(Window.Y + Window.Height / 2, start[4].Y0, 6);
        var end = GenieMotion.Outline(Window, Item, DockEdge.Bottom, 1, 8);
        Assert.All(end, e =>
        {
            Assert.Equal(Item.X, e.X0, 6);
            Assert.Equal(Item.Right, e.X1, 6);
            Assert.InRange(e.Y0, Item.Y - 1e-6, Item.Bottom + 1e-6);
        });
    }

    [Theory]
    [InlineData(DockEdge.Left)]
    [InlineData(DockEdge.Right)]
    public void A_side_Docks_outline_runs_down_the_window(DockEdge edge)
    {
        var start = GenieMotion.Outline(SideWindow, edge == DockEdge.Left ? LeftItem : RightItem, edge, 0, 4);
        // Each line is a column: its ends at the window's top and bottom; the first line on the side away from the Dock.
        Assert.All(start, e => { Assert.Equal(SideWindow.Y, e.Y0, 6); Assert.Equal(SideWindow.Bottom, e.Y1, 6); Assert.Equal(e.X0, e.X1, 6); });
        Assert.Equal(edge == DockEdge.Left ? SideWindow.Right : SideWindow.X, start[0].X0, 6);
        Assert.Equal(edge == DockEdge.Left ? SideWindow.X : SideWindow.Right, start[^1].X0, 6);
    }

    [Fact]
    public void The_picture_is_read_from_the_side_away_from_the_Dock()
    {
        Assert.Equal((0.25, 0.75), GenieMotion.Picture(0.25, 0.75, DockEdge.Bottom));
        Assert.Equal((0.75, 0.25), GenieMotion.Picture(0.25, 0.75, DockEdge.Right));
        Assert.Equal((0.25, 0.25), GenieMotion.Picture(0.25, 0.75, DockEdge.Left));
    }

    [Fact]
    public void A_band_takes_its_own_part_of_the_picture()
    {
        var s = new GenieStrip(0.25, 0.5, default);
        Assert.Equal(new Box(0, 200, 1600, 200), s.Source(1600, 800, DockEdge.Bottom));
        Assert.Equal(new Box(400, 0, 400, 800), s.Source(1600, 800, DockEdge.Right)); // its far side the left one
        Assert.Equal(new Box(800, 0, 400, 800), s.Source(1600, 800, DockEdge.Left)); // its far side the right one
    }

    [Fact]
    public void Right_Dock_outline_pours_rightward_and_ends_in_the_item()
    {
        var mid = GenieMotion.Outline(SideWindow, RightItem, DockEdge.Right, 0.5, 16);
        Assert.Equal(17, mid.Length);
        for (int i = 0; i < mid.Length; i++)
        {
            Assert.Equal(mid[i].X0, mid[i].X1, 6);
            if (i > 0) Assert.True(mid[i].X0 >= mid[i - 1].X0 - 1e-6, $"line {i} before line {i - 1}");
            Assert.True(mid[i].Y1 >= mid[i].Y0 - 1e-6);
        }
        Assert.True(mid[^1].X0 > SideWindow.Right, $"near edge at {mid[^1].X0}");
        Assert.True(mid[^1].Y1 - mid[^1].Y0 < SideWindow.Height * 0.5, $"near height {mid[^1].Y1 - mid[^1].Y0}");

        var end = GenieMotion.Outline(SideWindow, RightItem, DockEdge.Right, 1, 16);
        Assert.All(end, e =>
        {
            Assert.Equal(RightItem.Y, e.Y0, 6);
            Assert.Equal(RightItem.Bottom, e.Y1, 6);
            Assert.InRange(e.X0, RightItem.X - 1e-6, RightItem.Right + 1e-6);
        });
    }

    [Fact]
    public void When_the_window_overlaps_or_passes_the_item_it_still_bends_smoothly_and_lands_in_the_item()
    {
        // Window extending behind an auto-hide bottom Dock (window depth > distance to item's top).
        var behind = new Box(0, 30, 1600, 870);
        Covers(GenieMotion.At(behind, Item, DockEdge.Bottom, 0), behind);
        Covers(GenieMotion.At(behind, Item, DockEdge.Bottom, 1), Item);

        // Extreme case: window's far edge is already past the item's far edge.
        var past = new Box(200, 840, 600, 60);
        var bent = GenieMotion.Outline(past, Item, DockEdge.Bottom, GenieMotion.BendEnd, 16);
        double maxStep = 0;
        for (int i = 1; i < bent.Length; i++)
        {
            double prevW = bent[i - 1].X1 - bent[i - 1].X0, curW = bent[i].X1 - bent[i].X0;
            Assert.True(double.IsFinite(prevW) && double.IsFinite(curW));
            maxStep = Math.Max(maxStep, Math.Abs(prevW - curW));
        }
        // Must not collapse across a single 1 px step.
        Assert.True(maxStep < (past.Width - Item.Width) * 0.3, $"sharp width jump {maxStep:0.0}");
        Covers(GenieMotion.At(past, Item, DockEdge.Bottom, 1), Item);

        // Out-of-range m values clamp cleanly.
        Covers(GenieMotion.At(Window, Item, DockEdge.Bottom, -0.5), Window);
        Covers(GenieMotion.At(Window, Item, DockEdge.Bottom, 1.5), Item);
    }

    [Fact]
    public void The_funnel_stays_fuller_near_the_far_side_and_narrows_toward_the_Dock()
    {
        var bent = GenieMotion.Outline(Window, Item, DockEdge.Bottom, GenieMotion.BendEnd, 32);
        // At halfway down the window, the vase curve keeps more than the linear midpoint width.
        var mid = bent[16];
        double midWidth = mid.X1 - mid.X0;
        Assert.True(midWidth > (Window.Width + Item.Width) / 2, $"mid width {midWidth:0.0}");
        for (int i = 1; i < bent.Length; i++)
            Assert.True((bent[i].X1 - bent[i].X0) <= (bent[i - 1].X1 - bent[i - 1].X0) + 1e-6);
    }
}
