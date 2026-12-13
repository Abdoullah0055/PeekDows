using System;
using System.Collections.Generic;
using System.Linq;
using PeekDows.Core.Models;
using PeekDows.Core.Win32;

namespace PeekDows.Core.Services;

public class WindowDiscoveryService
{
    private Dictionary<IntPtr, ManagedWindow> _knownWindows = new();
    private readonly Func<bool, IReadOnlyList<RawWindowInfo>> _windowSource;

    public WindowDiscoveryService() : this(DefaultWindowSource) { }

    internal WindowDiscoveryService(Func<IReadOnlyList<RawWindowInfo>> windowSource)
        : this(_ => windowSource()) { }

    private WindowDiscoveryService(Func<bool, IReadOnlyList<RawWindowInfo>> windowSource)
    {
        _windowSource = windowSource;
    }

    public IReadOnlyList<RawWindowInfo> GetTopLevelWindows()
    {
        return _windowSource(false);
    }

    public IReadOnlyList<RawWindowInfo> GetDirectionalFocusWindows() => _windowSource(true);

    public WindowDiscoveryService Fork()
    {
        var fork = new WindowDiscoveryService(_windowSource);
        fork.AdoptBaseline(this);
        return fork;
    }

    public void AdoptBaseline(WindowDiscoveryService source) =>
        _knownWindows = source._knownWindows.ToDictionary(entry => entry.Key, entry => entry.Value.Copy());

    public WindowDiff Refresh(WindowClassifier classifier)
    {
        var rawWindows = GetTopLevelWindows();
        var now = DateTime.UtcNow;

        var current = new Dictionary<IntPtr, ManagedWindow>(rawWindows.Count);
        var currentEligible = new List<ManagedWindow>(rawWindows.Count);
        List<ManagedWindow>? added = null;
        List<ManagedWindow>? removed = null;

        foreach (var raw in rawWindows)
        {
            if (!classifier.IsEligible(raw)) continue;

            if (!_knownWindows.TryGetValue(raw.Hwnd, out var window) || window.ProcessId != raw.ProcessId)
            {
                window = ManagedWindow.FromRaw(raw, now);
                (added ??= []).Add(window);
            }
            else
            {
                window.Title = raw.Title;
                window.CurrentRect = raw.CurrentRect;
                window.IsVisible = raw.IsVisible;
                window.IsMinimized = raw.IsMinimized;
                window.IsMaximized = raw.IsMaximized;
                window.IsForeground = raw.IsForeground;
                window.LastSeenAt = now;
            }

            if (window.IsForeground) window.LastFocusedAt = now;
            current.Add(raw.Hwnd, window);
            currentEligible.Add(window);
        }

        foreach (var (hwnd, previous) in _knownWindows)
        {
            if (!current.TryGetValue(hwnd, out var live) || previous.ProcessId != live.ProcessId)
                (removed ??= []).Add(previous);
        }

        _knownWindows = current;
        return new WindowDiff
        {
            Added = added ?? [],
            Removed = removed ?? [],
            Current = currentEligible
        };
    }

    public IReadOnlyList<ManagedWindow> GetKnownWindows() => _knownWindows.Values.ToList();

    private static IReadOnlyList<RawWindowInfo> DefaultWindowSource(bool includeSmallWindows)
    {
        var windows = new List<RawWindowInfo>();
        // P-C2 fix: cache foreground once instead of per-window.
        IntPtr fgHwnd = NativeMethods.GetForegroundWindow();
        var pidNameCache = new Dictionary<uint, string>();
        var sbTitle = new System.Text.StringBuilder(256);
        var sbClass = new System.Text.StringBuilder(256);
        NativeMethods.EnumWindows((hwnd, lParam) =>
        {
            bool isVisible = NativeMethods.IsWindowVisible(hwnd);
            if (!isVisible) return true;
            bool isMinimized = NativeMethods.IsIconic(hwnd);
            if (isMinimized) return true;

            // P-C1: fast DWM check deferred — but still needed for IsEligible. Call here to avoid title/class alloc for cloaked.
            bool isCloaked = false;
            if (MonitorNativeMethods.DwmGetWindowAttribute(hwnd, MonitorNativeMethods.DWMWA_CLOAKED, out int cloakedVal, sizeof(int)) == 0)
            {
                isCloaked = cloakedVal != 0;
                if (isCloaked) return true;
            }

            if (!NativeMethods.GetWindowRect(hwnd, out var nativeRect)) return true;
            var rect = new Rect(nativeRect.left, nativeRect.top, nativeRect.right - nativeRect.left, nativeRect.bottom - nativeRect.top);
            if (!includeSmallWindows && (rect.Width < 250 || rect.Height < 180)) return true;

            sbTitle.Clear();
            if (NativeMethods.GetWindowText(hwnd, sbTitle, sbTitle.Capacity) == 0) return true;
            string title = sbTitle.ToString();
            if (string.IsNullOrWhiteSpace(title)) return true;

            sbClass.Clear();
            if (NativeMethods.GetClassName(hwnd, sbClass, sbClass.Capacity) == 0 ||
                !NativeMethods.TryGetWindowStyles(hwnd, out uint style, out uint extendedStyle))
                return true;
            string className = sbClass.ToString();

            NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
            if (!pidNameCache.TryGetValue(pid, out string? processName))
            {
                try
                {
                    using var process = System.Diagnostics.Process.GetProcessById((int)pid);
                    processName = process.ProcessName + ".exe";
                }
                catch { processName = "unknown.exe"; }
                pidNameCache[pid] = processName;
            }

            bool isMaximized = NativeMethods.IsZoomed(hwnd);
            bool isForeground = fgHwnd == hwnd;

            windows.Add(new RawWindowInfo
            {
                Hwnd = hwnd,
                Title = title,
                ClassName = className,
                ProcessId = (int)pid,
                ProcessName = processName,
                WindowStyle = style,
                ExtendedWindowStyle = extendedStyle,
                CurrentRect = rect,
                IsVisible = true,
                IsMinimized = false,
                IsMaximized = isMaximized,
                IsForeground = isForeground,
                IsCloaked = false
            });

            return true;
        }, IntPtr.Zero);

        return windows;
    }
}
