using Frostbar.Core.Shell;
using static Frostbar.Core.Shell.FullScreenRules;

namespace Frostbar.Core.Tests;

public sealed class FullScreenRulesTests
{
    const long WsPopup = unchecked((int)0x80000000);
    const long WsOverlappedWindow = 0x00CF0000;

    static CoverCandidate CuaOverlay(nint handle = 100) => new(
        Handle: handle,
        IsOwn: false,
        ClassName: "Cua.AgentCursorOverlay",
        Style: WsPopup,
        ExStyle: 0x080800A0,
        Zoomed: false,
        CoversMonitor: true,
        HasOwner: false);

    static CoverCandidate FullscreenGame(nint handle = 200) => new(
        Handle: handle,
        IsOwn: false,
        ClassName: "UnrealWindow",
        Style: WsPopup,
        ExStyle: 0,
        Zoomed: false,
        CoversMonitor: true,
        HasOwner: false);

    static CoverCandidate NormalApp(nint handle = 300, bool zoomed = false, long exStyle = 0) => new(
        Handle: handle,
        IsOwn: false,
        ClassName: "Chrome_WidgetWin_1",
        Style: WsOverlappedWindow,
        ExStyle: exStyle,
        Zoomed: zoomed,
        CoversMonitor: zoomed,
        HasOwner: false);

    [Theory]
    [InlineData(0x080800A0, true)] // Cua.AgentCursorOverlay: NOACTIVATE | LAYERED | TOOLWINDOW | TRANSPARENT
    [InlineData(0x080800A8, true)] // Cua.AgentCursorOverlay + TOPMOST
    [InlineData(0x000800A8, true)] // TOPMOST | LAYERED | TOOLWINDOW | TRANSPARENT
    [InlineData(WsExNoRedirectionBitmap | WsExTransparent, true)]
    [InlineData(WsExToolWindow | WsExNoActivate, true)]
    [InlineData(0, false)]
    [InlineData(WsExTopmost, false)]
    [InlineData(WsExLayered, false)]
    [InlineData(WsExToolWindow, false)]
    [InlineData(WsExTransparent, false)]
    [InlineData(WsExNoActivate, false)]
    public void Overlay_extended_styles_are_distinguished_from_normal_windows(long exStyle, bool expected) =>
        Assert.Equal(expected, IsOverlayExStyle(exStyle));

    [Theory]
    [InlineData(true, WsCaption, true)]
    [InlineData(true, WsOverlappedWindow, true)]
    [InlineData(true, WsPopup, false)]
    [InlineData(false, WsCaption, false)]
    public void Standard_maximized_requires_zoomed_and_caption(bool zoomed, long style, bool expected) =>
        Assert.Equal(expected, IsStandardMaximized(zoomed, style));

    [Fact]
    public void Cua_overlay_over_desktop_or_normal_apps_is_not_fullscreen()
    {
        var desktop = new CoverCandidate(1, false, "Progman", WsPopup, 0, false, true, false);
        Assert.Equal(0, FindFullscreenCover([CuaOverlay(), desktop]));
        Assert.Equal(0, FindFullscreenCover([CuaOverlay(), NormalApp(zoomed: false), desktop]));
        Assert.Equal(0, FindFullscreenCover([CuaOverlay(), NormalApp(zoomed: true), desktop]));
    }

    [Fact]
    public void Empty_or_shell_only_z_order_rejects_stale_explorer_claim()
    {
        var worker = new CoverCandidate(1, false, "WorkerW", WsPopup, 0, false, true, false);
        var staging = new CoverCandidate(2, false, "ForegroundStaging", WsPopup, 0, false, true, false);
        var taskView = new CoverCandidate(3, false, "XamlExplorerHostIslandWindow", WsPopup, 0, false, true, false);

        Assert.Equal(0, FindFullscreenCover([]));
        Assert.Equal(0, FindFullscreenCover([taskView, staging, worker]));
    }

    [Fact]
    public void Cua_overlay_over_real_borderless_fullscreen_game_still_detects_game()
    {
        var game = FullscreenGame(200);
        Assert.Equal(200, FindFullscreenCover([CuaOverlay(), game]));
    }

    [Fact]
    public void Own_small_chrome_does_not_block_real_fullscreen_but_own_full_overlay_does()
    {
        var ownBar = new CoverCandidate(10, true, "HwndWrapper", WsPopup, WsExTopmost | WsExToolWindow | WsExLayered, false, false, false);
        var ownAppGrid = new CoverCandidate(11, true, "HwndWrapper", WsPopup, WsExTopmost | WsExToolWindow, false, true, false);
        var game = FullscreenGame(200);

        Assert.Equal(200, FindFullscreenCover([CuaOverlay(), ownBar, game]));
        Assert.Equal(0, FindFullscreenCover([CuaOverlay(), ownAppGrid, game]));
    }

    [Fact]
    public void Foreground_normal_or_maximized_app_above_background_game_is_not_fullscreen()
    {
        var game = FullscreenGame(200);

        Assert.Equal(0, FindFullscreenCover([CuaOverlay(), NormalApp(300, zoomed: false), game]));
        Assert.Equal(0, FindFullscreenCover([CuaOverlay(), NormalApp(301, zoomed: true, exStyle: 0), game]));
        Assert.Equal(0, FindFullscreenCover([CuaOverlay(), NormalApp(302, zoomed: true, exStyle: WsExTopmost), game]));
    }

    [Fact]
    public void Small_topmost_helper_or_owned_dialog_does_not_hide_underlying_fullscreen_game()
    {
        var pip = new CoverCandidate(400, false, "Chrome_WidgetWin_1", WsPopup, WsExTopmost, false, false, false);
        var imeOrDialog = new CoverCandidate(401, false, "#32770", WsOverlappedWindow, 0, false, false, true);
        var game = FullscreenGame(200);

        Assert.Equal(200, FindFullscreenCover([CuaOverlay(), pip, game]));
        Assert.Equal(200, FindFullscreenCover([CuaOverlay(), imeOrDialog, game]));
    }

    [Fact]
    public void Invisible_alpha_layered_window_is_skipped()
    {
        var invisible = new CoverCandidate(500, false, "HiddenOverlay", WsPopup, WsExLayered | WsExTopmost, false, true, false, InvisibleAlpha: true);
        var game = FullscreenGame(200);

        Assert.Equal(CoverDecision.Skip, DecideCover(invisible));
        Assert.Equal(0, FindFullscreenCover([invisible]));
        Assert.Equal(200, FindFullscreenCover([invisible, game]));
    }
}
