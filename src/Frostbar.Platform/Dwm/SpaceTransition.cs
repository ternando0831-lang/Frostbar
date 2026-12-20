using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using Frostbar.Core.Shell;
using Frostbar.Core.Wm;
using Frostbar.Platform.Infrastructure;
using Frostbar.Platform.Interop;
using Frostbar.Platform.Shell;
using Frostbar.Platform.Wm;
using Windows.UI;
using Windows.UI.Composition;

namespace Frostbar.Platform.Dwm;

/// <summary>
/// macOS Spaces-style virtual desktop transition overlay driven natively by Windows.UI.Composition (DWM):
/// holds the departing desktop under the menu bar, Dynamic Island, and Dock while the destination desktop renders,
/// then slides both screens horizontally across a 24 DIP black gap (340 ms cubic ease-out,
/// <see cref="MotionTable.SpaceSlide"/>) or cross-fades in place (180 ms sine in-out,
/// <see cref="MotionTable.SpaceFade"/>) when Reduce Motion is enabled, desktop order is unknown, or the destination
/// snapshot could not be captured.
/// </summary>
public sealed class SpaceTransition : IDisposable
{
    readonly Dispatcher _ui;
    readonly PendingSpaceJumpGate _pendingGate = new();
    readonly Dictionary<IntPtr, int> _extraExcludeCounts = new();
    PendingSnapshot? _pending;
    ActiveRun? _active;
    SurfaceFactory? _watchedFactory;
    bool _disposed;

    /// <summary>Diagnostics: transitions started (slides + fades) and a summary of the last run.</summary>
    public int Played { get; private set; }
    public int Slides { get; private set; }
    public int Fades { get; private set; }
    public string Last { get; private set; } = "";

    public SpaceTransition(Dispatcher ui) => _ui = ui;

    /// <summary>Current QPC clock in 100 ns ticks, matching <c>Direct3D11CaptureFrame.SystemRelativeTime.Ticks</c>.</summary>
    public static long NowQpcTicks() => SpaceTransitionPlan.QpcToTicks(Stopwatch.GetTimestamp(), Stopwatch.Frequency);

    /// <summary>Handle returned by <see cref="BeginExplicitSwitch"/> to signal completion (or abort) once switching finishes.</summary>
    public sealed class ExplicitSwitchHandle : IDisposable
    {
        readonly SpaceTransition _owner;
        readonly ActiveRun _run;
        int _done;

        internal ExplicitSwitchHandle(SpaceTransition owner, ActiveRun run)
        {
            _owner = owner;
            _run = run;
        }

        /// <summary>
        /// Signals whether the desktop switch succeeded, optional fresh desktop order, the post-switch/post-foreground
        /// QPC timestamp, and an optional predicate that returns true once a restored minimized window is no longer iconic.
        /// </summary>
        public void Complete(bool switched, IReadOnlyList<Guid>? order = null, long switchCompletedQpcTicks = 0, Func<bool>? waitUntilReady = null)
        {
            if (Interlocked.Exchange(ref _done, 1) != 0) return;
            if (_owner._ui.CheckAccess()) _owner.FinishExplicitWait(_run, switched, order, switchCompletedQpcTicks, waitUntilReady);
            else if (!_owner._ui.HasShutdownStarted)
                _owner._ui.BeginInvoke(DispatcherPriority.Render, () => _owner.FinishExplicitWait(_run, switched, order, switchCompletedQpcTicks, waitUntilReady));
        }

        public void Dispose() => Complete(switched: false, order: null, switchCompletedQpcTicks: 0, waitUntilReady: null);
    }

    /// <summary>
    /// Re-raises the transition overlay above all app windows (including WS_EX_TOPMOST) and then raises shell chrome
    /// (MenuBar, Dynamic Island, Dock) above the overlay. UI thread.
    /// </summary>
    public void RaiseChrome()
    {
        if (!_disposed && _active is { } run) RaiseOverlayAndChrome(run);
    }

    /// <summary>
    /// Captures the current desktop before launching an app whose windows live only on another virtual desktop, so a
    /// single-instance jump back to that desktop immediately transitions from this snapshot. Temporarily excludes all
    /// shell chrome/popups from capture so neither Dock, MenuBar, Dynamic Island, nor AppGrid are baked into the slide.
    /// UI thread.
    /// </summary>
    public void ArmForLaunch(Guid fromDesktop, string appId, MonitorInfo mon, bool animationsEnabled,
        Func<IEnumerable<IntPtr>>? extraExcludeHandles = null, bool forceFreshCapture = false)
    {
        if (_disposed || !animationsEnabled || fromDesktop == Guid.Empty) return;
        DisposePending();
        bool abortedActive = _active != null;
        if (abortedActive)
        {
            AbortActive("superseded");
            SyncFactoryWatch();
        }
        var overlayRect = ComputeOverlayRect(mon);
        if (overlayRect.Width <= 0 || overlayRect.Height <= 0) return;
        SurfaceFactory factory;
        try { factory = SurfaceFactory.Shared(mon); }
        catch (Exception ex) { Log.Debug($"space transition: no surface factory for arm: {ex.Message}"); return; }

        CompositionDrawingSurface? surface;
        using (AcquireCaptureExclusion(extraExcludeHandles, out bool anyNewlyExcluded, out bool allVisibleExcluded))
        {
            if (!allVisibleExcluded)
            {
                Log.Debug("space transition: arm skipped because visible shell chrome could not be excluded from capture");
                return;
            }
            bool needsFlush = anyNewlyExcluded || forceFreshCapture || abortedActive;
            if (needsFlush) Native.DwmFlush();
            surface = CaptureScreen(factory, mon, overlayRect, allowLensFastPath: !needsFlush);
        }
        if (surface == null) return;
        if (!_pendingGate.Arm(fromDesktop, appId, Environment.TickCount64))
        {
            surface.Dispose();
            return;
        }
        LensCapture.Current?.WakeForTransition();
        var expiry = new DispatcherTimer(TimeSpan.FromMilliseconds(SpaceTransitionPlan.PendingTimeoutMs + 50), DispatcherPriority.Background, (_, _) =>
        {
            if (!_disposed && _pendingGate.IsExpired(Environment.TickCount64)) DisposePending();
        }, _ui);
        expiry.Start();
        _pending = new PendingSnapshot(factory, mon, overlayRect, surface, expiry);
        SyncFactoryWatch();
    }

    /// <summary>Discards any armed pending launch snapshot (e.g. when Mission Control opens or switches desktops). UI thread.</summary>
    public void CancelPending()
    {
        if (_disposed) return;
        DisposePending();
    }

    /// <summary>
    /// Discards a pending launch snapshot when a new window of the same app opens on the launch desktop.
    /// Preserves the snapshot when <paramref name="currentDesktop"/> already differs from the armed desktop. UI thread.
    /// </summary>
    public void CancelPendingForApp(string? appId, Guid currentDesktop)
    {
        if (_disposed || !_pendingGate.CancelForApp(appId, currentDesktop)) return;
        DisposePending();
    }

    /// <summary>
    /// Called as soon as Windows switches virtual desktops externally (e.g. a single-instance app activating its
    /// existing window on another desktop). Plays the transition if an armed launch snapshot matches. UI thread.
    /// </summary>
    public void OnExternalDesktopChanged(Guid toDesktop, long switchedQpcTicks, IReadOnlyList<Guid> primaryOrder,
        IReadOnlyList<Guid> fallbackOrder, bool animationsEnabled, Func<bool> reduceMotion, Action raiseChrome,
        Func<IEnumerable<IntPtr>>? extraExcludeHandles = null, Func<bool>? beforeOverlay = null, bool forceFreshCapture = false)
    {
        if (_disposed) return;
        if (_active is { WaitingExplicit: true }) return; // explicit switch owns this desktop change
        long now = Environment.TickCount64;
        if (_pending == null || !_pendingGate.MatchesSwitch(toDesktop, now))
        {
            if (_pendingGate.IsExpired(now)) DisposePending();
            return;
        }
        Guid fromDesktop = _pendingGate.FromDesktop;
        var pending = _pending;
        _pending = null;
        _pendingGate.Clear();
        pending.Expiry.Stop();

        if (!animationsEnabled || pending.Factory.IsDisposed)
        {
            pending.OldSurface.Dispose();
            SyncFactoryWatch();
            return;
        }

        bool closedExtra = beforeOverlay?.Invoke() == true;
        int direction = SpaceTransitionPlan.Direction(primaryOrder, fallbackOrder, fromDesktop, toDesktop);
        bool calm = reduceMotion();
        AbortActive("superseded");
        var exclusion = AcquireCaptureExclusion(extraExcludeHandles, out bool anyNewlyExcluded, out bool allVisibleExcluded);
        var run = CreateOverlayRun(pending.Factory, pending.Monitor, pending.OverlayRect, fromDesktop, toDesktop,
            pending.OldSurface, raiseChrome, exclusion, "single-instance", waitingExplicit: false, allVisibleExcluded);
        if (run == null)
        {
            exclusion.Dispose();
            pending.OldSurface.Dispose();
            SyncFactoryWatch();
            return;
        }
        _active = run;
        SyncFactoryWatch();
        // Unbroken safety timer from overlay creation through frame capture and playback.
        run.StartSafetyTimer(_ui, SpaceTransitionPlan.NewFrameTimeoutMs + (int)MotionTable.SpaceSlide + 300, () => Finish(run, "safety-timeout"));
        run.Direction = direction;
        // Overlay is already covering the screen; flush once if any shell UI was just closed or newly excluded so destination capture excludes it cleanly.
        if ((anyNewlyExcluded || forceFreshCapture || closedExtra) && !calm && direction != 0 && run.ExcludedFromCapture)
        {
            Native.DwmFlush();
            run.ExcludeAppliedQpcTicks = NowQpcTicks();
        }
        BeginTransitionPlayback(run, calm, Math.Max(switchedQpcTicks, run.ExcludeAppliedQpcTicks));
    }

    /// <summary>
    /// Captures and shows the departing desktop BEFORE calling an explicit desktop switch (e.g. Dock window list or
    /// Search window activation) so there is zero flash. Returns a handle whose <see cref="ExplicitSwitchHandle.Complete"/>
    /// starts the slide or fade once the switch finishes. UI thread.
    /// </summary>
    public ExplicitSwitchHandle? BeginExplicitSwitch(Guid fromDesktop, Guid toDesktop, MonitorInfo mon,
        bool animationsEnabled, Func<bool> reduceMotion, Action raiseChrome, Func<IReadOnlyList<Guid>> fallbackOrder,
        Func<IEnumerable<IntPtr>>? extraExcludeHandles = null, bool forceFreshCapture = false)
    {
        if (_disposed || !animationsEnabled || fromDesktop == Guid.Empty || toDesktop == Guid.Empty || fromDesktop == toDesktop)
            return null;
        DisposePending();
        AbortActive("superseded");
        var overlayRect = ComputeOverlayRect(mon);
        if (overlayRect.Width <= 0 || overlayRect.Height <= 0) return null;
        SurfaceFactory factory;
        try { factory = SurfaceFactory.Shared(mon); }
        catch (Exception ex) { Log.Debug($"space transition: no surface factory for explicit switch: {ex.Message}"); return null; }

        var exclusion = AcquireCaptureExclusion(extraExcludeHandles, out bool anyNewlyExcluded, out bool allVisibleExcluded);
        if (!allVisibleExcluded)
        {
            exclusion.Dispose();
            Log.Debug("space transition: explicit switch skipped because visible shell chrome could not be excluded from capture");
            return null;
        }
        CompositionDrawingSurface? oldSurface;
        long excludeAppliedQpc = 0;
        try
        {
            bool needsFlush = anyNewlyExcluded || forceFreshCapture;
            if (needsFlush)
            {
                Native.DwmFlush();
                excludeAppliedQpc = NowQpcTicks();
            }
            oldSurface = CaptureScreen(factory, mon, overlayRect, allowLensFastPath: !needsFlush);
        }
        catch
        {
            exclusion.Dispose();
            throw;
        }
        if (oldSurface == null)
        {
            exclusion.Dispose();
            return null;
        }

        LensCapture.Current?.WakeForTransition();
        var run = CreateOverlayRun(factory, mon, overlayRect, fromDesktop, toDesktop,
            oldSurface, raiseChrome, exclusion, "explicit", waitingExplicit: true, chromeExcluded: true);
        if (run == null)
        {
            exclusion.Dispose();
            oldSurface.Dispose();
            SyncFactoryWatch();
            return null;
        }
        run.ExcludeAppliedQpcTicks = excludeAppliedQpc;
        run.ReduceMotionCheck = reduceMotion;
        run.FallbackOrder = fallbackOrder;
        _active = run;
        SyncFactoryWatch();
        run.StartSafetyTimer(_ui, SpaceTransitionPlan.ExplicitHoldTimeoutMs, () => Finish(run, "explicit-timeout"));
        return new ExplicitSwitchHandle(this, run);
    }

    /// <summary>Aborts any active transition and drops any pending launch snapshot (e.g. display change or shutdown). UI thread.</summary>
    public void Abort()
    {
        DisposePending();
        AbortActive("abort");
        SyncFactoryWatch();
    }

    void FinishExplicitWait(ActiveRun run, bool switched, IReadOnlyList<Guid>? order, long switchCompletedQpcTicks, Func<bool>? waitUntilReady)
    {
        if (_disposed || _active != run || !run.WaitingExplicit) return;
        run.WaitingExplicit = false;
        if (!switched)
        {
            Finish(run, "cancelled");
            return;
        }
        // Re-assert overlay above any WS_EX_TOPMOST target window that ForceForeground just raised, then keep shell chrome on top.
        RaiseOverlayAndChrome(run);
        // Keep the safety timer continuously armed across restore wait, destination capture, and animation start.
        run.StartSafetyTimer(_ui, SpaceTransitionPlan.RestoreWaitTimeoutMs + SpaceTransitionPlan.NewFrameTimeoutMs + (int)MotionTable.SpaceSlide + 300,
            () => Finish(run, "safety-timeout"));
        IReadOnlyList<Guid> primary = order is { Count: > 0 } ? order : VirtualDesktops.Order();
        IReadOnlyList<Guid> fallback = run.FallbackOrder?.Invoke() ?? [];
        run.Direction = SpaceTransitionPlan.Direction(primary, fallback, run.FromDesktop, run.ToDesktop);
        bool calm = run.ReduceMotionCheck?.Invoke() ?? false;

        if (!calm && run.Direction != 0 && run.ExcludedFromCapture && waitUntilReady != null && !SafeReadyCheck(waitUntilReady))
        {
            long deadline = Environment.TickCount64 + SpaceTransitionPlan.RestoreWaitTimeoutMs;
            run.WaitTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(15), DispatcherPriority.Render, (_, _) =>
            {
                if (_disposed || _active != run || run.Animating) return;
                if (!SafeReadyCheck(waitUntilReady) && Environment.TickCount64 < deadline) return;
                run.StopWaiting();
                RaiseOverlayAndChrome(run);
                BeginTransitionPlayback(run, reduceMotion: false, Math.Max(NowQpcTicks(), run.ExcludeAppliedQpcTicks));
            }, _ui);
            run.WaitTimer.Start();
            return;
        }

        long minQpc = Math.Max(switchCompletedQpcTicks > 0 ? switchCompletedQpcTicks : NowQpcTicks(), run.ExcludeAppliedQpcTicks);
        BeginTransitionPlayback(run, calm, minQpc);
    }

    static bool SafeReadyCheck(Func<bool> check)
    {
        try { return check(); }
        catch (Exception) { return true; }
    }

    void BeginTransitionPlayback(ActiveRun run, bool reduceMotion, long switchCompletedQpcTicks)
    {
        try
        {
            // If WDA_EXCLUDEFROMCAPTURE failed, capturing the destination would read our own overlay (old desktop).
            if (!run.ExcludedFromCapture)
            {
                StartFade(run, "not-excluded");
                return;
            }
            // When Reduce Motion is on or desktop order is unknown, fade immediately without waiting for a new-desktop frame
            // (the real destination desktop is already live underneath our overlay).
            if (SpaceTransitionPlan.Decide(animationsEnabled: true, reduceMotion, run.Direction, hasOldFrame: true, hasNewFrame: true) == SpaceTransitionKind.Fade)
            {
                StartFade(run, reduceMotion ? "reduce-motion" : "unknown-order");
                return;
            }

            // Slide mode: acquire a guaranteed post-switch frame of the destination desktop.
            var lens = LensCapture.Current;
            if (lens != null && lens.IsCapturing(run.Monitor.Device))
            {
                var (afterId, latestQpc) = lens.LatestFrameInfo;
                // Already captured a frame composed AFTER the desktop switch & chrome exclusion completed: copy with 0 ms wait.
                if (SpaceTransitionPlan.IsPostSwitchFrame(afterId, afterId, latestQpc, switchCompletedQpcTicks))
                {
                    OnNewFrameReady(run, useLens: true, switchCompletedQpcTicks, afterId);
                    return;
                }
                lens.WakeForTransition();
                int fired = 0;
                void OnFrame(long id, long frameQpc)
                {
                    if (!SpaceTransitionPlan.IsPostSwitchFrame(id, afterId, frameQpc, switchCompletedQpcTicks)) return;
                    if (Interlocked.Exchange(ref fired, 1) != 0) return;
                    if (!_ui.HasShutdownStarted)
                        _ui.BeginInvoke(DispatcherPriority.Render, () => OnNewFrameReady(run, useLens: true, switchCompletedQpcTicks, afterId));
                }
                run.SubscribedLens = lens;
                run.FrameHandler = OnFrame;
                lens.FrameCaptured += OnFrame;
                var (curId, curQpc) = lens.LatestFrameInfo;
                if (SpaceTransitionPlan.IsPostSwitchFrame(curId, afterId, curQpc, switchCompletedQpcTicks) && Interlocked.Exchange(ref fired, 1) == 0)
                {
                    OnNewFrameReady(run, useLens: true, switchCompletedQpcTicks, afterId);
                    return;
                }
                run.WaitTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(SpaceTransitionPlan.NewFrameTimeoutMs), DispatcherPriority.Render, (_, _) =>
                {
                    if (Interlocked.Exchange(ref fired, 1) == 0) OnNewFrameReady(run, useLens: false, switchCompletedQpcTicks, afterId);
                }, _ui);
                run.WaitTimer.Start();
            }
            else
            {
                // No active WGC session: give DWM one refresh (~16 ms) to compose the new desktop, then BitBlt on demand.
                run.WaitTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Render, (_, _) =>
                {
                    OnNewFrameReady(run, useLens: false, switchCompletedQpcTicks, afterFrameId: -1);
                }, _ui);
                run.WaitTimer.Start();
            }
        }
        catch (Exception ex)
        {
            Log.Warn("space transition: playback setup failed", ex);
            Finish(run, "setup-error");
        }
    }

    void OnNewFrameReady(ActiveRun run, bool useLens, long minQpcTicks, long afterFrameId)
    {
        if (_disposed || _active != run || run.Animating) return;
        run.StopWaiting();
        CompositionDrawingSurface? newSurface = null;
        try
        {
            if (useLens) newSurface = TryCaptureViaLens(run.Factory, run.Monitor, run.OverlayRect, minQpcTicks, afterFrameId);
            newSurface ??= TryCaptureViaGdi(run.Factory, run.OverlayRect);

            var kind = SpaceTransitionPlan.Decide(animationsEnabled: true, reduceMotion: false, run.Direction, hasOldFrame: true, hasNewFrame: newSurface != null);
            if (kind == SpaceTransitionKind.Slide && newSurface != null) StartSlide(run, newSurface);
            else
            {
                newSurface?.Dispose();
                StartFade(run, "no-destination-frame");
            }
        }
        catch (Exception ex)
        {
            newSurface?.Dispose();
            Log.Warn("space transition: destination capture failed", ex);
            StartFade(run, "capture-error");
        }
    }

    void StartSlide(ActiveRun run, CompositionDrawingSurface newSurface)
    {
        run.Animating = true;
        try
        {
            var c = run.Factory.Compositor;
            var layout = SpaceTransitionPlan.Layout(run.OverlayRect.Width, run.Monitor.Scale, run.Direction);
            int w = run.OverlayRect.Width, h = run.OverlayRect.Height;

            run.NewSurface = newSurface;
            var newBrush = c.CreateSurfaceBrush(newSurface);
            newBrush.Stretch = CompositionStretch.None;
            newBrush.HorizontalAlignmentRatio = 0;
            newBrush.VerticalAlignmentRatio = 0;
            run.NewBrush = newBrush;

            var gapBrush = c.CreateColorBrush(Color.FromArgb(255, 0, 0, 0));
            run.GapBrush = gapBrush;

            var gapVisual = c.CreateSpriteVisual();
            gapVisual.Size = new Vector2(layout.GapPx, h);
            gapVisual.Offset = new Vector3(layout.GapX, 0, 0);
            gapVisual.Brush = gapBrush;
            run.GapVisual = gapVisual;

            var newVisual = c.CreateSpriteVisual();
            newVisual.Size = new Vector2(w, h);
            newVisual.Offset = new Vector3(layout.NewX, 0, 0);
            newVisual.Brush = newBrush;
            run.NewVisual = newVisual;

            run.Strip.Children.InsertAtTop(gapVisual);
            run.Strip.Children.InsertAtTop(newVisual);

            // Cubic bezier (1/3, 1, 2/3, 1) is mathematically identical to MotionTable.Out(t) = 1 - (1 - t)^3.
            var ease = c.CreateCubicBezierEasingFunction(new Vector2(1f / 3f, 1f), new Vector2(2f / 3f, 1f));
            var slide = c.CreateScalarKeyFrameAnimation();
            slide.InsertKeyFrame(0f, 0f);
            slide.InsertKeyFrame(1f, layout.EndOffsetX, ease);
            slide.Duration = TimeSpan.FromMilliseconds(MotionTable.SpaceSlide);
            run.Easing = ease;
            run.Animation = slide;

            var batch = c.CreateScopedBatch(CompositionBatchTypes.Animation);
            run.Batch = batch;
            batch.Completed += (_, _) => OnBatchCompleted(run);
            run.Strip.StartAnimation("Offset.X", slide);
            batch.End();

            RaiseOverlayAndChrome(run);
            run.StartSafetyTimer(_ui, (int)MotionTable.SpaceSlide + 160, () => Finish(run, "safety-timeout"));
            Played++;
            Slides++;
            Last = $"slide dir={run.Direction} gap={layout.GapPx}px ({run.Source})";
            Log.Debug($"space transition: {Last}, {w}x{h}, ready in {run.ElapsedMs} ms");
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException or ObjectDisposedException)
        {
            Log.Warn("space transition: slide start failed", ex);
            if (run.NewSurface == null) newSurface.Dispose();
            Finish(run, "slide-error");
        }
    }

    void StartFade(ActiveRun run, string reason)
    {
        run.Animating = true;
        try
        {
            var c = run.Factory.Compositor;
            // Approximates MotionTable.SineInOut within 0.002 across [0, 1].
            var ease = c.CreateCubicBezierEasingFunction(new Vector2(0.37f, 0f), new Vector2(0.63f, 1f));
            var fade = c.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0f, 1f);
            fade.InsertKeyFrame(1f, 0f, ease);
            fade.Duration = TimeSpan.FromMilliseconds(MotionTable.SpaceFade);
            run.Easing = ease;
            run.Animation = fade;

            var batch = c.CreateScopedBatch(CompositionBatchTypes.Animation);
            run.Batch = batch;
            batch.Completed += (_, _) => OnBatchCompleted(run);
            run.OldVisual.StartAnimation("Opacity", fade);
            batch.End();

            RaiseOverlayAndChrome(run);
            run.StartSafetyTimer(_ui, (int)MotionTable.SpaceFade + 160, () => Finish(run, "safety-timeout"));
            Played++;
            Fades++;
            Last = $"fade ({reason}, {run.Source})";
            Log.Debug($"space transition: {Last}, ready in {run.ElapsedMs} ms");
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException or ObjectDisposedException)
        {
            Log.Warn("space transition: fade start failed", ex);
            Finish(run, "fade-error");
        }
    }

    void OnBatchCompleted(ActiveRun run)
    {
        if (_ui.CheckAccess()) Finish(run, "completed");
        else if (!_ui.HasShutdownStarted)
            _ui.BeginInvoke(DispatcherPriority.Render, () => Finish(run, "completed"));
    }

    void Finish(ActiveRun run, string why)
    {
        if (_active != run) return;
        _active = null;
        run.Dispose();
        SyncFactoryWatch();
        if (why != "completed") Log.Debug($"space transition: ended ({why})");
    }

    void AbortActive(string why)
    {
        if (_active is not { } run) return;
        _active = null;
        run.Dispose();
        Log.Debug($"space transition: aborted ({why})");
    }

    void DisposePending()
    {
        _pendingGate.Clear();
        if (_pending is { } p)
        {
            _pending = null;
            p.Dispose();
        }
        SyncFactoryWatch();
    }

    void SyncFactoryWatch()
    {
        var want = _active?.Factory ?? _pending?.Factory;
        if (ReferenceEquals(want, _watchedFactory)) return;
        if (_watchedFactory != null)
        {
            _watchedFactory.DeviceReplaced -= OnDeviceLost;
            _watchedFactory.Disposed -= OnDeviceLost;
        }
        _watchedFactory = want;
        if (_watchedFactory != null)
        {
            _watchedFactory.DeviceReplaced += OnDeviceLost;
            _watchedFactory.Disposed += OnDeviceLost;
        }
    }

    void OnDeviceLost()
    {
        if (_disposed) return;
        Log.Debug("space transition: GPU device replaced or disposed; aborting overlay");
        Abort();
    }

    IDisposable AcquireCaptureExclusion(Func<IEnumerable<IntPtr>>? extraHandles, out bool anyNewlyExcluded, out bool allVisibleExcluded)
    {
        var backdropScope = WindowBackdrop.AcquireGlobalCaptureExclusion(out bool backdropNewly, out bool backdropAllOk);
        List<IntPtr>? acquiredExtras = null;
        bool extraNewly = false;
        bool extraAllOk = true;
        if (extraHandles != null)
        {
            foreach (var h in extraHandles())
            {
                if (h == IntPtr.Zero || !Native.IsWindow(h)) continue;
                if (acquiredExtras != null && acquiredExtras.Contains(h)) continue;
                _extraExcludeCounts.TryGetValue(h, out int count);
                if (count == 0)
                {
                    if (!Native.SetWindowDisplayAffinity(h, Native.WDA_EXCLUDEFROMCAPTURE))
                    {
                        if (Native.IsWindowVisible(h)) extraAllOk = false;
                        continue;
                    }
                    if (Native.IsWindowVisible(h)) extraNewly = true;
                }
                acquiredExtras ??= [];
                acquiredExtras.Add(h);
                _extraExcludeCounts[h] = count + 1;
            }
        }
        anyNewlyExcluded = backdropNewly || extraNewly;
        allVisibleExcluded = backdropAllOk && extraAllOk;
        return new CompositeExclusionScope(this, backdropScope, acquiredExtras);
    }

    void ReleaseExtraExclusions(List<IntPtr>? handles)
    {
        if (handles == null) return;
        foreach (var h in handles)
        {
            if (!_extraExcludeCounts.TryGetValue(h, out int count)) continue;
            if (count <= 1)
            {
                _extraExcludeCounts.Remove(h);
                if (Native.IsWindow(h)) Native.SetWindowDisplayAffinity(h, Native.WDA_NONE);
            }
            else _extraExcludeCounts[h] = count - 1;
        }
    }

    sealed class CompositeExclusionScope(SpaceTransition owner, IDisposable backdropScope, List<IntPtr>? extras) : IDisposable
    {
        int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            backdropScope.Dispose();
            owner.ReleaseExtraExclusions(extras);
        }
    }

    static void RaiseOverlayAndChrome(ActiveRun run)
    {
        Native.SetWindowPos(run.Window.Handle, Native.HWND_TOPMOST, 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        run.RaiseChrome();
    }

    static ActiveRun? CreateOverlayRun(SurfaceFactory factory, MonitorInfo mon, RECT overlayRect,
        Guid fromDesktop, Guid toDesktop, CompositionDrawingSurface oldSurface, Action raiseChrome,
        IDisposable captureExclusion, string source, bool waitingExplicit, bool chromeExcluded)
    {
        CompositionWindow? window = null;
        ContainerVisual? root = null;
        ContainerVisual? strip = null;
        InsetClip? clip = null;
        SpriteVisual? oldVisual = null;
        CompositionSurfaceBrush? oldBrush = null;
        try
        {
            var c = factory.Compositor;
            int w = overlayRect.Width, h = overlayRect.Height;
            root = c.CreateContainerVisual();
            root.Size = new Vector2(w, h);
            clip = c.CreateInsetClip();
            root.Clip = clip;

            strip = c.CreateContainerVisual();
            strip.Size = new Vector2(w, h);
            strip.Offset = Vector3.Zero;
            root.Children.InsertAtTop(strip);

            oldBrush = c.CreateSurfaceBrush(oldSurface);
            oldBrush.Stretch = CompositionStretch.None;
            oldBrush.HorizontalAlignmentRatio = 0;
            oldBrush.VerticalAlignmentRatio = 0;

            oldVisual = c.CreateSpriteVisual();
            oldVisual.Size = new Vector2(w, h);
            oldVisual.Offset = Vector3.Zero;
            oldVisual.Brush = oldBrush;
            strip.Children.InsertAtTop(oldVisual);

            window = new CompositionWindow(overlayRect, clickThrough: true);
            // Exclude the overlay from capture BEFORE showing it so WGC (LensCapture) and GDI BitBlt read the live
            // destination desktop underneath instead of capturing our frozen departing snapshot.
            bool overlayExcluded = Native.SetWindowDisplayAffinity(window.Handle, Native.WDA_EXCLUDEFROMCAPTURE);
            if (!overlayExcluded) Log.Warn($"space transition: SetWindowDisplayAffinity failed (err {Marshal.GetLastWin32Error()}); falling back to fade");
            bool excluded = overlayExcluded && chromeExcluded;
            window.SetRoot(root);
            window.Show();
            var run = new ActiveRun(factory, mon, overlayRect, fromDesktop, toDesktop, window, root, clip, strip,
                oldVisual, oldSurface, oldBrush, raiseChrome, captureExclusion, source, waitingExplicit, excluded);
            RaiseOverlayAndChrome(run);
            return run;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException or ObjectDisposedException)
        {
            Log.Warn("space transition: overlay creation failed", ex);
            window?.Dispose();
            oldVisual?.Dispose();
            oldBrush?.Dispose();
            strip?.Dispose();
            clip?.Dispose();
            root?.Dispose();
            return null;
        }
    }

    static RECT ComputeOverlayRect(MonitorInfo mon)
    {
        var (top, height) = SpaceTransitionPlan.OverlayVerticalBounds(mon.Bounds.Top, mon.Bounds.Bottom);
        return new RECT(mon.Bounds.Left, top, mon.Bounds.Right, top + height);
    }

    static CompositionDrawingSurface? CaptureScreen(SurfaceFactory factory, MonitorInfo mon, RECT overlayRect, bool allowLensFastPath)
    {
        if (allowLensFastPath)
        {
            // Only reuse a cached WGC frame if it was captured within MaxDepartingFrameAgeTicks (avoids stale 2 fps / 500 ms frames).
            long now = NowQpcTicks();
            var lens = LensCapture.Current;
            if (lens != null && lens.IsCapturing(mon.Device) && SpaceTransitionPlan.IsFreshDepartingFrame(lens.LatestFrameInfo.QpcTicks, now))
            {
                long minQpc = Math.Max(1, now - SpaceTransitionPlan.MaxDepartingFrameAgeTicks - 1);
                if (TryCaptureViaLens(factory, mon, overlayRect, minQpc) is { } fresh) return fresh;
            }
        }
        return TryCaptureViaGdi(factory, overlayRect);
    }

    static CompositionDrawingSurface? TryCaptureViaLens(SurfaceFactory factory, MonitorInfo mon, RECT overlayRect, long minQpcTicks, long afterFrameId = -1)
    {
        var lens = LensCapture.Current;
        if (lens == null || !lens.IsCapturing(mon.Device)) return null;
        int srcX = overlayRect.Left - mon.Bounds.Left;
        int srcY = overlayRect.Top - mon.Bounds.Top;
        return lens.CopyLatestScreen(factory, srcX, srcY, overlayRect.Width, overlayRect.Height, minQpcTicks, afterFrameId)?.Surface;
    }

    static CompositionDrawingSurface? TryCaptureViaGdi(SurfaceFactory factory, RECT rect)
    {
        int w = rect.Width, h = rect.Height;
        if (w <= 0 || h <= 0) return null;
        IntPtr screenDc = Native.GetDC(IntPtr.Zero);
        if (screenDc == IntPtr.Zero) return null;
        IntPtr memDc = IntPtr.Zero, dib = IntPtr.Zero, oldObj = IntPtr.Zero;
        try
        {
            memDc = Native.CreateCompatibleDC(screenDc);
            if (memDc == IntPtr.Zero) return null;
            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = w,
                    biHeight = -h, // top-down DIB matching D3D11 row order
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = 0, // BI_RGB
                },
            };
            dib = Native.CreateDIBSection(memDc, ref bmi, 0 /*DIB_RGB_COLORS*/, out IntPtr bits, IntPtr.Zero, 0);
            if (dib == IntPtr.Zero || bits == IntPtr.Zero) return null;
            oldObj = Native.SelectObject(memDc, dib);
            if (!Native.BitBlt(memDc, 0, 0, w, h, screenDc, rect.Left, rect.Top, Native.SRCCOPY | Native.CAPTUREBLT))
                return null;
            return factory.TryOpaqueSurfaceFromBgra(bits, w, h, w * 4);
        }
        finally
        {
            if (oldObj != IntPtr.Zero && memDc != IntPtr.Zero) Native.SelectObject(memDc, oldObj);
            if (dib != IntPtr.Zero) Native.DeleteObject(dib);
            if (memDc != IntPtr.Zero) Native.DeleteDC(memDc);
            Native.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Abort();
    }

    sealed class PendingSnapshot(SurfaceFactory factory, MonitorInfo monitor, RECT overlayRect, CompositionDrawingSurface oldSurface, DispatcherTimer expiry) : IDisposable
    {
        public readonly SurfaceFactory Factory = factory;
        public readonly MonitorInfo Monitor = monitor;
        public readonly RECT OverlayRect = overlayRect;
        public readonly CompositionDrawingSurface OldSurface = oldSurface;
        public readonly DispatcherTimer Expiry = expiry;

        public void Dispose()
        {
            Expiry.Stop();
            OldSurface.Dispose();
        }
    }

    internal sealed class ActiveRun(SurfaceFactory factory, MonitorInfo monitor, RECT overlayRect,
        Guid fromDesktop, Guid toDesktop, CompositionWindow window, ContainerVisual root, InsetClip clip,
        ContainerVisual strip, SpriteVisual oldVisual, CompositionDrawingSurface oldSurface,
        CompositionSurfaceBrush oldBrush, Action raiseChrome, IDisposable captureExclusion, string source,
        bool waitingExplicit, bool excludedFromCapture) : IDisposable
    {
        readonly long _startedAt = Stopwatch.GetTimestamp();
        public readonly SurfaceFactory Factory = factory;
        public readonly MonitorInfo Monitor = monitor;
        public readonly RECT OverlayRect = overlayRect;
        public readonly Guid FromDesktop = fromDesktop;
        public readonly Guid ToDesktop = toDesktop;
        public readonly CompositionWindow Window = window;
        public readonly ContainerVisual Root = root;
        public readonly InsetClip Clip = clip;
        public readonly ContainerVisual Strip = strip;
        public readonly SpriteVisual OldVisual = oldVisual;
        public readonly CompositionDrawingSurface OldSurface = oldSurface;
        public readonly CompositionSurfaceBrush OldBrush = oldBrush;
        public readonly Action RaiseChrome = raiseChrome;
        public readonly IDisposable CaptureExclusion = captureExclusion;
        public readonly string Source = source;
        public readonly bool ExcludedFromCapture = excludedFromCapture;
        public bool WaitingExplicit = waitingExplicit;
        public bool Animating;
        public int Direction;
        public long ExcludeAppliedQpcTicks;
        public Func<bool>? ReduceMotionCheck;
        public Func<IReadOnlyList<Guid>>? FallbackOrder;
        public LensCapture? SubscribedLens;
        public Action<long, long>? FrameHandler;
        public DispatcherTimer? WaitTimer;
        public DispatcherTimer? SafetyTimer;
        public CompositionDrawingSurface? NewSurface;
        public CompositionSurfaceBrush? NewBrush;
        public CompositionColorBrush? GapBrush;
        public SpriteVisual? GapVisual;
        public SpriteVisual? NewVisual;
        public CompositionEasingFunction? Easing;
        public CompositionAnimation? Animation;
        public CompositionScopedBatch? Batch;

        public long ElapsedMs => (long)Stopwatch.GetElapsedTime(_startedAt).TotalMilliseconds;

        public void StartSafetyTimer(Dispatcher ui, int ms, Action onTimeout)
        {
            StopSafetyTimer();
            SafetyTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(ms), DispatcherPriority.Normal, (_, _) =>
            {
                StopSafetyTimer();
                onTimeout();
            }, ui);
            SafetyTimer.Start();
        }

        public void StopSafetyTimer()
        {
            SafetyTimer?.Stop();
            SafetyTimer = null;
        }

        public void StopWaiting()
        {
            WaitTimer?.Stop();
            WaitTimer = null;
            if (SubscribedLens != null && FrameHandler != null) SubscribedLens.FrameCaptured -= FrameHandler;
            SubscribedLens = null;
            FrameHandler = null;
        }

        public void Dispose()
        {
            StopWaiting();
            StopSafetyTimer();
            try { CaptureExclusion.Dispose(); } catch (Exception) { }
            try { Batch?.Dispose(); } catch (Exception) { }
            Batch = null;
            try { Animation?.Dispose(); } catch (Exception) { }
            Animation = null;
            try { Easing?.Dispose(); } catch (Exception) { }
            Easing = null;
            try { Window.Dispose(); } catch (Exception) { }
            try { NewVisual?.Dispose(); } catch (Exception) { }
            try { GapVisual?.Dispose(); } catch (Exception) { }
            try { OldVisual.Dispose(); } catch (Exception) { }
            try { Strip.Dispose(); } catch (Exception) { }
            try { Clip.Dispose(); } catch (Exception) { }
            try { Root.Dispose(); } catch (Exception) { }
            try { NewBrush?.Dispose(); } catch (Exception) { }
            try { GapBrush?.Dispose(); } catch (Exception) { }
            try { OldBrush.Dispose(); } catch (Exception) { }
            try { NewSurface?.Dispose(); } catch (Exception) { }
            try { OldSurface.Dispose(); } catch (Exception) { }
        }
    }
}
