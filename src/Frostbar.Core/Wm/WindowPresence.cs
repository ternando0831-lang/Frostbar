namespace Frostbar.Core.Wm;

/// <summary>Where an app window is, for the Dock.</summary>
public enum Presence
{
    /// <summary>On this virtual desktop (not cloaked).</summary>
    Here,
    /// <summary>On another virtual desktop: the app runs, and bringing the window forward goes there.</summary>
    Elsewhere,
    /// <summary>Cloaked for another reason: not counted (an app's own cloak, a suspended Store app's frame).</summary>
    Hidden,
}

public static class WindowPresence
{
    /// <summary>DWMWA_CLOAKED's flags.</summary>
    public const int CloakedApp = 1, CloakedShell = 2, CloakedInherited = 4;

    /// <summary>
    /// A window cloaked by the shell (or not cloaked, e.g. minimized), not on the current desktop, with a desktop of
    /// its own, is on another desktop; any other cloaked window is not counted. Read on this PC (2026-10-15): a closed
    /// Settings app leaves a frame cloaked by the shell with an empty desktop id "on the current desktop", and the text
    /// input host's window has no desktop at all (GetWindowDesktopId fails with TYPE_E_ELEMENTNOTFOUND).
    /// </summary>
    /// <param name="cloaked">DWMWA_CLOAKED (0: not cloaked).</param>
    /// <param name="onCurrent">IsWindowOnCurrentVirtualDesktop, or null when it failed.</param>
    /// <param name="desktop">GetWindowDesktopId, or null when it failed.</param>
    public static Presence Of(int cloaked, bool? onCurrent, Guid? desktop)
    {
        bool elsewhere = onCurrent == false && desktop is { } d && d != Guid.Empty;
        if (cloaked == 0) return elsewhere ? Presence.Elsewhere : Presence.Here;
        if ((cloaked & CloakedShell) != 0 && elsewhere) return Presence.Elsewhere;
        return Presence.Hidden;
    }

    /// <summary>
    /// Whether a previously-foreground window may safely have focus restored to it (when closing Search, App Grid or
    /// Overview): only live, visible, non-minimized windows on this virtual desktop, so closing an overlay on an empty
    /// desktop never jumps back to a cloaked window on another desktop.
    /// </summary>
    public static bool CanRestoreFocus(bool exists, bool visible, bool iconic, Presence presence) =>
        exists && visible && !iconic && presence == Presence.Here;
}
