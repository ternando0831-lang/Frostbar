using Frostbar.Core.Dock;
using Xunit;

namespace Frostbar.Core.Tests;

public class AppIdsTests
{
    [Theory]
    [InlineData("Chrome.UserData.Profile1", "Chrome")]
    [InlineData("Chrome.UserData.Profile4", "Chrome")]
    [InlineData("Chrome.UserData.Default", "Chrome")]
    [InlineData("Brave.UserData.Profile1", "Brave")]
    [InlineData("MSEdge.UserData.Profile2", "MSEdge")]
    [InlineData("Chrome", "Chrome")]
    [InlineData("Chrome._crx_agimnaknmldooml.UserData.Profile4", "Chrome._crx_agimnaknmldooml.UserData.Profile4")]
    [InlineData("Brave._crx_abcd.UserData.Profile1", "Brave._crx_abcd.UserData.Profile1")]
    [InlineData(@"C:\Users\u\App.UserData.X\app.exe", @"C:\Users\u\App.UserData.X\app.exe")]
    [InlineData("", "")]
    public void NormalizeAppId_collapses_browser_profiles_without_touching_web_apps_or_paths(string raw, string expected) =>
        Assert.Equal(expected, AppIds.NormalizeAppId(raw));

    [Theory]
    [InlineData("Chrome._crx_agimnaknmldooml.UserData.Profile4", true)]
    [InlineData("Brave._crx_abcd.UserData.Profile1", true)]
    [InlineData("Chrome.UserData.Profile1", false)]
    [InlineData("Chrome", false)]
    [InlineData(null, false)]
    public void IsWebApp_detects_chromium_crx_apps(string? appId, bool expected) =>
        Assert.Equal(expected, AppIds.IsWebApp(appId));

    [Theory]
    [InlineData(@"C:\Windows\System32\ApplicationFrameHost.exe", true)]
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome_proxy.exe", true)]
    [InlineData(@"C:\Windows\explorer.exe", true)]
    [InlineData(@"C:\Windows\System32\conhost.exe", true)]
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe", false)]
    [InlineData(@"C:\Program Files\Blender Foundation\Blender 5.2\blender.exe", false)]
    [InlineData(null, false)]
    public void IsSharedHostExe_identifies_shared_hosts(string? exe, bool expected) =>
        Assert.Equal(expected, AppIds.IsSharedHostExe(exe));

    [Theory]
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe", @"c:\program files\google\chrome\application\CHROME.EXE", true)]
    [InlineData(@"C:\Program Files\Blender Foundation\Blender 5.2\blender-launcher.exe", @"C:\Program Files\Blender Foundation\Blender 5.2\blender.exe", true)]
    [InlineData(@"C:\Program Files\Blender Foundation\Blender 5.2\blender.exe", @"C:\Program Files\Blender Foundation\Blender 5.2\blender-launcher.exe", true)]
    [InlineData(@"C:\Users\u\AppData\Local\LINE\bin\LineLauncher.exe", @"C:\Users\u\AppData\Local\LINE\bin\current\LINE.exe", true)]
    [InlineData(@"C:\Users\u\AppData\Local\LINE\bin\current\LINE.exe", @"C:\Users\u\AppData\Local\LINE\bin\LineLauncher.exe", true)]
    [InlineData(@"C:\Program Files\Blender Foundation\Blender 4.3\blender-launcher.exe", @"C:\Program Files\Blender Foundation\Blender 5.2\blender.exe", false)]
    [InlineData(@"C:\Apps\Launcher.exe", @"C:\Apps\App.exe", false)]
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe", @"C:\Program Files\Google\Chrome\Application\chrome_proxy.exe", false)]
    public void SameProgram_matches_exact_and_launcher_pairs_only(string a, string b, bool expected) =>
        Assert.Equal(expected, AppIds.SameProgram(a, b));

    [Fact]
    public void Chrome_exe_pin_claims_Chrome_windows_and_tracks_active_here()
    {
        const string chromeExe = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
        PinnedApp[] pins = [new("pin:" + chromeExe, chromeExe, "Google Chrome", chromeExe, ExePath: chromeExe)];
        RunningWindow[] here = [new(101, "Chrome", "Google Chrome", chromeExe, false)];

        var items = DockModel.Build(pins, here, "Chrome", new List<string>(), "Apps", "Trash");
        var appItems = items.Where(i => i.Kind == DockItemKind.App).ToList();
        Assert.Single(appItems);
        Assert.Equal("pin:" + chromeExe, appItems[0].Key);
        Assert.Equal([101L], appItems[0].Windows.Select(w => w.Hwnd).ToArray());
        Assert.True(appItems[0].Running);
        Assert.True(appItems[0].Active);

        RunningWindow[] awayOnly = [new(102, "Chrome", "Google Chrome", chromeExe, false, Elsewhere: true)];
        var awayItems = DockModel.Build(pins, awayOnly, "Chrome", new List<string>(), "Apps", "Trash");
        var awayPin = Assert.Single(awayItems, i => i.Kind == DockItemKind.App);
        Assert.True(awayPin.Running);
        Assert.False(awayPin.Active);
    }

    [Fact]
    public void Chrome_exe_pin_does_not_absorb_chromium_PWA_sharing_chrome_exe()
    {
        const string chromeExe = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
        const string youtubeId = "Chrome._crx_agimnaknmldooml.UserData.Profile4";
        const string youtubeProxy = @"C:\Program Files\Google\Chrome\Application\chrome_proxy.exe";
        PinnedApp chromePin = new("pin:" + chromeExe, chromeExe, "Google Chrome", chromeExe, ExePath: chromeExe);
        RunningWindow browserWin = new(1, "Chrome", "Google Chrome", chromeExe, false);
        RunningWindow pwaWin = new(2, youtubeId, "YouTube", chromeExe, false);

        // Unpinned PWA stays its own running item even when both share chrome.exe.
        var unpinnedPwa = DockModel.Build([chromePin], [browserWin, pwaWin], youtubeId, new List<string>(), "Apps", "Trash");
        var apps = unpinnedPwa.Where(i => i.Kind == DockItemKind.App).ToList();
        Assert.Equal(2, apps.Count);
        Assert.Equal([1L], apps[0].Windows.Select(w => w.Hwnd).ToArray());
        Assert.False(apps[0].Active);
        Assert.Equal(youtubeId, apps[1].AppId);
        Assert.Equal([2L], apps[1].Windows.Select(w => w.Hwnd).ToArray());
        Assert.True(apps[1].Active);

        // Pinned PWA keeps its own window and is never claimed by the Chrome .exe pin.
        PinnedApp pwaPin = new("pin:" + youtubeId, youtubeId, "YouTube", @"shell:AppsFolder\" + youtubeId, ExePath: youtubeProxy);
        var pinnedBoth = DockModel.Build([chromePin, pwaPin], [browserWin, pwaWin], youtubeId, new List<string>(), "Apps", "Trash");
        var pinnedApps = pinnedBoth.Where(i => i.Kind == DockItemKind.App).ToList();
        Assert.Equal(2, pinnedApps.Count);
        Assert.Equal([1L], pinnedApps[0].Windows.Select(w => w.Hwnd).ToArray());
        Assert.Equal([2L], pinnedApps[1].Windows.Select(w => w.Hwnd).ToArray());
        Assert.True(pinnedApps[1].Active);
    }

    [Fact]
    public void Blender_exe_pin_and_launcher_AppsFolder_pin_both_claim_blender_windows()
    {
        const string blenderExe = @"C:\Program Files\Blender Foundation\Blender 5.2\blender.exe";
        const string launcherExe = @"C:\Program Files\Blender Foundation\Blender 5.2\blender-launcher.exe";
        const string explicitAumid = "BlenderFoundation.Blender5.2";
        RunningWindow[] windows = [new(11, explicitAumid, "Blender", blenderExe, false)];

        PinnedApp[] exePins = [new("pin:" + blenderExe, blenderExe, "Blender", blenderExe, ExePath: blenderExe)];
        var byExe = DockModel.Build(exePins, windows, explicitAumid, new List<string>(), "Apps", "Trash");
        var exeApps = byExe.Where(i => i.Kind == DockItemKind.App).ToList();
        Assert.Single(exeApps);
        Assert.Equal([11L], exeApps[0].Windows.Select(w => w.Hwnd).ToArray());
        Assert.True(exeApps[0].Active);

        const string launcherParsing = @"{6D809377-6AF0-444B-8957-A3773F02200E}\Blender Foundation\Blender 5.2\blender-launcher.exe";
        PinnedApp[] gridPins = [new("pin:" + launcherParsing, launcherParsing, "Blender 5.2", @"shell:AppsFolder\" + launcherParsing, ExePath: launcherExe)];
        var byGrid = DockModel.Build(gridPins, windows, explicitAumid, new List<string>(), "Apps", "Trash");
        var gridApps = byGrid.Where(i => i.Kind == DockItemKind.App).ToList();
        Assert.Single(gridApps);
        Assert.Equal([11L], gridApps[0].Windows.Select(w => w.Hwnd).ToArray());
        Assert.True(gridApps[0].Active);
    }

    [Fact]
    public void Shared_host_pins_never_fallback_match_unrelated_apps()
    {
        const string hostExe = @"C:\Windows\System32\ApplicationFrameHost.exe";
        PinnedApp[] pins = [new("pin:calc", "Calc.AppId", "Calculator", @"shell:AppsFolder\Calc.AppId", ExePath: hostExe)];
        RunningWindow[] windows = [new(21, "Settings.AppId", "Settings", hostExe, false)];

        var items = DockModel.Build(pins, windows, "Settings.AppId", new List<string>(), "Apps", "Trash");
        var apps = items.Where(i => i.Kind == DockItemKind.App).ToList();
        Assert.Equal(2, apps.Count);
        Assert.Empty(apps[0].Windows);
        Assert.Equal("Settings.AppId", apps[1].AppId);
        Assert.Equal([21L], apps[1].Windows.Select(w => w.Hwnd).ToArray());
    }

    [Fact]
    public void Duplicate_exe_pins_do_not_share_windows()
    {
        const string chromeExe = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
        PinnedApp[] pins =
        [
            new("pin:1", chromeExe, "Chrome 1", chromeExe, ExePath: chromeExe),
            new("pin:2", @"C:\Program Files\Google\Chrome\Application\CHROME.EXE", "Chrome 2", chromeExe, ExePath: chromeExe),
        ];
        RunningWindow[] windows = [new(31, "Chrome", "Google Chrome", chromeExe, false)];

        var items = DockModel.Build(pins, windows, "Chrome", new List<string>(), "Apps", "Trash");
        var apps = items.Where(i => i.Kind == DockItemKind.App).ToList();
        Assert.Equal(2, apps.Count);
        Assert.Equal([31L], apps[0].Windows.Select(w => w.Hwnd).ToArray());
        Assert.Empty(apps[1].Windows);
        Assert.False(apps[1].Running);
    }

    [Fact]
    public void Recent_and_launching_launcher_entries_do_not_duplicate_pinned_or_running_main_exe()
    {
        const string blenderExe = @"C:\Program Files\Blender Foundation\Blender 5.2\blender.exe";
        const string launcherExe = @"C:\Program Files\Blender Foundation\Blender 5.2\blender-launcher.exe";
        const string launcherId = "Blender.Launcher";

        PinnedApp pinnedMain = new("pin:" + blenderExe, blenderExe, "Blender", blenderExe, ExePath: blenderExe);
        PinnedApp startingLauncher = new("running:" + launcherId, launcherId, "Blender", @"shell:AppsFolder\" + launcherId, ExePath: launcherExe);
        PinnedApp recentLauncher = new("recent:" + launcherId, launcherId, "Blender", launcherExe, ExePath: launcherExe);

        // Launcher starting/recent entries are suppressed when main exe is pinned.
        var withPinned = DockModel.Build([pinnedMain], [], null, new List<string>(), "Apps", "Trash",
            recent: [recentLauncher], launching: [startingLauncher]);
        Assert.DoesNotContain(withPinned, i => i.Key == "running:" + launcherId || i.Key == "recent:" + launcherId);

        // Recent launcher entry is suppressed when main exe is already in the unpinned running section.
        RunningWindow runningMain = new(41, "BlenderFoundation.Blender5.2", "Blender", blenderExe, false);
        var withRunning = DockModel.Build([], [runningMain], null, new List<string>(), "Apps", "Trash",
            recent: [recentLauncher]);
        Assert.DoesNotContain(withRunning, i => i.Key == "recent:" + launcherId);
    }

    [Fact]
    public void Merging_fallback_window_groups_preserves_input_z_order()
    {
        const string appExe = @"C:\Apps\Multi\app.exe";
        PinnedApp[] pins = [new("pin:" + appExe, appExe, "App", appExe, ExePath: appExe)];
        RunningWindow[] windows =
        [
            new(1, "App.A", "App", appExe, false),
            new(2, "App.B", "App", appExe, false),
            new(3, "App.A", "App", appExe, false),
        ];

        var items = DockModel.Build(pins, windows, "App.B", new List<string>(), "Apps", "Trash");
        var pin = Assert.Single(items, i => i.Kind == DockItemKind.App);
        Assert.Equal([1L, 2L, 3L], pin.Windows.Select(w => w.Hwnd).ToArray());
        Assert.True(pin.Active);
    }

    [Fact]
    public void LaunchMatch_matches_launcher_pair_and_isolates_web_apps_and_shared_hosts()
    {
        const string blenderExe = @"C:\Program Files\Blender Foundation\Blender 5.2\blender.exe";
        const string launcherExe = @"C:\Program Files\Blender Foundation\Blender 5.2\blender-launcher.exe";
        const string chromeExe = @"C:\Program Files\Google\Chrome\Application\chrome.exe";
        const string youtubeId = "Chrome._crx_agimnaknmldooml.UserData.Profile4";
        const string hostExe = @"C:\Windows\System32\ApplicationFrameHost.exe";

        DockItem[] items =
        [
            new(DockItemKind.App, "pin:blender", "Blender.Main", "Blender", blenderExe, true, [], false),
            new(DockItemKind.App, "pin:chrome", "Chrome", "Chrome", chromeExe, true, [], false),
            new(DockItemKind.App, "pin:yt", youtubeId, "YouTube", @"shell:AppsFolder\" + youtubeId, true, [], false),
            new(DockItemKind.App, "pin:calc", "Calc.AppId", "Calculator", hostExe, true, [], false),
        ];

        string? ProgramOf(DockItem i) => i.Key == "pin:yt" ? chromeExe : i.Windows.FirstOrDefault()?.ExePath ?? i.LaunchTarget;

        Assert.Equal((0, LaunchMatchBy.Program), LaunchMatch.Find(items, "Blender.Launcher", launcherExe, ProgramOf));
        // PWA launch never collapses onto browser pin even with shared chrome.exe.
        Assert.Equal((2, LaunchMatchBy.AppId), LaunchMatch.Find(items, youtubeId, chromeExe, ProgramOf));
        Assert.Equal((-1, LaunchMatchBy.None), LaunchMatch.Find(items, "Chrome._crx_other.UserData.Profile4", chromeExe, ProgramOf));
        // Browser launch matches browser pin, never a PWA pin when browser pin is absent.
        Assert.Equal((-1, LaunchMatchBy.None), LaunchMatch.Find([items[2]], "Chrome", chromeExe, ProgramOf));
        // Shared host never cross-matches unrelated app.
        Assert.Equal((-1, LaunchMatchBy.None), LaunchMatch.Find(items, "Settings.AppId", hostExe, ProgramOf));
    }
}
