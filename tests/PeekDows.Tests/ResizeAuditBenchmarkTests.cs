using System.Diagnostics;
using PeekDows.App.Animation;
using PeekDows.Core.Models;
using PeekDows.Core.Services;
using PeekDows.Core.Win32;
using Xunit.Abstractions;

namespace PeekDows.Tests;

[Trait("Category", "PerformanceBenchmark")]
public sealed class ResizeAuditBenchmarkTests(ITestOutputHelper output)
{
    private void Measure(string name, Action action, int batch)
    {
        for (int i = 0; i < batch; i++) action();
        var samples = new double[31];
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < samples.Length; i++)
        {
            long start = Stopwatch.GetTimestamp();
            for (int j = 0; j < batch; j++) action();
            samples[i] = Stopwatch.GetElapsedTime(start).TotalMicroseconds / batch;
        }
        bytes = (GC.GetAllocatedBytesForCurrentThread() - bytes) / (samples.Length * batch);
        Array.Sort(samples);
        output.WriteLine($"[AUDIT] {name} median={samples[15]:F4}us p95={samples[29]:F4}us alloc={bytes}B");
    }

    [Fact]
    public void ArrangeAndDiscovery()
    {
        var raw = Enumerable.Range(1, 100).Select(i => new RawWindowInfo
        {
            Hwnd = i, ProcessId = 1000000 + i, ProcessName = "editor.exe", ClassName = "Editor",
            Title = "Document", CurrentRect = new(0, 0, 800, 600), IsVisible = true
        }).ToArray();
        var settings = new AppSettings();
        var classifier = new WindowClassifier(settings);
        var discovery = new WindowDiscoveryService(() => raw);
        Measure("refresh100", () => discovery.Refresh(classifier), 300);
        var engine = new LayoutEngine();
        var area = new Rect(0, 0, 1920, 1080);
        var windows = discovery.Refresh(classifier).Current.Take(8).ToArray();
        Measure("grid8", () => engine.CalculateClassicPeekGridPlacements(windows, area, settings), 1000);
        var positioner = new FakeWindowPositioner();
        var placement = new WindowPlacementService(positioner);
        Measure("refresh100+grid8+apply", () =>
        {
            var current = discovery.Refresh(classifier).Current;
            placement.ApplyPlacements(engine.CalculateClassicPeekGridPlacements(current, area, settings));
            positioner.Calls.Clear();
        }, 200);

        var now = DateTime.UtcNow;
        var tracker = new UnstableWindowTracker();
        for (int i = 1; i <= 1000; i++) tracker.MarkUnstable(i, now.AddMinutes(-i));
        Measure("cooldown1000expired", () => tracker.HasRecentUnstable(now), 1000);
    }

    // Opt in to Win32. Only resize private hidden windows, never touch the user's desktop.
    [Fact]
    public void NativeResize()
    {
        if (Environment.GetEnvironmentVariable("PEEKDOWS_NATIVE_BENCH") != "1") return;
        var forms = new List<Form>();
        try
        {
            var api = new HiddenWindows();
            for (int i = 0; i < 8; i++)
            {
                var form = new Form { FormBorderStyle = FormBorderStyle.None, ShowInTaskbar = false };
                forms.Add(form);
                _ = form.Handle;
            }
            var handles = forms.Select(f => f.Handle).ToArray();
            Assert.All(handles, hwnd => Assert.True(api.CanArrangeWindow(hwnd)));
            Measure("nativeEligibility", () => api.CanArrangeWindow(handles[0]), 1000);
            var clock = DateTime.UtcNow;
            using var service = new WindowAnimationService(api, () => clock);
            foreach (int distance in new[] { 4, 480 })
            {
                var a = new Rect(0, 0, 700, 500);
                var b = new Rect(0, 0, 700 + distance, 500 + distance);
                foreach (var hwnd in handles) Assert.True(api.SetWindowPos(hwnd, a));
                api.Writes = 0;
                bool forward = true;
                Measure($"nativeResize8x{distance}", () =>
                {
                    foreach (var hwnd in handles)
                        service.Begin(hwnd, forward ? b : a, PlacementKind.Reposition);
                    for (int tick = 0; tick < 10; tick++)
                    {
                        clock = clock.AddMilliseconds(16);
                        service.Tick();
                    }
                    forward = !forward;
                }, 4);
                output.WriteLine($"[AUDIT] distance={distance} writes/transition={api.Writes / 128.0}");
                Assert.True(api.Writes > 0);
                foreach (var hwnd in handles)
                {
                    Assert.True(api.TryGetRect(hwnd, out var actual));
                    Assert.Equal(a, actual);
                    Assert.False(NativeMethods.IsWindowVisible(hwnd));
                }
            }
        }
        finally { foreach (var form in forms) form.Dispose(); }
    }

    private sealed class HiddenWindows : IWindowAnimationApi
    {
        private readonly Win32AnimationApi _native = new();
        public int Writes;
        public uint GetOwnerId(nint hwnd)
        {
            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            return pid;
        }
        public bool IsWindow(nint hwnd) => _native.IsWindow(hwnd);
        public bool CanArrangeWindow(nint hwnd) => WindowClassifier.CanArrangeNativeWindow(hwnd);
        public bool IsZoomed(nint hwnd) => false;
        public bool TryGetRect(nint hwnd, out Rect rect) => _native.TryGetRect(hwnd, out rect);
        public bool SetWindowPos(nint hwnd, Rect rect, bool bringToFront = false)
        {
            Writes++;
            return NativeMethods.SetWindowPos(hwnd, 0, rect.Left, rect.Top, rect.Width, rect.Height,
                NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOZORDER | NativeMethods.SWP_ASYNCWINDOWPOS);
        }
        public bool AreMouseButtonsPressed() => false;
        public bool Maximize(nint hwnd) => throw new NotSupportedException();
        public Rect GetWorkAreaForWindow(nint hwnd) => throw new NotSupportedException();
        public Point GetCursorPosition() => throw new NotSupportedException();
        public nint WindowFromPoint(Point pt) => throw new NotSupportedException();
    }
}
