using System.Diagnostics;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using PeekDows.App.Settings;
using PeekDows.App.Tray;
using PeekDows.Core.Services;
using PeekDows.Core.Win32;
using Xunit.Abstractions;

namespace PeekDows.Tests;

// Opt-in because the actual WinForms host needs an interactive Windows session and WebView2.
public sealed class SettingsWebViewJourneyTests(ITestOutputHelper output)
{
    [Fact]
    public async Task NativeSettings_SaveDiscardNavigateAndResize()
    {
        if (Environment.GetEnvironmentVariable("PEEKDOWS_SETTINGS_JOURNEY") != "1") return;
        var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var pump = new Control();
                _ = pump.Handle;
                pump.BeginInvoke(async () =>
                {
                    try { await RunJourney(); finished.SetResult(); }
                    catch (Exception ex) { finished.SetException(ex); }
                    finally { Application.ExitThread(); }
                });
                Application.Run();
            }
            catch (Exception ex) { finished.TrySetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(90));
        Assert.True(thread.Join(TimeSpan.FromSeconds(5)));
    }

    private async Task RunJourney()
    {
        var folder = Directory.CreateTempSubdirectory("PeekDows-Settings-");
        try
        {
            var service = new SettingsService(Path.Combine(folder.FullName, "settings.json"));
            using var controller = new SettingsBridgeTests.FakeBridgeController(service.Load(), service);
            using var tray = new TrayIconController(controller, null, service);
            controller.SettingsRequested = tray.OpenSettings;
            using var menu = new TrayMenuBuilder(controller).Build();
            var settings = menu.Items.OfType<ToolStripMenuItem>().Single(item => item.Text == "Settings");
            settings.PerformClick();
            using var host = Assert.Single(Application.OpenForms.OfType<SettingsHostForm>());
            string? failure = null;
            host.InitializationFailed += reason => failure = reason;
            Assert.True(NativeMethods.IsWindowVisible(host.Handle));
            Assert.Contains(Screen.AllScreens, screen => screen.WorkingArea.IntersectsWith(host.Bounds));
            host.Opacity = 0;
            host.Location = new Point(-30000, -30000);
            var start = Stopwatch.GetTimestamp();
            while (failure is null && Stopwatch.GetElapsedTime(start).TotalSeconds < 30)
            {
                if (host.Controls.OfType<WebView2>().FirstOrDefault()?.CoreWebView2 is { } core &&
                    SettingsHostForm.IsSettingsDocument(core.Source) &&
                    await core.ExecuteScriptAsync("!!(typeof state !== 'undefined' && state.snapshot)") == "true")
                    break;
                await Task.Delay(100);
            }
            Assert.Null(failure);
            var web = Assert.Single(host.Controls.OfType<WebView2>()).CoreWebView2;
            async Task Check(string expression)
            {
                string actual = await web.ExecuteScriptAsync(expression);
                Assert.True(actual == "true", expression + " returned " + actual);
            }
            async Task Click(string selector)
            {
                await Check($"(() => {{ const el=document.querySelector('{selector}'); if (!el || el.disabled) return false; el.click(); return true; }})()");
            }
            async Task Capture(string name)
            {
                var target = Environment.GetEnvironmentVariable("PEEKDOWS_SETTINGS_SHOTS");
                if (string.IsNullOrEmpty(target)) return;
                Directory.CreateDirectory(target);
                await Task.Delay(300);
                await using var stream = File.Create(Path.Combine(target, name + ".png"));
                await web.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, stream);
            }
            await Check("state.snapshot.enabled && !state.dirty && $('versionLine').textContent.startsWith('v')");
            await Check("Array.from(document.images).every(i => i.naturalWidth > 0)");
            await Check("document.querySelectorAll('[id]').length === new Set([...document.querySelectorAll('[id]')].map(x=>x.id)).size");
            await Capture("native");
            await Click("#slotC");
            await Check("$('slotC').getAttribute('aria-pressed') === 'true' && !state.dirty");
            await Click("[data-layoutmode=Custom]");
            await Click("#splitRight");
            await Check("($('zoneWidth').value = '64', $('zoneWidth').dispatchEvent(new Event('input')), $('slotA').style.width === '64%' && state.dirty)");
            // Reproduce a hidden native window with the WebView and draft still alive.
            const int swHide = 0;
            NativeMethods.ShowWindow(host.Handle, swHide);
            Assert.False(NativeMethods.IsWindowVisible(host.Handle));
            settings.PerformClick();
            Assert.Same(host, Assert.Single(Application.OpenForms.OfType<SettingsHostForm>()));
            Assert.True(NativeMethods.IsWindowVisible(host.Handle));
            host.WindowState = FormWindowState.Minimized;
            Assert.True(NativeMethods.IsIconic(host.Handle));
            settings.PerformClick();
            Assert.False(NativeMethods.IsIconic(host.Handle));
            await Check("state.dirty && $('zoneWidth').value === '64'");
            await Capture("custom");
            await Click("#saveBtn");
            for (int i = 0; i < 100 && await web.ExecuteScriptAsync("!!pendingSave") != "false"; i++)
                await Task.Delay(50);
            await Check("state.snapshot.customZones.widthPercent === 64 && !state.dirty && $('saveBtn').disabled");
            Assert.Equal(64, service.Load().CustomZones.WidthPercent);
            Assert.Single(controller.Arrangements);
            await Click("[data-layoutmode=Halves]");
            await Click("[data-page=sound]");
            await Click("#cancelBtn");
            await Check("state.draft.layoutMode === 'Custom' && !state.dirty");
            await Check("($('find').value='seuil', $('find').dispatchEvent(new Event('input')), $('find').dispatchEvent(new KeyboardEvent('keydown',{key:'Enter'})), $('page-focus').classList.contains('active'))");
            await Capture("focus");
            foreach (var width in new[] { 740, 1040 })
            {
                host.Width = width;
                await Task.Delay(150);
                foreach (var section in new[] { "layout", "general", "focus", "sound", "hotkeys", "windows", "ignored", "about", "guide" })
                {
                    await Click($"[data-page={section}]");
                    await Check($"$('page-{section}').classList.contains('active') && $('main').scrollWidth <= $('main').clientWidth + 1 && document.documentElement.scrollWidth <= innerWidth + 1");
                    await Check("[...document.querySelectorAll('.page.active .seg')].every(el => el.scrollWidth <= el.clientWidth + 1)");
                    if (width == 1040 && section is "general" or "sound" or "guide" or "hotkeys" or "focus")
                        await Capture(section);
                }
                output.WriteLine($"[SETTINGS] All 9 sections fit at {width}px");
            }
            await Click("#guideStart");
            for (int i = 0; i < 4; i++) await Click("#guideNext");
            await Click("#guideLinks button");
            await Check("$('page-focus').classList.contains('active') && !state.dirty");
            Assert.Equal(1, controller.SaveCount);
            output.WriteLine("[SETTINGS] WebView2 preview, save, discard, search and guide OK");
        }
        finally { folder.Delete(recursive: true); }
    }
}
