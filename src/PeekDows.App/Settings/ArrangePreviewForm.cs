using PeekDows.Core.Models;

namespace PeekDows.App.Settings;

internal delegate Task<bool> PreviewPresenter(IReadOnlyList<PreviewWindow> windows);

internal sealed record PreviewWindow(string Title, string App, string? Icon, Rect Screen,
    bool Primary, Rect Current, Rect? Target, string? Reason, bool Custom);

// Text-only fallback for the legacy settings UI when WebView2 is unavailable.
internal sealed class ArrangePreviewForm : Form
{
    public static bool Confirm(IReadOnlyList<PreviewWindow> windows)
    {
        using var dialog = new ArrangePreviewForm(windows);
        return dialog.ShowDialog() == DialogResult.OK;
    }

    private ArrangePreviewForm(IReadOnlyList<PreviewWindow> windows)
    {
        Text = "Desktop preview";
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(700, 480);
        MinimumSize = new Size(380, 260);
        var count = windows.Count(w => w.Target.HasValue);
        var lines = windows.Select(w => w.Target is Rect t
            ? $"{w.Title}   →   {t.Width} × {t.Height} px at ({t.Left}, {t.Top})"
            : $"{w.Title}   ·   Stays in place ({w.Reason})");
        var text = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill,
            ScrollBars = ScrollBars.Vertical, Text = "Visual preview unavailable. Nothing has moved.\r\n\r\n" +
                (windows.Count == 0 ? "Open a resizable window and try again." : string.Join("\r\n\r\n", lines)) };
        var apply = new Button { Text = $"Arrange ({count})", AutoSize = true, Enabled = count > 0, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(10),
            FlowDirection = FlowDirection.RightToLeft };
        actions.Controls.AddRange([apply, cancel]);
        Controls.Add(text);
        Controls.Add(actions);
        CancelButton = cancel;
        AcceptButton = apply;
        SettingsTheme.Apply(this);
        ActiveControl = cancel;
    }
}

// Native, full-scale projection. All geometry comes from the frozen plan, never from page input.
internal sealed class PreviewOutline : Form
{
    private readonly PreviewWindow _window;
    public PreviewOutline(PreviewWindow window)
    {
        _window = window;
        Text = "Desktop preview · Click or press Esc to return";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        var area = window.Screen;
        Bounds = new Rectangle(area.Left, area.Top, area.Width, area.Height);
        ShowInTaskbar = false;
        TopMost = true;
        DoubleBuffered = true;
        BackColor = Color.FromArgb(12, 14, 20);
        Opacity = .83;
        Click += (_, _) => Close();
        KeyDown += (_, _) => Close();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var t = _window.Target ?? _window.Current;
        var box = new Rectangle(t.Left - _window.Screen.Left, t.Top - _window.Screen.Top, t.Width, t.Height);
        using var fill = new SolidBrush(Color.FromArgb(36, 64, 124));
        using var pen = new Pen(Color.FromArgb(144, 183, 255), 5) { Alignment = System.Drawing.Drawing2D.PenAlignment.Inset };
        e.Graphics.FillRectangle(fill, box);
        e.Graphics.DrawRectangle(pen, box);
        box.Intersect(ClientRectangle);
        using var font = new Font("Segoe UI", 15, FontStyle.Bold);
        const TextFormatFlags flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
        TextRenderer.DrawText(e.Graphics, _window.Title, font, box, Color.White, flags);
        var footer = new Rectangle(0, Height - 56, Width, 50);
        TextRenderer.DrawText(e.Graphics, $"{t.Width} × {t.Height} px   ·   Click or press Esc to return",
            Font, footer, Color.White, Color.FromArgb(20, 21, 24), flags);
    }
}
