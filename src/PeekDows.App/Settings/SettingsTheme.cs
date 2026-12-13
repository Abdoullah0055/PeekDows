using System.Runtime.InteropServices;

namespace PeekDows.App.Settings;

internal static class SettingsTheme
{
    internal static readonly Color Background = Color.FromArgb(20, 21, 24);
    private static readonly Color Surface = Color.FromArgb(37, 39, 45);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    internal static void UseDarkTitle(Form form)
    {
        form.HandleCreated += (_, _) =>
        {
            if (SystemInformation.HighContrast) return;
            int enabled = 1;
            _ = DwmSetWindowAttribute(form.Handle, 20, ref enabled, sizeof(int));
        };
    }

    internal static void Apply(Form form)
    {
        if (SystemInformation.HighContrast) return;
        UseDarkTitle(form);
        Paint(form);
    }

    private static void Paint(Control control)
    {
        control.BackColor = control is TextBoxBase or ComboBox or ListBox or NumericUpDown or Button
            ? Surface : Background;
        control.ForeColor = Color.FromArgb(241, 242, 247);
        if (control is Button button)
        {
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderColor = Color.FromArgb(73, 76, 86);
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(55, 59, 69);
        }
        foreach (Control child in control.Controls) Paint(child);
    }
}
