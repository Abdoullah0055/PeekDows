using System;
using System.Collections.Generic;
using PeekDows.App.Animation;
using PeekDows.Core.Models;
using PeekDows.Core.Services;
using PeekDows.Core.Win32;
using Xunit;

namespace PeekDows.Tests;

public class WindowAnimationServiceTests
{
    private static readonly Rect StartRect = new(0, 0, 800, 600);
    private static readonly Rect TargetRect = new(128, 72, 1152, 648);

    private sealed class FakeAnimationApi : IWindowAnimationApi
    {
        public Dictionary<IntPtr, Rect> Rects = new();
        public Dictionary<IntPtr, Rect> WorkAreas = new();
        public HashSet<IntPtr> InvalidWindows = new();
        public HashSet<IntPtr> NotificationWindows = new();
        public HashSet<IntPtr> MaximizedWindows = new();
        public List<(IntPtr Hwnd, Rect Rect, bool BringToFront)> SetWindowPosCalls = new();
        public List<IntPtr> MaximizeCalls = new();
        public List<IntPtr> RestoreCalls = new();
        public bool FailSetWindowPos;
        public bool MouseButtonsPressed;
        public uint OwnerId = 10;
        public uint GetOwnerId(IntPtr hwnd) => OwnerId;

        public bool IsWindow(IntPtr hwnd) => !InvalidWindows.Contains(hwnd);
        public bool CanArrangeWindow(IntPtr hwnd) => IsWindow(hwnd) && !NotificationWindows.Contains(hwnd);
        public bool IsZoomed(IntPtr hwnd) => MaximizedWindows.Contains(hwnd);

        public bool SetWindowPos(IntPtr hwnd, Rect rect, bool bringToFront = false)
        {
            if (FailSetWindowPos) return false;
            SetWindowPosCalls.Add((hwnd, rect, bringToFront));
            Rects[hwnd] = rect;
            return true;
        }

        public bool Maximize(IntPtr hwnd)
        {
            MaximizeCalls.Add(hwnd);
            MaximizedWindows.Add(hwnd);
            return true;
        }

        public Rect GetWorkAreaForWindow(IntPtr hwnd) => WorkAreas.TryGetValue(hwnd, out var r) ? r : new Rect(0, 0, 1920, 1080);

        public bool TryGetRect(IntPtr hwnd, out Rect rect) => Rects.TryGetValue(hwnd, out rect!);

        public bool AreMouseButtonsPressed() => MouseButtonsPressed;
        public System.Drawing.Point GetCursorPosition() => CursorPos;
        public System.Drawing.Point CursorPos = new(0, 0);
        public IntPtr WindowUnderCursor = IntPtr.Zero;
        public IntPtr WindowFromPoint(System.Drawing.Point pt) => WindowUnderCursor;
    }

    private sealed class FakeClock
    {
        public DateTime Now { get; set; } = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Local);
        public DateTime Get() => Now;
        public void AdvanceMs(int ms) => Now = Now.AddMilliseconds(ms);
    }

    private static IntPtr H(int id) => (IntPtr)id;

    private sealed class SwitchedDesktop : IVirtualDesktopService
    {
        public bool IsWindowOnCurrentVirtualDesktop(IntPtr hwnd) => true;
        public bool IsWindowOnCurrentVirtualDesktopNow(IntPtr hwnd) => hwnd != H(1);
    }

    [Theory]
    [InlineData(1, false)] // Left the desktop during verification delay.
    [InlineData(2, false)] // Mouse held over this window.
    [InlineData(3, false)] // Animation still active.
    [InlineData(4, true)]
    public void CustomRetry_RespectsLiveDesktopAndInteraction(int handle, bool expected)
    {
        var (svc, api, _) = Create();
        using var animator = svc;
        api.Rects[H(3)] = StartRect;
        svc.Begin(H(3), TargetRect, PlacementKind.Reposition);
        api.MouseButtonsPressed = true;
        api.WindowUnderCursor = H(2);
        Assert.Equal(expected, PeekDows.App.PeekDowsAppContext.CanRetryCustomPlacement(
            H(handle), new SwitchedDesktop(), svc));
    }

    [Theory]
    [InlineData(PlacementKind.Reposition)]
    [InlineData(PlacementKind.Maximize)]
    public void Pause_LeavesGrabbedWindowAloneAndSettlesOthers(PlacementKind kind)
    {
        var (svc, api, clock) = Create();
        using var animator = svc;
        var grabs = new List<IntPtr>();
        svc.Grabbed += grabs.Add;
        api.Rects[H(2)] = StartRect;
        svc.Begin(H(1), TargetRect, kind);
        svc.Begin(H(2), TargetRect, PlacementKind.Reposition);
        clock.AdvanceMs(70);
        var dragged = new Rect(400, 20, 900, 550);
        api.Rects[H(1)] = dragged;
        api.MouseButtonsPressed = true;
        api.WindowUnderCursor = H(1);

        svc.SnapAllToTarget();

        Assert.Equal(H(1), Assert.Single(grabs));
        Assert.Equal(dragged, api.Rects[H(1)]);
        Assert.Empty(api.MaximizeCalls);
        Assert.Equal(TargetRect, api.Rects[H(2)]);
        Assert.False(svc.IsAnimating(H(1)));
        Assert.False(svc.IsAnimating(H(2)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecycledHandle_CannotReceivePreviousOwnersResize(bool snap)
    {
        var (svc, api, clock) = Create();
        using var animator = svc;
        svc.Begin(1, TargetRect, PlacementKind.Reposition);
        api.OwnerId = 11;
        clock.AdvanceMs(150);
        if (snap) svc.SnapAllToTarget();
        else svc.Tick();
        Assert.False(svc.IsAnimating(1));
        Assert.Empty(api.SetWindowPosCalls);
    }

    [Fact]
    public void Frames_KeepSharedEdgesAcrossNegativeAndOddCoordinates()
    {
        var leftStart = new Rect(-1920, 0, 961, 1080);
        var rightStart = new Rect(-959, 0, 959, 1080);
        var leftEnd = new Rect(-1439, 0, 575, 900);
        var rightEnd = new Rect(-864, 0, 864, 900);
        for (int ms = 0; ms <= 150; ms++)
        {
            var progress = WindowAnimationService.EaseOutCubic(ms / 150.0);
            var left = WindowAnimationService.LerpRect(leftStart, leftEnd, progress);
            var right = WindowAnimationService.LerpRect(rightStart, rightEnd, progress);
            Assert.Equal(left.Right, right.Left);
            Assert.Equal(0, right.Right);
            Assert.Equal(left.Height, right.Height);
        }
    }

    [Fact]
    public void AdjacentAnimatedEdges_DoNotOpenOnePixelSeam()
    {
        var left = WindowAnimationService.LerpRect(new Rect(0, 0, 500, 600), new Rect(1, 0, 501, 600), 0.5);
        var right = WindowAnimationService.LerpRect(new Rect(500, 0, 400, 600), new Rect(502, 0, 400, 600), 0.5);
        Assert.Equal(501, left.Right);
        Assert.Equal(left.Right, right.Left);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TinyChangeOrRaiseAtTarget_IsNotLost(bool raise)
    {
        var (svc, _, _) = Create();
        using var animator = svc;
        var positioner = new FakeWindowPositioner();
        var placement = new WindowPlacementService(positioner, _ => true, _ => false, null, null,
            _ => true, null, animator: svc, shouldAnimate: () => true);
        var target = raise ? StartRect : StartRect with { Width = 801 };
        placement.ApplyPlacements([new() { Hwnd = 1, TargetRect = target, BringToFront = raise }]);
        var call = Assert.Single(positioner.Calls);
        Assert.Equal(target, call.Rect);
        Assert.Equal(raise, call.BringToFront);
    }

    [Fact]
    public void RestoreToWorkArea_StillPlacesWhenRestoredBoundsAreSmaller()
    {
        var (svc, api, _) = Create();
        using var animator = svc;
        var positioner = new FakeWindowPositioner();
        var placement = new WindowPlacementService(positioner, _ => true, _ => true, null, null,
            _ => true, (_, _) => true, animator: svc, shouldAnimate: () => true);
        placement.ApplyPlacements([new() { Hwnd = 1, TargetRect = api.GetWorkAreaForWindow(1),
            Kind = PlacementKind.RestoreAndReposition }]);
        Assert.Equal(new Rect(0, 0, 1920, 1080), Assert.Single(positioner.Calls).Rect);
    }

    [Theory]
    [InlineData(PlacementKind.Reposition)]
    [InlineData(PlacementKind.Maximize)]
    public void LateGrab_WinsEvenOnLastFrame(PlacementKind kind)
    {
        var (svc, api, clock) = Create();
        using var animator = svc;
        svc.Begin(H(1), TargetRect, kind);
        clock.AdvanceMs(165);
        api.MouseButtonsPressed = true;
        api.WindowUnderCursor = H(1);
        api.Rects[H(1)] = new Rect(-700, 50, 600, 500);
        svc.Tick();
        Assert.Empty(api.SetWindowPosCalls);
        Assert.Empty(api.MaximizeCalls);
        Assert.False(svc.IsAnimating(H(1)));
    }

    [Fact]
    public void TinyResize_LandsWithinThreeFrames()
    {
        var (svc, api, clock) = Create();
        using var animator = svc;
        var target = StartRect with { Width = 804 };
        svc.Begin(H(1), target, PlacementKind.Reposition);
        for (int i = 0; i < 3; i++)
        {
            clock.AdvanceMs(16);
            svc.Tick();
        }
        Assert.Equal(target, api.Rects[H(1)]);
        Assert.False(svc.IsAnimating(H(1)));
    }

    [Fact]
    public void SlowConsumer_SkipsQueuedIntermediateSizesButAlwaysGetsFinal()
    {
        var (svc, api, clock) = Create();
        using var animator = svc;
        svc.Begin(1, TargetRect, PlacementKind.Reposition);
        for (int i = 0; i < 10; i++)
        {
            api.Rects[1] = StartRect; // the last posted resize is still pending
            clock.AdvanceMs(16);
            svc.Tick();
        }
        Assert.InRange(api.SetWindowPosCalls.Count, 2, 4);
        Assert.Equal(TargetRect, api.SetWindowPosCalls[^1].Rect);
    }

    [Fact]
    public void SmallResize_OnlyWritesDistinctFramesAndLandsExactly()
    {
        var (svc, api, clock) = Create();
        using var animator = svc;
        var target = StartRect with { Width = 804 };
        svc.Begin(H(1), target, PlacementKind.Reposition);
        for (int i = 0; i < 10; i++)
        {
            clock.AdvanceMs(16);
            svc.Tick();
        }
        Assert.Equal(target, api.Rects[H(1)]);
        Assert.InRange(api.SetWindowPosCalls.Count, 2, 4);
        Assert.False(svc.IsAnimating(H(1)));
    }

    [Fact]
    public void RepeatRequest_DoesNotRestartTransition()
    {
        var (svc, api, clock) = Create();
        using var animator = svc;
        svc.Begin(H(1), TargetRect, PlacementKind.Reposition);
        clock.AdvanceMs(75);
        svc.Tick();
        svc.Begin(H(1), TargetRect, PlacementKind.Reposition);
        clock.AdvanceMs(75);
        svc.Tick();
        Assert.Equal(TargetRect, api.Rects[H(1)]);
        Assert.False(svc.IsAnimating(H(1)));
    }

    [Fact]
    public void FinalWriteFailure_TripsCooldown()
    {
        var api = new FakeAnimationApi();
        var clock = new FakeClock();
        var tracker = new UnstableWindowTracker(clock.Get);
        using var svc = new WindowAnimationService(api, clock.Get, tracker);
        api.Rects[H(1)] = StartRect;
        svc.Begin(H(1), TargetRect, PlacementKind.Reposition);
        api.FailSetWindowPos = true;
        clock.AdvanceMs(150);
        svc.Tick();
        Assert.True(tracker.IsUnstable(H(1)));
    }

    [Fact]
    public void SupersedingInstantMove_CancelsOldAnimation()
    {
        var (svc, api, clock) = Create();
        using var animator = svc;
        svc.Begin(H(1), TargetRect, PlacementKind.Reposition);
        var placement = new WindowPlacementService(new FakeWindowPositioner(), _ => true, _ => false,
            null, null, _ => true, null, animator: svc, shouldAnimate: () => false);
        placement.ApplyPlacements([new() { Hwnd = H(1), TargetRect = StartRect, SlotId = "A" }]);
        clock.AdvanceMs(160);
        svc.Tick();
        Assert.Empty(api.SetWindowPosCalls);
    }

    private static (WindowAnimationService svc, FakeAnimationApi api, FakeClock clock) Create()
    {
        var api = new FakeAnimationApi();
        var clock = new FakeClock();
        var svc = new WindowAnimationService(api, clock.Get);
        api.Rects[H(1)] = StartRect;
        return (svc, api, clock);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void NotificationDuringAnimation_IsDroppedWithoutResizeOrMaximize(bool snapToTarget)
    {
        var (service, api, clock) = Create();
        using var animation = service;
        Assert.Equal(AnimationStartResult.Started, animation.Begin(H(1), TargetRect, PlacementKind.Maximize));
        api.NotificationWindows.Add(H(1));
        clock.AdvanceMs(WindowAnimationService.DurationMs);

        if (snapToTarget)
            animation.SnapAllToTarget();
        else
            animation.Tick();

        Assert.True(api.IsWindow(H(1)));
        Assert.False(animation.IsAnimating(H(1)));
        Assert.Empty(api.SetWindowPosCalls);
        Assert.Empty(api.MaximizeCalls);
    }

    [Fact]
    public void Begin_ThenTicks_ProgressTowardTargetWithEasing()
    {
        var (svc, api, clock) = Create();
        Assert.Equal(AnimationStartResult.Started, svc.Begin(H(1), TargetRect, PlacementKind.Reposition));
        Assert.True(svc.IsAnimating(H(1)));

        clock.AdvanceMs(75); // halfway through the 150ms duration
        svc.Tick();

        var call = Assert.Single(api.SetWindowPosCalls);
        // Ease-out cubic at t=0.5 gives 0.875 progress; exact same math on both sides.
        var expected = WindowAnimationService.LerpRect(StartRect, TargetRect, WindowAnimationService.EaseOutCubic(0.5));
        Assert.Equal(expected, call.Rect);
        Assert.True(svc.IsAnimating(H(1)));
    }

    [Fact]
    public void FinalTick_SnapsExactTarget_AndStopsAnimating()
    {
        var (svc, api, clock) = Create();
        svc.Begin(H(1), TargetRect, PlacementKind.Reposition);

        clock.AdvanceMs(150);
        svc.Tick();

        Assert.Equal(TargetRect, api.Rects[H(1)]);
        Assert.False(svc.IsAnimating(H(1)));
    }

    [Fact]
    public void MaximizeKind_FinalFrameIssuesNativeMaximize()
    {
        var (svc, api, clock) = Create();
        svc.Begin(H(1), new Rect(0, 0, 1920, 1080), PlacementKind.Maximize);

        clock.AdvanceMs(150);
        svc.Tick();

        Assert.Contains(H(1), api.MaximizeCalls);
        Assert.False(svc.IsAnimating(H(1)));
    }

    [Fact]
    public void MaximizeKind_WithinOnePixelOfTarget_MaximizesImmediatelyAndCancelsOldTween()
    {
        var (svc, api, clock) = Create();
        using var animator = svc;
        Assert.Equal(AnimationStartResult.Started, svc.Begin(H(1), TargetRect, PlacementKind.Reposition));
        var positioner = new FakeWindowPositioner();
        var placement = new WindowPlacementService(positioner, _ => true, _ => false, null, null,
            _ => true, null, animator: svc, shouldAnimate: () => true);

        var result = placement.ApplyPlacements([new()
        {
            Hwnd = H(1), SlotId = "Maximize", Kind = PlacementKind.Maximize,
            TargetRect = new Rect(0, 0, StartRect.Width + 1, StartRect.Height)
        }]);

        Assert.Equal(H(1), Assert.Single(positioner.MaximizeCalls));
        Assert.Equal(H(1), Assert.Single(result.ChangedHwnds));
        Assert.False(svc.IsAnimating(H(1)));
        clock.AdvanceMs(150);
        svc.Tick();
        Assert.Empty(api.SetWindowPosCalls);
        Assert.Empty(api.MaximizeCalls);
    }

    [Fact]
    public void AnimatedRestore_PostsExactlyOneRestore_AndStartsFromWorkArea()
    {
        var (svc, api, clock) = Create();
        using var animator = svc;
        var workArea = new Rect(0, 0, 1920, 1080);
        api.WorkAreas[H(1)] = workArea;
        var positioner = new FakeWindowPositioner();
        var placement = new WindowPlacementService(positioner, _ => true, _ => true, null, null,
            _ => true, (hwnd, command) =>
            {
                Assert.Equal(NativeMethods.SW_RESTORE, command);
                api.RestoreCalls.Add(hwnd);
                return true;
            }, animator: svc, shouldAnimate: () => true);

        var result = placement.ApplyPlacements([new()
        {
            Hwnd = H(1), SlotId = "A", Kind = PlacementKind.RestoreAndReposition, TargetRect = TargetRect
        }]);
        clock.AdvanceMs(75);
        svc.Tick();

        Assert.Equal(H(1), Assert.Single(api.RestoreCalls));
        Assert.Equal(H(1), Assert.Single(result.SucceededHwnds));
        Assert.Equal(WindowAnimationService.LerpRect(workArea, TargetRect, WindowAnimationService.EaseOutCubic(0.5)),
            Assert.Single(api.SetWindowPosCalls).Rect);
        Assert.Empty(positioner.Calls);
    }

    [Fact]
    public void AnimatedRestore_DeclinedTweenAndFailedMove_CanStillBeUndone()
    {
        var (svc, api, _) = Create();
        using var animator = svc;
        api.InvalidWindows.Add(H(1));
        var positioner = new FakeWindowPositioner([H(1)]);
        var placement = new WindowPlacementService(positioner, _ => true, _ => true, null, null,
            _ => true, (_, _) => true, animator: svc, shouldAnimate: () => true);
        var history = new ArrangeHistoryService(isWindowValid: _ => true);
        var snapshot = history.Capture([new() { Hwnd = H(1), CurrentRect = StartRect, IsMaximized = true }]);

        var result = placement.ApplyPlacements([new()
        {
            Hwnd = H(1), SlotId = "A", Kind = PlacementKind.RestoreAndReposition, TargetRect = TargetRect
        }]);
        history.Commit(snapshot, result.ChangedHwnds);

        Assert.Empty(result.SucceededHwnds);
        Assert.Equal(H(1), Assert.Single(result.ChangedHwnds));
        Assert.True(history.CanUndo);
        var undo = new FakeWindowPositioner();
        history.Undo(undo, svc.Cancel);
        Assert.Equal(H(1), Assert.Single(undo.MaximizeCalls));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnimationWithNoChange_OnlyReportsMutationIfRestoreWasAccepted(bool isMaximized)
    {
        var (svc, api, _) = Create();
        using var animator = svc;
        api.WorkAreas[H(1)] = StartRect;
        var positioner = new FakeWindowPositioner();
        var placement = new WindowPlacementService(positioner, _ => true, _ => isMaximized, null, null,
            _ => true, (_, _) => true, animator: svc, shouldAnimate: () => true);

        var result = placement.ApplyPlacements([new()
        {
            Hwnd = H(1), SlotId = "A", TargetRect = StartRect,
            Kind = isMaximized ? PlacementKind.RestoreAndReposition : PlacementKind.Reposition
        }]);

        Assert.Equal(H(1), Assert.Single(result.SucceededHwnds));
        Assert.Equal(isMaximized, result.ChangedHwnds.Contains(H(1)));
        Assert.False(svc.IsAnimating(H(1)));
        Assert.Empty(positioner.Calls);
    }

    [Fact]
    public void MaximizeKind_AlreadyZoomed_IsNoOpButSucceeds()
    {
        var (svc, api, clock) = Create();
        api.MaximizedWindows.Add(H(1));

        var began = svc.Begin(H(1), new Rect(0, 0, 1920, 1080), PlacementKind.Maximize);

        Assert.Equal(AnimationStartResult.NoChange, began);
        Assert.False(svc.IsAnimating(H(1)));
        Assert.Empty(api.MaximizeCalls);
    }

    [Fact]
    public void NewerBegin_SupersedesOlderTween()
    {
        var (svc, api, clock) = Create();
        svc.Begin(H(1), TargetRect, PlacementKind.Reposition);

        clock.AdvanceMs(40);
        var newTarget = new Rect(0, 0, 640, 480);
        svc.Begin(H(1), newTarget, PlacementKind.Reposition);

        clock.AdvanceMs(150);
        svc.Tick();

        // The final snap must go to the NEW target, not the first one.
        Assert.Equal(newTarget, api.Rects[H(1)]);
        Assert.False(svc.IsAnimating(H(1)));
    }

    [Fact]
    public void UserGrab_DeviationBeyondThreshold_CancelsTween()
    {
        var (svc, api, clock) = Create();
        svc.Begin(H(1), TargetRect, PlacementKind.Reposition);

        // Advance past the grab-detection grace period, then simulate the user dragging
        // the window far away from where the tween should be — with a mouse button held.
        clock.AdvanceMs(75);
        api.MouseButtonsPressed = true;
        api.WindowUnderCursor = H(1);
        api.Rects[H(1)] = new Rect(600, 400, 800, 600);
        svc.Tick();

        Assert.False(svc.IsAnimating(H(1)));
        // The animator must NOT have written its expected rect over the user's position.
        Assert.Equal(new Rect(600, 400, 800, 600), api.Rects[H(1)]);
    }

    [Fact]
    public void DeviationWithoutMouseButtons_DoesNotCancel_AsyncLagIsNotAGrab()
    {
        var (svc, api, clock) = Create();
        svc.Begin(H(1), TargetRect, PlacementKind.Reposition);

        // Past grace, the window lags far behind the commanded path (async SetWindowPos
        // still in flight) but NO mouse button is held — this must NOT be a grab:
        // production logs show false "user grab" cancels exactly in this situation.
        clock.AdvanceMs(75);
        api.Rects[H(1)] = new Rect(300, 200, 1000, 660);
        svc.Tick();

        Assert.True(svc.IsAnimating(H(1)));
        // The animator kept driving the tween toward the target.
        Assert.NotEmpty(api.SetWindowPosCalls);
    }

    [Fact]
    public void DeviationDuringGracePeriod_DoesNotCancel()
    {
        var (svc, api, clock) = Create();
        svc.Begin(H(1), TargetRect, PlacementKind.RestoreAndReposition);

        // Within the 50ms grace: async restore landing is not a user grab.
        clock.AdvanceMs(16);
        api.Rects[H(1)] = new Rect(300, 200, 900, 700);
        svc.Tick();

        Assert.True(svc.IsAnimating(H(1)));
    }

    [Fact]
    public void VanishedWindow_TweenDropped()
    {
        var (svc, api, clock) = Create();
        svc.Begin(H(1), TargetRect, PlacementKind.Reposition);

        clock.AdvanceMs(16);
        api.InvalidWindows.Add(H(1));
        svc.Tick();

        Assert.False(svc.IsAnimating(H(1)));
    }

    [Fact]
    public void SetWindowPosFailure_CancelsTween()
    {
        var (svc, api, clock) = Create();
        svc.Begin(H(1), TargetRect, PlacementKind.Reposition);

        clock.AdvanceMs(16);
        api.FailSetWindowPos = true;
        svc.Tick();

        Assert.False(svc.IsAnimating(H(1)));
    }

    [Fact]
    public void SnapAllToTarget_WritesFinalRects_IncludingMaximize_AndClears()
    {
        var (svc, api, clock) = Create();
        svc.Begin(H(1), TargetRect, PlacementKind.Reposition);
        api.Rects[H(2)] = new Rect(10, 10, 400, 300);
        svc.Begin(H(2), new Rect(0, 0, 1920, 1080), PlacementKind.Maximize);

        clock.AdvanceMs(30);
        svc.SnapAllToTarget();

        Assert.Equal(TargetRect, api.Rects[H(1)]);
        Assert.Contains(H(2), api.MaximizeCalls);
        Assert.False(svc.IsAnimating(H(1)));
        Assert.False(svc.IsAnimating(H(2)));

        // Subsequent ticks are no-ops (registry empty) and must not write again.
        int callCount = api.SetWindowPosCalls.Count;
        svc.Tick();
        Assert.Equal(callCount, api.SetWindowPosCalls.Count);
    }

    [Fact]
    public void Begin_InvalidWindow_DeclinesAnimation()
    {
        var (svc, api, _) = Create();
        api.InvalidWindows.Add(H(1));
        Assert.Equal(AnimationStartResult.Declined, svc.Begin(H(1), TargetRect, PlacementKind.Reposition));
    }

    [Fact]
    public void Begin_AlreadyAtTarget_ReturnsNoChangeWithoutAnimating()
    {
        var (svc, api, _) = Create();
        api.Rects[H(1)] = TargetRect;
        var began = svc.Begin(H(1), TargetRect, PlacementKind.Reposition);
        Assert.Equal(AnimationStartResult.NoChange, began);
        Assert.False(svc.IsAnimating(H(1)));
        Assert.Empty(api.SetWindowPosCalls);
    }
}
