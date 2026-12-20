using System.Diagnostics;
using System.Windows.Threading;
using Frostbar.App.Common;
using Frostbar.Core.AppGrid;
using Frostbar.Core.Dock;
using Frostbar.Core.Shell;
using Frostbar.Core.Wm;
using Frostbar.Platform.Dwm;
using Frostbar.Platform.Infrastructure;
using Frostbar.Platform.Interop;
using Frostbar.Platform.Shell;
using Windows.UI.Composition;

namespace Frostbar.App.Dock;

/// <summary>
/// macOS's genie for windows the Dock brings back (2026-11-28, the user's "A ジニー" and "ジニーを本格的に"): the
/// window's still picture (<see cref="GenieRenderer"/>) poured out of its Dock item into its place (Core's GenieMotion)
/// in a click-through window of ours above everything, and only then the window itself restored, with Windows' own
/// animation off for it (DWMWA_TRANSITIONS_FORCEDISABLED, which another app's window takes: Lab S38–S39). The
/// picture fades off once the window shows under it. Without a picture in time, or with reduced motion, the window
/// comes back as before (Windows' animation out of the item). One run at a time.
/// </summary>
sealed class Genie : IDisposable
{
    /// <summary>Frames the Dock's picture shows under ours before ours fades (DWM draws a new thumbnail about 100 ms late).</summary>
    const int HandOverFrames = 7;

    readonly Dispatcher _ui;
    FrameClock? _frameClock;

    FrameClock Clock
    {
        get
        {
            if (_frameClock == null)
            {
                _frameClock = new FrameClock(_ui);
                _frameClock.Tick += _ => Step();
            }
            return _frameClock;
        }
    }
    readonly DisplaySteps _steps = new();
    readonly Dictionary<IntPtr, DispatcherTimer> _restoreTransitions = new();
    SurfaceFactory? _factory;
    GenieRenderer? _renderer;
    volatile Run? _run;

    /// <summary>Diagnostics: runs begun, the last one's account.</summary>
    public int Runs { get; private set; }
    public string Last { get; private set; } = "";
    public bool Busy => _run != null;
    public bool IsHandling(IntPtr hwnd) => _run is { } r && r.Hwnd == hwnd;
    /// <summary>Raised on the UI thread when a genie run begins (true) or ends (false).</summary>
    public event Action<bool>? BusyChanged;

    sealed class Run
    {
        public required IntPtr Hwnd;
        public required MonitorInfo Monitor;
        public required Box Frame, Item;
        public Box LandedItem;
        public required DockEdge Edge;
        public required Action BringBack;
        public Action<bool>? PictureAway;
        /// <summary>The item's place now (screen pixels): the Dock magnifies and closes up under the pointer while the genie runs.</summary>
        public Func<RECT?>? ItemNow;
        /// <summary>Into the Dock: whether what the Dock shows of the window there has come (its picture; its icon at once).</summary>
        public Func<bool>? Arrived;
        /// <summary>Into the Dock (a minimize); out of it otherwise.</summary>
        public bool Into;
        /// <summary>Into the Dock: whether the window has been seen minimized (an async minimize can take a moment to land).</summary>
        public bool SawMinimized;
        public CompositionWindow? Window;
        public SpriteVisual? Visual;
        public CompositionDrawingSurface? Surface;
        public RECT At;
        public int Frames, Shown;
        public double Fade = -1;
        public long Began, Pictured, Landed;
        public string Stage = "picture";
    }

    public Genie(Dispatcher ui)
    {
        _ui = ui;
        // Its clock (a thread of its own) is made at the first run: nothing of it in the Dock's start-up.
        // Its shaders compiled off the UI thread ahead of the first run, once start-up is over (ready some 1.7 s in, not
        // alongside it). Until then a window comes back as before.
        var later = new DispatcherTimer(TimeSpan.FromSeconds(3), DispatcherPriority.Background, (s, _) => { ((DispatcherTimer)s!).Stop(); GC.KeepAlive(GenieRenderer.Compiled); }, ui);
        later.Start();
    }

    /// <summary>
    /// Brings the minimized <paramref name="hwnd"/> back out of <paramref name="item"/> (its Dock item, screen pixels)
    /// on <paramref name="mon"/>, then runs <paramref name="bringBack"/> (it restores the window and brings it in front).
    /// False when there is no genie for it (the caller brings it back as before).
    /// </summary>
    public bool Restore(IntPtr hwnd, RECT item, DockEdge edge, MonitorInfo mon, Action bringBack, Action<bool>? pictureAway = null, Func<RECT?>? itemNow = null)
    {
        if (_run != null || !Native.IsIconic(hwnd) || Native.IsHungAppWindow(hwnd) || ReduceMotion.Calms("genie")) return false;
        if (!GenieRenderer.Compiled.IsCompletedSuccessfully) return false;
        var frame = RestoredFrame(hwnd, mon);
        if (frame is not { } f || f.Width < 8 || f.Height < 8) return false;
        try
        {
            UseFactory(mon);
            _renderer ??= new GenieRenderer(_factory!);
        }
        catch (Exception ex) { Log.Warn("genie: no renderer", ex); return false; }
        // Windows' own restore animation must stay off for it, or it plays after the genie's (another app's window takes
        // the attribute: Lab S38; one that refuses it comes back as before). On again a moment after the run.
        int off = 1;
        if (Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_TRANSITIONS_FORCEDISABLED, ref off, 4) != 0) { Log.Debug($"genie: window {hwnd}: its transitions stay on"); return false; }
        CancelRestoreTransitions(hwnd);
        var run = _run = new Run
        {
            Hwnd = hwnd, Monitor = mon, Frame = f, Item = new Box(item.Left, item.Top, item.Width, item.Height), Edge = edge, BringBack = bringBack,
            PictureAway = pictureAway, ItemNow = itemNow, Began = Stopwatch.GetTimestamp(),
        };
        BusyChanged?.Invoke(true);
        Runs++;
        _renderer.TakePicture(hwnd, _ui, ok =>
        {
            if (_run != run) return;
            if (!ok || !Native.IsIconic(hwnd)) { Finish(run, $"no picture{(ok ? " (no longer minimized)" : "")}", restoreTransitionsNow: true); if (Native.IsWindow(hwnd)) bringBack(); return; }
            run.Pictured = Stopwatch.GetTimestamp();
            // The picture is the window's frame as it was; restored maximized, the work area. Its size settles the frame.
            if (!Native.IsZoomed(hwnd) && (Placement(hwnd).Flags & Native.WPF_RESTORETOMAXIMIZED) == 0)
                run.Frame = run.Frame with { X = run.Frame.X + Math.Round((run.Frame.Width - _renderer!.PictureWidth) / 2), Width = _renderer.PictureWidth, Height = _renderer.PictureHeight };
            run.Item = Fitted(run.Item, run.Frame);
            if (!Begin(run)) { Finish(run, "no window", restoreTransitionsNow: true); if (Native.IsWindow(hwnd)) bringBack(); return; }
            run.PictureAway?.Invoke(true); // the Dock's picture leaves its slot as this one comes out of it
            run.Stage = "out";
            _steps.Begin();
            Clock.Start();
        });
        return true;
    }

    /// <summary>
    /// Minimizes the shown <paramref name="hwnd"/> into <paramref name="item"/> (where its Dock item will be): its picture
    /// is taken while it shows, laid over it, and only then <paramref name="minimize"/> runs (Windows' animation off for
    /// it: the window goes at once under its picture), and the picture pours into the item. For minimizes the shell
    /// makes (the Dock, the menu): one by the window's own title bar is known only once Windows' animation has begun
    /// (Lab S39), and keeps it. False when there is no genie for it (the caller minimizes as before).
    /// </summary>
    public bool Minimize(IntPtr hwnd, RECT item, DockEdge edge, MonitorInfo mon, Action minimize, Action<bool>? pictureAway = null, Func<RECT?>? itemNow = null, Func<bool>? arrived = null)
    {
        if (_run != null || Native.IsIconic(hwnd) || Native.IsHungAppWindow(hwnd) || ReduceMotion.Calms("genie")) return false;
        if (!GenieRenderer.Compiled.IsCompletedSuccessfully || !Native.IsWindowVisible(hwnd)) return false;
        var fb = Native.FrameBounds(hwnd);
        var f = new Box(fb.Left, fb.Top, fb.Right - fb.Left, fb.Bottom - fb.Top);
        var b = mon.Bounds;
        double cx = f.X + f.Width / 2, cy = f.Y + f.Height / 2;
        if (f.Width < 8 || f.Height < 8 || cx < b.Left || cx >= b.Right || cy < b.Top || cy >= b.Bottom) return false;
        try
        {
            UseFactory(mon);
            _renderer ??= new GenieRenderer(_factory!);
        }
        catch (Exception ex) { Log.Warn("genie: no renderer", ex); return false; }
        int off = 1;
        if (Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_TRANSITIONS_FORCEDISABLED, ref off, 4) != 0) { Log.Debug($"genie: window {hwnd}: its transitions stay on"); return false; }
        CancelRestoreTransitions(hwnd);
        var run = _run = new Run
        {
            Hwnd = hwnd, Monitor = mon, Frame = f, Item = new Box(item.Left, item.Top, item.Width, item.Height), Edge = edge, BringBack = minimize,
            PictureAway = pictureAway, ItemNow = itemNow, Arrived = arrived, Began = Stopwatch.GetTimestamp(), Into = true,
        };
        BusyChanged?.Invoke(true);
        Runs++;
        _renderer.TakePicture(hwnd, _ui, ok =>
        {
            if (_run != run) return;
            if (!ok || Native.IsIconic(hwnd)) { Finish(run, $"no picture{(ok ? " (minimized meanwhile)" : "")}", restoreTransitionsNow: true); if (Native.IsWindow(hwnd) && !Native.IsIconic(hwnd)) minimize(); return; }
            run.Pictured = Stopwatch.GetTimestamp();
            run.Item = Fitted(run.Item, run.Frame);
            if (!Begin(run, 0)) { Finish(run, "no window", restoreTransitionsNow: true); if (Native.IsWindow(hwnd) && !Native.IsIconic(hwnd)) minimize(); return; }
            // The picture is over the window: the window goes (at once, under it), and the Dock's own picture of it waits.
            run.PictureAway?.Invoke(true);
            minimize();
            run.Stage = "in";
            _steps.Begin();
            Clock.Start();
        });
        return true;
    }

    void UseFactory(MonitorInfo mon)
    {
        var next = SurfaceFactory.Shared(mon);
        if (_factory == next) return;
        if (_factory != null) _factory.DeviceReplaced -= Forget;
        _renderer?.Dispose();
        _renderer = null;
        _factory = next;
        _factory.DeviceReplaced += Forget;
    }

    void Forget()
    {
        if (_run is { } run) Abort(run, "device lost");
        _renderer?.Dispose();
        _renderer = null;
    }

    /// <summary>Our window over the frame and the item, the picture drawn at <paramref name="m"/> (1: in the item, 0: the window's place).</summary>
    bool Begin(Run run, double m = 1)
    {
        var mon = Monitors.Get(run.Monitor.Handle) ?? run.Monitor;
        var b = mon.Bounds;
        // Room round the item for it to move along the Dock's row as the Dock magnifies (three items either way).
        double reach = 3 * Math.Max(run.Item.Width, run.Item.Height);
        var room = run.Edge == DockEdge.Bottom ? run.Item with { X = run.Item.X - reach, Width = run.Item.Width + 2 * reach }
            : run.Item with { Y = run.Item.Y - reach, Height = run.Item.Height + 2 * reach };
        double l = Math.Min(run.Frame.X, room.X) - 2, t = Math.Min(run.Frame.Y, room.Y) - 2;
        double r = Math.Max(run.Frame.Right, room.Right) + 2, btm = Math.Max(run.Frame.Bottom, room.Bottom) + 2;
        var at = new RECT((int)Math.Max(b.Left, Math.Floor(l)), (int)Math.Max(b.Top, Math.Floor(t)), (int)Math.Min(b.Right, Math.Ceiling(r)), (int)Math.Min(b.Bottom, Math.Ceiling(btm)));
        // Not the whole monitor: Explorer takes a topmost window over all of it for a full-screen app (ADR-004).
        if (at.Left == b.Left && at.Top == b.Top && at.Right == b.Right && at.Bottom == b.Bottom) at = new RECT(at.Left, at.Top + 1, at.Right, at.Bottom);
        if (at.Width <= 0 || at.Height <= 0) return false;
        run.At = at;
        try
        {
            var c = Composition.Compositor;
            run.Surface = _renderer!.Surface(at.Width, at.Height);
            run.Visual = c.CreateSpriteVisual();
            run.Visual.Size = new System.Numerics.Vector2(at.Width, at.Height);
            var brush = c.CreateSurfaceBrush(run.Surface);
            brush.Stretch = CompositionStretch.None;
            brush.HorizontalAlignmentRatio = 0;
            brush.VerticalAlignmentRatio = 0;
            run.Visual.Brush = brush;
            if (!Draw(run, m)) return false;
            run.Window = new CompositionWindow(at, clickThrough: true);
            run.Window.SetRoot(run.Visual);
            run.Window.Show();
            run.Window.Move(at); // over the Dock too (topmost, raised last)
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ArgumentException or ObjectDisposedException)
        {
            Log.Warn("genie: its window", ex);
            return false;
        }
    }

    bool Draw(Run run, double m)
    {
        try
        {
            if (run.Surface == null || _renderer == null) return false;
            if (run.ItemNow?.Invoke() is { Width: > 0, Height: > 0 } now) run.Item = Fitted(new Box(now.Left, now.Top, now.Width, now.Height), run.Frame);
            var ends = GenieMotion.Outline(run.Frame, run.Item, run.Edge, m);
            for (int i = 0; i < ends.Length; i++)
                ends[i] = (ends[i].X0 - run.At.Left, ends[i].Y0 - run.At.Top, ends[i].X1 - run.At.Left, ends[i].Y1 - run.At.Top);
            return _renderer.Draw(run.Surface, run.At.Width, run.At.Height, ends, run.Edge);
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or ObjectDisposedException)
        {
            Log.Warn("genie: draw failed", ex);
            return false;
        }
    }

    /// <summary>Keeps the landed minimize picture aligned with its Dock item while the Dock magnifies during hand-over and fade.</summary>
    static void FollowItem(Run run)
    {
        if (!run.Into || run.Visual == null || run.ItemNow?.Invoke() is not { Width: > 0, Height: > 0 } now) return;
        var item = Fitted(new Box(now.Left, now.Top, now.Width, now.Height), run.Frame);
        float dx = (float)(item.X + item.Width / 2 - (run.LandedItem.X + run.LandedItem.Width / 2));
        float dy = (float)(item.Y + item.Height / 2 - (run.LandedItem.Y + run.LandedItem.Height / 2));
        run.Visual.Offset = new System.Numerics.Vector3(dx, dy, 0);
    }

    void Step()
    {
        if (_run is not { } run) { _frameClock?.Stop(); return; }
        if (!Native.IsWindow(run.Hwnd)) { Finish(run, "window gone", restoreTransitionsNow: true); return; }
        run.Frames++;
        // Above the Dock all along: the Dock raises itself over the other topmost windows as the front window changes
        // (ADR-009), and the picture's end in the item went under its plate (2026-11-28, genie-film).
        run.Window?.Move(run.At);
        switch (run.Stage)
        {
            case "in":
            {
                if (Native.IsIconic(run.Hwnd)) run.SawMinimized = true;
                else if (run.SawMinimized) { Finish(run, "restored meanwhile", restoreTransitionsNow: true); return; }
                double t = _steps.Next(MotionTable.Genie);
                if (!Draw(run, MotionTable.GenieIn(t))) { Finish(run, "drawing failed"); return; }
                if (t < 1) return;
                // In the item: the Dock's own picture of the window shows there now; ours goes a frame later.
                run.Landed = Stopwatch.GetTimestamp();
                run.LandedItem = run.Item;
                run.PictureAway?.Invoke(false);
                run.Stage = "handing";
                return;
            }
            case "handing":
                if (Native.IsIconic(run.Hwnd)) run.SawMinimized = true;
                else if (run.SawMinimized) { Finish(run, "restored meanwhile", restoreTransitionsNow: true); return; }
                FollowItem(run);
                // Ours fades once the Dock's own picture shows (the slot may still be opening), and a few frames more: DWM
                // draws a thumbnail it was just told to show some 100 ms later, and the slot stood empty that long when ours
                // went at once (2026-11-28, genie-film). Half a second at most.
                if (run.Arrived?.Invoke() != false) run.Shown++;
                if (run.Shown < HandOverFrames && Stopwatch.GetElapsedTime(run.Landed).TotalMilliseconds < 500) return;
                run.Stage = "fading";
                _steps.Begin();
                return;
            case "out":
            {
                if (!Native.IsIconic(run.Hwnd)) { Finish(run, "restored meanwhile", restoreTransitionsNow: true); return; }
                double t = _steps.Next(MotionTable.Genie);
                if (!Draw(run, 1 - MotionTable.GenieOut(t))) { Abort(run, "drawing failed"); return; }
                if (t < 1) return;
                // The window itself, under its picture: at once (Windows' animation off for it), then the picture fades.
                run.Landed = Stopwatch.GetTimestamp();
                Native.SetDwm(run.Hwnd, Native.DWMWA_TRANSITIONS_FORCEDISABLED, 1);
                run.BringBack();
                run.Stage = "landing";
                return;
            }
            case "landing":
                // Shown for two frames (its picture stays over it until then), or a second at most.
                if (!Native.IsIconic(run.Hwnd) && Native.IsWindowVisible(run.Hwnd)) run.Shown++;
                if (run.Shown < 3 && Stopwatch.GetElapsedTime(run.Landed).TotalMilliseconds < 1000) return;
                run.Stage = "fading";
                _steps.Begin();
                return;
            case "fading":
            {
                if (run.Into && run.SawMinimized && !Native.IsIconic(run.Hwnd)) { Finish(run, "restored meanwhile", restoreTransitionsNow: true); return; }
                FollowItem(run);
                double t = _steps.Next(MotionTable.GenieHandOver);
                if (run.Visual != null) run.Visual.Opacity = (float)(1 - MotionTable.Smooth(t));
                if (t >= 1) Finish(run, "done");
                return;
            }
        }
    }

    /// <summary>A run cut short: a window being brought back comes back at once (and a minimize still waiting on its picture completes).</summary>
    void Abort(Run run, string why, bool restoreTransitionsNow = false)
    {
        bool beforeMinimize = run.Into && run.Stage == "picture";
        Finish(run, why, restoreTransitionsNow || beforeMinimize);
        if (!run.Into && Native.IsWindow(run.Hwnd) && Native.IsIconic(run.Hwnd)) run.BringBack();
        else if (beforeMinimize && Native.IsWindow(run.Hwnd) && !Native.IsIconic(run.Hwnd)) run.BringBack();
    }

    void Finish(Run run, string how, bool restoreTransitionsNow = false)
    {
        bool cleared = _run == run;
        if (cleared) _run = null;
        _frameClock?.Stop();
        double ms(long t) => t == 0 ? -1 : Stopwatch.GetElapsedTime(run.Began).TotalMilliseconds - Stopwatch.GetElapsedTime(t).TotalMilliseconds;
        Last = $"{how}: {(run.Into ? "into" : "out")}, window 0x{run.Hwnd:X}, item {Rc(run.Item)}, frame {Rc(run.Frame)}, picture at {ms(run.Pictured):0} ms, landed at {ms(run.Landed):0} ms, {run.Frames} frames, edge {DockFrame.Name(run.Edge)}";
        Log.Debug("genie: " + Last);
        run.Window?.Dispose();
        if (run.Visual != null)
        {
            var brush = run.Visual.Brush;
            run.Visual.Brush = null;
            brush?.Dispose();
            run.Visual.Dispose();
        }
        run.Surface?.Dispose();
        _renderer?.ForgetPicture();
        run.PictureAway?.Invoke(false);
        if (restoreTransitionsNow) RestoreTransitionsNow(run.Hwnd);
        else ScheduleRestoreTransitions(run.Hwnd);
        if (cleared) BusyChanged?.Invoke(false);
    }

    void CancelRestoreTransitions(IntPtr hwnd)
    {
        if (_restoreTransitions.Remove(hwnd, out var timer)) timer.Stop();
    }

    void RestoreTransitionsNow(IntPtr hwnd)
    {
        CancelRestoreTransitions(hwnd);
        if (Native.IsWindow(hwnd)) Native.SetDwm(hwnd, Native.DWMWA_TRANSITIONS_FORCEDISABLED, 0);
    }

    void ScheduleRestoreTransitions(IntPtr hwnd)
    {
        CancelRestoreTransitions(hwnd);
        // Windows' own animations back for the window, once its restore is well past.
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(400), DispatcherPriority.Background, (s, _) =>
        {
            ((DispatcherTimer)s!).Stop();
            _restoreTransitions.Remove(hwnd);
            if (Native.IsWindow(hwnd)) Native.SetDwm(hwnd, Native.DWMWA_TRANSITIONS_FORCEDISABLED, 0);
        }, _ui);
        _restoreTransitions[hwnd] = timer;
        timer.Start();
    }

    static string Rc(Box b) => $"{b.X:0},{b.Y:0}-{b.Right:0},{b.Bottom:0}";

    /// <summary>
    /// The window's shape inside its Dock item, as the Dock draws a minimized window's picture there (the window's
    /// proportions, 6% of the item's side clear all round): the genie ends there, not squeezed into the square item.
    /// </summary>
    static Box Fitted(Box item, Box frame)
    {
        double room = 1 - 2 * 0.06, k = Math.Min(item.Width * room / frame.Width, item.Height * room / frame.Height);
        double w = frame.Width * k, h = frame.Height * k;
        return new Box(item.X + (item.Width - w) / 2, item.Y + (item.Height - h) / 2, w, h);
    }

    static Native.WINDOWPLACEMENT Placement(IntPtr hwnd)
    {
        var p = new Native.WINDOWPLACEMENT { Length = System.Runtime.InteropServices.Marshal.SizeOf<Native.WINDOWPLACEMENT>() };
        Native.GetWindowPlacement(hwnd, ref p);
        return p;
    }

    /// <summary>
    /// Where a minimized window's visible frame will be once restored (screen pixels): the work area of its monitor
    /// when it comes back maximized, else its normal place. That place is kept in workspace coordinates (from the
    /// primary monitor's work area); the invisible resize borders round it are taken off once the picture tells the
    /// frame's size. Null off <paramref name="mon"/> (the genie stays on the Dock's monitor).
    /// </summary>
    internal static Box? RestoredFrame(IntPtr hwnd, MonitorInfo mon)
    {
        var p = Placement(hwnd);
        var primary = Monitors.Primary();
        int dx = primary.Work.Left - primary.Bounds.Left, dy = primary.Work.Top - primary.Bounds.Top;
        var n = new RECT(p.Normal.Left + dx, p.Normal.Top + dy, p.Normal.Right + dx, p.Normal.Bottom + dy);
        int cx = (n.Left + n.Right) / 2, cy = (n.Top + n.Bottom) / 2;
        var b = mon.Bounds;
        if (cx < b.Left || cx >= b.Right || cy < b.Top || cy >= b.Bottom) return null;
        if ((p.Flags & Native.WPF_RESTORETOMAXIMIZED) != 0)
        {
            var actual = Monitors.Of(hwnd);
            if (actual != null && actual.Handle != mon.Handle) return null;
            return new Box(mon.Work.Left, mon.Work.Top, mon.Work.Width, mon.Work.Height);
        }
        return new Box(n.Left, n.Top, n.Width, n.Height);
    }

    /// <summary>Diagnostics.</summary>
    public object State() => new { runs = Runs, busy = Busy, stage = _run?.Stage, last = Last, renderer = _renderer != null, compiled = GenieRenderer.Compiled.IsCompletedSuccessfully };

    public void Dispose()
    {
        if (_run is { } run) Abort(run, "shell closing", restoreTransitionsNow: true);
        foreach (var (hwnd, timer) in _restoreTransitions.ToList())
        {
            timer.Stop();
            if (Native.IsWindow(hwnd)) Native.SetDwm(hwnd, Native.DWMWA_TRANSITIONS_FORCEDISABLED, 0);
        }
        _restoreTransitions.Clear();
        if (_factory != null) { _factory.DeviceReplaced -= Forget; _factory = null; }
        _frameClock?.Dispose();
        _renderer?.Dispose();
        _renderer = null;
    }
}
