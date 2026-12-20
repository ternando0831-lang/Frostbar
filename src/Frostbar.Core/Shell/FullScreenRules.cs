namespace Frostbar.Core.Shell;

/// <summary>
/// Pure rules for deciding whether top-level windows represent a real fullscreen application rather than shell
/// surfaces, transparent click-through overlays, or standard maximized windows.
/// </summary>
public static class FullScreenRules
{
    public const long WsCaption = 0x00C00000;
    public const long WsExTopmost = 0x00000008;
    public const long WsExTransparent = 0x00000020;
    public const long WsExToolWindow = 0x00000080;
    public const long WsExLayered = 0x00080000;
    public const long WsExNoRedirectionBitmap = 0x00200000;
    public const long WsExNoActivate = 0x08000000;

    /// <summary>
    /// Shell window classes that cover the monitor without being fullscreen apps (desktop, taskbar, focus staging,
    /// Windows 10/11 Task View / Alt+Tab / virtual desktop switcher overlays).
    /// </summary>
    public static bool IsIgnoredShellClass(string? className) => className is
        "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "ForegroundStaging"
        or "MultitaskingViewFrame" or "XamlExplorerHostIslandWindow";

    /// <summary>
    /// Click-through or non-activating tool/HUD overlay extended styles (e.g. agent cursor overlays or GPU HUDs)
    /// that can span a monitor without representing an interactive fullscreen application.
    /// </summary>
    public static bool IsOverlayExStyle(long exStyle) =>
        ((exStyle & WsExTransparent) != 0 && (exStyle & (WsExLayered | WsExNoRedirectionBitmap | WsExNoActivate)) != 0)
        || (exStyle & (WsExToolWindow | WsExNoActivate)) == (WsExToolWindow | WsExNoActivate);

    /// <summary>Standard maximized window with a title bar, which covers the monitor only while bars are unreserved.</summary>
    public static bool IsStandardMaximized(bool zoomed, long style) =>
        zoomed && (style & WsCaption) == WsCaption;

    public enum CoverDecision { Skip, Fullscreen, NotFullscreen }

    public readonly record struct CoverCandidate(
        nint Handle,
        bool IsOwn,
        string? ClassName,
        long Style,
        long ExStyle,
        bool Zoomed,
        bool CoversMonitor,
        bool HasOwner,
        bool InvisibleAlpha = false);

    /// <summary>Evaluates one top-level Z-order entry against monitor fullscreen coverage rules.</summary>
    public static CoverDecision DecideCover(in CoverCandidate w)
    {
        if (w.InvisibleAlpha || IsIgnoredShellClass(w.ClassName) || IsOverlayExStyle(w.ExStyle))
            return CoverDecision.Skip;
        if (w.IsOwn)
            return w.CoversMonitor ? CoverDecision.NotFullscreen : CoverDecision.Skip;
        bool stdMax = IsStandardMaximized(w.Zoomed, w.Style);
        if (w.CoversMonitor && !stdMax)
            return CoverDecision.Fullscreen;
        bool topmost = (w.ExStyle & WsExTopmost) != 0;
        if (!w.CoversMonitor && !stdMax && (topmost || w.HasOwner))
            return CoverDecision.Skip;
        return CoverDecision.NotFullscreen;
    }

    /// <summary>
    /// Walks Z-order from top to bottom and returns the first real fullscreen window handle, or 0 if none backs the
    /// fullscreen claim above normal desktop/application windows.
    /// </summary>
    public static nint FindFullscreenCover(IEnumerable<CoverCandidate> zOrderTopToBottom)
    {
        foreach (var w in zOrderTopToBottom)
        {
            switch (DecideCover(w))
            {
                case CoverDecision.Skip: continue;
                case CoverDecision.Fullscreen: return w.Handle;
                case CoverDecision.NotFullscreen: return 0;
            }
        }
        return 0;
    }
}
