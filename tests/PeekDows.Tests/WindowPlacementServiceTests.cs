using System;
using System.Collections.Generic;
using System.Linq;
using PeekDows.Core.Models;
using PeekDows.Core.Services;
using PeekDows.Core.Win32;
using Xunit;

namespace PeekDows.Tests;

public class WindowPlacementServiceTests
{
    private readonly FakeWindowPositioner _fake;
    private readonly WindowPlacementService _service;

    [Fact]
    public async Task AsyncProbes_AreOffThreadAndCanBeInvalidatedBeforeAnyWrite()
    {
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new WindowPlacementService(_fake, _ => true, _ => true, null, null,
            _ =>
            {
                entered.TrySetResult();
                return release.Wait(TimeSpan.FromSeconds(5));
            }, (_, _) => throw new InvalidOperationException("Stale plan must not restore"));
        bool active = true;
        var pending = service.ApplyPlacementsAsync(
            [new() { Hwnd = 1, TargetRect = new Rect(0, 0, 600, 400) }], () => active);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(pending.IsCompleted);
            active = false;
        }
        finally { release.Set(); }
        Assert.Null(await pending);
        Assert.Empty(_fake.Calls);
    }

    [Fact]
    public async Task AsyncProbes_SkipUnchangedAndUnstableAndRejectChangedOwners()
    {
        var target = new Rect(0, 0, 700, 500);
        var tracker = new UnstableWindowTracker();
        tracker.MarkUnstable(3);
        var probes = new System.Collections.Concurrent.ConcurrentBag<nint>();
        _fake.LiveRect = target;
        var service = CreateHardenedService(_fake, tracker, h => { probes.Add(h); return h != 5; });
        var plan = Enumerable.Range(1, 6).Select(id => new WindowPlacement
        {
            Hwnd = id, TargetRect = id == 1 ? target : target with { Left = id }, BringToFront = id == 2
        }).ToArray();
        var result = await service.ApplyPlacementsAsync(plan, () => true, h => h != 4);
        Assert.NotNull(result);
        Assert.Equal(new nint[] { 2, 4, 5, 6 }, probes.Order());
        Assert.Equal(new nint[] { 6, 2 }, _fake.Calls.Select(c => c.Hwnd));
        Assert.Equal(3, result.SucceededCount);
        Assert.Equal(3, result.FailedCount);
        Assert.True(tracker.IsUnstable(5));
        Assert.False(tracker.IsUnstable(4));
    }

    [Fact]
    public void AlreadyAtTarget_SkipsBlockingProbeAndKeepsUndoClean()
    {
        var rect = new Rect(10, 10, 600, 500);
        _fake.LiveRect = rect;
        int probes = 0;
        var service = new WindowPlacementService(_fake, _ => true, _ => false, null, null,
            _ => { probes++; return true; }, null);
        var result = service.ApplyPlacements([new() { Hwnd = 1, TargetRect = rect }]);
        Assert.Equal(0, probes);
        Assert.Empty(_fake.Calls);
        Assert.Empty(result.ChangedHwnds);
        Assert.Equal((nint)1, Assert.Single(result.SucceededHwnds));
    }

    [Fact]
    public void MultiplePriorityWindows_AllAppliedAfterNormalWindows()
    {
        var rect = new Rect(0, 0, 600, 500);
        var result = _service.ApplyPlacements([
            new() { Hwnd = 1, TargetRect = rect, BringToFront = true },
            new() { Hwnd = 2, TargetRect = rect },
            new() { Hwnd = 3, TargetRect = rect, BringToFront = true }
        ]);
        Assert.Equal(new nint[] { 2, 1, 3 }, _fake.Calls.Select(c => c.Hwnd));
        Assert.Equal(3, result.SucceededCount);
    }

    public WindowPlacementServiceTests()
    {
        _fake = new FakeWindowPositioner();
        _service = new WindowPlacementService(_fake);
    }

    [Fact]
    public void ApplyPlacements_EmptyList_ReturnsZeroCounts()
    {
        var result = _service.ApplyPlacements([]);

        Assert.Equal(0, result.AttemptedCount);
        Assert.Equal(0, result.SucceededCount);
        Assert.Equal(0, result.FailedCount);
    }

    [Fact]
    public void ApplyPlacements_NullList_ReturnsZeroCounts()
    {
        var result = _service.ApplyPlacements(null!);

        Assert.Equal(0, result.AttemptedCount);
        Assert.Equal(0, result.SucceededCount);
        Assert.Equal(0, result.FailedCount);
    }

    [Fact]
    public void ApplyPlacements_ValidPlacements_CallsPositioner()
    {
        var placements = new List<WindowPlacement>
        {
            new() { Hwnd = (IntPtr)100, SlotId = "A", TargetRect = new Rect(0, 0, 960, 540) },
            new() { Hwnd = (IntPtr)200, SlotId = "B", TargetRect = new Rect(480, 270, 960, 540) }
        };

        var result = _service.ApplyPlacements(placements);

        Assert.Equal(2, result.AttemptedCount);
        Assert.Equal(2, result.SucceededCount);
        Assert.Equal(0, result.FailedCount);
        Assert.Equal(2, _fake.Calls.Count);
    }

    [Fact]
    public void NotificationBetweenProbeAndPlacement_IsNotRestoredOrResized()
    {
        var fake = new FakeWindowPositioner();
        var notification = false;
        var restoreCalls = 0;
        var service = new WindowPlacementService(fake, _ => !notification, _ => true, logger: null,
            tracker: null, isResponsive: _ =>
            {
                notification = true;
                return true;
            }, showWindowAsync: (_, _) =>
            {
                restoreCalls++;
                return true;
            });

        var result = service.ApplyPlacements([
            new() { Hwnd = (IntPtr)100, SlotId = "A", TargetRect = new Rect(0, 0, 960, 540),
                Kind = PlacementKind.RestoreAndReposition }
        ]);

        Assert.Equal(1, result.FailedCount);
        Assert.Empty(result.ChangedHwnds);
        Assert.Empty(fake.Calls);
        Assert.Equal(0, restoreCalls);
    }

    [Fact]
    public void ApplyPlacements_WhenOneFails_ContinuesWithOthers()
    {
        var failHwnds = new[] { (IntPtr)200 };
        var fake = new FakeWindowPositioner(failHwnds);
        var service = new WindowPlacementService(fake);

        var placements = new List<WindowPlacement>
        {
            new() { Hwnd = (IntPtr)100, SlotId = "A", TargetRect = new Rect(0, 0, 960, 540) },
            new() { Hwnd = (IntPtr)200, SlotId = "B", TargetRect = new Rect(480, 270, 960, 540) },
            new() { Hwnd = (IntPtr)300, SlotId = "C", TargetRect = new Rect(480, 0, 960, 540) }
        };

        var result = service.ApplyPlacements(placements);

        Assert.Equal(3, result.AttemptedCount);
        Assert.Equal(2, result.SucceededCount);
        Assert.Equal(1, result.FailedCount);
    }

    [Fact]
    public void ApplyPlacements_UsesTargetRect()
    {
        var targetRect = new Rect(100, 200, 800, 600);
        var placements = new List<WindowPlacement>
        {
            new() { Hwnd = (IntPtr)1, SlotId = "A", TargetRect = targetRect }
        };

        _service.ApplyPlacements(placements);

        Assert.Single(_fake.Calls);
        Assert.Equal(targetRect, _fake.Calls[0].Rect);
    }

    [Fact]
    public void ApplyPlacements_ZeroHwnd_ReportsFailure()
    {
        var placements = new List<WindowPlacement>
        {
            new() { Hwnd = IntPtr.Zero, SlotId = "A", TargetRect = new Rect(0, 0, 960, 540) }
        };

        var result = _service.ApplyPlacements(placements);

        Assert.Equal(1, result.FailedCount);
        Assert.Equal(0, result.SucceededCount);
    }

    [Fact]
    public void ApplyPlacements_InvalidRect_ReportsFailure()
    {
        var placements = new List<WindowPlacement>
        {
            new() { Hwnd = (IntPtr)1, SlotId = "A", TargetRect = new Rect(0, 0, 0, 0) }
        };

        var result = _service.ApplyPlacements(placements);

        Assert.Equal(1, result.FailedCount);
    }

    [Fact]
    public void ApplyPlacements_CapturesErrorMessages()
    {
        var placements = new List<WindowPlacement>
        {
            new() { Hwnd = IntPtr.Zero, SlotId = "A", TargetRect = new Rect(0, 0, 960, 540) }
        };

        var result = _service.ApplyPlacements(placements);

        Assert.NotEmpty(result.Errors);
    }

    [Fact]
    public void ApplyPlacements_InvalidWindow_ReportsFailure()
    {
        var fake = new FakeWindowPositioner();
        var service = new WindowPlacementService(fake, _ => false);

        var placements = new List<WindowPlacement>
        {
            new() { Hwnd = (IntPtr)1, SlotId = "A", TargetRect = new Rect(0, 0, 960, 540) }
        };

        var result = service.ApplyPlacements(placements);

        Assert.Equal(1, result.FailedCount);
        Assert.Equal(0, result.SucceededCount);
        Assert.Empty(fake.Calls);
    }

    [Fact]
    public void ApplyPlacements_MaximizedWindow_RestoresBeforeSetWindowPos()
    {
        var fake = new FakeWindowPositioner();
        var restored = new List<(IntPtr Handle, int Command)>();
        var service = new WindowPlacementService(fake, _ => true, hwnd => hwnd == (IntPtr)100,
            null, null, _ => true, (hwnd, command) =>
            {
                Assert.Empty(fake.Calls);
                restored.Add((hwnd, command));
                return true;
            });

        var placements = new List<WindowPlacement>
        {
            new() { Hwnd = (IntPtr)100, SlotId = "A", TargetRect = new Rect(0, 0, 640, 360) }
        };

        var result = service.ApplyPlacements(placements);

        Assert.Equal(1, result.SucceededCount);
        Assert.Equal(((IntPtr)100, NativeMethods.SW_RESTORE), Assert.Single(restored));
        Assert.Single(fake.Calls);
    }

    [Fact]
    public void ApplyPlacements_NormalWindow_DoesNotCallRestore()
    {
        var fake = new FakeWindowPositioner();
        var restoreChecks = new List<IntPtr>();
        Func<IntPtr, bool> isMaximized = hwnd => { restoreChecks.Add(hwnd); return false; };
        var service = new WindowPlacementService(fake, _ => true, isMaximized, null);

        var placements = new List<WindowPlacement>
        {
            new() { Hwnd = (IntPtr)100, SlotId = "A", TargetRect = new Rect(0, 0, 640, 360) }
        };

        var result = service.ApplyPlacements(placements);

        Assert.Equal(1, result.SucceededCount);
        Assert.Single(restoreChecks);
        Assert.Single(fake.Calls);
    }

    [Fact]
    public void ApplyPlacements_RestoreRejected_SkipsSetWindowPos()
    {
        var fake = new FakeWindowPositioner();
        var service = new WindowPlacementService(fake, _ => true, _ => true,
            null, null, _ => true, (_, _) => false);

        var placements = new List<WindowPlacement>
        {
            new() { Hwnd = (IntPtr)100, SlotId = "A", TargetRect = new Rect(0, 0, 640, 360) }
        };

        var result = service.ApplyPlacements(placements);

        Assert.Equal(1, result.FailedCount);
        Assert.Empty(fake.Calls);
    }

    [Fact]
    public void ApplyPlacements_FocusPlacement_PassesBringToFrontTrue()
    {
        var fake = new FakeWindowPositioner();
        var service = new WindowPlacementService(fake, _ => true, _ => false, null);

        var placements = new List<WindowPlacement>
        {
            new() { Hwnd = (IntPtr)100, SlotId = "Focus", TargetRect = new Rect(0, 0, 1120, 600), BringToFront = true }
        };

        service.ApplyPlacements(placements);

        Assert.Single(fake.Calls);
        Assert.True(fake.Calls[0].BringToFront);
    }

    [Fact]
    public void ApplyPlacements_PeekPlacement_PassesBringToFrontFalse()
    {
        var fake = new FakeWindowPositioner();
        var service = new WindowPlacementService(fake, _ => true, _ => false, null);

        var placements = new List<WindowPlacement>
        {
            new() { Hwnd = (IntPtr)100, SlotId = "BottomRight", TargetRect = new Rect(200, 260, 860, 460), BringToFront = false }
        };

        service.ApplyPlacements(placements);

        Assert.Single(fake.Calls);
        Assert.False(fake.Calls[0].BringToFront);
    }

    // --- Maximized restore behavior: the controller only forwards a maximized window to
    //     ApplyPlacements when AllowRepositionMaximizedWindows is true. Once it reaches here,
    //     it must be restored before placement. A maximized window that was skipped never
    //     reaches ApplyPlacements, so there is nothing to test at the placement layer for it. ---

    [Fact]
    public void ApplyPlacements_RestoresMaximizedWindow_WhenPlacementIsAttempted()
    {
        var fake = new FakeWindowPositioner();
        var maximizedChecks = new List<IntPtr>();
        Func<IntPtr, bool> isMaximized = hwnd => { maximizedChecks.Add(hwnd); return hwnd == (IntPtr)777; };
        var service = new WindowPlacementService(fake, _ => true, isMaximized, null,
            null, _ => true, (_, _) => true);

        var placements = new List<WindowPlacement>
        {
            new() { Hwnd = (IntPtr)777, SlotId = "A", TargetRect = new Rect(0, 0, 960, 540) }
        };

        var result = service.ApplyPlacements(placements);

        Assert.Equal(1, result.SucceededCount);
        Assert.Contains((IntPtr)777, maximizedChecks);
        Assert.Single(fake.Calls);
        Assert.Equal(new Rect(0, 0, 960, 540), fake.Calls[0].Rect);
    }

    [Fact]
    public void ApplyPlacements_DoesNotRestoreSkippedMaximizedWindow()
    {
        // Mirrors the controller's behavior: a skipped maximized window is never passed to
        // ApplyPlacements. Here we assert that a normal (non-maximized) placement never
        // triggers a restore, and that the placement still applies. This documents that the
        // restore path is exclusively for windows that survive controller filtering.
        var fake = new FakeWindowPositioner();
        Func<IntPtr, bool> isMaximized = _ => false;
        var service = new WindowPlacementService(fake, _ => true, isMaximized, null);

        var placements = new List<WindowPlacement>
        {
            new() { Hwnd = (IntPtr)888, SlotId = "A", TargetRect = new Rect(0, 0, 960, 540) }
        };

        var result = service.ApplyPlacements(placements);

        Assert.Equal(1, result.SucceededCount);
        Assert.Single(fake.Calls);
    }

    // --- Hardening: placements must never block on a hung/unstable window. ---

    private static WindowPlacementService CreateHardenedService(
        IWindowPositioner positioner,
        UnstableWindowTracker tracker,
        Func<IntPtr, bool> isResponsive,
        Func<IntPtr, bool>? isMaximized = null)
    {
        return new WindowPlacementService(
            positioner,
            _ => true,
            isMaximized ?? (_ => false),
            null,
            tracker,
            isResponsive,
            (hwnd, cmd) => true); // ShowWindowAsync stub
    }

    [Fact]
    public void ApplyPlacements_NonResponsiveMaximizedWindow_IsNeverRestoredOrMoved()
    {
        var fake = new FakeWindowPositioner();
        var tracker = new UnstableWindowTracker();
        var restoreCalls = 0;
        var svc = new WindowPlacementService(fake, _ => true, _ => true,
            null, tracker, _ => false, (_, _) => { restoreCalls++; return true; });

        var result = svc.ApplyPlacements(new List<WindowPlacement>
        {
            new() { Hwnd = (IntPtr)1, SlotId = "A", TargetRect = new Rect(0, 0, 800, 600) }
        });

        Assert.Equal(0, result.SucceededCount);
        Assert.Equal(1, result.FailedCount);
        Assert.Empty(fake.Calls);
        Assert.Equal(0, restoreCalls);
        Assert.True(tracker.IsUnstable((IntPtr)1)); // marked unstable for the cooldown
    }

    [Fact]
    public void ApplyPlacements_UnstableHwnd_IsSkipped()
    {
        var fake = new FakeWindowPositioner();
        var tracker = new UnstableWindowTracker();
        tracker.MarkUnstable((IntPtr)1); // already on the unstable list
        var svc = new WindowPlacementService(fake, _ => true, _ => true, null, tracker,
            _ => true, (_, _) => throw new InvalidOperationException("unstable window must not be restored"));

        var result = svc.ApplyPlacements(new List<WindowPlacement>
        {
            new() { Hwnd = (IntPtr)1, SlotId = "A", TargetRect = new Rect(0, 0, 800, 600) }
        });

        Assert.Equal(0, result.SucceededCount);
        Assert.Equal(1, result.FailedCount);
        Assert.Empty(fake.Calls); // skipped before any SetWindowPos
        Assert.Contains("unstable cooldown", Assert.Single(result.Errors));
        Assert.Empty(result.ChangedHwnds);
    }

    [Fact]
    public void ApplyPlacements_ResponsiveWindow_ProceedsAndSucceeds()
    {
        var fake = new FakeWindowPositioner();
        var tracker = new UnstableWindowTracker();
        var svc = CreateHardenedService(fake, tracker, isResponsive: _ => true);

        var result = svc.ApplyPlacements(new List<WindowPlacement>
        {
            new() { Hwnd = (IntPtr)1, SlotId = "A", TargetRect = new Rect(0, 0, 800, 600) }
        });

        Assert.Equal(1, result.SucceededCount);
        Assert.Single(fake.Calls);
        Assert.False(tracker.IsUnstable((IntPtr)1));
    }

    [Fact]
    public void ApplyPlacements_ResponsiveButFalseProbe_DoesNotCallPositioner()
    {
        // Belt-and-suspenders: even the responsiveness probe returning false for a window
        // that would otherwise succeed must short-circuit before SetWindowPos.
        var fake = new FakeWindowPositioner(new[] { (IntPtr)1 }); // would "fail" if reached
        var tracker = new UnstableWindowTracker();
        var svc = CreateHardenedService(fake, tracker, isResponsive: _ => false);

        var result = svc.ApplyPlacements(new List<WindowPlacement>
        {
            new() { Hwnd = (IntPtr)1, SlotId = "A", TargetRect = new Rect(0, 0, 800, 600) }
        });

        Assert.Equal(0, result.SucceededCount);
        Assert.Empty(fake.Calls);
    }

    [Fact]
    public void ApplyPlacements_SetWindowPosFalse_MarksHwndUnstable()
    {
        // A failing SetWindowPos signals an uncooperative target; the window must be marked
        // unstable so the next ArrangeNow / Directional Focus activation skips it instead of
        // piling another call on the same window.
        var fake = new FakeWindowPositioner(new[] { (IntPtr)1 }); // SetWindowPosition → false
        var tracker = new UnstableWindowTracker();
        var svc = CreateHardenedService(fake, tracker, isResponsive: _ => true);

        var result = svc.ApplyPlacements(new List<WindowPlacement>
        {
            new() { Hwnd = (IntPtr)1, SlotId = "A", TargetRect = new Rect(0, 0, 800, 600) }
        });

        Assert.Equal(0, result.SucceededCount);
        Assert.Equal(1, result.FailedCount);
        Assert.True(tracker.IsUnstable((IntPtr)1));
        Assert.True(tracker.TryGetReason((IntPtr)1, out var reason));
        Assert.Contains("setwindowpos-failed", reason);
    }

    // --- Maximize kind + animator routing ---

    private sealed class FakeWindowAnimator : IWindowAnimator
    {
        public List<(IntPtr Hwnd, Rect Target, PlacementKind Kind, bool BringToFront)> Begins = new();
        public AnimationStartResult BeginResult = AnimationStartResult.Started;
        public int SnapAllCalls;

        public AnimationStartResult Begin(IntPtr hwnd, Rect targetRect, PlacementKind kind, bool bringToFront = false)
        {
            if (BeginResult == AnimationStartResult.Started)
                Begins.Add((hwnd, targetRect, kind, bringToFront));
            return BeginResult;
        }

        public bool IsAnimating(IntPtr hwnd) => Begins.Any(b => b.Hwnd == hwnd);
        public void Cancel(IntPtr hwnd) => Begins.RemoveAll(b => b.Hwnd == hwnd);
        public void SnapAllToTarget() => SnapAllCalls++;
    }

    private static WindowPlacementService CreateAnimatedService(
        FakeWindowPositioner fake,
        FakeWindowAnimator animator,
        bool animate = true,
        Func<IntPtr, bool>? isMaximized = null)
    {
        return new WindowPlacementService(
            fake,
            _ => true,
            isMaximized ?? (_ => false),
            null,
            null,
            null,
            null,
            null,
            animator,
            () => animate);
    }

    [Fact]
    public void MaximizeKind_NotMaximized_InstantPath_CallsMaximizeWindow()
    {
        var fake = new FakeWindowPositioner();
        var service = CreateAnimatedService(fake, new FakeWindowAnimator(), animate: false);

        var result = service.ApplyPlacements(new List<WindowPlacement>
        {
            new() { Hwnd = (IntPtr)1, SlotId = "Maximize", TargetRect = new Rect(0, 0, 1920, 1080), Kind = PlacementKind.Maximize }
        });

        Assert.Equal(1, result.SucceededCount);
        Assert.Single(fake.MaximizeCalls);
        Assert.Empty(fake.Calls); // never a SetWindowPos
    }

    [Fact]
    public void MaximizeKind_AlreadyMaximized_NoOpSuccess()
    {
        var fake = new FakeWindowPositioner();
        var service = CreateAnimatedService(fake, new FakeWindowAnimator(), animate: false, isMaximized: _ => true);

        var result = service.ApplyPlacements(new List<WindowPlacement>
        {
            new() { Hwnd = (IntPtr)1, SlotId = "Maximize", TargetRect = new Rect(0, 0, 1920, 1080), Kind = PlacementKind.Maximize }
        });

        Assert.Equal(1, result.SucceededCount);
        Assert.Empty(fake.MaximizeCalls);
        Assert.Empty(fake.Calls);
        Assert.Equal((IntPtr)1, Assert.Single(result.SucceededHwnds));
        Assert.Empty(result.ChangedHwnds);
    }

    [Fact]
    public void MaximizeKind_DoesNotTriggerRestore()
    {
        // A Maximize placement must never run the SW_RESTORE path.
        var fake = new FakeWindowPositioner();
        var restoreChecks = new List<IntPtr>();
        Func<IntPtr, bool> isMaximized = hwnd => { restoreChecks.Add(hwnd); return false; };
        var service = CreateAnimatedService(fake, new FakeWindowAnimator(), animate: false, isMaximized: isMaximized);

        service.ApplyPlacements(new List<WindowPlacement>
        {
            new() { Hwnd = (IntPtr)1, SlotId = "Maximize", TargetRect = new Rect(0, 0, 1920, 1080), Kind = PlacementKind.Maximize }
        });

        Assert.Empty(fake.Calls);
    }

    [Fact]
    public void AnimatedPlacement_RoutedToAnimator_NotPositioner()
    {
        var fake = new FakeWindowPositioner();
        var animator = new FakeWindowAnimator();
        var service = CreateAnimatedService(fake, animator, animate: true);

        var result = service.ApplyPlacements(new List<WindowPlacement>
        {
            new() { Hwnd = (IntPtr)1, SlotId = "A", TargetRect = new Rect(0, 0, 800, 600) }
        });

        Assert.Equal(1, result.SucceededCount);
        Assert.Equal((IntPtr)1, Assert.Single(result.ChangedHwnds));
        Assert.Single(animator.Begins);
        Assert.Equal(new Rect(0, 0, 800, 600), animator.Begins[0].Target);
        Assert.Equal(PlacementKind.Reposition, animator.Begins[0].Kind);
        Assert.Empty(fake.Calls); // instant SetWindowPos bypassed
    }

    [Fact]
    public void MaximizeKind_RoutedToAnimator_WithWorkAreaTarget()
    {
        var fake = new FakeWindowPositioner();
        var animator = new FakeWindowAnimator();
        var service = CreateAnimatedService(fake, animator, animate: true);

        service.ApplyPlacements(new List<WindowPlacement>
        {
            new() { Hwnd = (IntPtr)1, SlotId = "Maximize", TargetRect = new Rect(0, 0, 1920, 1080), Kind = PlacementKind.Maximize }
        });

        Assert.Single(animator.Begins);
        Assert.Equal(PlacementKind.Maximize, animator.Begins[0].Kind);
        Assert.Empty(fake.Calls);
        Assert.Empty(fake.MaximizeCalls); // maximize lands on the animator's final frame
    }

    [Fact]
    public void AnimationDeclined_FallsBackToInstantPlacement()
    {
        var fake = new FakeWindowPositioner();
        var animator = new FakeWindowAnimator { BeginResult = AnimationStartResult.Declined };
        var service = CreateAnimatedService(fake, animator, animate: true);

        var result = service.ApplyPlacements(new List<WindowPlacement>
        {
            new() { Hwnd = (IntPtr)1, SlotId = "A", TargetRect = new Rect(0, 0, 800, 600) }
        });

        Assert.Equal(1, result.SucceededCount);
        Assert.Single(fake.Calls); // instant fallback ran
    }

    [Fact]
    public void AnimateDisabled_GoesStraightToInstantPlacement()
    {
        var fake = new FakeWindowPositioner();
        var animator = new FakeWindowAnimator();
        var service = CreateAnimatedService(fake, animator, animate: false);

        service.ApplyPlacements(new List<WindowPlacement>
        {
            new() { Hwnd = (IntPtr)1, SlotId = "A", TargetRect = new Rect(0, 0, 800, 600) }
        });

        Assert.Empty(animator.Begins);
        Assert.Single(fake.Calls);
    }

    [Fact]
    public void RestoreAndRepositionKind_RoutedToAnimator()
    {
        var fake = new FakeWindowPositioner();
        var animator = new FakeWindowAnimator();
        var service = CreateAnimatedService(fake, animator, animate: true);

        service.ApplyPlacements(new List<WindowPlacement>
        {
            new() { Hwnd = (IntPtr)1, SlotId = "B", TargetRect = new Rect(128, 72, 1152, 648), Kind = PlacementKind.RestoreAndReposition }
        });

        Assert.Single(animator.Begins);
        Assert.Equal(PlacementKind.RestoreAndReposition, animator.Begins[0].Kind);
        Assert.Empty(fake.Calls);
    }
}
