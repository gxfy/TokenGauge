using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using TokenGauge.Core;

namespace TokenGauge;

public partial class TaskbarWindow : Window
{
    private readonly MonitorController _controller;
    private readonly DispatcherTimer _position = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly DispatcherTimer _leave = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private readonly DispatcherTimer _layoutRefresh = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private string? _previewTheme;
    private string? _lastFrameKey;
    public event Action? MainRequested;

    public TaskbarWindow(MonitorController controller)
    {
        InitializeComponent(); _controller = controller;
        Details.CustomPopupPlacementCallback = PlaceDetails;
        MarqueeText.SetIsActive(DetailsBody, false);
        DetailsBody.DataContext = controller;
        SourceInitialized += (_, _) => TaskbarPlacement.Configure(this);
        Opacity = 0;
        Loaded += async (_, _) => { _position.Start(); UpdateDisplay(); await RefreshPositionAsync(); };
        _controller.DisplayChanged += UpdateDisplay;
        TaskbarPlacement.LayoutChanged += OnLayoutChanged;
        TaskbarPlacement.ZOrderMayHaveChanged += OnZOrderChanged;
        _position.Tick += async (_, _) => await RefreshPositionAsync();
        _layoutRefresh.Tick += async (_, _) => { _layoutRefresh.Stop(); await RefreshPositionAsync(); };
        _leave.Tick += (_, _) =>
        {
            _leave.Stop();
            if (!Bar.IsMouseOver && !DetailsBody.IsMouseOver) CloseDetails();
        };
        Closed += (_, _) => { _position.Stop(); _leave.Stop(); _layoutRefresh.Stop(); CloseDetails(); _controller.DisplayChanged -= UpdateDisplay; TaskbarPlacement.LayoutChanged -= OnLayoutChanged; TaskbarPlacement.ZOrderMayHaveChanged -= OnZOrderChanged; TaskbarPlacement.StopWatching(); };
    }

    private void Reposition()
    {
        var show = _controller.Settings.ShowWidget && TaskbarPlacement.Position(this, _controller.Settings);
        if (show) { Opacity = 1; if (!IsVisible) Show(); }
        else if (!show && IsVisible) { CloseDetails(); Hide(); }
    }

    private void OnLayoutChanged()
    {
        void Schedule() { if (_position.IsEnabled && !_layoutRefresh.IsEnabled) _layoutRefresh.Start(); }
        if (Dispatcher.CheckAccess()) Schedule();
        else Dispatcher.BeginInvoke(Schedule);
    }

    private void OnZOrderChanged()
    {
        void Restore() { if (_position.IsEnabled) Reposition(); }
        if (Dispatcher.CheckAccess()) Restore();
        else Dispatcher.BeginInvoke(Restore);
    }

    private async Task RefreshPositionAsync()
    {
        TaskbarPlacement.WatchLayout();
        await TaskbarPlacement.RefreshLayoutAsync();
        if (_position.IsEnabled) Reposition();
    }

    private const double RingSize = 20, RingStroke = 2.4;
    private static readonly double RingFull = 2 * Math.PI * ((RingSize - RingStroke) / 2) / RingStroke;

    private static SolidColorBrush Solid(string hex)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        return brush;
    }

    private static LinearGradientBrush VerticalGradient(string topHex, string bottomHex)
    {
        var brush = new LinearGradientBrush(
            (Color)ColorConverter.ConvertFromString(topHex),
            (Color)ColorConverter.ConvertFromString(bottomHex),
            new Point(0, 0), new Point(0, 1));
        brush.Freeze();
        return brush;
    }

    private void UpdateDisplay()
    {
        if (Details.IsOpen && !_controller.CanShowHoverDetails) CloseDetails();

        var row = _controller.Current;
        var sub2User = _controller.CurrentSub2UserSite;
        var newApi = _controller.CurrentNewApiSite;
        var credit = _controller.CurrentCredit;
        var light = ThemeManager.IsLight(_previewTheme ?? _controller.Settings.WidgetTheme, taskbar: true);

        // 精致磨砂玻璃微胶囊材质（外层 Bar 全透明无框，只留此胶囊悬浮于任务栏之上）
        var pillBg = light
            ? VerticalGradient("#EEFFFFFF", "#DFF2F7FD")
            : VerticalGradient("#DC161F31", "#CC0C121E");
        var pillBorder = light
            ? VerticalGradient("#FFFFFFFF", "#92B4C5D8")
            : VerticalGradient("#50FFFFFF", "#1E94A3B8");

        var primaryText = Solid(light ? "#0F172A" : "#F8FAFC");
        var secondaryText = Solid(light ? "#475569" : "#94A3B8");
        var dividerBrush = Solid(light ? "#3C64748B" : "#3E94A3B8");
        var trackBrush = Solid(light ? "#66CBD5E1" : "#3A94A3B8");
        var okBrush = Solid(light ? "#047857" : "#34D399");
        var warnBrush = Solid(light ? "#B45309" : "#FBBF24");
        var dangerBrush = Solid(light ? "#DC2626" : "#FB7185");
        var accentBrush = Solid(light ? "#0284C7" : "#38BDF8");

        Brush QuotaBrush(double? remaining) =>
            remaining is null ? secondaryText : remaining <= 10 ? dangerBrush : remaining <= 25 ? warnBrush : okBrush;

        double? percent = null;
        string metric = "";
        bool showRing = false;
        bool showMetric = false;
        bool stale = false;
        bool isEmpty = false;
        Brush dotBrush = accentBrush;
        string frameKey;

        if (credit is not null)
        {
            stale = credit.Stale || credit.NeedsLogin;
            frameKey = $"credit:{credit.Provider}";
            AccountName.Text = credit.TaskbarTitle;
            if (credit.PrimaryWindowPercent is { } windowPct)
            {
                var sub = credit.CompactCreditBalanceText is { Length: > 0 } pts ? $"{pts} · {credit.RewardText}" : credit.RewardText;
                AccountMeta.Text = stale ? $"{credit.StatusText} · {credit.CompactCreditBalanceText ?? "套餐额度"}" : sub;
                percent = windowPct;
                metric = $"{windowPct:0}%";
                QuotaLabel.Text = "套餐剩余";
                showRing = true;
            }
            else
            {
                AccountMeta.Text = stale ? credit.StatusText : credit.RewardText;
                metric = credit.BalanceText;
                QuotaLabel.Text = "当前额度";
                showRing = false;
            }
            showMetric = true;
            dotBrush = credit.HasIssue ? dangerBrush : accentBrush;
        }
        else if (newApi is not null)
        {
            stale = newApi.NeedsRelogin;
            frameKey = $"newapi:{newApi.SiteId}";
            AccountName.Text = newApi.TaskbarTitle;
            AccountMeta.Text = newApi.TaskbarMetaText;
            metric = newApi.TaskbarPrimaryText;
            QuotaLabel.Text = newApi.TaskbarQuotaLabel;
            showRing = false;
            showMetric = true;
            dotBrush = newApi.HasIssue || newApi.NeedsRelogin ? dangerBrush : accentBrush;
        }
        else if (sub2User is not null)
        {
            stale = sub2User.NeedsRelogin;
            frameKey = $"sub2user:{sub2User.SiteId}";
            AccountName.Text = sub2User.UserTaskbarTitle;
            AccountMeta.Text = sub2User.UserTaskbarMetaText;
            percent = sub2User.UserTaskbarPercent;
            metric = sub2User.UserTaskbarPrimaryText;
            QuotaLabel.Text = sub2User.UserTaskbarQuotaLabel;
            showRing = percent is not null;
            showMetric = true;
            dotBrush = sub2User.HasIssue || sub2User.NeedsRelogin ? dangerBrush : accentBrush;
        }
        else if (row is not null)
        {
            stale = row.IsStale;
            frameKey = $"account:{row.SiteId}:{row.Id}";
            var sitePrefix = !row.IsScopedQuota && _controller.HasMultipleAdminSub2Sites && !string.IsNullOrEmpty(row.SiteName) ? row.SiteName + " · " : "";
            AccountName.Text = (_controller.IsDemo ? "示例 · " : "") + sitePrefix + row.DisplayName;
            AccountMeta.Text = row.IsScopedQuota ? $"7d 剩余 {row.SevenDayText}" : stale ? $"旧数据 · {row.CapacityText}" : $"{row.CapacityText} 并发";
            percent = row.IsScopedQuota && row.Usage?.FiveHour is null
                ? row.Usage?.SevenDay?.RemainingPercent : row.Usage?.FiveHour?.RemainingPercent;
            metric = percent is { } value ? $"{value:0}%" : "—";
            QuotaLabel.Text = row.IsScopedQuota && row.Usage?.FiveHour is null ? "7D 剩余" : "5H 剩余";
            if (row.IsScopedQuota && row.Usage?.FiveHour is null) AccountMeta.Text = "5h 剩余 —";
            showRing = true;
            showMetric = true;
            dotBrush = stale || !row.Available || row.Info.Status is "error" or "disabled" || row.IsLowQuota ? dangerBrush : accentBrush;
        }
        else
        {
            isEmpty = true;
            frameKey = "empty";
            AccountName.Text = "";
            AccountMeta.Text = "";
            showRing = false;
            showMetric = false;
            dotBrush = secondaryText;
        }

        // 外层 Bar 保持完全透明，仅由 GlassPill 承载视觉与鼠标交互，彻底去除外层长条灰框
        Bar.Background = Brushes.Transparent;
        AutomationProperties.SetName(Bar, isEmpty ? $"TokenGauge 任务栏监控 · {_controller.WidgetMessage}" : "TokenGauge 任务栏监控");
        GlassPill.Background = pillBg;
        GlassPill.BorderBrush = pillBorder;
        GlassPill.Padding = isEmpty ? new Thickness(10, 0, 10, 0) : new Thickness(13, 0, 13, 0);
        PillContent.Visibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;
        IdlePulseHost.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;

        // 空态脉冲：正常待命用极光蓝，站点均未登录时用柔和琥珀色暗示，不堆砌文字
        var hasSites = _controller.Sub2Sites.Count > 0 || _controller.NewApiSites.Count > 0;
        var idleWarn = hasSites && _controller.Sub2Sites.All(s => !s.IsLoggedIn) && _controller.NewApiSites.All(s => !s.IsLoggedIn);
        var pulseTrackBrush = Solid(idleWarn
            ? (light ? "#D97706" : "#FBBF24")
            : (light ? "#0284C7" : "#38BDF8"));
        var pulseOuterGlowBrush = Solid(idleWarn
            ? (light ? "#2CF59E0B" : "#34FBBF24")
            : (light ? "#280EA5E9" : "#3438BDF8"));
        var pulseMidGlowBrush = Solid(idleWarn
            ? (light ? "#58F59E0B" : "#6AFBBF24")
            : (light ? "#560284C7" : "#6E38BDF8"));
        var pulseCoreBrush = Solid(idleWarn
            ? (light ? "#D97706" : "#FEF08A")
            : (light ? "#0EA5E9" : "#BAE6FD"));

        IdlePulseTrack.Stroke = pulseTrackBrush;
        IdlePulseOuterGlow.Stroke = pulseOuterGlowBrush;
        IdlePulseMidGlow.Stroke = pulseMidGlowBrush;
        IdlePulseCore.Stroke = pulseCoreBrush;

        NameDivider.Background = dividerBrush;
        AccountName.Foreground = primaryText;
        AccountMeta.Foreground = stale ? warnBrush : secondaryText;
        StatusDot.Fill = dotBrush;
        StatusHalo.Fill = dotBrush;

        var quotaColor = showRing ? QuotaBrush(percent) : (stale ? warnBrush : primaryText);
        RingTrack.Stroke = trackBrush;
        RingArc.Stroke = quotaColor;
        QuotaText.Foreground = quotaColor;
        QuotaLabel.Foreground = secondaryText;

        var shown = percent is > 0 ? Math.Max(percent.Value, 3) / 100 * RingFull : 0;
        var dash = new DoubleCollection { Math.Round(shown, 3), Math.Round(RingFull + 2, 3) };
        dash.Freeze();
        RingArc.StrokeDashArray = dash;
        RingArc.Visibility = showRing && percent is > 0 ? Visibility.Visible : Visibility.Collapsed;
        RingArea.Visibility = showRing ? Visibility.Visible : Visibility.Collapsed;
        NameDivider.Visibility = showMetric ? Visibility.Visible : Visibility.Collapsed;
        MetricArea.Visibility = showMetric ? Visibility.Visible : Visibility.Collapsed;

        if (SystemParameters.HighContrast)
        {
            Bar.Background = Brushes.Transparent;
            GlassPill.Background = SystemColors.WindowBrush;
            GlassPill.BorderBrush = SystemColors.WindowTextBrush;
            AccountName.Foreground = AccountMeta.Foreground = QuotaText.Foreground = QuotaLabel.Foreground = SystemColors.WindowTextBrush;
            RingTrack.Stroke = RingArc.Stroke = SystemColors.WindowTextBrush;
            StatusDot.Fill = StatusHalo.Fill = NameDivider.Background = SystemColors.WindowTextBrush;
            IdlePulseTrack.Stroke = IdlePulseCore.Stroke = SystemColors.WindowTextBrush;
            IdlePulseOuterGlow.Stroke = IdlePulseMidGlow.Stroke = Brushes.Transparent;
        }

        // 轮播切换至新项目时播放微滑淡入 + 圆环与百分比 0→目标值快速增长
        var frameChanged = _lastFrameKey is not null && _lastFrameKey != frameKey;
        if (frameChanged)
        {
            MotionEffects.SetAnimatedText(QuotaText, null);
            RingArc.BeginAnimation(System.Windows.Shapes.Shape.StrokeDashOffsetProperty, null);
        }
        MotionEffects.SetAnimatedText(QuotaText, metric);
        _lastFrameKey = frameKey;
        if (frameChanged && IsVisible && MotionEffects.CanAnimate)
        {
            MotionEffects.PlayMicroSlide(isEmpty ? IdlePulseHost : PillContent, offsetY: 5, durationMs: 220);
            if (showRing && percent is > 0)
            {
                MotionEffects.PlayRing(RingArc, 20, 520);
                MotionEffects.PlayCountUp(QuotaText, 20, 480);
            }
        }

        if (IsLoaded) Reposition();
    }

    private void Bar_Enter(object sender, MouseEventArgs e) => ShowDetails();

    private static CustomPopupPlacement[] PlaceDetails(Size popupSize, Size targetSize, Point offset)
    {
        var left = (targetSize.Width - popupSize.Width) / 2 + offset.X;
        return [new(new(left, -popupSize.Height - 8 + offset.Y), PopupPrimaryAxis.Horizontal),
            new(new(left, targetSize.Height + 8 + offset.Y), PopupPrimaryAxis.Horizontal)];
    }

    internal void ShowDetails()
    {
        if (!_controller.CanShowHoverDetails) return;

        _leave.Stop();
        var wasOpen = Details.IsOpen;
        DetailsBody.Width = Math.Min(560, Math.Max(320, SystemParameters.WorkArea.Width - 24));
        DetailsBody.MaxHeight = Math.Max(160, Math.Min(540, SystemParameters.WorkArea.Height - 48));
        _controller.HoverPaused = true; Details.IsOpen = true;
        MarqueeText.SetIsActive(DetailsBody, true);
        if (!wasOpen && MotionEffects.CanAnimate)
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
            {
                if (Details.IsOpen) MotionEffects.PlayPageEntrance(DetailsContent, animateSlide: true);
            });
    }

    internal void CloseDetails()
    {
        if (!Details.IsOpen) return;
        MarqueeText.SetIsActive(DetailsBody, false);
        Details.IsOpen = false; _controller.ResumeRotation();
    }

    internal bool IsDetailsOpen => Details.IsOpen;
    internal int DetailRowCount => SelectedAccountItems.Items.Count;
    private void Details_Enter(object sender, MouseEventArgs e) { _leave.Stop(); _controller.HoverPaused = true; }
    private void Bar_Leave(object sender, MouseEventArgs e) { _leave.Stop(); _leave.Start(); }
    private void Bar_LeftButtonDown(object sender, MouseButtonEventArgs e) { if (e.ClickCount == 2) OpenMain(sender, e); }
    private void OpenMain(object sender, MouseButtonEventArgs e) { CloseDetails(); MainRequested?.Invoke(); e.Handled = true; }
    public FrameworkElement PreviewDetails => DetailsBody;
    public FrameworkElement PreviewBar => Bar;
    internal void PreviewTheme(string? theme) { _previewTheme = theme; UpdateDisplay(); }
}
