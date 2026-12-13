using System.Diagnostics;
using PeekDows.App.Animation;
using PeekDows.Core.Models;
using PeekDows.Core.Services;
using PeekDows.Core.Win32;
using Xunit.Abstractions;

namespace PeekDows.Tests;

// Opt-in Windows integration tests. No desktop enumeration, activation or input injection.
[Trait("Category", "PerformanceBenchmark")]
public sealed class WindowLoopBenchmarkTests(ITestOutputHelper output)
{
    private const int Count = 8;
    private static bool Enabled => Environment.GetEnvironmentVariable("PEEKDOWS_NATIVE_BENCH") == "1";

    private static Task RunOnUiThread(Func<Task> test)
    {
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var pump = new Control();
                _ = pump.Handle;
                pump.BeginInvoke(async () =>
                {
                    try { await test(); completion.TrySetResult(); }
                    catch (Exception ex) { completion.TrySetException(ex); }
                    finally { Application.ExitThread(); }
                });
                Application.Run();
            }
            catch (Exception ex) { completion.TrySetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task.WaitAsync(TimeSpan.FromSeconds(100));
    }

    [Fact]
    public Task NativeTimer() => !Enabled ? Task.CompletedTask : RunOnUiThread(async () =>
    {
        using var windows = new HiddenBatch(Count);
        var api = new MeasuredApi(windows.Handles[0]);
        using var animation = new WindowAnimationService(api);
        var first = new List<double>();
        var last = new List<double>();
        var gaps = new List<double>();
        int writes = 0;
        for (int run = -1; run < 30; run++)
        {
            var target = run % 2 == 0 ? new Rect(0, 0, 640, 480) : new Rect(0, 0, 1120, 960);
            api.Start();
            foreach (var h in windows.Handles)
                Assert.Equal(AnimationStartResult.Started, animation.Begin(h, target, PlacementKind.Reposition));

            await api.Landed.Task.WaitAsync(TimeSpan.FromSeconds(10));
            while (windows.Handles.Any(animation.IsAnimating)) await Task.Delay(1);
            foreach (var h in windows.Handles)
            {
                Assert.True(api.TryGetRect(h, out var rect));
                Assert.Equal(target, rect);
                Assert.False(NativeMethods.IsWindowVisible(h));
                Assert.False(animation.IsAnimating(h));
            }
            if (run < 0) continue;
            first.Add(api.Stamps[0]);
            last.Add(api.Stamps[^1]);
            for (int i = 1; i < api.Stamps.Count; i++)
                gaps.Add(api.Stamps[i] - api.Stamps[i - 1]);
            writes += api.Writes;
        }
        Report("first-frame", first);
        Report("last-frame", last);
        if (gaps.Count > 0) Report("frame-gap", gaps);
        output.WriteLine($"[LOOP] writes/transition={writes / 30.0:F1}");
    });

    [Fact]
    public Task SlowTargets() => !Enabled ? Task.CompletedTask : RunOnUiThread(async () =>
    {
        using var release = new ManualResetEventSlim();
        var ready = new TaskCompletionSource<nint[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var stalled = new Thread(() =>
        {
            try
            {
                using var batch = new HiddenBatch(Count);
                ready.SetResult(batch.Handles);
                release.Wait(TimeSpan.FromSeconds(60));
            }
            catch (Exception ex) { ready.TrySetException(ex); }
        }) { IsBackground = true };
        stalled.Start();
        try
        {
            using var healthy = new HiddenBatch(1);
            var handles = await ready.Task.WaitAsync(TimeSpan.FromSeconds(15));
            var plan = handles.Append(healthy.Handles[0]).Select(h =>
                new WindowPlacement { Hwnd = h, TargetRect = new Rect(0, 0, 920, 720) }).ToArray();

            var ui = new List<double>();
            var total = new List<double>();
            for (int i = -1; i < 3; i++)
            {
                var positioner = new FakeWindowPositioner();
                var service = new WindowPlacementService(positioner, NativeMethods.IsWindow, _ => false,
                    null, new UnstableWindowTracker(), h => NativeMethods.SendMessageTimeout(
                        h, NativeMethods.WM_NULL, 0, 0, NativeMethods.SMTO_ABORTIFHUNG, 200, out _) != 0, null);

                var heartbeat = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
                var watch = Stopwatch.StartNew();
                SynchronizationContext.Current!.Post(_ => heartbeat.SetResult(watch.Elapsed.TotalMilliseconds), null);
                var uiThread = Environment.CurrentManagedThreadId;
                int commitThread = 0;
                var result = await service.ApplyPlacementsAsync(plan, () => true, _ =>
                {
                    commitThread = Environment.CurrentManagedThreadId;
                    return true;
                });
                double elapsed = watch.Elapsed.TotalMilliseconds;
                double delay = await heartbeat.Task;
                Assert.Equal(uiThread, commitThread);
                Assert.NotNull(result);
                Assert.Equal(Count, result.FailedCount);
                Assert.Equal(healthy.Handles[0], Assert.Single(positioner.Calls).Hwnd);
                if (i < 0) continue;
                ui.Add(delay);
                total.Add(elapsed);
            }
            Report("UI-message", ui);
            Report("batch", total);
            Assert.True(ui.Max() < 500, "The UI was blocked by the responsiveness probes.");
        }
        finally
        {
            release.Set();
            Assert.True(stalled.Join(TimeSpan.FromSeconds(10)));
        }
    });

    private void Report(string metric, List<double> samples)
    {
        samples.Sort();
        output.WriteLine($"[LOOP] {metric} n={samples.Count} median={samples[samples.Count / 2]:F3}ms p95={samples[(int)(samples.Count * 0.95)]:F3}ms");
    }

    private sealed class HiddenBatch : IDisposable
    {
        private readonly List<NativeWindow> _windows = [];
        public nint[] Handles { get; }
        public HiddenBatch(int count)
        {
            for (int i = 0; i < count; i++)
            {
                var window = new NativeWindow();
                _windows.Add(window);
                window.CreateHandle(new CreateParams
                {
                    Style = unchecked((int)NativeMethods.WS_POPUP),
                    Width = 640, Height = 480
                });
            }
            Handles = _windows.Select(w => w.Handle).ToArray();
        }

        public void Dispose()
        {
            foreach (var window in _windows) window.DestroyHandle();
        }
    }

    private sealed class MeasuredApi(nint first) : IWindowAnimationApi
    {
        private readonly Win32AnimationApi _native = new();
        private readonly Stopwatch _watch = new();
        public readonly List<double> Stamps = [];
        public TaskCompletionSource Landed { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Writes;
        public void Start()
        {
            Writes = 0;
            Stamps.Clear();
            Landed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _watch.Restart();
        }

        public bool IsWindow(nint h) => _native.IsWindow(h);
        public uint GetOwnerId(nint h)
        {
            NativeMethods.GetWindowThreadProcessId(h, out uint pid);
            return pid;
        }
        public bool CanArrangeWindow(nint h) => WindowClassifier.CanArrangeNativeWindow(h);
        public bool IsZoomed(nint h) => false;
        public bool TryGetRect(nint h, out Rect rect) => _native.TryGetRect(h, out rect);
        public bool SetWindowPos(nint h, Rect rect, bool bringToFront = false)
        {
            if (h == first) Stamps.Add(_watch.Elapsed.TotalMilliseconds);
            Writes++;
            bool ok = NativeMethods.SetWindowPos(h, 0, rect.Left, rect.Top, rect.Width, rect.Height,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_ASYNCWINDOWPOS);
            if (h == first && rect.Width is 640 or 1120) Landed.TrySetResult();
            return ok;
        }
        public bool AreMouseButtonsPressed() => false;
        public bool Maximize(nint hwnd) => throw new NotSupportedException();
        public Rect GetWorkAreaForWindow(nint hwnd) => throw new NotSupportedException();
        public Point GetCursorPosition() => throw new NotSupportedException();
        public nint WindowFromPoint(Point pt) => throw new NotSupportedException();
    }
}
