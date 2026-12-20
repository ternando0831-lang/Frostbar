using System.Runtime.InteropServices;
using Frostbar.Platform.Infrastructure;
using Frostbar.Platform.Interop;

namespace Frostbar.Platform.Shell;

/// <summary>
/// Intercepts WM_QUERYENDSESSION and WM_ENDSESSION on every top-level window of the UI thread (Core's EndSession).
/// WPF's Application handles WM_QUERYENDSESSION on its hidden parking window by immediately calling Shutdown() before
/// WM_ENDSESSION arrives, so a cancelled sign-out/shutdown killed the shell and WPF also dropped Restart Manager's
/// ENDSESSION_CLOSEAPP flag (2026-10-16). Subclassing each top-level UI-thread window answers TRUE to
/// WM_QUERYENDSESSION without triggering WPF's premature shutdown, stays alive on WM_ENDSESSION(FALSE), and stops
/// cleanly on WM_ENDSESSION(TRUE). Made and disposed on the UI thread.
/// </summary>
public sealed class EndSessionWatch : IDisposable
{
    static readonly UIntPtr SubclassId = new(0x4D414345u); // "MACE"
    const long QueryMemoryMs = 120_000;

    readonly Native.HookProc _proc; // kept alive with this object
    readonly Native.SubclassProc _subProc;
    readonly HashSet<IntPtr> _subclassed = new();
    IntPtr _hook, _activeHwnd;
    long _queryAt = long.MinValue, _notifiedAt = long.MinValue;
    uint _query, _notifiedQuery;
    bool _inQuery, _ended, _disposed;

    /// <summary>WM_QUERYENDSESSION arrived (fired once per query burst; the shell answers TRUE and waits for WM_ENDSESSION).</summary>
    public event Action<uint>? Queried;
    /// <summary>WM_ENDSESSION arrived with wParam == 0: the user or another app cancelled sign-out/shutdown (the shell stays running).</summary>
    public event Action<uint>? Cancelled;
    /// <summary>WM_ENDSESSION arrived with wParam != 0: the session or app really ends (endFlags, preceding queryFlags if seen).</summary>
    public event Action<uint, uint?>? Ending;

    public EndSessionWatch()
    {
        _proc = OnSent;
        _subProc = OnSubclassed;
        uint tid = Native.GetCurrentThreadId();
        _hook = Native.SetWindowsHookEx(Native.WH_CALLWNDPROC, _proc, IntPtr.Zero, tid);
        if (_hook == IntPtr.Zero) Log.Warn($"end of session: no hook on the UI thread ({Marshal.GetLastWin32Error()}): Windows' shutting-down state decides alone");
        Native.EnumThreadWindows(tid, (h, _) => { Attach(h); return true; }, IntPtr.Zero);
    }

    /// <summary>The flags of the WM_QUERYENDSESSION sent to a window of this thread in the last 120 s, or null.</summary>
    // None seen: null (now minus long.MinValue overflowed, and the log said 0x00000000 for "not seen").
    public uint? QueryFlags => _queryAt != long.MinValue && Environment.TickCount64 - _queryAt < QueryMemoryMs ? _query : null;

    void Attach(IntPtr hwnd)
    {
        if (_disposed || hwnd == IntPtr.Zero || _subclassed.Contains(hwnd)) return;
        if ((Native.GetWindowLongPtr(hwnd, Native.GWL_STYLE).ToInt64() & Native.WS_CHILD) != 0) return;
        if (Native.SetWindowSubclass(hwnd, _subProc, SubclassId, UIntPtr.Zero)) _subclassed.Add(hwnd);
    }

    IntPtr OnSent(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && lParam != IntPtr.Zero && !_disposed)
        {
            try
            {
                // CWPSTRUCT: lParam, wParam, message, hwnd.
                uint msg = (uint)Marshal.ReadInt32(lParam, 2 * IntPtr.Size);
                if (msg == Native.WM_CREATE)
                {
                    IntPtr hwnd = Marshal.ReadIntPtr(lParam, 3 * IntPtr.Size);
                    Attach(hwnd);
                }
                else if (msg == Native.WM_QUERYENDSESSION)
                {
                    IntPtr hwnd = Marshal.ReadIntPtr(lParam, 3 * IntPtr.Size);
                    if (!_subclassed.Contains(hwnd))
                    {
                        _query = unchecked((uint)Marshal.ReadIntPtr(lParam).ToInt64());
                        _queryAt = Environment.TickCount64;
                    }
                }
            }
            catch (Exception) { } // nothing may leave a hook
        }
        return Native.CallNextHookEx(_hook, code, wParam, lParam);
    }

    IntPtr OnSubclassed(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr refData)
    {
        if (msg == Native.WM_NCDESTROY)
        {
            if (_subclassed.Remove(hwnd)) Native.RemoveWindowSubclass(hwnd, _subProc, SubclassId);
            return Native.DefSubclassProc(hwnd, msg, wParam, lParam);
        }
        if (msg == Native.WM_QUERYENDSESSION)
        {
            uint flags = unchecked((uint)lParam.ToInt64());
            long now = Environment.TickCount64;
            bool first = !_inQuery || flags != _notifiedQuery || now - _notifiedAt > 10_000;
            _query = flags;
            _queryAt = now;
            _inQuery = true;
            if (first)
            {
                _notifiedQuery = flags;
                _notifiedAt = now;
                try { Queried?.Invoke(flags); }
                catch (Exception ex) { Log.Warn("end of session: query listener failed", ex); }
            }
            return new IntPtr(1); // TRUE: allow sign-out/shutdown, wait for WM_ENDSESSION before stopping
        }
        if (msg == Native.WM_ENDSESSION)
        {
            bool ending = wParam != IntPtr.Zero;
            uint flags = unchecked((uint)lParam.ToInt64());
            if (!ending)
            {
                if (_inQuery)
                {
                    uint effective = flags != 0 ? flags : (QueryFlags ?? 0u);
                    _inQuery = false;
                    _queryAt = long.MinValue;
                    _notifiedAt = long.MinValue;
                    try { Cancelled?.Invoke(effective); }
                    catch (Exception ex) { Log.Warn("end of session: cancel listener failed", ex); }
                }
                return IntPtr.Zero;
            }
            if (!_ended)
            {
                _ended = true;
                _inQuery = false;
                uint? q = QueryFlags;
                _activeHwnd = hwnd;
                try { Ending?.Invoke(flags, q); }
                catch (Exception ex) { Log.Error("end of session: ending listener failed", ex); }
                finally
                {
                    _activeHwnd = IntPtr.Zero;
                    if (_disposed && _subclassed.Remove(hwnd) && Native.IsWindow(hwnd)) Native.RemoveWindowSubclass(hwnd, _subProc, SubclassId);
                }
            }
            return IntPtr.Zero;
        }
        return Native.DefSubclassProc(hwnd, msg, wParam, lParam);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_hook != IntPtr.Zero)
        {
            Native.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
        foreach (var hwnd in _subclassed.ToList())
        {
            if (hwnd == _activeHwnd) continue; // removed in OnSubclassed's finally as it unwinds
            if (Native.IsWindow(hwnd)) Native.RemoveWindowSubclass(hwnd, _subProc, SubclassId);
            _subclassed.Remove(hwnd);
        }
    }
}
