using System;
using System.Collections.Generic;
using System.Linq;
using PeekDows.Core.Models;
using PeekDows.Core.Win32;

namespace PeekDows.Core.Services;

public sealed class WindowPlacementService
{
    private const int SlowWin32CallThresholdMs = 500;

    private readonly IWindowPositioner _positioner;
    private readonly Func<IntPtr, bool> _canArrangeWindow;
    private readonly Func<IntPtr, bool> _isWindowMaximized;
    private readonly FileLogger? _logger;
    private readonly Func<IntPtr, bool>? _isResponsive;
    private readonly Func<IntPtr, int, bool> _showWindowAsync;
    private readonly UnstableWindowTracker? _tracker;
    private readonly Func<DateTime> _nowProvider;
    private readonly IWindowAnimator? _animator;
    private readonly Func<bool>? _shouldAnimate;

    private static bool IsAvailable(IntPtr hwnd) => NativeMethods.IsWindowVisible(hwnd)
        && !NativeMethods.IsIconic(hwnd) && WindowClassifier.CanArrangeNativeWindow(hwnd);

    public WindowPlacementService() : this(new Win32WindowPositioner(), IsAvailable, NativeMethods.IsZoomed, null) { }

    public WindowPlacementService(FileLogger logger) : this(new Win32WindowPositioner(), IsAvailable, NativeMethods.IsZoomed, logger) { }

    public WindowPlacementService(FileLogger logger, UnstableWindowTracker tracker)
        : this(new Win32WindowPositioner(), IsAvailable, NativeMethods.IsZoomed,
               logger, tracker, hwnd => IsResponsiveProbe(hwnd), null)
    {
    }

    public WindowPlacementService(FileLogger logger, UnstableWindowTracker tracker, IWindowAnimator animator, Func<bool> shouldAnimate)
        : this(new Win32WindowPositioner(), IsAvailable, NativeMethods.IsZoomed,
               logger, tracker, hwnd => IsResponsiveProbe(hwnd), null, null, animator, shouldAnimate)
    {
    }

    internal WindowPlacementService(IWindowPositioner positioner) : this(positioner, _ => true, _ => false, null) { }

    internal WindowPlacementService(IWindowPositioner positioner, Func<IntPtr, bool> isWindowValid) : this(positioner, isWindowValid, _ => false, null) { }

    internal WindowPlacementService(IWindowPositioner positioner, Func<IntPtr, bool> isWindowValid, FileLogger? logger) : this(positioner, isWindowValid, _ => false, logger) { }

    internal WindowPlacementService(IWindowPositioner positioner, Func<IntPtr, bool> isWindowValid, Func<IntPtr, bool> isWindowMaximized, FileLogger? logger)
        : this(positioner, isWindowValid, isWindowMaximized, logger, null, null, null)
    {
    }

    /// <summary>
    /// Internal master ctor. The Win32-abstracting seams (<paramref name="isResponsive"/>,
    /// <paramref name="showWindowAsync"/>) and the <paramref name="tracker"/>/clock enable
    /// both defensive behaviour at runtime and deterministic unit testing.
    /// </summary>
    internal WindowPlacementService(
        IWindowPositioner positioner,
        Func<IntPtr, bool> isWindowValid,
        Func<IntPtr, bool> isWindowMaximized,
        FileLogger? logger,
        UnstableWindowTracker? tracker,
        Func<IntPtr, bool>? isResponsive,
        Func<IntPtr, int, bool>? showWindowAsync,
        Func<DateTime>? nowProvider = null,
        IWindowAnimator? animator = null,
        Func<bool>? shouldAnimate = null)
    {
        _positioner = positioner;
        _canArrangeWindow = isWindowValid;
        _isWindowMaximized = isWindowMaximized;
        _logger = logger;
        _tracker = tracker;
        _isResponsive = isResponsive;
        _showWindowAsync = showWindowAsync ?? ((hwnd, cmd) => NativeMethods.ShowWindowAsync(hwnd, cmd));
        _nowProvider = nowProvider ?? (() => DateTime.UtcNow);
        _animator = animator;
        _shouldAnimate = shouldAnimate;
    }

    /// <summary>
    /// Production responsiveness probe used by the default ctor wiring. Bounded via
    /// SendMessageTimeout(SMTO_ABORTIFHUNG) so a hung window returns false quickly instead
    /// of blocking. Kept here so the <see cref="WindowActivationService"/> and the placement
    /// service share one probe definition.
    /// </summary>
    private static bool IsResponsiveProbe(IntPtr hwnd)
    {
        IntPtr result = NativeMethods.SendMessageTimeout(
            hwnd, NativeMethods.WM_NULL, IntPtr.Zero, IntPtr.Zero,
            NativeMethods.SMTO_ABORTIFHUNG, 200, out _);
        return result != IntPtr.Zero;
    }

    private enum Probe { Skipped, Ready, Failed }

    /// <summary>
    /// Probe foreign UI threads concurrently. All eligibility checks, tracker updates,
    /// placements and animator calls stay on the original WinForms context.
    /// A null result means the caller invalidated the whole plan while waiting.
    /// </summary>
    public async Task<PlacementResult?> ApplyPlacementsAsync(IReadOnlyList<WindowPlacement> placements,
        Func<bool> canCommit, Func<IntPtr, bool>? stillCurrent = null)
    {
        if (!canCommit()) return null;
        if (_isResponsive is null || placements.Count == 0)
            return ApplyCore(placements, null, stillCurrent);

        var probes = new Probe[placements.Count];
        var pending = new List<int>(placements.Count);
        for (int i = 0; i < placements.Count; i++)
        {
            var p = placements[i];
            if (p.Hwnd == IntPtr.Zero || p.TargetRect.Width <= 0 || p.TargetRect.Height <= 0 ||
                !_canArrangeWindow(p.Hwnd) || _tracker?.IsUnstable(p.Hwnd, _nowProvider()) == true)
                continue;
            bool zoomed = _isWindowMaximized(p.Hwnd);
            if ((zoomed && p.Kind == PlacementKind.Maximize) || IsAlreadyPlaced(p, zoomed)) continue;
            pending.Add(i);
        }

        if (pending.Count > 0)
        {
            // Bound outstanding WM_NULL calls even for uncapped stacked layouts.
            await Parallel.ForEachAsync(pending,
                new ParallelOptions { MaxDegreeOfParallelism = 8, TaskScheduler = TaskScheduler.Default },
                (index, _) =>
                {
                    try { probes[index] = _isResponsive(placements[index].Hwnd) ? Probe.Ready : Probe.Failed; }
                    catch (Exception) { probes[index] = Probe.Failed; }
                    return ValueTask.CompletedTask;
                });
        }

        return canCommit() ? ApplyCore(placements, probes, stillCurrent) : null;
    }

    private bool IsAlreadyPlaced(WindowPlacement p, bool zoomed) =>
        !zoomed && p.Kind == PlacementKind.Reposition && !p.BringToFront &&
        _animator?.IsAnimating(p.Hwnd) != true && _positioner.IsAtTarget(p.Hwnd, p.TargetRect);

    public PlacementResult ApplyPlacements(IReadOnlyList<WindowPlacement> placements) =>
        ApplyCore(placements, null, null);

    private PlacementResult ApplyCore(IReadOnlyList<WindowPlacement> placements,
        Probe[]? probes, Func<IntPtr, bool>? stillCurrent)
    {
        if (placements == null || placements.Count == 0)
        {
            _logger?.Info("ApplyPlacements: no placements to apply");
            return new PlacementResult
            {
                AttemptedCount = 0,
                SucceededCount = 0,
                FailedCount = 0
            };
        }

        _logger?.Info($"ApplyPlacements started: {placements.Count} placement(s)");

        int succeeded = 0;
        int failed = 0;
        var errors = new List<string>();
        var succeededHwnds = new List<IntPtr>(placements.Count);
        var changedHwnds = new HashSet<IntPtr>(placements.Count);

        // Preserve order within each group, including one focus target per monitor.
        int firstFocus = placements.Count;
        for (int i = 0; i < placements.Count; i++)
        {
            var placement = placements[i];
            if (placement.BringToFront)
            {
                firstFocus = Math.Min(firstFocus, i);
                continue;
            }
            TryApplyPlacement(placement, probes?[i], stillCurrent, ref succeeded, ref failed, errors, succeededHwnds, changedHwnds);
        }
        for (int i = firstFocus; i < placements.Count; i++)
        {
            var placement = placements[i];
            if (placement.BringToFront)
                TryApplyPlacement(placement, probes?[i], stillCurrent, ref succeeded, ref failed, errors, succeededHwnds, changedHwnds);
        }

        _logger?.Info($"ApplyPlacements completed: attempted={placements.Count}, succeeded={succeeded}, failed={failed}");

        return new PlacementResult
        {
            AttemptedCount = placements.Count,
            SucceededCount = succeeded,
            FailedCount = failed,
            Errors = errors,
            SucceededHwnds = succeededHwnds,
            ChangedHwnds = changedHwnds.ToArray()
        };
    }

    private bool TryApplyPlacement(WindowPlacement placement, Probe? probe, Func<IntPtr, bool>? stillCurrent,
        ref int succeeded, ref int failed,
        List<string> errors, List<IntPtr> succeededHwnds, HashSet<IntPtr> changedHwnds)
    {
        try
        {
            _logger?.Info($"Attempting placement: hwnd={placement.Hwnd}, slot={placement.SlotId}, rect={placement.TargetRect}, bringToFront={placement.BringToFront}");

            if (placement.Hwnd == IntPtr.Zero)
            {
                failed++;
                var msg = $"Invalid hwnd for slot {placement.SlotId}";
                errors.Add(msg);
                _logger?.Warn($"Placement skipped: {msg}");
                return false;
            }

            if (!_canArrangeWindow(placement.Hwnd) || stillCurrent?.Invoke(placement.Hwnd) == false)
            {
                failed++;
                var msg = $"Window is not eligible for placement: hwnd={placement.Hwnd}, slot={placement.SlotId}";
                errors.Add(msg);
                _logger?.Warn($"Placement skipped: {msg}");
                return false;
            }

            if (placement.TargetRect.Width <= 0 || placement.TargetRect.Height <= 0)
            {
                failed++;
                var msg = $"Invalid rect for slot {placement.SlotId}: {placement.TargetRect}";
                errors.Add(msg);
                _logger?.Warn($"Placement skipped: {msg}");
                return false;
            }

            bool isMaximized = _isWindowMaximized(placement.Hwnd);
            if (placement.Kind == PlacementKind.Maximize && isMaximized)
            {
                _animator?.Cancel(placement.Hwnd);
                _logger?.Info($"Placement skipped (already maximized): hwnd={placement.Hwnd}, slot={placement.SlotId}");
                succeeded++;
                succeededHwnds.Add(placement.Hwnd);
                return true;
            }

            // Unstable-window circuit breaker: a window that recently hung, blocked a
            // SetWindowPos, or failed monitor resolution is skipped entirely for the cooldown
            // window. This is the primary freeze prevention for arrange.
            var now = _nowProvider();
            if (_tracker is not null && _tracker.IsUnstable(placement.Hwnd, now))
            {
                _tracker.TryGetReason(placement.Hwnd, out var reason);
                failed++;
                var msg = $"Placement skipped: hwnd in unstable cooldown, hwnd={placement.Hwnd}, slot={placement.SlotId}, reason={reason ?? "unknown"}";
                errors.Add(msg);
                _logger?.Warn(msg);
                return false;
            }

            // Only a pure geometry request can be satisfied without contacting the
            // owning UI thread. A pending animation could still move it off target.
            if (IsAlreadyPlaced(placement, isMaximized))
            {
                succeeded++;
                succeededHwnds.Add(placement.Hwnd);
                return true;
            }

            // The target changed after the preflight. Never move an unprobed window.
            if (probe == Probe.Skipped)
            {
                failed++;
                errors.Add($"Placement skipped: target changed before commit, hwnd={placement.Hwnd}");
                return false;
            }
            if (probe == Probe.Failed || (probe is null && _isResponsive?.Invoke(placement.Hwnd) == false))
            {
                _tracker?.MarkUnstable(placement.Hwnd, now, "not-responding-placement");
                failed++;
                var msg = $"Placement skipped: target window not responding, hwnd={placement.Hwnd}, slot={placement.SlotId}";
                errors.Add(msg);
                _logger?.Warn(msg);
                return false;
            }

            // The responsiveness probe can wait for the app's thread. Recheck the target
            // before issuing a restore, resize or maximize against a stale handle.
            if (probe is null && _isResponsive is not null && !_canArrangeWindow(placement.Hwnd))
            {
                failed++;
                var msg = $"Window is no longer eligible for placement: hwnd={placement.Hwnd}, slot={placement.SlotId}";
                errors.Add(msg);
                _logger?.Warn(msg);
                return false;
            }

            if (isMaximized)
            {
                // An accepted asynchronous restore may change the window even if placement fails.
                if (!_showWindowAsync(placement.Hwnd, NativeMethods.SW_RESTORE))
                {
                    failed++;
                    var msg = $"ShowWindowAsync(SW_RESTORE) failed: hwnd={placement.Hwnd}, slot={placement.SlotId}";
                    errors.Add(msg);
                    _logger?.Warn(msg);
                    return false;
                }
                changedHwnds.Add(placement.Hwnd);
            }

            if (_shouldAnimate?.Invoke() == true && _animator is not null)
            {
                var animation = _animator.Begin(placement.Hwnd, placement.TargetRect, placement.Kind, placement.BringToFront);
                if (animation != AnimationStartResult.Declined)
                {
                    if (animation == AnimationStartResult.Started)
                        changedHwnds.Add(placement.Hwnd);
                    succeeded++;
                    succeededHwnds.Add(placement.Hwnd);
                    _logger?.Info($"Placement animation {animation}: hwnd={placement.Hwnd}, slot={placement.SlotId}, kind={placement.Kind}, target={placement.TargetRect}, bringToFront={placement.BringToFront}");
                    return true;
                }

                _logger?.Info($"Animation declined for hwnd={placement.Hwnd}, falling back to instant placement");
            }

            _animator?.Cancel(placement.Hwnd);
            if (placement.Kind == PlacementKind.Maximize)
            {
                _logger?.Info($"MaximizeWindow called: hwnd={placement.Hwnd}");
                var (maxResult, maxWin32Error) = _positioner.MaximizeWindow(placement.Hwnd);
                if (maxResult)
                {
                    changedHwnds.Add(placement.Hwnd);
                    succeeded++;
                    succeededHwnds.Add(placement.Hwnd);
                    _logger?.Info($"MaximizeWindow succeeded: hwnd={placement.Hwnd}");
                }
                else
                {
                    failed++;
                    var maxMsg = $"MaximizeWindow failed: hwnd={placement.Hwnd}, win32Error={maxWin32Error}";
                    errors.Add(maxMsg);
                    _logger?.Error(maxMsg);
                }
                return maxResult;
            }

            _logger?.Info($"SetWindowPos called: hwnd={placement.Hwnd}, bringToFront={placement.BringToFront}");
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            var (result, win32Error) = _positioner.SetWindowPosition(placement.Hwnd, placement.TargetRect, placement.BringToFront);
            long elapsedMs = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000 / System.Diagnostics.Stopwatch.Frequency;

            if (result)
            {
                changedHwnds.Add(placement.Hwnd);
                succeeded++;
                succeededHwnds.Add(placement.Hwnd);
                _logger?.Info($"SetWindowPos succeeded: hwnd={placement.Hwnd}, slot={placement.SlotId}, durationMs={elapsedMs}");
                if (elapsedMs >= SlowWin32CallThresholdMs)
                {
                    _tracker?.MarkUnstable(placement.Hwnd, now, $"slow-setwindowpos-{elapsedMs}ms");
                    _logger?.Warn($"Placement warning: SetWindowPos took {elapsedMs}ms, hwnd={placement.Hwnd}, slot={placement.SlotId}");
                }
            }
            else
            {
                failed++;
                _tracker?.MarkUnstable(placement.Hwnd, now, $"setwindowpos-failed-{win32Error}");
                var msg = $"SetWindowPos failed: hwnd={placement.Hwnd}, slot={placement.SlotId}, win32Error={win32Error}";
                errors.Add(msg);
                _logger?.Error(msg);
            }

            return result;
        }
        catch (Exception ex)
        {
            failed++;
            var msg = $"Exception for hwnd={placement.Hwnd}, slot={placement.SlotId}: {ex.Message}";
            errors.Add(msg);
            _logger?.Error($"Placement exception: hwnd={placement.Hwnd}, slot={placement.SlotId}", ex);
            return false;
        }
    }
}
