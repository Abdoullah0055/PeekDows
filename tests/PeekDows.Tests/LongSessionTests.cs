using System.Diagnostics;
using PeekDows.App.Focus;
using PeekDows.Core.Services;
using Xunit.Abstractions;

namespace PeekDows.Tests;

public sealed class LongSessionTests(ITestOutputHelper output)
{
    [Fact]
    public void DesktopCache_DiscardsOldHandlesUnderChurn()
    {
        var manager = new DesktopManager();
        var service = new VirtualDesktopService(manager);
        Assert.True(service.IsWindowOnCurrentVirtualDesktop(1));
        Assert.True(service.IsWindowOnCurrentVirtualDesktop(1));
        Assert.Equal(1, manager.Reads);
        for (int i = 2; i <= 10000; i++) service.IsWindowOnCurrentVirtualDesktop(i);
        manager.Current = false;
        Assert.False(service.IsWindowOnCurrentVirtualDesktop(1));
        Assert.False(service.IsWindowOnCurrentVirtualDesktopNow(10000));
        Assert.False(service.IsWindowOnCurrentVirtualDesktop(10000));
    }

    private sealed class DesktopManager : VirtualDesktopService.IVirtualDesktopManager
    {
        public bool Current = true;
        public int Reads;
        public int IsWindowOnCurrentVirtualDesktop(nint hwnd, out bool current)
        {
            Reads++;
            current = Current;
            return 0;
        }
        public int GetWindowDesktopId(nint hwnd, out Guid desktopId) => throw new NotSupportedException();
        public int MoveWindowToDesktop(nint hwnd, ref Guid desktopId) => throw new NotSupportedException();
    }

    [Fact]
    public void RepeatedHintIcons_DoNotReopenProcessesEachTick()
    {
        using var icons = new WindowIconService();
        var windows = new NativeWindow[8];
        try
        {
            for (int i = 0; i < windows.Length; i++)
            {
                var window = windows[i] = new NativeWindow();
                window.CreateHandle(new CreateParams { Width = 300, Height = 240 });
                Assert.NotEqual("?", icons.GetEntry(window.Handle).Label);
            }
            const int ticks = 80;
            var samples = new double[ticks];
            var bytes = GC.GetAllocatedBytesForCurrentThread();
            int hits = 0;
            for (int tick = 0; tick < ticks; tick++)
            {
                var start = Stopwatch.GetTimestamp();
                foreach (var window in windows)
                    if (icons.GetEntry(window.Handle).Label != "?") hits++;
                samples[tick] = Stopwatch.GetElapsedTime(start).TotalMicroseconds;
            }
            bytes = (GC.GetAllocatedBytesForCurrentThread() - bytes) / ticks;
            Array.Sort(samples);
            output.WriteLine($"[HINT] 8 icons median={samples[40]:F2}us p95={samples[75]:F2}us alloc={bytes}B/tick");
            Assert.Equal(ticks * 8, hits);
            Assert.True(bytes < 1024, $"Warm tick allocated {bytes} bytes");
        }
        finally
        {
            foreach (var window in windows) window?.DestroyHandle();
        }
    }
}
