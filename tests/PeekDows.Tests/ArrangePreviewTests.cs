using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using PeekDows.App.Settings;
using PeekDows.Core.Models;
using PeekDows.Core.Services;

namespace PeekDows.Tests;

[CollectionDefinition("Desktop preview", DisableParallelization = true)]
public sealed class DesktopPreviewCollection { }

[Collection("Desktop preview")]
public class ArrangePreviewTests
{
    [Fact]
    public async Task CompareInspectCancelAndApply()
    {
        if (Environment.GetEnvironmentVariable("PEEKDOWS_SETTINGS_JOURNEY") != "1") return;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var s = new Rect(-20000,0,1920,1080);
                var other = new Rect(-18080,0,1080,1920);
                var a = new PreviewWindow("Project notes — Notepad","Notepad",null,s,true,
                    new(s.Left+130,40,720,580),new(s.Left,0,1728,972),null,false);
                var b = new PreviewWindow("Music","Spotify",null,s,true,
                    new(s.Left+1020,150,860,800),new(s.Left+192,108,1728,972),null,false);
                var c = new PreviewWindow("ChatGPT","ChatGPT",null,s,true,
                    new(s.Left+420,130,600,640),null,"Ignored app",false);
                Check([a,b,c], "overlap", DialogResult.Cancel);
                Check([a,b with { Screen = other, Primary = false, Target = other, Current = other },c], "portrait", DialogResult.OK);
                Check([c], "ignored", DialogResult.Cancel);
                Check([], "empty", DialogResult.Cancel);
                done.SetResult();
            }
            catch (Exception ex) { done.SetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(65));
    }

    private static void Check(PreviewWindow[] windows, string mode, DialogResult expected)
    {
        var service = new SettingsService(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json"));
        using var controller = new SettingsBridgeTests.FakeBridgeController(service.Load(), service);
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        controller.PreviewRequested = async present => answer.SetResult(await present(windows));
        using var dialog = SettingsHostForm.TryCreate(controller,service,null,out var unavailable);
        Assert.True(dialog != null,unavailable);
        dialog.Opacity = 0;
        dialog.StartPosition = FormStartPosition.Manual;
        dialog.Location = new Point(-30000,-30000);
        var left = new Rect(-20000,0,1920,1080);
        var right = new Rect(-18080,0,1080,1920);
        dialog.ReadDisplays = _ => [
            new("3",left,left,true,true),
            new("2",right,right,false,false),
            new("5",new Rect(-17000,-300,1920,1080),new Rect(-17000,-300,1920,1040),false,false)
        ];
        Exception? error = null;
        dialog.Shown += async (_,_) =>
        {
            try
            {
                for (int i=0;i<100;i++)
                {
                    await Task.Delay(100);
                    if (dialog.Controls.OfType<WebView2>().FirstOrDefault()?.CoreWebView2 is { } ready &&
                        await ready.ExecuteScriptAsync("!!(typeof state !== 'undefined' && state.snapshot && document.querySelector('#previewArrange:not(:disabled)'))") == "true") break;
                }
                var web = Assert.Single(dialog.Controls.OfType<WebView2>()).CoreWebView2;
                await web.ExecuteScriptAsync("document.getElementById('previewArrange').click()");
                const string prefix = "const root=document.getElementById('desktopPreview').shadowRoot;const $=id=>root.getElementById(id);";
                async Task<string> Eval(string js) => await web.ExecuteScriptAsync("(()=>{"+prefix+"return "+js+"})()");
                for(int i=0; i<80 && await Eval("!!$('cancel')")!="true";i++) await Task.Delay(50);
                async Task Verify(string js)
                {
                    if (await Eval(js) != "true")
                        Assert.Fail(mode + " " + js + " " + await web.ExecuteScriptAsync("document.getElementById('layoutNote').textContent"));
                }
                await Verify("root.querySelectorAll('.tile').length === 3 && document.getElementById('settings').inert");
                await Verify("($('topology').lastChild.click(), !$('vacant').hidden && $('inspect').hidden)");
                await Verify("($('topology').firstChild.click(), $('display').textContent.includes('display 3'))");
                async Task Capture(string suffix)
                {
                    await Task.Delay(350);
                    var dir = Environment.GetEnvironmentVariable("PEEKDOWS_SETTINGS_SHOTS");
                    if (dir == null) return;
                    Directory.CreateDirectory(dir);
                    await using var output = File.Create(Path.Combine(dir,mode+suffix+".png"));
                    await web.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png,output);
                }
                await Verify($"root.querySelectorAll('.row').length === {windows.Length}");
                if (mode == "overlap")
                {
                    await Capture("");
                    await Eval("$('identify').click()");
                    for(int i=0; i<30 && Application.OpenForms.OfType<DisplayBadge>().Count()!=3; i++)
                        await Task.Delay(50);
                    Assert.Equal(3,Application.OpenForms.OfType<DisplayBadge>().Count());
                    await Task.Delay(2700);
                    Assert.Empty(Application.OpenForms.OfType<DisplayBadge>());
                    await Verify("($('before').click(), $('map').querySelector('.zone').style.width === '37.5%')");
                    await Verify("($('after').click(), $('map').querySelector('.zone').style.width === '90%')");
                    var shown = new TaskCompletionSource<Size>(TaskCreationOptions.RunContinuationsAsynchronously);
                    using var probe = new System.Windows.Forms.Timer { Interval = 50 };
                    probe.Tick += (_,_) =>
                    {
                        if (Application.OpenForms.OfType<PreviewOutline>().FirstOrDefault() is not { } outline) return;
                        probe.Stop();
                        shown.SetResult(outline.ClientSize);
                        outline.Close();
                    };
                    probe.Start();
                    await Eval("$('inspect').click()");
                    Assert.Equal(new Size(1920,1080), await shown.Task.WaitAsync(TimeSpan.FromSeconds(4)));
                    await Verify("($('list').lastChild.click(), $('hint').textContent.includes('Ignored app'))");
                    dialog.MinimumSize = Size.Empty;
                    dialog.ClientSize = new Size(680,460);
                    await Capture("-small");
                }
                else if (mode == "portrait")
                {
                    await Verify("(root.querySelectorAll('.row')[1].click(), $('display').textContent.includes('display 2'))");
                    await Capture("");
                }
                else await Verify("$('apply').hidden");
                await Verify("document.body.scrollHeight <= innerHeight && document.body.scrollWidth <= innerWidth && $('cancel').getBoundingClientRect().bottom <= innerHeight");
                await Eval(expected == DialogResult.OK ? "$('apply').click()" : "$('cancel').click()");
                Assert.Equal(expected == DialogResult.OK,await answer.Task.WaitAsync(TimeSpan.FromSeconds(2)));
                await Verify("!document.getElementById('settings').inert && !root.childElementCount");
                dialog.Close();
            }
            catch(Exception ex) { error = ex; dialog.Close(); }
        };
        using var timeout = new System.Windows.Forms.Timer { Interval = 15000 };
        timeout.Tick += (_,_) => { error = new TimeoutException(); dialog.Close(); };
        timeout.Start();
        dialog.ShowDialog();
        Assert.Null(error);
    }
}
