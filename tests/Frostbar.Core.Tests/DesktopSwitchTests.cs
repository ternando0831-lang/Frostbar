using Frostbar.Core.Wm;

namespace Frostbar.Core.Tests;

public sealed class DesktopSwitchTests
{
    [Fact]
    public void Switching_from_empty_desktop_to_a_desktop_with_windows_picks_the_top_window()
    {
        Assert.Equal(DesktopFrontAction.UseTopWindow,
            DesktopSwitchRules.PickFallback(hasCurrent: true, currentIsDesktop: true, currentAliveHere: false, hasTopWindowHere: true));
    }

    [Fact]
    public void Switching_between_two_empty_desktops_keeps_desktop_as_front()
    {
        Assert.Equal(DesktopFrontAction.KeepCurrent,
            DesktopSwitchRules.PickFallback(hasCurrent: true, currentIsDesktop: true, currentAliveHere: false, hasTopWindowHere: false));
    }

    [Fact]
    public void A_pinned_app_window_still_alive_here_stays_in_front()
    {
        Assert.Equal(DesktopFrontAction.KeepCurrent,
            DesktopSwitchRules.PickFallback(hasCurrent: true, currentIsDesktop: false, currentAliveHere: true, hasTopWindowHere: true));
    }

    [Fact]
    public void A_stale_app_from_another_desktop_falls_back_to_top_window_or_desktop()
    {
        Assert.Equal(DesktopFrontAction.UseTopWindow,
            DesktopSwitchRules.PickFallback(hasCurrent: true, currentIsDesktop: false, currentAliveHere: false, hasTopWindowHere: true));
        Assert.Equal(DesktopFrontAction.UseDesktop,
            DesktopSwitchRules.PickFallback(hasCurrent: true, currentIsDesktop: false, currentAliveHere: false, hasTopWindowHere: false));
        Assert.Equal(DesktopFrontAction.UseDesktop,
            DesktopSwitchRules.PickFallback(hasCurrent: false, currentIsDesktop: false, currentAliveHere: false, hasTopWindowHere: false));
    }

    [Fact]
    public void Menu_commands_act_only_on_desktop_or_windows_present_on_this_desktop()
    {
        Assert.True(DesktopSwitchRules.CanActOnFront(isDesktop: true, Presence.Elsewhere));
        Assert.True(DesktopSwitchRules.CanActOnFront(isDesktop: false, Presence.Here));
        Assert.False(DesktopSwitchRules.CanActOnFront(isDesktop: false, Presence.Elsewhere));
        Assert.False(DesktopSwitchRules.CanActOnFront(isDesktop: false, Presence.Hidden));
    }

    [Fact]
    public void Show_all_restores_only_live_windows_here_and_keeps_other_desktops_hidden()
    {
        var live = new HashSet<long> { 1, 2, 3 };
        var where = new Dictionary<long, Presence>
        {
            [1] = Presence.Here,
            [2] = Presence.Elsewhere,
            [3] = Presence.Hidden,
            [4] = Presence.Here, // destroyed
        };
        var (restore, keep) = DesktopSwitchRules.PartitionHidden([1L, 2L, 3L, 4L], live.Contains, h => where[h]);
        Assert.Equal([1L], restore);
        Assert.Equal([2L, 3L], keep);
    }

    [Fact]
    public void Desktop_change_tracker_deduplicates_ignores_empty_and_preserves_order()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var sequence = new Queue<Guid>([Guid.Empty, Guid.Empty, a, a, Guid.Empty, b, b, a]);
        Guid current = sequence.Dequeue();
        var seen = new List<Guid>();
        var tracker = new DesktopChangeTracker(() => current, seen.Add);

        while (sequence.Count > 0)
        {
            current = sequence.Dequeue();
            tracker.Poll();
        }

        Assert.Equal([a, b, a], seen);
    }
}
