using System;
using System.IO;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using PeekDows.App.Tray;
using PeekDows.Core.Models;
using PeekDows.Core.Services;

namespace PeekDows.App.Settings;

/// <summary>
/// WinForms host for the WebView2-based settings UI. Owns the message pump between the
/// UI and the pure SettingsBridge, mirrors external tray changes into the page, and
/// guards against closing with unsaved changes. TryCreate returns null (never throws)
/// when the WebView2 runtime is unavailable so the caller can fall back to the legacy
/// window.
/// </summary>
public sealed partial class SettingsHostForm : Form
{
    private const string VirtualHost = "app.local";

    private readonly IPeekDowsController _controller;
    private readonly SettingsService _settingsService;
    private readonly FileLogger? _logger;
    private readonly SettingsBridge _bridge;
    private WebView2? _webView;
    private bool _isDirty;
    private bool _isClosing;

    private bool IsStopping => _isClosing || Disposing || IsDisposed;

    /// <summary>Raised when WebView2 fails after the host form was created.</summary>
    public event Action<string>? InitializationFailed;

    /// <summary>
    /// Returns a ready-to-show host form, or null when the WebView2 runtime is missing
    /// (caller falls back to the legacy window). Never throws.
    /// </summary>
    public static SettingsHostForm? TryCreate(
        IPeekDowsController controller,
        SettingsService settingsService,
        FileLogger? logger,
        out string? unavailableReason)
    {
        try
        {
            // Cheap synchronous probe — throws when the Evergreen runtime is absent.
            _ = CoreWebView2Environment.GetAvailableBrowserVersionString();
            unavailableReason = null;
            return new SettingsHostForm(controller, settingsService, logger);
        }
        catch (Exception ex)
        {
            unavailableReason = ex.Message;
            return null;
        }
    }

    private SettingsHostForm(IPeekDowsController controller, SettingsService settingsService, FileLogger? logger)
    {
        _controller = controller;
        _settingsService = settingsService;
        _logger = logger;
        _bridge = new SettingsBridge(controller, logger, openSettingsFolder: OpenSettingsFolder,
            runDialog: RunSettingsDialog, postAsyncResponse: PostMessageToPage);
        _bridge.SetWindowsProvider(() => _controller.GetWindowsSnapshot());
        _bridge.SetWindowsMessageHandler((type, root) => WindowsMessageHandler.TryHandle(type, root, () => _controller.GetWindowsSnapshot(), WindowsMessageHandler.CamelCase));
        _bridge.DirtyChanged += OnDirtyChanged;
        _bridge.PreviewAction = HandlePreview;
        LocationChanged += (_, _) => UpdatePreviewLocation();
        Disposed += (_, _) => EndPreview(false);

        Text = "PeekDows Settings";
        BackColor = SettingsTheme.Background;
        Icon = System.Drawing.Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        StartPosition = FormStartPosition.CenterScreen;
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        MinimumSize = new System.Drawing.Size(Math.Min(740, area.Width), Math.Min(500, area.Height));
        Size = new System.Drawing.Size(Math.Min(1100, area.Width), Math.Min(790, area.Height));
        SettingsTheme.UseDarkTitle(this);

        SubscribeExternalEvents();
        Load += async (_, _) => await InitializeWebViewAsync();
        FormClosing += OnFormClosing;
        Disposed += (_, _) => UnsubscribeExternalEvents();
    }

    private async System.Threading.Tasks.Task InitializeWebViewAsync()
    {
        try
        {
            _logger?.Info("SettingsHostForm: initializing WebView2");
            var environment = await CoreWebView2Environment.CreateAsync();
            if (IsStopping) return;

            var webView = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = SettingsTheme.Background };
            _webView = webView;
            Controls.Add(webView);
            await webView.EnsureCoreWebView2Async(environment);
            if (IsStopping || webView.IsDisposed) return;

            var core = webView.CoreWebView2;
            var wwwroot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
            foreach (var asset in new[] { "index.html", "app.css", "app.js", "guide.js", "navigation.js", "preview.js", "preview.css" })
                if (!File.Exists(Path.Combine(wwwroot, asset)))
                    throw new FileNotFoundException($"Missing settings resource {asset}.");
            core.SetVirtualHostNameToFolderMapping(VirtualHost, wwwroot, CoreWebView2HostResourceAccessKind.Allow);
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false; // Avoid reloading over a draft.
            core.Settings.IsSwipeNavigationEnabled = false;
            core.NavigationStarting += (_, e) => e.Cancel = !IsSettingsDocument(e.Uri);
            core.FrameNavigationStarting += (_, e) => e.Cancel = true;
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.WindowCloseRequested += (_, _) =>
            {
                if (IsSettingsDocument(core.Source)) RunSettingsDialog(Close);
            };
            core.WebMessageReceived += OnWebMessageReceived;
            core.ProcessFailed += (_, _) => EndPreview(false);

            core.NavigationCompleted += (_, navigation) =>
            {
                if (IsStopping || navigation.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
                if (navigation.IsSuccess)
                    _logger?.Info("SettingsHostForm: settings UI loaded");
                else
                    RunSettingsDialog(() =>
                    {
                        InitializationFailed?.Invoke($"Settings page could not load ({navigation.WebErrorStatus}).");
                        Close();
                    });
            };
            core.Navigate($"https://{VirtualHost}/index.html");
        }
        catch (Exception ex)
        {
            if (IsStopping) return;

            _logger?.Error("SettingsHostForm: WebView2 initialization failed", ex);
            InitializationFailed?.Invoke(ex.Message);
            Close();
        }
    }

    internal static bool IsSettingsDocument(string? address)
        => Uri.TryCreate(address, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps
            && string.Equals(uri.Host, VirtualHost, StringComparison.OrdinalIgnoreCase)
            && uri.IsDefaultPort && uri.UserInfo.Length == 0
            && uri.AbsolutePath == "/index.html" && uri.Query.Length == 0;

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            if (IsStopping) return;

            var core = _webView?.CoreWebView2;
            if (core is null || !IsSettingsDocument(core.Source) || !IsSettingsDocument(e.Source))
                return;

            var response = _bridge.HandleWebMessage(e.WebMessageAsJson);
            if (response != null)
                PostMessageToPage(response);
        }
        catch (Exception ex)
        {
            // The bridge never throws by contract; this is a belt-and-braces guard so a
            // malformed post can never take down the UI thread.
            _logger?.Warn($"SettingsHostForm: bridge dispatch failed: {ex.Message}");
        }
    }

    // WebView2 callbacks must return before a WinForms modal message loop starts.
    private void RunSettingsDialog(Action action) => BeginInvoke(() =>
    {
        if (IsStopping) return;
        try { action(); }
        catch (Exception ex) { _logger?.Error("SettingsHostForm: settings action failed", ex); }
    });

    // ----- external changes while the window is open -----

    private void SubscribeExternalEvents()
    {
        _controller.AutoArrangeChanged += OnExternalChange;
        _controller.AnimateWindowTransitionsChanged += OnExternalChange;
        _controller.DirectionalFocusChanged += OnExternalChange;
        _controller.StartWithWindowsChanged += OnExternalChange;
        _controller.AllowRepositionMaximizedWindowsChanged += OnExternalChange;
        _controller.WindowSizePresetChanged += OnExternalPresetChange;
        _controller.FocusHintModeChanged += OnExternalHintModeChange;
        _controller.LayoutModeChanged += OnExternalHintModeChange;
        _controller.SoundChanged += OnExternalChange;
        _controller.StateChanged += OnExternalStateChange;
    }

    private void UnsubscribeExternalEvents()
    {
        _controller.AutoArrangeChanged -= OnExternalChange;
        _controller.AnimateWindowTransitionsChanged -= OnExternalChange;
        _controller.DirectionalFocusChanged -= OnExternalChange;
        _controller.StartWithWindowsChanged -= OnExternalChange;
        _controller.AllowRepositionMaximizedWindowsChanged -= OnExternalChange;
        _controller.WindowSizePresetChanged -= OnExternalPresetChange;
        _controller.FocusHintModeChanged -= OnExternalHintModeChange;
        _controller.LayoutModeChanged -= OnExternalHintModeChange;
        _controller.SoundChanged -= OnExternalChange;
        _controller.StateChanged -= OnExternalStateChange;
        _bridge.DirtyChanged -= OnDirtyChanged;
        InitializationFailed = null;
    }

    private void OnExternalChange(bool _) => PostExternalChange();
    private void OnExternalPresetChange(WindowSizePreset _) => PostExternalChange();
    private void OnExternalHintModeChange(string _) => PostExternalChange();
    private void OnExternalStateChange(RuntimeState _) => PostToPage(_bridge.BuildRuntimeStatusMessage);

    private void PostExternalChange() => PostToPage(_bridge.BuildExternalChangeMessage);

    private void PostMessageToPage(string message) => PostToPage(() => message);

    private void PostToPage(Func<string> buildMessage)
    {
        if (!IsHandleCreated || IsStopping) return;
        try
        {
            if (InvokeRequired)
            {
                BeginInvoke(() => PostToPage(buildMessage));
                return;
            }

            var core = _webView?.CoreWebView2;
            if (core is not null && IsSettingsDocument(core.Source))
                core.PostWebMessageAsJson(buildMessage());
        }
        catch (Exception ex)
        {
            _logger?.Warn($"SettingsHostForm: page message post failed: {ex.Message}");
        }
    }

    // ----- dirty close guard -----

    private void OnDirtyChanged(bool dirty)
    {
        _isDirty = dirty;
        _logger?.Info($"SettingsHostForm: dirty state = {dirty}");
    }

    private void OnFormClosing(object? sender, FormClosingEventArgs e)
    {
        if (_isDirty && e.CloseReason == CloseReason.UserClosing)
        {
            var result = MessageBox.Show(this,
                "You have unsaved changes. Close anyway?",
                "PeekDows", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2);
            if (result == DialogResult.No) e.Cancel = true;
        }
        if (!e.Cancel) _isClosing = true;
    }

    private void OpenSettingsFolder()
    {
        try
        {
            var dir = Path.GetDirectoryName(_settingsService.SettingsFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = dir,
                    UseShellExecute = true
                });
            }
        }
        catch (Exception ex)
        {
            _logger?.Error("SettingsHostForm: failed to open settings folder", ex);
        }
    }
}
