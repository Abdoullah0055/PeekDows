using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using PeekDows.App.Animation;
using PeekDows.Core.Models;
using PeekDows.Core.Services;
using PeekDows.Core.Win32;
using Xunit.Abstractions;

namespace PeekDows.Tests;

/// <summary>
/// Real WinForms message loops on a temporary, non-interactive desktop. No switch to
/// the test desktop, no desktop enumeration and no writes to any non-fixture HWND.
/// </summary>
[Trait("Category", "NativeJourney")]
public sealed class NativeArrangeJourneyTests(ITestOutputHelper output)
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint CreateDesktopW(string name, nint device, nint mode, uint flags, uint access, nint security);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetThreadDesktop(nint desktop);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseDesktop(nint desktop);

    [Fact]
    public async Task LayoutsAndUndoAcrossWindowThreads()
    {
        if (Environment.GetEnvironmentVariable("PEEKDOWS_NATIVE_JOURNEY") != "1") return;
        nint desktop = 0;
        var ready = new TaskCompletionSource<(Control Pump, nint[] Handles)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var host = new Thread(() =>
        {
            var windows = new List<NativeWindow>();
            try
            {
                const uint readCreateWrite = 0x01 | 0x02 | 0x80;
                desktop = CreateDesktopW($"PeekDows-Test-{Guid.NewGuid():N}", 0, 0, 0, readCreateWrite, 0);
                if (desktop == 0 || !SetThreadDesktop(desktop)) throw new Win32Exception();
                using var pump = new Control();
                _ = pump.Handle;
                for (int i = 0; i < 8; i++)
                {
                    var window = new NativeWindow();
                    windows.Add(window);
                    window.CreateHandle(new CreateParams
                    {
                        Style = unchecked((int)NativeMethods.WS_POPUP) | 0x10000000, // WS_VISIBLE
                        X = 30 + i * 8, Y = 50 + i * 4, Width = 400 + i, Height = 310
                    });
                }
                pump.BeginInvoke(() => ready.TrySetResult((pump, windows.Select(w => w.Handle).ToArray())));
                Application.Run();
            }
            catch (Exception ex) { ready.TrySetException(ex); }
            finally { foreach (var window in windows) window.DestroyHandle(); }
        }) { IsBackground = true };
        var driver = new Thread(() =>
        {
            try
            {
                if (!SetThreadDesktop(desktop)) throw new Win32Exception();
                using var pump = new Control();
                _ = pump.Handle;
                pump.BeginInvoke(async () =>
                {
                    try
                    {
                        var batch = await ready.Task;
                        await Exercise(batch.Handles);
                        completed.TrySetResult();
                    }
                    catch (Exception ex) { completed.TrySetException(ex); }
                    finally { Application.ExitThread(); }
                });
                Application.Run();
            }
            catch (Exception ex) { completed.TrySetException(ex); }
        }) { IsBackground = true };

        host.Start();
        try
        {
            var batch = await ready.Task.WaitAsync(TimeSpan.FromSeconds(30));
            try
            {
                driver.Start();
                await completed.Task.WaitAsync(TimeSpan.FromSeconds(90));
            }
            finally
            {
                batch.Pump.BeginInvoke(() => Application.ExitThread());
                Assert.True(driver.Join(TimeSpan.FromSeconds(10)));
            }
        }
        finally
        {
            Assert.True(host.Join(TimeSpan.FromSeconds(10)));
            if (desktop != 0) Assert.True(CloseDesktop(desktop));
        }
    }

    private async Task Exercise(nint[] handles)
    {
        using var directory = new TemporaryLogs();
        using var log = new FileLogger(directory.Path);
        var api = new Win32AnimationApi();
        var tracker = new UnstableWindowTracker();
        using var animation = new WindowAnimationService(api, tracker, log);
        bool animate = true;
        var service = new WindowPlacementService(log, tracker, animation, () => animate);
        var engine = new LayoutEngine();
        var history = new ArrangeHistoryService(log);
        var area = new Rect(0, 0, 1200, 660);
        var settings = new AppSettings { CustomZones = new(57, true, 43) };
        var original = handles.Select(h =>
        {
            Assert.Equal((uint)Environment.ProcessId, api.GetOwnerId(h));
            Assert.True(api.TryGetRect(h, out var rect));
            return new ManagedWindow { Hwnd = h, ProcessId = Environment.ProcessId, CurrentRect = rect, IsVisible = true };
        }).ToArray();

        async Task WaitFor(Func<bool> done, string step)
        {
            var start = Stopwatch.GetTimestamp();
            while (!done() && Stopwatch.GetElapsedTime(start).TotalSeconds < 4) await Task.Delay(5);
            Assert.True(done(), step);
        }

        bool At(nint h, Rect target) => api.TryGetRect(h, out var actual) && actual == target;
        var modes = new[] { "Grid", "Halves", "Thirds", "Custom" };
        foreach (var animated in new[] { false, true })
        {
            animate = animated;
            foreach (var mode in modes)
            {
                var placements = engine.CalculatePlacements(mode, original, area, settings);
                Assert.Equal(handles.Length, placements.Count);
                Assert.Equal(handles.Order(), placements.Select(p => p.Hwnd).Order());
                var snapshot = history.Capture(original);
                var watch = Stopwatch.StartNew();
                var result = await service.ApplyPlacementsAsync(placements, () => true);
                Assert.NotNull(result);
                Assert.Equal(handles.Length, result.SucceededCount);
                history.Commit(snapshot, result.ChangedHwnds);
                await WaitFor(() => placements.All(p => !animation.IsAnimating(p.Hwnd) && At(p.Hwnd, p.TargetRect)),
                    $"Off target after {mode}, animate={animated}");
                watch.Stop();
                Assert.True(history.CanUndo);
                history.Undo(animation.Cancel);
                await WaitFor(() => original.All(w => At(w.Hwnd, w.CurrentRect)), $"Undo {mode}, animate={animated}");
                Assert.False(history.CanUndo);
                output.WriteLine($"[JOURNEY] {mode} animated={animated} settled={watch.Elapsed.TotalMilliseconds:F2}ms undo=OK");
            }
        }

        // Retarget in flight, then undo while the following transition is still active.
        var left = engine.CalculatePlacements("Halves", original, area, settings);
        var right = engine.CalculatePlacements("Thirds", original, area, settings);
        var before = history.Capture(original);
        var first = await service.ApplyPlacementsAsync(left, () => true);
        Assert.Equal(8, first!.SucceededCount);
        history.Commit(before, first.ChangedHwnds);
        Assert.Contains(handles, animation.IsAnimating);
        var second = await service.ApplyPlacementsAsync(right, () => true);
        Assert.Equal(8, second!.SucceededCount);
        await WaitFor(() => right.All(p => !animation.IsAnimating(p.Hwnd) && At(p.Hwnd, p.TargetRect)), "Superseded");
        var last = await service.ApplyPlacementsAsync(left, () => true);
        Assert.Equal(8, last!.SucceededCount);
        Assert.Contains(handles, animation.IsAnimating);
        history.Undo(animation.Cancel);
        await Task.Delay(250);
        await WaitFor(() => original.All(w => At(w.Hwnd, w.CurrentRect)), "Undo mid-animation");
        Assert.All(handles, h => Assert.False(animation.IsAnimating(h)));
        output.WriteLine("[JOURNEY] Retarget and undo mid-animation OK");

        const int hide = 0, minimize = 6;
        Assert.True(NativeMethods.ShowWindowAsync(handles[0], hide));
        Assert.True(NativeMethods.ShowWindowAsync(handles[1], minimize));
        await WaitFor(() => !NativeMethods.IsWindowVisible(handles[0]) && NativeMethods.IsIconic(handles[1]),
            "Prepare hidden and minimized windows");
        var partial = await service.ApplyPlacementsAsync(left, () => true);
        Assert.Equal(6, partial!.SucceededCount);
        Assert.Equal(2, partial.FailedCount);
        Assert.Equal(handles.Skip(2).Order(), partial.SucceededHwnds.Order());
        await WaitFor(() => left.Where(p => partial.SucceededHwnds.Contains(p.Hwnd))
            .All(p => !animation.IsAnimating(p.Hwnd) && At(p.Hwnd, p.TargetRect)), "Remaining six windows");
        Assert.False(NativeMethods.IsWindowVisible(handles[0]));
        Assert.True(NativeMethods.IsIconic(handles[1]));
        output.WriteLine("[JOURNEY] Hidden and minimized skipped, six others on target OK");
    }

    private sealed class TemporaryLogs : IDisposable
    {
        public readonly string Path = Directory.CreateTempSubdirectory("PeekDows-Journey-").FullName;
        public void Dispose() => Directory.Delete(Path, true);
    }
}
