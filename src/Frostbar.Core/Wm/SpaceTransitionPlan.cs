namespace Frostbar.Core.Wm;

/// <summary>How a virtual desktop transition renders once the target desktop is ready.</summary>
public enum SpaceTransitionKind
{
    /// <summary>No transition overlay (animations disabled or no captured source desktop).</summary>
    None,
    /// <summary>macOS Spaces two-screen horizontal slide with a black gap between desktops.</summary>
    Slide,
    /// <summary>Cross-fade in place (Reduce Motion, unknown desktop order, or destination capture unavailable).</summary>
    Fade,
}

/// <summary>Pixel geometry of the two-screen strip inside the transition overlay.</summary>
/// <param name="GapPx">Black Space gap width in physical pixels.</param>
/// <param name="OldX">Initial X offset of the departing desktop visual (always 0).</param>
/// <param name="GapX">Initial X offset of the black gap visual.</param>
/// <param name="NewX">Initial X offset of the arriving desktop visual.</param>
/// <param name="EndOffsetX">Target X translation of the strip container at the end of the slide.</param>
public readonly record struct SpaceStripLayout(int GapPx, int OldX, int GapX, int NewX, int EndOffsetX);

/// <summary>
/// Pure planning rules for virtual desktop transition animations (macOS Spaces style): slide direction from desktop
/// order, degradation from horizontal slide to fade or none, DPI-scaled strip geometry, and overlay vertical bounds
/// that keep the menu bar unobstructed and avoid full-monitor fullscreen flags (ADR-004).
/// </summary>
public static class SpaceTransitionPlan
{
    /// <summary>Black Space gap between adjacent desktops, in DIPs (matches macOS Spaces).</summary>
    public const int GapDip = 24;

    /// <summary>How long an armed snapshot waits for a single-instance app launch to jump desktops, in ms.</summary>
    public const int PendingTimeoutMs = 3000;

    /// <summary>How long to wait for a post-switch WGC frame before taking an on-demand GDI snapshot, in ms.</summary>
    public const int NewFrameTimeoutMs = 70;

    /// <summary>Hard safety timeout while waiting for an explicit desktop switch call to finish, in ms.</summary>
    public const int ExplicitHoldTimeoutMs = 1500;

    /// <summary>Maximum time to wait for a restored minimized target window to leave the iconic state before capturing, in ms.</summary>
    public const int RestoreWaitTimeoutMs = 120;

    /// <summary>Maximum age of a cached WGC frame usable for the departing desktop snapshot (50 ms; older frames fall back to on-demand GDI).</summary>
    public const long MaxDepartingFrameAgeTicks = 50 * TimeSpan.TicksPerMillisecond;

    /// <summary>Maximum allowed clock skew between WGC SystemRelativeTime and local QPC before falling back (5 s).</summary>
    public const long MaxClockSkewTicks = 5 * TimeSpan.TicksPerSecond;

    /// <summary>
    /// True when a departing WGC frame generated at <paramref name="frameQpcTicks"/> is fresh enough
    /// (within <see cref="MaxDepartingFrameAgeTicks"/> of <paramref name="nowQpcTicks"/>) to reuse without GDI BitBlt.
    /// Rejects stale quiet-mode (2 fps / up to 500 ms) frames and unknown timestamps (&lt;= 0).
    /// </summary>
    public static bool IsFreshDepartingFrame(long frameQpcTicks, long nowQpcTicks) =>
        frameQpcTicks > 0 && nowQpcTicks >= frameQpcTicks && nowQpcTicks - frameQpcTicks <= MaxDepartingFrameAgeTicks;

    /// <summary>
    /// Determines whether a captured WGC frame is guaranteed to have been generated AFTER the desktop switch completed.
    /// Uses 100 ns QPC timestamps (<c>Direct3D11CaptureFrame.SystemRelativeTime</c> vs local QPC) whenever available so
    /// frames queued before the switch are rejected and frames already captured after the switch are accepted without waiting.
    /// Falls back to strictly newer frame ids when timestamps are unavailable (&lt;= 0).
    /// </summary>
    public static bool IsPostSwitchFrame(long frameId, long afterFrameId, long frameQpcTicks, long switchCompletedQpcTicks)
    {
        if (frameQpcTicks > 0 && switchCompletedQpcTicks > 0)
            return frameQpcTicks > switchCompletedQpcTicks;
        return frameId > afterFrameId;
    }

    /// <summary>
    /// Converts a raw QueryPerformanceCounter timestamp (<c>Stopwatch.GetTimestamp()</c> or
    /// <c>DXGI_OUTDUPL_FRAME_INFO.LastPresentTime</c>) at <paramref name="frequency"/> Hz into 100 ns ticks
    /// matching <c>Direct3D11CaptureFrame.SystemRelativeTime.Ticks</c>. Returns 0 for non-positive inputs.
    /// </summary>
    public static long QpcToTicks(long rawQpc, long frequency)
    {
        if (rawQpc <= 0 || frequency <= 0) return 0;
        if (frequency == TimeSpan.TicksPerSecond) return rawQpc;
        return (long)((Int128)rawQpc * TimeSpan.TicksPerSecond / frequency);
    }

    /// <summary>
    /// Normalizes a WGC <c>SystemRelativeTime.Ticks</c> reading against the current local QPC ticks; returns 0 when
    /// the value is non-positive or diverges by more than <see cref="MaxClockSkewTicks"/> so callers fall back safely.
    /// </summary>
    public static long NormalizeFrameQpcTicks(long rawFrameQpcTicks, long nowQpcTicks) =>
        rawFrameQpcTicks > 0 && nowQpcTicks > 0 && Math.Abs(rawFrameQpcTicks - nowQpcTicks) <= MaxClockSkewTicks
            ? rawFrameQpcTicks
            : 0;

    /// <summary>
    /// Slide direction from <paramref name="from"/> to <paramref name="to"/> within <paramref name="order"/>:
    /// +1 when moving to a desktop on the right (strip slides left), -1 when moving left (strip slides right),
    /// or 0 when either desktop is empty, identical, or absent from <paramref name="order"/>.
    /// </summary>
    public static int Direction(IReadOnlyList<Guid> order, Guid from, Guid to)
    {
        if (order == null || from == Guid.Empty || to == Guid.Empty || from == to) return 0;
        int fromIndex = -1, toIndex = -1;
        for (int i = 0; i < order.Count; i++)
        {
            if (fromIndex < 0 && order[i] == from) fromIndex = i;
            if (toIndex < 0 && order[i] == to) toIndex = i;
            if (fromIndex >= 0 && toIndex >= 0) break;
        }
        if (fromIndex < 0 || toIndex < 0 || fromIndex == toIndex) return 0;
        return toIndex > fromIndex ? 1 : -1;
    }

    /// <summary>
    /// Resolves slide direction from <paramref name="primaryOrder"/> first, falling back to
    /// <paramref name="fallbackOrder"/> when a newly added desktop is not yet written to the registry list.
    /// </summary>
    public static int Direction(IReadOnlyList<Guid> primaryOrder, IReadOnlyList<Guid> fallbackOrder, Guid from, Guid to)
    {
        int dir = Direction(primaryOrder, from, to);
        return dir != 0 ? dir : Direction(fallbackOrder, from, to);
    }

    /// <summary>Chooses between horizontal slide, cross-fade fallback, or no animation.</summary>
    public static SpaceTransitionKind Decide(bool animationsEnabled, bool reduceMotion, int direction, bool hasOldFrame, bool hasNewFrame)
    {
        if (!animationsEnabled || !hasOldFrame) return SpaceTransitionKind.None;
        if (reduceMotion || direction == 0 || !hasNewFrame) return SpaceTransitionKind.Fade;
        return SpaceTransitionKind.Slide;
    }

    /// <summary>Computes pixel coordinates of the [Old | Gap | New] strip for a slide in <paramref name="direction"/>.</summary>
    public static SpaceStripLayout Layout(int widthPx, double scale, int direction)
    {
        int w = Math.Max(0, widthPx);
        double clampedScale = double.IsFinite(scale) && scale > 0.5 ? scale : 1.0;
        int gap = Math.Max(1, (int)Math.Round(GapDip * clampedScale));
        int stride = w + gap;
        return direction >= 0
            ? new SpaceStripLayout(gap, OldX: 0, GapX: w, NewX: stride, EndOffsetX: -stride)
            : new SpaceStripLayout(gap, OldX: 0, GapX: -gap, NewX: -stride, EndOffsetX: stride);
    }

    /// <summary>
    /// Computes the overlay's top Y and height in physical pixels: always starts 1 px below
    /// <paramref name="monitorTop"/> down to <paramref name="monitorBottom"/> so Explorer never treats the topmost
    /// overlay as a fullscreen application (ADR-004), while covering the area behind transparent, auto-hiding, or
    /// disappearing menu bars (the shell's MenuBar, Dynamic Island, and Dock are raised above the overlay).
    /// </summary>
    public static (int Top, int Height) OverlayVerticalBounds(int monitorTop, int monitorBottom)
    {
        if (monitorBottom <= monitorTop + 1) return (monitorTop, 0);
        int top = monitorTop + 1;
        return (top, monitorBottom - top);
    }
}

/// <summary>
/// Tracks an armed single-instance cross-desktop launch so only a desktop switch away from the launch desktop within
/// <see cref="SpaceTransitionPlan.PendingTimeoutMs"/> consumes the captured source snapshot.
/// </summary>
public sealed class PendingSpaceJumpGate
{
    public bool HasPending { get; private set; }
    public Guid FromDesktop { get; private set; }
    public string AppId { get; private set; } = "";
    public long StartedAtMs { get; private set; }

    /// <summary>Arms a pending launch on <paramref name="fromDesktop"/>; ignores empty desktop ids.</summary>
    public bool Arm(Guid fromDesktop, string? appId, long nowMs)
    {
        if (fromDesktop == Guid.Empty)
        {
            Clear();
            return false;
        }
        HasPending = true;
        FromDesktop = fromDesktop;
        AppId = appId ?? "";
        StartedAtMs = nowMs;
        return true;
    }

    /// <summary>True when the armed launch has outlived <paramref name="timeoutMs"/>.</summary>
    public bool IsExpired(long nowMs, long timeoutMs = SpaceTransitionPlan.PendingTimeoutMs)
    {
        if (!HasPending) return false;
        long elapsed = nowMs - StartedAtMs;
        return elapsed < 0 || elapsed > timeoutMs;
    }

    /// <summary>True when <paramref name="toDesktop"/> is a valid jump away from the armed desktop within the window.</summary>
    public bool MatchesSwitch(Guid toDesktop, long nowMs, long timeoutMs = SpaceTransitionPlan.PendingTimeoutMs) =>
        HasPending && toDesktop != Guid.Empty && toDesktop != FromDesktop && !IsExpired(nowMs, timeoutMs);

    /// <summary>
    /// Cancels the armed launch when a new window of the same app opens on the SAME desktop where the launch began.
    /// When <paramref name="currentDesktop"/> already differs from <see cref="FromDesktop"/>, Windows has already
    /// switched desktops (and WindowTracker simply rebuilt ahead of the registry notification), so the armed snapshot
    /// is preserved for the imminent transition.
    /// </summary>
    public bool CancelForApp(string? appId, Guid currentDesktop)
    {
        if (!HasPending || string.IsNullOrEmpty(AppId) || string.IsNullOrEmpty(appId)) return false;
        if (currentDesktop != Guid.Empty && currentDesktop != FromDesktop) return false;
        if (!string.Equals(AppId, appId, StringComparison.OrdinalIgnoreCase)) return false;
        Clear();
        return true;
    }

    /// <summary>Clears any armed launch state.</summary>
    public void Clear()
    {
        HasPending = false;
        FromDesktop = Guid.Empty;
        AppId = "";
        StartedAtMs = 0;
    }
}
