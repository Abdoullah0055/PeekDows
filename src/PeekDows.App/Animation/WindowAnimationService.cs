using System;
using System.Diagnostics;
using PeekDows.Core.Models;
using PeekDows.Core.Services;
using PeekDows.Core.Win32;

namespace PeekDows.App.Animation;

/// <summary>
/// Win32 seam for the window animator so unit tests can drive tween behavior without
/// touching real windows. Every method must be non-blocking (async Win32 flags inside).
/// </summary>
public interface IWindowAnimationApi
{
    bool IsWindow(IntPtr hwnd);
    bool CanArrangeWindow(IntPtr hwnd) => IsWindow(hwnd);
    uint GetOwnerId(IntPtr hwnd);
    bool IsZoomed(IntPtr hwnd);

    /// <summary>
    /// Moves/resizes the window to rect, asynchronously (SWP_ASYNCWINDOWPOS). When
    /// <paramref name="bringToFront"/> is false the call preserves Z-order
    /// (SWP_NOZORDER); when true it inserts at HWND_TOP to raise above peers
    /// (still NOACTIVATE so focus is not stolen).
    /// </summary>
    bool SetWindowPos(IntPtr hwnd, Rect rect, bool bringToFront = false);

    /// <summary>Natively maximizes via non-blocking ShowWindowAsync(SW_MAXIMIZE).</summary>
    bool Maximize(IntPtr hwnd);

    /// <summary>Returns the monitor WorkArea for the window (fallback 1920x1080 if unknown).</summary>
    Rect GetWorkAreaForWindow(IntPtr hwnd);

    /// <summary>Reads the window's current rect (GetWindowRect). False when unavailable.</summary>
    bool TryGetRect(IntPtr hwnd, out Rect rect);

    /// <summary>
    /// True while a physical mouse button (left or right) is held. Used by grab detection:
    /// a window drifting off its commanded path is only a user grab when the user is
    /// actually dragging — async SetWindowPos lag produces the same drift without buttons.
    /// </summary>
    bool AreMouseButtonsPressed();

    /// <summary>Current cursor position in screen coordinates.</summary>
    System.Drawing.Point GetCursorPosition();

    /// <summary>Window handle at the given screen point (WindowFromPoint). IntPtr.Zero if none.</summary>
    IntPtr WindowFromPoint(System.Drawing.Point pt);
}

public sealed class Win32AnimationApi : IWindowAnimationApi
{
    public bool IsWindow(IntPtr hwnd) => NativeMethods.IsWindow(hwnd);
    public bool CanArrangeWindow(IntPtr hwnd) => WindowClassifier.CanArrangeNativeWindow(hwnd);
    public uint GetOwnerId(IntPtr hwnd)
    {
        if (!NativeMethods.IsWindowVisible(hwnd) || NativeMethods.IsIconic(hwnd)) return 0;
        NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
        return pid;
    }
    public bool IsZoomed(IntPtr hwnd) => NativeMethods.IsZoomed(hwnd);

    public bool SetWindowPos(IntPtr hwnd, Rect rect, bool bringToFront = false)
    {
        var insertAfter = bringToFront ? NativeMethods.HWND_TOP : NativeMethods.HWND_NOTOPMOST;
        uint flags = (uint)(NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_ASYNCWINDOWPOS);
        if (!bringToFront) flags |= (uint)NativeMethods.SWP_NOZORDER;
        return NativeMethods.SetWindowPos(hwnd, insertAfter, rect.Left, rect.Top, rect.Width, rect.Height, flags);
    }

    public bool Maximize(IntPtr hwnd) => NativeMethods.ShowWindowAsync(hwnd, NativeMethods.SW_MAXIMIZE);
    public Rect GetWorkAreaForWindow(IntPtr hwnd)
    {
        try
        {
            var svc = new MonitorService(null);
            var mi = svc.GetMonitorForWindow(hwnd);
            if (!mi.IsFallback) return mi.WorkArea;
        }
        catch { }
        return new Rect(0, 0, 1920, 1080);
    }

    public bool TryGetRect(IntPtr hwnd, out Rect rect)
    {
        if (NativeMethods.GetWindowRect(hwnd, out var nativeRect))
        {
            rect = new Rect(nativeRect.left, nativeRect.top, nativeRect.right - nativeRect.left, nativeRect.bottom - nativeRect.top);
            return true;
        }
        rect = default;
        return false;
    }

    public bool AreMouseButtonsPressed()
    {
        const int VK_LBUTTON = 0x01;
        const int VK_RBUTTON = 0x02;
        return (NativeMethods.GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0
            || (NativeMethods.GetAsyncKeyState(VK_RBUTTON) & 0x8000) != 0;
    }

    public System.Drawing.Point GetCursorPosition() => System.Windows.Forms.Cursor.Position;

    public IntPtr WindowFromPoint(System.Drawing.Point pt)
    {
        try { return NativeMethods.WindowFromPoint(new System.Drawing.Point(pt.X, pt.Y)); } catch { return IntPtr.Zero; }
    }
}

/// <summary>
/// Central window-transition animator (spec 2026-09-09). One shared ~60fps WinForms timer
/// drives every in-flight tween; there is never one timer per window. Motion is ease-out
/// cubic over 150ms with per-frame non-blocking SetWindowPos (no-activate, no z-order).
/// Hardening rules:
/// - windows on the UnstableWindowTracker are marked when an animated SetWindowPos fails;
/// - user grabs (real rect deviating from the expected interpolated rect beyond a few px,
///   outside a short post-restore grace period) cancel the tween — PeekDows never fights
///   the user;
/// - vanishing windows cancel their tween;
/// - SnapAllToTarget() is called on pause: every tween lands instantly on its target.
/// </summary>
public sealed class WindowAnimationService : IWindowAnimator, IDisposable
{
    // A 16ms request can slip to two ~15.6ms Windows timer periods.
    internal const int TickIntervalMs = 15;
    internal const int DurationMs = 150;
    private const int ShortDurationMs = 48;
    private const int PendingFrameRetryMs = 64;
    internal const int UserGrabDeviationPx = 6;

    /// <summary>
    /// Grace period after a restore during which deviation does NOT cancel the tween:
    /// an async SW_RESTORE lands a few ms after the request and temporarily moves the
    /// window in ways that look like a grab but are not.
    /// </summary>
    internal const int GrabDetectionGraceMs = 50;

    internal const int SlowWin32CallThresholdMs = 500;

    private sealed class Tween
    {
        public uint OwnerId;
        public Rect From;
        public Rect To;
        public PlacementKind Kind;
        public bool BringToFront;
        public long StartedAt;
        public int Duration;
        public double LastWriteMs;
        public Rect LastObserved;

        /// <summary>
        /// The rect we last commanded via SetWindowPos. Grab detection compares the real
        /// rect against THIS (not against the current tick's expected position): a window
        /// legitimately lags one async frame behind, so "not yet at the new expected spot"
        /// is normal, while "not where we last put it" means someone else moved it.
        /// </summary>
        public Rect LastWritten;
    }

    private readonly Dictionary<IntPtr, Tween> _tweens = new();
    private readonly IWindowAnimationApi _api;
    private readonly Func<long> _elapsedTicks;
    internal event Action<IntPtr>? Grabbed;
    private readonly UnstableWindowTracker? _tracker;
    private readonly FileLogger? _logger;
    private readonly System.Windows.Forms.Timer _timer;
    private bool _disposed;

    public WindowAnimationService(IWindowAnimationApi api, UnstableWindowTracker? tracker = null, FileLogger? logger = null)
        : this(api, null, tracker, logger)
    {
    }

    internal WindowAnimationService(IWindowAnimationApi api, Func<DateTime>? nowProvider, UnstableWindowTracker? tracker = null, FileLogger? logger = null)
    {
        _api = api;
        long origin = Stopwatch.GetTimestamp();
        _elapsedTicks = nowProvider is null
            ? () => Stopwatch.GetElapsedTime(origin).Ticks
            : () => nowProvider().Ticks;
        _tracker = tracker;
        _logger = logger;
        _timer = new System.Windows.Forms.Timer { Interval = TickIntervalMs };
        _timer.Tick += OnTimerTick;
    }

    public AnimationStartResult Begin(IntPtr hwnd, Rect targetRect, PlacementKind kind, bool bringToFront = false)
    {
        if (hwnd == IntPtr.Zero || !_api.CanArrangeWindow(hwnd))
        {
            return AnimationStartResult.Declined;
        }

        uint owner = _api.GetOwnerId(hwnd);
        if (owner == 0)
        {
            Cancel(hwnd);
            return AnimationStartResult.Declined;
        }

        if (kind == PlacementKind.Maximize && _api.IsZoomed(hwnd))
        {
            Cancel(hwnd);
            return AnimationStartResult.NoChange;
        }

        if (_tweens.TryGetValue(hwnd, out var running) && running.OwnerId == owner && running.To == targetRect
            && running.Kind == kind && running.BringToFront == bringToFront)
            return AnimationStartResult.NoChange;

        Rect from;
        if (kind == PlacementKind.RestoreAndReposition)
        {
            // Placement service posts the restore. The tween starts from the monitor work area.
            from = _api.GetWorkAreaForWindow(hwnd);
            _logger?.Info($"Animation RestoreAndReposition: hwnd={hwnd}, WorkArea as From={from}, to={targetRect}");
        }
        else if (!_api.TryGetRect(hwnd, out from))
        {
            return AnimationStartResult.Declined;
        }

        var distance = MaxComponentDeviation(from, targetRect);
        if (distance <= 1)
        {
            Cancel(hwnd);
            // Tiny deltas and z-order changes still require an instant placement.
            // A restore starts from a synthetic work area, not the restored bounds.
            if (kind == PlacementKind.Maximize || bringToFront || from != targetRect ||
                (kind == PlacementKind.RestoreAndReposition &&
                    (_api.IsZoomed(hwnd) || !_api.TryGetRect(hwnd, out var live) || live != targetRect)))
                return AnimationStartResult.Declined;
            return AnimationStartResult.NoChange;
        }

        _tweens[hwnd] = new Tween
        {
            OwnerId = owner, From = from, To = targetRect, Kind = kind, BringToFront = bringToFront,
            StartedAt = _elapsedTicks(), LastWritten = from, LastObserved = from,
            Duration = kind == PlacementKind.Reposition && distance <= UserGrabDeviationPx
                ? ShortDurationMs : DurationMs
        };
        if (!_timer.Enabled)
        {
            _timer.Start();
        }

        _logger?.Info($"Animation begun: hwnd={hwnd}, kind={kind}, bringToFront={bringToFront}, from={from}, to={targetRect}");
        return AnimationStartResult.Started;
    }

    public bool IsAnimating(IntPtr hwnd) => _tweens.ContainsKey(hwnd);

    internal bool IsPointerDownOnWindow(IntPtr hwnd) => _api.AreMouseButtonsPressed()
        && IsAncestorOrSelf(_api.WindowFromPoint(_api.GetCursorPosition()), hwnd);

    public void Cancel(IntPtr hwnd)
    {
        if (_tweens.Remove(hwnd) && _tweens.Count == 0)
            _timer.Stop();
    }

    public void SnapAllToTarget()
    {
        if (_tweens.Count == 0) return;

        // Pausing or switching off transitions must yield to the same grabs as a normal tick.
        AdvanceFrames(finishNow: true);
        _logger?.Info("Animation: remaining transitions settled (pause/supersede)");
    }

    internal void Tick() => AdvanceFrames(finishNow: false);

    private void AdvanceFrames(bool finishNow)
    {
        var now = _elapsedTicks();
        bool? buttonsPressed = null;
        IntPtr? underCursor = null;

        // Dictionary.Remove is safe during enumeration on .NET 10.
        foreach (var (hwnd, tween) in _tweens)
        {
            if (_api.GetOwnerId(hwnd) != tween.OwnerId || !_api.CanArrangeWindow(hwnd))
            {
                _tweens.Remove(hwnd);
                continue;
            }

            double elapsedMs = Math.Max(0, now - tween.StartedAt) / (double)TimeSpan.TicksPerMillisecond;
            bool final = finishNow || elapsedMs >= tween.Duration;
            var expected = final ? tween.To : LerpRect(tween.From, tween.To, EaseOutCubic(elapsedMs / tween.Duration));

            // Yield to a real drag, including on delayed final frames. Sample mouse state
            // once across the batch and share the rect read with the pacing check.
            bool dragging = elapsedMs >= (tween.Kind == PlacementKind.RestoreAndReposition ? GrabDetectionGraceMs : 0)
                && (buttonsPressed ??= _api.AreMouseButtonsPressed())
                && IsAncestorOrSelf(underCursor ??= _api.WindowFromPoint(_api.GetCursorPosition()), hwnd);
            bool checkPending = !final && tween.LastWritten != tween.From;
            if ((dragging || checkPending) && _api.TryGetRect(hwnd, out var actual))
            {
                if (dragging && MaxComponentDeviation(actual, tween.LastWritten) > UserGrabDeviationPx
                    && MaxComponentDeviation(actual, expected) > UserGrabDeviationPx)
                {
                    _tweens.Remove(hwnd);
                    Grabbed?.Invoke(hwnd);
                    _logger?.Info($"Animation cancelled (user grab): hwnd={hwnd}");
                    continue;
                }

                // A slow application can still be processing the previous posted move.
                // Wait for progress, with a bounded retry for clamped sizes. Never wait
                // on the final command, even if the target hasn't processed any frames.
                if (checkPending && actual != tween.LastWritten && actual == tween.LastObserved
                    && elapsedMs - tween.LastWriteMs < PendingFrameRetryMs)
                    continue;
                tween.LastObserved = actual;
            }

            // Rounding can produce several identical frames. A native maximize still
            // needs its final command even if the last rect already fills the screen.
            if (expected == tween.LastWritten && !final) continue;
            bool landed = expected == tween.To && tween.Kind != PlacementKind.Maximize;
            if (!WriteFrame(hwnd, tween, expected, final) || final || landed)
                _tweens.Remove(hwnd);
            else
            {
                tween.LastWritten = expected;
                tween.LastWriteMs = elapsedMs;
            }
        }

        if (_tweens.Count == 0) _timer.Stop();
    }

    private bool WriteFrame(IntPtr hwnd, Tween tween, Rect rect, bool final)
    {
        bool maximize = final && tween.Kind == PlacementKind.Maximize;
        var start = Stopwatch.GetTimestamp();
        bool ok = maximize ? _api.Maximize(hwnd) : _api.SetWindowPos(hwnd, rect, tween.BringToFront);
        var elapsed = Stopwatch.GetElapsedTime(start);
        if (ok && elapsed.TotalMilliseconds < SlowWin32CallThresholdMs) return true;

        var operation = maximize ? "maximize" : "setwindowpos";
        var reason = ok ? $"slow-animated-{operation}-{(long)elapsed.TotalMilliseconds}ms" : $"animated-{operation}-failed";
        _logger?.Warn($"Animation stopped: hwnd={hwnd}, reason={reason}");
        _tracker?.MarkUnstable(hwnd, reason: reason);
        return false;
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        try
        {
            Tick();
        }
        catch (Exception ex)
        {
            _logger?.Error("WindowAnimationService tick error", ex);
        }
    }

    internal static double EaseOutCubic(double t)
    {
        var remaining = 1.0 - t;
        return 1.0 - remaining * remaining * remaining;
    }

    internal static Rect LerpRect(Rect from, Rect to, double t)
    {
        // Interpolate shared edges identically, even across negative monitor coordinates.
        static int Edge(int a, int b, double progress) => (int)Math.Round(a + (b - (double)a) * progress);
        int left = Edge(from.Left, to.Left, t);
        int top = Edge(from.Top, to.Top, t);
        return new Rect(left, top, Math.Max(1, Edge(from.Right, to.Right, t) - left),
            Math.Max(1, Edge(from.Bottom, to.Bottom, t) - top));
    }

    internal static int MaxComponentDeviation(Rect a, Rect b)
    {
        return Math.Max(
            Math.Max(Math.Abs(a.Left - b.Left), Math.Abs(a.Top - b.Top)),
            Math.Max(Math.Abs(a.Width - b.Width), Math.Abs(a.Height - b.Height)));
    }

    private bool IsAncestorOrSelf(IntPtr child, IntPtr ancestor)
    {
        try
        {
            var cur = child;
            while (cur != IntPtr.Zero)
            {
                if (cur == ancestor) return true;
                cur = NativeMethods.GetParent(cur);
            }
        }
        catch { }
        return false;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { SnapAllToTarget(); } catch { }
        _timer.Stop();
        _timer.Tick -= OnTimerTick;
        _timer.Dispose();
    }
}
