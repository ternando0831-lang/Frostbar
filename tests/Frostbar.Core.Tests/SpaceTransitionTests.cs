using Frostbar.Core.Dock;
using Frostbar.Core.Shell;
using Frostbar.Core.Wm;

namespace Frostbar.Core.Tests;

public sealed class SpaceTransitionTests
{
    static readonly Guid D1 = Guid.Parse("11111111-1111-1111-1111-111111111111");
    static readonly Guid D2 = Guid.Parse("22222222-2222-2222-2222-222222222222");
    static readonly Guid D3 = Guid.Parse("33333333-3333-3333-3333-333333333333");
    static readonly Guid Unknown = Guid.Parse("99999999-9999-9999-9999-999999999999");

    [Fact]
    public void Direction_resolves_right_left_same_and_missing()
    {
        Guid[] order = [D1, D2, D3];
        Assert.Equal(1, SpaceTransitionPlan.Direction(order, D1, D2));
        Assert.Equal(1, SpaceTransitionPlan.Direction(order, D1, D3));
        Assert.Equal(-1, SpaceTransitionPlan.Direction(order, D2, D1));
        Assert.Equal(-1, SpaceTransitionPlan.Direction(order, D3, D1));
        Assert.Equal(0, SpaceTransitionPlan.Direction(order, D2, D2));
        Assert.Equal(0, SpaceTransitionPlan.Direction(order, Guid.Empty, D2));
        Assert.Equal(0, SpaceTransitionPlan.Direction(order, D1, Guid.Empty));
        Assert.Equal(0, SpaceTransitionPlan.Direction(order, D1, Unknown));
        Assert.Equal(0, SpaceTransitionPlan.Direction([], D1, D2));
    }

    [Fact]
    public void Direction_falls_back_to_live_order_when_registry_order_lags()
    {
        Guid[] laggingRegistry = [D1, D2];
        Guid[] liveComOrder = [D1, D2, D3];
        Assert.Equal(1, SpaceTransitionPlan.Direction(laggingRegistry, liveComOrder, D2, D3));
        Assert.Equal(-1, SpaceTransitionPlan.Direction(laggingRegistry, liveComOrder, D3, D1));
        // Primary order wins when both endpoints are already present there.
        Assert.Equal(-1, SpaceTransitionPlan.Direction([D2, D1], [D1, D2], D1, D2));
    }

    [Fact]
    public void Decide_chooses_slide_fade_or_none_by_settings_and_inputs()
    {
        Assert.Equal(SpaceTransitionKind.None, SpaceTransitionPlan.Decide(animationsEnabled: false, reduceMotion: false, direction: 1, hasOldFrame: true, hasNewFrame: true));
        Assert.Equal(SpaceTransitionKind.None, SpaceTransitionPlan.Decide(animationsEnabled: true, reduceMotion: false, direction: 1, hasOldFrame: false, hasNewFrame: true));
        Assert.Equal(SpaceTransitionKind.Fade, SpaceTransitionPlan.Decide(animationsEnabled: true, reduceMotion: true, direction: 1, hasOldFrame: true, hasNewFrame: true));
        Assert.Equal(SpaceTransitionKind.Fade, SpaceTransitionPlan.Decide(animationsEnabled: true, reduceMotion: false, direction: 0, hasOldFrame: true, hasNewFrame: true));
        Assert.Equal(SpaceTransitionKind.Fade, SpaceTransitionPlan.Decide(animationsEnabled: true, reduceMotion: false, direction: -1, hasOldFrame: true, hasNewFrame: false));
        Assert.Equal(SpaceTransitionKind.Slide, SpaceTransitionPlan.Decide(animationsEnabled: true, reduceMotion: false, direction: 1, hasOldFrame: true, hasNewFrame: true));
        Assert.Equal(SpaceTransitionKind.Slide, SpaceTransitionPlan.Decide(animationsEnabled: true, reduceMotion: false, direction: -1, hasOldFrame: true, hasNewFrame: true));
    }

    [Fact]
    public void Layout_scales_gap_by_dpi_and_handles_edge_inputs()
    {
        var right100 = SpaceTransitionPlan.Layout(1920, scale: 1.0, direction: 1);
        Assert.Equal(24, right100.GapPx);
        Assert.Equal(0, right100.OldX);
        Assert.Equal(1920, right100.GapX);
        Assert.Equal(1944, right100.NewX);
        Assert.Equal(-1944, right100.EndOffsetX);

        var left125 = SpaceTransitionPlan.Layout(2560, scale: 1.25, direction: -1);
        Assert.Equal(30, left125.GapPx);
        Assert.Equal(0, left125.OldX);
        Assert.Equal(-30, left125.GapX);
        Assert.Equal(-2590, left125.NewX);
        Assert.Equal(2590, left125.EndOffsetX);

        var scaled150 = SpaceTransitionPlan.Layout(3840, scale: 1.5, direction: 1);
        Assert.Equal(36, scaled150.GapPx);

        // Degenerate / boundary inputs clamp cleanly instead of throwing or producing zero gap.
        var badScale = SpaceTransitionPlan.Layout(1920, scale: double.NaN, direction: 1);
        Assert.Equal(24, badScale.GapPx);
        var tinyScale = SpaceTransitionPlan.Layout(1920, scale: 0.25, direction: 1);
        Assert.Equal(24, tinyScale.GapPx);
        var zeroWidth = SpaceTransitionPlan.Layout(-100, scale: 1.0, direction: 0);
        Assert.Equal(24, zeroWidth.GapPx);
        Assert.Equal(0, zeroWidth.GapX);
        Assert.Equal(24, zeroWidth.NewX);
        Assert.Equal(-24, zeroWidth.EndOffsetX);
    }

    [Fact]
    public void OverlayVerticalBounds_covers_below_top_pixel_and_never_triggers_fullscreen_detection()
    {
        // Always starts 1 px below monitorTop so Explorer never raises ABN_FULLSCREENAPP (ADR-004), while covering
        // behind transparent, auto-hiding, or disappearing menu bars (shell chrome is raised above the overlay).
        Assert.Equal((1, 1079), SpaceTransitionPlan.OverlayVerticalBounds(0, 1080));
        // Negative monitor coordinates (multi-monitor virtual space).
        Assert.Equal((-1079, 1079), SpaceTransitionPlan.OverlayVerticalBounds(-1080, 0));
        // Degenerate 1 px or inverted monitor yields zero height.
        Assert.Equal((0, 0), SpaceTransitionPlan.OverlayVerticalBounds(0, 1));
        Assert.Equal((100, 0), SpaceTransitionPlan.OverlayVerticalBounds(100, 100));
    }

    [Fact]
    public void IsPostSwitchFrame_rejects_pre_switch_frames_and_accepts_post_switch_immediately()
    {
        long switchAt = 100_000_000;
        // Frame generated BEFORE switch is rejected even if its frameId arrived after afterFrameId.
        Assert.False(SpaceTransitionPlan.IsPostSwitchFrame(frameId: 10, afterFrameId: 9, frameQpcTicks: switchAt - 50_000, switchCompletedQpcTicks: switchAt));
        // Frame generated AT the exact switch timestamp is rejected conservatively.
        Assert.False(SpaceTransitionPlan.IsPostSwitchFrame(frameId: 10, afterFrameId: 9, frameQpcTicks: switchAt, switchCompletedQpcTicks: switchAt));
        // Frame already generated AFTER switch is accepted immediately even when frameId == afterFrameId (0 ms wait).
        Assert.True(SpaceTransitionPlan.IsPostSwitchFrame(frameId: 9, afterFrameId: 9, frameQpcTicks: switchAt + 10_000, switchCompletedQpcTicks: switchAt));
        // When WGC QPC timestamp is unavailable (0), falls back to strictly newer frameId.
        Assert.False(SpaceTransitionPlan.IsPostSwitchFrame(frameId: 9, afterFrameId: 9, frameQpcTicks: 0, switchCompletedQpcTicks: switchAt));
        Assert.True(SpaceTransitionPlan.IsPostSwitchFrame(frameId: 10, afterFrameId: 9, frameQpcTicks: 0, switchCompletedQpcTicks: switchAt));
    }

    [Fact]
    public void NormalizeFrameQpcTicks_discards_non_positive_or_skewed_clocks()
    {
        long now = 500 * TimeSpan.TicksPerSecond;
        Assert.Equal(now - 10_000, SpaceTransitionPlan.NormalizeFrameQpcTicks(now - 10_000, now));
        Assert.Equal(0, SpaceTransitionPlan.NormalizeFrameQpcTicks(0, now));
        Assert.Equal(0, SpaceTransitionPlan.NormalizeFrameQpcTicks(-1, now));
        Assert.Equal(0, SpaceTransitionPlan.NormalizeFrameQpcTicks(now - SpaceTransitionPlan.MaxClockSkewTicks - 1, now));
        Assert.Equal(0, SpaceTransitionPlan.NormalizeFrameQpcTicks(now + SpaceTransitionPlan.MaxClockSkewTicks + 1, now));
    }

    [Fact]
    public void IsFreshDepartingFrame_rejects_stale_quiet_mode_and_unknown_frames()
    {
        long now = 500 * TimeSpan.TicksPerSecond;
        Assert.True(SpaceTransitionPlan.IsFreshDepartingFrame(now, now));
        Assert.True(SpaceTransitionPlan.IsFreshDepartingFrame(now - SpaceTransitionPlan.MaxDepartingFrameAgeTicks, now));
        // Quiet-mode (2 fps / up to 500 ms) or older than 50 ms is rejected so capture falls back to on-demand GDI.
        Assert.False(SpaceTransitionPlan.IsFreshDepartingFrame(now - SpaceTransitionPlan.MaxDepartingFrameAgeTicks - 1, now));
        Assert.False(SpaceTransitionPlan.IsFreshDepartingFrame(now - 250 * TimeSpan.TicksPerMillisecond, now));
        // Unknown (0), negative, or future timestamps are rejected.
        Assert.False(SpaceTransitionPlan.IsFreshDepartingFrame(0, now));
        Assert.False(SpaceTransitionPlan.IsFreshDepartingFrame(-1, now));
        Assert.False(SpaceTransitionPlan.IsFreshDepartingFrame(now + 1, now));
    }

    [Fact]
    public void PendingJumpGate_matches_switch_within_timeout_and_handles_clock_bounds_and_rearm()
    {
        var gate = new PendingSpaceJumpGate();
        Assert.False(gate.Arm(Guid.Empty, "Discord", nowMs: 1000));
        Assert.False(gate.HasPending);

        Assert.True(gate.Arm(D2, "Discord", nowMs: 1000));
        Assert.True(gate.HasPending);
        Assert.Equal(D2, gate.FromDesktop);

        // Same desktop or empty never matches.
        Assert.False(gate.MatchesSwitch(D2, nowMs: 1200));
        Assert.False(gate.MatchesSwitch(Guid.Empty, nowMs: 1200));
        // Clock going backwards is treated as expired.
        Assert.True(gate.IsExpired(nowMs: 999));
        Assert.False(gate.MatchesSwitch(D1, nowMs: 999));
        // Jump to another desktop within 3000 ms matches (including exact boundary).
        Assert.True(gate.MatchesSwitch(D1, nowMs: 1500));
        Assert.True(gate.MatchesSwitch(D3, nowMs: 1000 + SpaceTransitionPlan.PendingTimeoutMs));
        // Past 3000 ms expires.
        Assert.False(gate.MatchesSwitch(D1, nowMs: 1000 + SpaceTransitionPlan.PendingTimeoutMs + 1));
        Assert.True(gate.IsExpired(1000 + SpaceTransitionPlan.PendingTimeoutMs + 1));

        // Re-arming overwrites the prior desktop and timestamp.
        Assert.True(gate.Arm(D1, "Obsidian", nowMs: 9000));
        Assert.Equal(D1, gate.FromDesktop);
        Assert.Equal("Obsidian", gate.AppId);
        Assert.True(gate.MatchesSwitch(D2, nowMs: 9100));
    }

    [Fact]
    public void PendingJumpGate_cancels_only_on_same_desktop_and_preserves_after_desktop_switch()
    {
        var gate = new PendingSpaceJumpGate();
        gate.Arm(D2, "Chrome.AppId", nowMs: 5000);
        // Empty or mismatched appId never cancels.
        Assert.False(gate.CancelForApp("", D2));
        Assert.False(gate.CancelForApp(null, D2));
        Assert.False(gate.CancelForApp("Other.AppId", D2));
        Assert.True(gate.HasPending);

        // If Explorer already switched desktops to D1 before WindowTracker rebuilt, do NOT cancel the pending transition.
        Assert.False(gate.CancelForApp("Chrome.AppId", currentDesktop: D1));
        Assert.True(gate.HasPending);
        Assert.True(gate.MatchesSwitch(D1, nowMs: 5100));

        // On the launch desktop D2, a new window of the same app cancels the pending jump case-insensitively.
        Assert.True(gate.CancelForApp("chrome.appid", currentDesktop: D2));
        Assert.False(gate.HasPending);
        Assert.False(gate.MatchesSwitch(D1, nowMs: 5100));
    }

    [Fact]
    public void LaunchPlan_arms_cross_desktop_transition_for_all_external_launch_paths()
    {
        var away = new DockItem(DockItemKind.App, "pin:discord", "Discord", "Discord.AppId", @"C:\discord.lnk",
            Pinned: true,
            Windows: [new RunningWindow(101, "Discord.AppId", "Discord", @"C:\discord.exe", Minimized: false, Elsewhere: true)],
            Active: false);
        // AppGrid (AppsFolder), Stack / Recent / Shortcut, and direct Program all arm cross-desktop transition.
        foreach (var kind in new[] { LaunchKind.AppsFolder, LaunchKind.Shortcut, LaunchKind.Program })
        {
            var d = LaunchPlan.Decide(away, kind, bounce: true);
            Assert.True(d.ArmCrossDesktop);
            Assert.False(d.BringForward);
            Assert.False(d.Bounce);
            Assert.False(d.AddItem);
        }
        // Documents, folders, and URIs never arm.
        foreach (var kind in new[] { LaunchKind.Document, LaunchKind.Folder, LaunchKind.Uri })
            Assert.Equal(LaunchDecision.None, LaunchPlan.Decide(away, kind));
    }

    [Fact]
    public void MotionTable_space_transition_durations_match_spec()
    {
        Assert.Equal(340, MotionTable.SpaceSlide);
        Assert.Equal(180, MotionTable.SpaceFade);
    }
}
