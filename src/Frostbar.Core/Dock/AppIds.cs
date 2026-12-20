namespace Frostbar.Core.Dock;

/// <summary>
/// Helpers for matching Dock pins, AppIDs, Chromium profile variants, and launcher/main executable pairs without
/// collapsing PWAs or shared host processes.
/// </summary>
public static class AppIds
{
    static readonly HashSet<string> SharedHostExes = new(StringComparer.OrdinalIgnoreCase)
    {
        "ApplicationFrameHost.exe",
        "WWAHost.exe",
        "chrome_proxy.exe",
        "msedge_proxy.exe",
        "brave_proxy.exe",
        "rundll32.exe",
        "dllhost.exe",
        "svchost.exe",
        "explorer.exe",
        "conhost.exe",
        "cmd.exe",
        "powershell.exe",
        "pwsh.exe",
        "java.exe",
        "javaw.exe",
        "python.exe",
        "pythonw.exe",
        "wscript.exe",
        "cscript.exe",
        "mshta.exe",
    };

    static readonly string[] LauncherSuffixes = ["-launcher", "_launcher", " launcher", "launcher"];

    /// <summary>Whether <paramref name="appId"/> identifies a packaged Chromium web app / PWA (<c>._crx_</c>).</summary>
    public static bool IsWebApp(string? appId) =>
        !string.IsNullOrEmpty(appId) && appId.Contains("._crx_", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Collapses per-profile Chromium AppIDs (for example <c>Chrome.UserData.Profile1</c> → <c>Chrome</c>) while
    /// keeping PWAs (<c>._crx_</c>) and file paths untouched.
    /// </summary>
    public static string NormalizeAppId(string appId)
    {
        if (string.IsNullOrEmpty(appId) || appId.Contains('\\') || appId.Contains('/') || IsWebApp(appId))
            return appId;
        int idx = appId.IndexOf(".UserData.", StringComparison.OrdinalIgnoreCase);
        return idx > 0 ? appId[..idx] : appId;
    }

    /// <summary>Whether <paramref name="exePath"/> names a shared host process shared across distinct apps.</summary>
    public static bool IsSharedHostExe(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return false;
        try
        {
            string name = Path.GetFileName(exePath.Trim().Trim('"'));
            return !string.IsNullOrEmpty(name) && SharedHostExes.Contains(name);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Returns the trimmed rooted <c>.exe</c> path when <paramref name="value"/> names one; otherwise <c>null</c>.</summary>
    public static string? ExePathOf(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        string s = value.Trim().Trim('"');
        if (!s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            return Path.IsPathRooted(s) ? s : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Whether two paths refer to the same program executable or a launcher/main executable pair in the same folder
    /// tree (such as <c>blender-launcher.exe</c> ↔ <c>blender.exe</c> or <c>LineLauncher.exe</c> ↔ <c>current\LINE.exe</c>).
    /// </summary>
    public static bool SameProgram(string? a, string? b)
    {
        if (LaunchMatch.SameFile(a, b)) return true;
        string? fa = TryFullPath(a), fb = TryFullPath(b);
        if (fa == null || fb == null) return false;
        if (!fa.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !fb.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            return false;
        return MatchesLauncher(fa, fb) || MatchesLauncher(fb, fa);
    }

    static bool MatchesLauncher(string launcherFullPath, string mainFullPath)
    {
        string launcherStem = Path.GetFileNameWithoutExtension(launcherFullPath);
        string mainStem = Path.GetFileNameWithoutExtension(mainFullPath);
        string? baseStem = StripLauncherSuffix(launcherStem);
        if (baseStem == null || !string.Equals(baseStem, mainStem, StringComparison.OrdinalIgnoreCase))
            return false;
        string? launcherDir = Path.GetDirectoryName(launcherFullPath);
        string? mainDir = Path.GetDirectoryName(mainFullPath);
        return !string.IsNullOrEmpty(launcherDir)
            && !string.IsNullOrEmpty(mainDir)
            && (string.Equals(launcherDir, mainDir, StringComparison.OrdinalIgnoreCase)
                || string.Equals(launcherDir, Path.GetDirectoryName(mainDir), StringComparison.OrdinalIgnoreCase));
    }

    static string? StripLauncherSuffix(string stem)
    {
        foreach (string suffix in LauncherSuffixes)
        {
            if (!stem.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) continue;
            string trimmed = stem[..^suffix.Length].Trim();
            return trimmed.Length > 0 ? trimmed : null;
        }
        return null;
    }

    static string? TryFullPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string s = path.Trim().Trim('"');
        try
        {
            return Path.IsPathRooted(s) ? Path.GetFullPath(s) : null;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}
