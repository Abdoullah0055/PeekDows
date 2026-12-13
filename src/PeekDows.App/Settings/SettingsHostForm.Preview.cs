using System.Text.Json;
using PeekDows.Core.Models;

namespace PeekDows.App.Settings;

internal sealed record PreviewDisplay(string Number, Rect Bounds, Rect Work, bool Primary, bool Here)
{
    internal static PreviewDisplay[] Capture(IntPtr host)
    {
        var here = Screen.FromHandle(host);
        static Rect Box(Rectangle r) => new(r.X, r.Y, r.Width, r.Height);
        return Screen.AllScreens.OrderBy(s => s.DeviceName).Select((s, i) =>
        {
            var suffix = Path.GetFileName(s.DeviceName);
            var number = suffix.StartsWith("DISPLAY", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(suffix.AsSpan(7), out var n) ? n.ToString() : "S" + (i + 1);
            return new PreviewDisplay(number, Box(s.Bounds), Box(s.WorkingArea), s.Primary, s.DeviceName == here.DeviceName);
        }).ToArray();
    }
}

public sealed partial class SettingsHostForm
{
    private TaskCompletionSource<bool>? _answer;
    private IReadOnlyList<PreviewWindow> _entries = [];
    private PreviewDisplay[] _displays = [];
    private readonly List<Form> _badges = [];
    private bool _previewRunning;
    private string? _lastScreen;

    private void UpdatePreviewLocation()
    {
        if (_answer == null || IsStopping || WindowState == FormWindowState.Minimized) return;
        var current = Screen.FromHandle(Handle).DeviceName;
        if (current == _lastScreen) return;
        _lastScreen = current;
        var here = ReadDisplays(Handle).FirstOrDefault(d => d.Here)?.Number;
        PostMessageToPage(JsonSerializer.Serialize(new { type = "previewLocation", here }));
    }

    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<IntPtr, PreviewDisplay[]> ReadDisplays { get; set; } = PreviewDisplay.Capture;

    private async void HandlePreview(string action)
    {
        if (action == "open")
        {
            if (_previewRunning || _isDirty)
            {
                PostMessageToPage("{\"type\":\"previewUnavailable\"}");
                return;
            }
            _previewRunning = true;
            bool presented = false;
            try
            {
                await _controller.PreviewInline(windows =>
                {
                    if (IsStopping) return Task.FromResult(false);
                    _entries = windows;
                    _displays = ReadDisplays(Handle);
                    _lastScreen = Screen.FromHandle(Handle).DeviceName;
                    if (_displays.Length == 0 || windows.Any(w => !_displays.Any(d => d.Work == w.Screen)))
                        return Task.FromResult(false);
                    var message = JsonSerializer.Serialize(new { type = "desktopPreview", windows, displays = _displays },
                        JsonSerializerOptions.Web);
                    _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    if (_webView?.CoreWebView2 is not { } core || !IsSettingsDocument(core.Source))
                        return Task.FromResult(false);
                    core.PostWebMessageAsJson(message);
                    presented = true;
                    return _answer.Task;
                });
            }
            catch (Exception ex) { _logger?.Error("Desktop preview failed", ex); }
            finally
            {
                _previewRunning = false;
                if (_answer != null) EndPreview(false);
                if (!presented && !IsStopping) PostMessageToPage("{\"type\":\"previewUnavailable\"}");
            }
            return;
        }
        if (_answer == null) return;
        if (action is "apply" or "cancel")
            EndPreview(action == "apply" && _entries.Any(w => w.Target.HasValue));
        else if (action == "identify")
        {
            if (_badges.Count > 0) return;
            try
            {
                foreach (var display in _displays)
                {
                    var badge = new DisplayBadge(display);
                    _badges.Add(badge);
                    badge.Show(this);
                }
                var batch = _badges.ToArray();
                await Task.Delay(2500);
                foreach (var badge in batch)
                    if (_badges.Remove(badge)) badge.Dispose();
            }
            catch (Exception ex)
            {
                HideBadges();
                _logger?.Error("Display identification failed", ex);
            }
        }
        else if ((action.StartsWith("inspect:", StringComparison.Ordinal) ||
            action.StartsWith("current:", StringComparison.Ordinal)) &&
            int.TryParse(action.AsSpan(8), out int i) && (uint)i < (uint)_entries.Count)
        {
            HideBadges();
            var window = _entries[i];
            try
            {
                using var overlay = new PreviewOutline(action.StartsWith("current:", StringComparison.Ordinal)
                    ? window with { Target = null } : window);
                overlay.ShowDialog(this);
                if (!IsStopping) _webView?.Focus();
            }
            catch (Exception ex) { _logger?.Error("Full-size preview failed", ex); }
        }
    }

    private void HideBadges()
    {
        foreach (var badge in _badges) badge.Dispose();
        _badges.Clear();
    }

    private void EndPreview(bool apply)
    {
        HideBadges();
        _answer?.TrySetResult(apply);
        _answer = null;
        _entries = [];
        _displays = [];
    }
}

internal sealed class DisplayBadge : Form
{
    private readonly PreviewDisplay _display;
    protected override bool ShowWithoutActivation => true;
    public DisplayBadge(PreviewDisplay display)
    {
        _display = display;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        BackColor = Color.FromArgb(20, 29, 50);
        TopMost = true;
        var area = display.Work;
        Location = new Point(area.Left + 28, area.Top + 28);
        Shown += (_, _) => ClientSize = LogicalToDeviceUnits(new Size(230, 134));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        using var number = new Font("Segoe UI", 40, FontStyle.Bold);
        var label = _display.Primary ? "Primary display" : "Display";
        const TextFormatFlags flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter;
        TextRenderer.DrawText(e.Graphics, _display.Number, number, new Rectangle(0,0,Width,Height*2/3),
            Color.FromArgb(156,189,255), flags);
        TextRenderer.DrawText(e.Graphics, label + "  ·  " + _display.Bounds.Width + " × " + _display.Bounds.Height,
            Font, new Rectangle(0,Height*2/3,Width,Height/4), Color.White, flags);
    }
}
