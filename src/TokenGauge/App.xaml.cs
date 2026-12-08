using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using TokenGauge.Core;

namespace TokenGauge;

public partial class App : System.Windows.Application
{
    private MonitorController? _controller;
    private CreditHub? _credits;
    private UpdateController? _updater;
    private CreditLoginWindow? _creditLogin;
    private MainWindow? _main;
    private TaskbarWindow? _widget;
    private System.Windows.Forms.NotifyIcon? _tray;
    private Mutex? _mutex;
    private bool _ownsMutex, _exiting;

    protected override async void OnStartup(StartupEventArgs e)
    {
        if (e.Args.Contains(DoubaoHiddenDesktopCheckIn.WorkerSwitch))
        {
            Environment.Exit(DoubaoHiddenDesktopCheckIn.RunWorkerProcess(e.Args));
            return;
        }
        base.OnStartup(e);
        var demo = e.Args.Contains("--demo");
        _mutex = new Mutex(true, demo ? "Local\\TokenGauge.Demo" : "Local\\TokenGauge.Profile", out _ownsMutex);
        if (!_ownsMutex) { MessageBox.Show("TokenGauge 已在运行，请从任务栏监控条或托盘打开。", "TokenGauge"); Shutdown(); return; }
        _credits = new(demo);
        _controller = new(demo, credits: _credits);
        _updater = new(demo, () => _controller.Settings.AutoCheckUpdatesEnabled, () => _controller.Settings.AutoDownloadUpdatesEnabled);
        _updater.ExitForUpdateRequested += () => Dispatcher.InvokeAsync(ExitAsync).Task.Unwrap();
        ThemeManager.Apply(_controller.Settings.Theme);
        _main = new(_controller, _credits, _updater); MainWindow = _main;
        _main.CreditLoginRequested += CreditLoginAsync;
        _widget = new(_controller); _widget.MainRequested += ShowMain;
        CreateTray();
        SystemEvents.UserPreferenceChanged += PreferencesChanged;
        SystemEvents.PowerModeChanged += WakeCredits;
        System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged += WakeCredits;
        _widget.Show();
        if (!e.Args.Contains("--background")) _main.Show();
        await _credits.StartAsync();
        var keepDisplayDraft = _main.HasUnsavedDisplaySettings();
        _controller.InitializeDisplaySettingsFromCredits();
        if (!keepDisplayDraft) _main.RefreshDisplaySettings();
        await _controller.StartAsync();
        if (_exiting) return;
        _updater.Start();
        var capture = Array.IndexOf(e.Args, "--capture");
        if (demo && capture >= 0 && capture + 1 < e.Args.Length)
        {
            await Task.Delay(600);
            var directory = Path.GetFullPath(e.Args[capture + 1]); Directory.CreateDirectory(directory);
            ThemeManager.Apply("Light");
            _widget.PreviewTheme("Light");
            foreach (var row in _controller.Accounts) row.RefreshPresentation();
            foreach (var site in _controller.NewApiSites) site.RefreshPresentation();
            _main.PreviewDashboard(); _main.UpdateLayout();
            Capture(_main, Path.Combine(directory, "dashboard.png"));
            _main.PreviewSub2("demo-admin"); _main.UpdateLayout();
            Capture(_main, Path.Combine(directory, "main.png"));
            _main.PreviewSub2("demo-user"); _main.UpdateLayout();
            Capture(_main, Path.Combine(directory, "sub2-user.png"));
            _main.PreviewNewApi("demo-newapi-admin"); _main.UpdateLayout();
            Capture(_main, Path.Combine(directory, "newapi.png"));
            if (_controller.FindNewApiSite("demo-newapi-admin") is { } naLight)
            {
                naLight.ActiveTab = NewApiSubTab.ApiTokens; _main.UpdateLayout();
                Capture(_main, Path.Combine(directory, "newapi-tokens.png"));
                naLight.ActiveTab = NewApiSubTab.Channels;
            }
            _main.PreviewSub2("demo-admin"); _main.UpdateLayout();
            Capture(_widget.PreviewBar, Path.Combine(directory, "taskbar.png"));
            _controller.PreviewSub2UserFrame("demo-user");
            Capture(_widget.PreviewBar, Path.Combine(directory, "taskbar-sub2-user.png"));
            _controller.PreviewNewApiFrame("demo-newapi-admin");
            Capture(_widget.PreviewBar, Path.Combine(directory, "taskbar-newapi.png"));
            _controller.PreviewAccountFrame();
            foreach (var monitor in _credits.Monitors)
            { _main.PreviewCredits(monitor.Provider); _main.UpdateLayout(); Capture(_main, Path.Combine(directory, "credits-" + monitor.Provider.FileId() + "-light.png")); }
            _controller.PreviewAccountFrame(); _main.PreviewSettings(false);
            var details = _widget.PreviewDetails;
            details.Measure(new Size(560, double.PositiveInfinity)); details.Arrange(new Rect(details.DesiredSize));
            Capture(details, Path.Combine(directory, "details.png"));
            _main.PreviewSettings(true); _main.UpdateLayout();
            Capture(_main, Path.Combine(directory, "settings.png"));
            _main.PreviewSettings(false);
            ThemeManager.Apply("Dark");
            _widget.PreviewTheme("Dark");
            foreach (var row in _controller.Accounts) row.RefreshPresentation();
            foreach (var site in _controller.NewApiSites) site.RefreshPresentation();
            await Task.Delay(120);
            _main.PreviewDashboard(); _main.UpdateLayout();
            Capture(_main, Path.Combine(directory, "dashboard-dark.png"));
            _main.PreviewSub2("demo-admin"); _main.UpdateLayout();
            Capture(_main, Path.Combine(directory, "main-dark.png"));
            _main.PreviewSub2("demo-user"); _main.UpdateLayout();
            Capture(_main, Path.Combine(directory, "sub2-user-dark.png"));
            _main.PreviewNewApi("demo-newapi-admin"); _main.UpdateLayout();
            Capture(_main, Path.Combine(directory, "newapi-dark.png"));
            _main.PreviewSub2("demo-admin"); _main.UpdateLayout();
            foreach (var monitor in _credits.Monitors)
            { _main.PreviewCredits(monitor.Provider); _main.UpdateLayout(); Capture(_main, Path.Combine(directory, "credits-" + monitor.Provider.FileId() + "-dark.png")); }
            _controller.PreviewAccountFrame(); _main.PreviewSettings(false);
            Capture(details, Path.Combine(directory, "details-dark.png"));
            Capture(_widget.PreviewBar, Path.Combine(directory, "taskbar-dark.png"));
            _main.PreviewSettings(true); _main.UpdateLayout();
            Capture(_main, Path.Combine(directory, "settings-dark.png"));
            _main.PreviewSettings(false);
            _main.Width = _main.MinWidth; _main.Height = _main.MinHeight;
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            await Task.Delay(120); _main.PreviewDashboard(); _main.UpdateLayout();
            Capture(_main, Path.Combine(directory, "dashboard-compact-dark.png"));
            _main.PreviewSettings(false); _main.UpdateLayout();
            Capture(_main, Path.Combine(directory, "main-compact-dark.png"));
            foreach (var monitor in _credits.Monitors)
            { _main.PreviewCredits(monitor.Provider); _main.UpdateLayout(); Capture(_main, Path.Combine(directory, "credits-" + monitor.Provider.FileId() + "-compact-dark.png")); }
            _main.PreviewSettings(false);
            _main.Width = 1160; _main.Height = 780;
            if (e.Args.Contains("--smoke-test"))
            {
                var presentedId = _controller.Current?.Id;
                var presentationRotated = false;
                void ObserveRotation() { if (_controller.Current is { } row && row.Id != presentedId) presentationRotated = true; }
                _controller.DisplayChanged += ObserveRotation;
                string report;
                try { report = await RuntimeChecks.RunAsync() + Environment.NewLine + await RuntimeChecks.RunViewChecksAsync(_main, _widget, _controller, directory); }
                finally { _controller.DisplayChanged -= ObserveRotation; }
                File.WriteAllText(Path.Combine(directory, "smoke-test.txt"), report + Environment.NewLine +
                    $"Taskbar controller observed rotation: {presentationRotated}; hovered: {_controller.HoverPaused}" + Environment.NewLine +
                    "Taskbar placement API: " + TaskbarPlacement.Position(_widget, _controller.Settings) + Environment.NewLine +
                    TaskbarPlacement.LayoutSummary() + Environment.NewLine + TaskbarPlacement.WindowSummary(_widget));
                await ExitAsync();
            }
        }
    }

    private void CreateTray()
    {
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("打开主界面", null, (_, _) => Dispatcher.Invoke(ShowMain));
        menu.Items.Add("刷新账号与额度", null, async (_, _) => { if (_controller is not null) await _controller.RefreshAsync(true); });
        menu.Items.Add("检查更新", null, (_, _) => Dispatcher.Invoke(() => { ShowMain(); if (_main is not null) _ = _main.OpenUpdateSettingsAsync(triggerManualCheck: true); }));
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("退出 TokenGauge", null, async (_, _) => await ExitAsync());
        using var stream = GetResourceStream(new Uri("pack://application:,,,/Assets/TokenGauge.ico")).Stream;
        using var icon = new System.Drawing.Icon(stream);
        _tray = new() { Icon = (System.Drawing.Icon)icon.Clone(), Text = "TokenGauge · 右键打开主界面", ContextMenuStrip = menu, Visible = true };
        _tray.DoubleClick += (_, _) => Dispatcher.Invoke(ShowMain);
    }
    private void ShowMain()
    {
        if (_main is null) return;
        _main.Show(); _main.WindowState = WindowState.Normal; _main.Activate();
    }
    private void PreferencesChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (_controller is not null) Dispatcher.BeginInvoke(() =>
        {
            ThemeManager.Apply(_controller.Settings.Theme);
            foreach (var site in _controller.Sub2Sites) site.RefreshPresentation();
            foreach (var site in _controller.NewApiSites) site.RefreshPresentation();
            foreach (var monitor in _credits?.Monitors ?? []) monitor.RefreshPresentation();
            _controller.UpdateDisplay();
        });
    }
    private void WakeCredits(object? sender, EventArgs e)
    { if (!_exiting) Dispatcher.BeginInvoke(() => _credits?.Wake()); }
    private Task CreditLoginAsync(CreditProvider provider)
    {
        if (_credits is null || _main is null || _credits[provider].IsDemo || _exiting) return Task.CompletedTask;
        if (_creditLogin is not null) { _creditLogin.Activate(); return Task.CompletedTask; }
        _creditLogin = new(_credits[provider]) { Owner = _main };
        try { _creditLogin.ShowDialog(); }
        finally { _creditLogin = null; }
        return Task.CompletedTask;
    }
    private async Task ExitAsync()
    {
        if (_exiting) return;
        _exiting = true;
        if (_creditLogin is { } creditLogin) await creditLogin.CloseAsync();
        if (_updater is not null) await _updater.DisposeAsync();
        SystemEvents.PowerModeChanged -= WakeCredits;
        System.Net.NetworkInformation.NetworkChange.NetworkAvailabilityChanged -= WakeCredits;
        if (_credits is not null) await _credits.DisposeAsync();
        if (_controller is not null) await _controller.StopAsync();
        if (_main is not null) { _main.AllowClose = true; _main.Close(); }
        _widget?.Close(); _tray?.Dispose();
        SystemEvents.UserPreferenceChanged -= PreferencesChanged;
        _controller?.Dispose();
        if (_ownsMutex) { _mutex?.ReleaseMutex(); _ownsMutex = false; }
        _mutex?.Dispose(); Shutdown();
    }
    internal static void Capture(FrameworkElement element, string path)
    {
        var background = element is Window window
            ? (Equals(window.Background, Brushes.Transparent) ? ThemeManager.Brush("BackgroundBrush") : window.Background)
            : null;
        if (element is Window { Content: FrameworkElement content }) element = content;
        MotionEffects.CompleteAll(element);
        element.UpdateLayout();
        var bitmap = new RenderTargetBitmap(Math.Max(1, (int)Math.Ceiling(element.ActualWidth)), Math.Max(1, (int)Math.Ceiling(element.ActualHeight)), 96, 96, PixelFormats.Pbgra32);
        if (background is not null)
        {
            var backdrop = new DrawingVisual();
            using (var drawing = backdrop.RenderOpen()) drawing.DrawRectangle(background, null, new Rect(0, 0, bitmap.PixelWidth, bitmap.PixelHeight));
            bitmap.Render(backdrop);
        }
        bitmap.Render(element);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path); png.Save(file);
    }
}
