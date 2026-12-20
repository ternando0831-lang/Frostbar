namespace Frostbar.Core.Wm;

/// <summary>What <c>ForegroundTracker.OnDesktopChanged</c> does when GetForegroundWindow did not name an active app here.</summary>
public enum DesktopFrontAction { KeepCurrent, UseTopWindow, UseDesktop }

/// <summary>
/// Pure rules for virtual desktop transitions: front-app fallback, MenuBar command eligibility on the current desktop,
/// per-desktop Show All partitioning, and ordered deduplicated desktop-id tracking.
/// </summary>
public static class DesktopSwitchRules
{
    /// <summary>
    /// Chooses the front-app fallback after a virtual desktop switch when GetForegroundWindow did not yield an active
    /// app window on this desktop: keep Current only when it is a real non-minimized app window still on this desktop
    /// (e.g. pinned to all desktops); otherwise pick this desktop's topmost visible window (even if Current was the
    /// desktop on the previous empty desktop); otherwise fall back to the desktop (Finder/Explorer).
    /// </summary>
    public static DesktopFrontAction PickFallback(bool hasCurrent, bool currentIsDesktop, bool currentAliveHere, bool hasTopWindowHere)
    {
        if (hasCurrent && !currentIsDesktop && currentAliveHere) return DesktopFrontAction.KeepCurrent;
        if (hasTopWindowHere) return DesktopFrontAction.UseTopWindow;
        return hasCurrent && currentIsDesktop ? DesktopFrontAction.KeepCurrent : DesktopFrontAction.UseDesktop;
    }

    /// <summary>
    /// Whether a MenuBar command targeting the tracked front app may act on it on the current desktop: desktop
    /// commands always belong here; an app's window must currently be on this virtual desktop.
    /// </summary>
    public static bool CanActOnFront(bool isDesktop, Presence presence) => isDesktop || presence == Presence.Here;

    /// <summary>
    /// Partitions hidden windows for "Show All": restores only live windows on this virtual desktop and keeps live
    /// windows on other desktops so they can still be restored after returning there.
    /// </summary>
    public static (List<T> Restore, List<T> Keep) PartitionHidden<T>(IEnumerable<T> hidden, Func<T, bool> exists, Func<T, Presence> presence)
    {
        var restore = new List<T>();
        var keep = new List<T>();
        foreach (var h in hidden)
        {
            if (!exists(h)) continue;
            if (presence(h) == Presence.Here) restore.Add(h);
            else keep.Add(h);
        }
        return (restore, keep);
    }
}

/// <summary>
/// Tracks Explorer's current virtual desktop id and invokes <paramref name="onChanged"/> strictly in order under a
/// single lock whenever the id transitions to a different non-empty Guid.
/// </summary>
public sealed class DesktopChangeTracker
{
    readonly object _gate = new();
    readonly Func<Guid> _readCurrent;
    readonly Action<Guid> _onChanged;
    Guid _last;

    public DesktopChangeTracker(Func<Guid> readCurrent, Action<Guid> onChanged)
    {
        _readCurrent = readCurrent;
        _onChanged = onChanged;
        _last = readCurrent();
    }

    public bool Poll()
    {
        lock (_gate)
        {
            Guid now = _readCurrent();
            if (now == Guid.Empty || now == _last) return false;
            _last = now;
            _onChanged(now);
            return true;
        }
    }
}
