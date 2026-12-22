using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using TokenGauge.Core;

namespace TokenGauge;

public sealed class SidebarNavItem : ObservableObject
{
    private bool _isSelected;
    private string _title;
    private Brush _statusDotBrush;
    private string _tooltipText;

    public string PageKey { get; }
    public MonitorKind? Kind { get; }
    public string? Sub2SiteId { get; }
    public string? NewApiSiteId { get; }
    public Geometry IconData { get; }
    public bool CanRemove { get; }
    public string Title { get => _title; set => Set(ref _title, value); }
    public Brush StatusDotBrush { get => _statusDotBrush; set => Set(ref _statusDotBrush, value); }
    public string TooltipText { get => _tooltipText; set => Set(ref _tooltipText, value); }
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }

    public SidebarNavItem(string pageKey, string title, Geometry iconData, Brush statusDotBrush,
        bool canRemove = false, MonitorKind? kind = null, string? sub2SiteId = null, string? tooltipText = null, string? newApiSiteId = null)
    {
        PageKey = pageKey;
        _title = title;
        IconData = iconData;
        _statusDotBrush = statusDotBrush;
        CanRemove = canRemove;
        Kind = kind;
        Sub2SiteId = sub2SiteId;
        NewApiSiteId = newApiSiteId;
        _tooltipText = tooltipText ?? title;
    }
}

public sealed class DisplayMatrixRow : ObservableObject
{
    private bool _inTaskbar;
    private bool _onHover;
    private Brush _statusDotBrush;
    private string _title;
    private string _subtitle;

    public string Key { get; }
    public MonitorKind Kind { get; }
    public string? Sub2SiteId { get; }
    public string? NewApiSiteId { get; }
    public string Title { get => _title; set => Set(ref _title, value); }
    public string Subtitle { get => _subtitle; set => Set(ref _subtitle, value); }
    public Brush StatusDotBrush { get => _statusDotBrush; set => Set(ref _statusDotBrush, value); }
    public bool InTaskbar { get => _inTaskbar; set => Set(ref _inTaskbar, value); }
    public bool OnHover { get => _onHover; set => Set(ref _onHover, value); }
    public string TaskbarAutomationName => $"{Title}是否轮播";
    public string HoverAutomationName => $"{Title}是否在悬停弹窗显示";

    public DisplayMatrixRow(string key, MonitorKind kind, string title, string subtitle, Brush statusDotBrush,
        bool inTaskbar, bool onHover, string? sub2SiteId = null, string? newApiSiteId = null)
    {
        Key = key;
        Kind = kind;
        _title = title;
        _subtitle = subtitle;
        _statusDotBrush = statusDotBrush;
        _inTaskbar = inTaskbar;
        _onHover = onHover;
        Sub2SiteId = sub2SiteId;
        NewApiSiteId = newApiSiteId;
    }
}

public partial class MainWindow : Window
{
    private static readonly Geometry DashboardIcon = Geometry.Parse("M 2,2 H 6.8 V 6.8 H 2 Z M 9.2,2 H 14 V 6.8 H 9.2 Z M 2,9.2 H 6.8 V 14 H 2 Z M 9.2,9.2 H 14 V 14 H 9.2 Z");
    private static readonly Geometry Sub2Icon = Geometry.Parse("M 1.5,8.5 H 4.5 L 6.5,3.2 L 9.5,12.8 L 11.5,8.5 H 14.5");
    private static readonly Geometry NewApiIcon = Geometry.Parse("M 2.5,5.5 L 8,2.2 L 13.5,5.5 V 10.5 L 8,13.8 L 2.5,10.5 Z M 2.5,5.5 L 8,8.5 L 13.5,5.5 M 8,8.5 V 13.8");
    private static readonly Geometry TraeIcon = Geometry.Parse("M 8,1.8 L 13.5,5 V 11 L 8,14.2 L 2.5,11 V 5 Z M 8,5.2 V 10.8 M 5.4,6.7 L 10.6,9.3");
    private static readonly Geometry WorkBuddyIcon = Geometry.Parse("M 2,3.5 H 14 V 12.5 H 2 Z M 5,6.8 L 7.2,8.5 L 5,10.2 M 8.5,10.2 H 11");
    private static readonly Geometry DoubaoIcon = Geometry.Parse("M 3,3.2 H 13 A 1,1 0 0 1 14,4.2 V 10.2 A 1,1 0 0 1 13,11.2 H 7.2 L 4.2,13.6 V 11.2 H 3 A 1,1 0 0 1 2,10.2 V 4.2 A 1,1 0 0 1 3,3.2 Z M 5.8,7.2 H 10.2");
    private static readonly Geometry MiniMaxIcon = Geometry.Parse("M 2.5,12 V 4.2 L 6,8.2 L 8,5.6 L 10,8.2 L 13.5,4.2 V 12 M 4.8,13.5 H 11.2");
    private static readonly Geometry SettingsIcon = Geometry.Parse("M 2,4.5 H 6 M 9,4.5 H 14 M 7.5,3 A 1.5,1.5 0 1 1 7.49,3 Z M 2,11.5 H 8 M 11,11.5 H 14 M 9.5,10 A 1.5,1.5 0 1 1 9.49,10 Z");

    private readonly MonitorController _controller;
    private readonly CreditHub _credits;
    private readonly UpdateController _updater;
    private readonly bool _ownsUpdater;
    private readonly Dictionary<string, Sub2View> _sub2Views = new(StringComparer.Ordinal);
    private readonly Dictionary<string, NewApiView> _newApiViews = new(StringComparer.Ordinal);
    private readonly SidebarNavItem _dashboardNav;
    private readonly SidebarNavItem _settingsNav;
    private int _tabEntranceSeq;
    private string _currentPageKey = "dashboard";
    private bool _promptingNavigation;

    internal ObservableCollection<SidebarNavItem> NavMonitorItems { get; } = [];
    internal ObservableCollection<DisplayMatrixRow> DisplayMatrixRows { get; } = [];
    internal string CurrentPageKey => _currentPageKey;
    internal DashboardView DashboardPage { get; }
    internal IReadOnlyList<CreditView> CreditPages { get; }
    internal Sub2View? ActiveSub2View => DynamicPageHost.Content as Sub2View;
    internal NewApiView? ActiveNewApiView => DynamicPageHost.Content as NewApiView;

    public bool AllowClose { get; set; }
    public event Func<CreditProvider, Task>? CreditLoginRequested;

    public MainWindow(MonitorController controller, CreditHub credits, UpdateController? updater = null)
    {
        InitializeComponent();
        _controller = controller;
        _credits = credits;
        DataContext = controller;
        _ownsUpdater = updater is null;
        _updater = updater ?? new UpdateController(controller.IsDemo, () => controller.Settings.AutoCheckUpdatesEnabled, () => controller.Settings.AutoDownloadUpdatesEnabled);
        UpdateCard.DataContext = _updater;
        UpdateBannerButton.DataContext = _updater;

        _dashboardNav = new("dashboard", "仪表盘", DashboardIcon, ThemeManager.Brush("AccentBrush")) { IsSelected = true };
        _settingsNav = new("settings", "显示设置", SettingsIcon, ThemeManager.Brush("MutedBrush"));
        DashboardNavButton.DataContext = _dashboardNav;
        DashboardNavButton.Tag = "dashboard";
        SettingsNavButton.DataContext = _settingsNav;
        SettingsNavButton.Tag = "settings";
        DynamicNavList.ItemsSource = NavMonitorItems;
        DisplayMatrixList.ItemsSource = DisplayMatrixRows;

        DashboardPage = new(controller, credits);
        DashboardPage.NavigateRequested += pageKey => _ = TrySwitchPageAsync(pageKey);
        DashboardPage.AddMonitorRequested += () => _ = OpenAddMonitorFlowAsync();

        CreditPages = credits.Monitors.Select(m => new CreditView(m)).ToArray();
        foreach (var page in CreditPages)
        {
            page.LoginRequested += async provider => { if (CreditLoginRequested is { } login) await login(provider); };
            page.RemoveRequested += async provider =>
            {
                if (MonitorSettings.CreditToMonitorKind(provider) is { } kind)
                    await ConfirmAndRemoveSingletonMonitorAsync(kind, provider.Name() + "监控");
            };
        }

        RebuildNavigationItems();
        RefreshDisplaySettings();
        SelectPageDirect("dashboard");

        _controller.MonitorsChanged += OnMonitorsChanged;
        _controller.DisplayChanged += UpdateSidebarDots;
        ThemeManager.ThemeApplied += UpdateSidebarDots;

        Closed += async (_, _) =>
        {
            _controller.MonitorsChanged -= OnMonitorsChanged;
            _controller.DisplayChanged -= UpdateSidebarDots;
            ThemeManager.ThemeApplied -= UpdateSidebarDots;
            DashboardPage.ViewModel.Dispose();
            foreach (var page in CreditPages) page.ViewModel.Dispose();
            if (_ownsUpdater) await _updater.DisposeAsync();
        };

        SourceInitialized += (_, _) =>
        {
            WindowMaximizeBounds.Attach(this);
            UpdateWindowStateChrome();
        };
        Loaded += (_, _) =>
        {
            MotionEffects.StartAuroraDrift(AuroraOrb1, AuroraOrb2, AuroraOrb3, AuroraOrb4);
            ScheduleTabEntrance();
        };
        StateChanged += (_, _) => UpdateWindowStateChrome();
        Closing += (_, e) => { if (!AllowClose) { e.Cancel = true; Hide(); } };
        PreviewKeyDown += KeyboardShortcuts;
    }

    private void OnMonitorsChanged()
    {
        RebuildNavigationItems();
        if (!HasUnsavedDisplaySettings()) RefreshDisplaySettings();
        else SyncDisplayMatrixRowsPreservingDrafts();
        if (!IsPageKeyValid(_currentPageKey)) SelectPageDirect("dashboard");
    }

    private void RebuildNavigationItems()
    {
        var desired = new List<SidebarNavItem>();
        foreach (var site in _controller.Sub2Sites)
        {
            var key = "sub2:" + site.SiteId;
            var role = site.RoleBadgeText;
            desired.Add(new(key, site.NavTitle, Sub2Icon, site.StatusDotBrush,
                canRemove: true, kind: MonitorKind.Sub2, sub2SiteId: site.SiteId,
                tooltipText: $"{site.DisplayTitle}（{role} · {site.OriginHost}）\n右键可移出监控列表"));
        }
        foreach (var site in _controller.NewApiSites)
        {
            var key = "newapi:" + site.SiteId;
            var role = site.RoleBadgeText;
            desired.Add(new(key, site.NavTitle, NewApiIcon, site.StatusDotBrush,
                canRemove: true, kind: MonitorKind.NewApi, newApiSiteId: site.SiteId,
                tooltipText: $"{site.DisplayTitle}（New-API · {role} · {site.OriginHost}）\n右键可移出监控列表"));
        }
        if (_controller.IsTraeEnabled)
            desired.Add(new("trae", "TRAE监控", TraeIcon, _controller.TraeStatusDotBrush, canRemove: true, kind: MonitorKind.Trae, tooltipText: "TRAE监控\n右键可移出监控列表"));
        if (_controller.IsWorkBuddyEnabled)
            desired.Add(new("workbuddy", "WorkBuddy监控", WorkBuddyIcon, _controller.WorkBuddyStatusDotBrush, canRemove: true, kind: MonitorKind.WorkBuddy, tooltipText: "WorkBuddy监控\n右键可移出监控列表"));
        if (_controller.IsDoubaoEnabled)
            desired.Add(new("doubao", "豆包监控", DoubaoIcon, _controller.DoubaoStatusDotBrush, canRemove: true, kind: MonitorKind.Doubao, tooltipText: "豆包监控\n右键可移出监控列表"));
        if (_controller.IsMiniMaxEnabled)
            desired.Add(new("minimax", "MiniMax监控", MiniMaxIcon, _controller.MiniMaxStatusDotBrush, canRemove: true, kind: MonitorKind.MiniMax, tooltipText: "MiniMax监控\n右键可移出监控列表"));

        // 清理已移除站点的缓存视图
        var liveSiteIds = _controller.Sub2Sites.Select(s => s.SiteId).ToHashSet(StringComparer.Ordinal);
        foreach (var staleId in _sub2Views.Keys.Where(id => !liveSiteIds.Contains(id)).ToArray())
            _sub2Views.Remove(staleId);
        var liveNewApiIds = _controller.NewApiSites.Select(s => s.SiteId).ToHashSet(StringComparer.Ordinal);
        foreach (var staleId in _newApiViews.Keys.Where(id => !liveNewApiIds.Contains(id)).ToArray())
            _newApiViews.Remove(staleId);

        NavMonitorItems.Clear();
        foreach (var item in desired)
        {
            item.IsSelected = string.Equals(item.PageKey, _currentPageKey, StringComparison.Ordinal);
            NavMonitorItems.Add(item);
        }

        EmptyNavHint.Visibility = NavMonitorItems.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        MonitorsSectionHeader.Visibility = NavMonitorItems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UpdateSidebarDots()
    {
        foreach (var item in NavMonitorItems)
        {
            if (item.Sub2SiteId is { } siteId && _controller.FindSub2Site(siteId) is { } site)
            {
                item.Title = site.NavTitle;
                item.StatusDotBrush = site.StatusDotBrush;
                item.TooltipText = $"{site.DisplayTitle}（{site.RoleBadgeText} · {site.OriginHost}）\n右键可移出监控列表";
            }
            else if (item.NewApiSiteId is { } newApiId && _controller.FindNewApiSite(newApiId) is { } newApiSite)
            {
                item.Title = newApiSite.NavTitle;
                item.StatusDotBrush = newApiSite.StatusDotBrush;
                item.TooltipText = $"{newApiSite.DisplayTitle}（New-API · {newApiSite.RoleBadgeText} · {newApiSite.OriginHost}）\n右键可移出监控列表";
            }
            else if (item.Kind is { } kind)
            {
                item.StatusDotBrush = kind switch
                {
                    MonitorKind.Trae => _controller.TraeStatusDotBrush,
                    MonitorKind.WorkBuddy => _controller.WorkBuddyStatusDotBrush,
                    MonitorKind.Doubao => _controller.DoubaoStatusDotBrush,
                    MonitorKind.MiniMax => _controller.MiniMaxStatusDotBrush,
                    _ => ThemeManager.Brush("MutedBrush")
                };
            }
        }
        foreach (var row in DisplayMatrixRows)
        {
            if (row.Sub2SiteId is { } siteId && _controller.FindSub2Site(siteId) is { } site)
            {
                row.Title = site.DisplayTitle;
                row.Subtitle = site.DisplayModeText;
                row.StatusDotBrush = site.StatusDotBrush;
            }
            else if (row.NewApiSiteId is { } newApiId && _controller.FindNewApiSite(newApiId) is { } newApiSite)
            {
                row.Title = newApiSite.DisplayTitle;
                row.Subtitle = newApiSite.IsAdmin ? "New-API 管理员 · 余额 / 渠道" : "New-API 用户 · 余额 / 消耗";
                row.StatusDotBrush = newApiSite.StatusDotBrush;
            }
            else
            {
                row.StatusDotBrush = row.Kind switch
                {
                    MonitorKind.Trae => _controller.TraeStatusDotBrush,
                    MonitorKind.WorkBuddy => _controller.WorkBuddyStatusDotBrush,
                    MonitorKind.Doubao => _controller.DoubaoStatusDotBrush,
                    MonitorKind.MiniMax => _controller.MiniMaxStatusDotBrush,
                    _ => ThemeManager.Brush("MutedBrush")
                };
            }
        }
    }

    private bool IsPageKeyValid(string key) => key switch
    {
        "dashboard" or "settings" => true,
        "trae" => _controller.IsTraeEnabled,
        "workbuddy" => _controller.IsWorkBuddyEnabled,
        "doubao" => _controller.IsDoubaoEnabled,
        "minimax" => _controller.IsMiniMaxEnabled,
        _ when key.StartsWith("sub2:", StringComparison.Ordinal) => _controller.FindSub2Site(key[5..]) is not null,
        _ when key.StartsWith("newapi:", StringComparison.Ordinal) => _controller.FindNewApiSite(key[7..]) is not null,
        _ => false
    };

    private IReadOnlyList<string> OrderedPageKeys()
    {
        var keys = new List<string> { "dashboard" };
        keys.AddRange(NavMonitorItems.Select(n => n.PageKey));
        keys.Add("settings");
        return keys;
    }

    internal Sub2View GetOrCreateSub2View(Sub2SiteMonitor site)
    {
        if (_sub2Views.TryGetValue(site.SiteId, out var existing)) return existing;
        var view = new Sub2View(site);
        view.ReloginRequested += ReloginSub2SiteAsync;
        view.RemoveRequested += ConfirmAndRemoveSub2SiteAsync;
        _sub2Views[site.SiteId] = view;
        return view;
    }

    internal NewApiView GetOrCreateNewApiView(NewApiSiteMonitor site)
    {
        if (_newApiViews.TryGetValue(site.SiteId, out var existing)) return existing;
        var view = new NewApiView(site);
        view.ReloginRequested += ReloginNewApiSiteAsync;
        view.RemoveRequested += ConfirmAndRemoveNewApiSiteAsync;
        view.CheckinSettingsChanged += (s, auto, runAt) => _controller.SaveNewApiCheckinSettings(s, auto, runAt);
        _newApiViews[site.SiteId] = view;
        return view;
    }

    private async Task OpenAddMonitorFlowAsync()
    {
        var picker = new AddMonitorDialog(this, _controller);
        if (picker.ShowDialog() != true) return;

        if (picker.SelectedCustomSite)
        {
            if (_controller.IsDemo)
            {
                GlassDialog.ShowConfirm(this, "示例模式", "示例模式已内置 sub2api 与 New-API 示例站点；退出示例模式后可输入任意站点网址自动识别并添加。", "知道了", danger: false);
                return;
            }
            var login = new SiteLoginDialog(this);
            if (login.ShowDialog() != true) return;
            if (login.VerifiedSub2Site is { } scopedInfo && login.ScopedAccessKey is { } key && login.ScopedUsages is { } usages)
            {
                var added = await _controller.AddSub2ScopedSiteAsync(scopedInfo, key, usages);
                await TrySwitchPageAsync("sub2:" + added.SiteId);
            }
            else if (login.DetectedKind == DetectedSiteKind.Sub2Api && login.VerifiedSub2Site is { } sub2Info && login.Sub2Tokens is { } tokens)
            {
                var added = await _controller.AddSub2SiteAsync(sub2Info, tokens, login.Sub2Profile);
                await TrySwitchPageAsync("sub2:" + added.SiteId);
            }
            else if (login.DetectedKind == DetectedSiteKind.NewApi && login.VerifiedNewApiSite is { } newApiInfo && login.NewApiSession is { } session)
            {
                var added = await _controller.AddNewApiSiteAsync(newApiInfo, session, login.NewApiProfile);
                await TrySwitchPageAsync("newapi:" + added.SiteId);
            }
            return;
        }

        if (picker.SelectedKind is not { } kind) return;
        _controller.EnableMonitor(kind);
        await TrySwitchPageAsync(MonitorSettings.MonitorKey(kind));
    }

    private async Task ReloginSub2SiteAsync(Sub2SiteMonitor site)
    {
        if (_controller.IsDemo) return;
        if (site.IsScoped)
        {
            var scopedLogin = new SiteLoginDialog(this, site.Origin, site.ScopedAccountIds);
            if (scopedLogin.ShowDialog() == true && scopedLogin.VerifiedSub2Site is { } verified &&
                scopedLogin.ScopedAccessKey is { } key && scopedLogin.ScopedUsages is { } usages)
                await _controller.ReloginSub2ScopedSiteAsync(site.SiteId, verified, key, usages);
            return;
        }
        var login = new Sub2LoginDialog(this, site.Origin, site.DisplayTitle);
        if (login.ShowDialog() == true && login.Tokens is { } tokens)
            await _controller.ReloginSub2SiteAsync(site.SiteId, tokens, login.Profile, login.VerifiedSite);
    }

    private async Task ReloginNewApiSiteAsync(NewApiSiteMonitor site)
    {
        if (_controller.IsDemo) return;
        var login = new NewApiLoginDialog(this, site.Origin, site.DisplayTitle, site.SiteId);
        if (login.ShowDialog() == true && login.Session is { } session)
            await _controller.ReloginNewApiSiteAsync(site.SiteId, session, login.Profile, login.VerifiedSite);
    }

    private async Task ConfirmAndRemoveSub2SiteAsync(Sub2SiteMonitor site)
    {
        if (!GlassDialog.ShowConfirm(this, $"移出「{site.DisplayTitle}」",
            $"确定将「{site.DisplayTitle}」从监控列表移除吗？将退出该站点的本机登录并清理已选账号配置，网站端数据不受影响。",
            "确认移除", danger: true))
            return;
        await _controller.RemoveSub2SiteAsync(site.SiteId);
    }

    private async Task ConfirmAndRemoveNewApiSiteAsync(NewApiSiteMonitor site)
    {
        if (!GlassDialog.ShowConfirm(this, $"移出「{site.DisplayTitle}」",
            $"确定将「{site.DisplayTitle}」从监控列表移除吗？将退出该站点的本机登录并清理本机配置，网站端数据不受影响。",
            "确认移除", danger: true))
            return;
        await _controller.RemoveNewApiSiteAsync(site.SiteId);
    }

    private async Task ConfirmAndRemoveSingletonMonitorAsync(MonitorKind kind, string title)
    {
        if (!GlassDialog.ShowConfirm(this, $"移出「{title}」",
            $"确定移出「{title}」吗？移出后将断开本机连接、停止该项后台刷新与任务栏轮播（当天防重复记录会保留）；随时可通过「添加监控」重新添加。",
            "确认移出", danger: true))
            return;
        await _controller.DisableMonitorAsync(kind, disconnectCredentials: true);
    }

    private async void AddMonitor_Click(object sender, RoutedEventArgs e) => await OpenAddMonitorFlowAsync();

    private async void RemoveNavMonitor_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: SidebarNavItem item }) return;
        if (item.Sub2SiteId is { } siteId && _controller.FindSub2Site(siteId) is { } site)
            await ConfirmAndRemoveSub2SiteAsync(site);
        else if (item.NewApiSiteId is { } newApiId && _controller.FindNewApiSite(newApiId) is { } newApiSite)
            await ConfirmAndRemoveNewApiSiteAsync(newApiSite);
        else if (item.Kind is { } kind && kind is not (MonitorKind.Sub2 or MonitorKind.NewApi))
            await ConfirmAndRemoveSingletonMonitorAsync(kind, item.Title);
    }

    private async void NavItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string key })
            await TrySwitchPageAsync(key);
    }

    private async void KeyboardShortcuts(object sender, KeyEventArgs e)
    {
        if (e.KeyboardDevice.Modifiers != ModifierKeys.Control) return;
        switch (e.Key)
        {
            case Key.R:
                e.Handled = true;
                await RefreshCurrentPageAsync();
                break;
            case Key.F:
                e.Handled = true;
                await FocusAccountSearchAsync();
                break;
            case Key.D1 or Key.NumPad1: e.Handled = true; await SwitchByOrdinalAsync(0); break;
            case Key.D2 or Key.NumPad2: e.Handled = true; await SwitchByOrdinalAsync(1); break;
            case Key.D3 or Key.NumPad3: e.Handled = true; await SwitchByOrdinalAsync(2); break;
            case Key.D4 or Key.NumPad4: e.Handled = true; await SwitchByOrdinalAsync(3); break;
            case Key.D5 or Key.NumPad5: e.Handled = true; await SwitchByOrdinalAsync(4); break;
            case Key.D6 or Key.NumPad6: e.Handled = true; await SwitchByOrdinalAsync(5); break;
            case Key.D7 or Key.NumPad7: e.Handled = true; await SwitchByOrdinalAsync(6); break;
            case Key.D8 or Key.NumPad8: e.Handled = true; await SwitchByOrdinalAsync(7); break;
            case Key.D9 or Key.NumPad9: e.Handled = true; await SwitchByOrdinalAsync(8); break;
        }
    }

    private Task SwitchByOrdinalAsync(int index)
    {
        var keys = OrderedPageKeys();
        return index >= 0 && index < keys.Count ? TrySwitchPageAsync(keys[index]) : Task.CompletedTask;
    }

    private async Task RefreshCurrentPageAsync()
    {
        if (_currentPageKey == "dashboard") { await DashboardPage.ViewModel.RefreshAllAsync(); return; }
        if (_currentPageKey.StartsWith("sub2:", StringComparison.Ordinal) && _controller.FindSub2Site(_currentPageKey[5..]) is { } site)
        {
            await site.RefreshCoreAsync(true);
            if (!site.IsAccountsTab) await site.RefreshActiveSubTabAsync();
            return;
        }
        if (_currentPageKey.StartsWith("newapi:", StringComparison.Ordinal) && _controller.FindNewApiSite(_currentPageKey[7..]) is { } newApi)
        {
            await newApi.RefreshCoreAsync(forcePublicInfo: true);
            await newApi.RefreshActiveSubTabAsync();
            return;
        }
        var creditIndex = CreditPageIndex(_currentPageKey);
        if (creditIndex >= 0) await _credits.Monitors[creditIndex].RefreshAsync();
        else await DashboardPage.ViewModel.RefreshAllAsync();
    }

    internal void FocusAccountSearch()
    {
        var target = _currentPageKey.StartsWith("sub2:", StringComparison.Ordinal)
            ? _currentPageKey
            : _controller.Sub2Sites.FirstOrDefault(s => s.IsAdmin) is { } admin
                ? "sub2:" + admin.SiteId
                : _controller.Sub2Sites.FirstOrDefault() is { } any ? "sub2:" + any.SiteId : null;
        if (target is null) return;
        SelectPageDirect(target);
        FocusSub2SearchLater();
    }

    private async Task FocusAccountSearchAsync()
    {
        if (_currentPageKey.StartsWith("newapi:", StringComparison.Ordinal))
        {
            FocusSub2SearchLater();
            return;
        }
        var target = _currentPageKey.StartsWith("sub2:", StringComparison.Ordinal)
            ? _currentPageKey
            : _controller.Sub2Sites.FirstOrDefault(s => s.IsAdmin) is { } admin
                ? "sub2:" + admin.SiteId
                : _controller.Sub2Sites.FirstOrDefault() is { } any
                    ? "sub2:" + any.SiteId
                    : _controller.NewApiSites.FirstOrDefault() is { } na ? "newapi:" + na.SiteId : null;
        if (target is null) return;
        await TrySwitchPageAsync(target, focusSearch: true);
    }

    private void FocusSub2SearchLater()
    {
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, () =>
        {
            if (ActiveSub2View is { } sub2 && IsVisible)
            {
                sub2.FocusSearch();
                Keyboard.Focus(sub2.AccountSearchInput);
            }
            else if (ActiveNewApiView is { } newApi && IsVisible)
            {
                newApi.FocusSearch();
            }
        });
    }

    private static int CreditPageIndex(string key) => key switch
    {
        "trae" => 0,
        "workbuddy" => 1,
        "doubao" => 2,
        "minimax" => 3,
        _ => -1
    };

    private void SelectPageDirect(string pageKey)
    {
        if (!IsPageKeyValid(pageKey)) pageKey = "dashboard";
        var pageChanged = _currentPageKey != pageKey;
        _currentPageKey = pageKey;

        _dashboardNav.IsSelected = pageKey == "dashboard";
        _settingsNav.IsSelected = pageKey == "settings";
        foreach (var item in NavMonitorItems)
            item.IsSelected = string.Equals(item.PageKey, pageKey, StringComparison.Ordinal);

        SettingsPanel.Visibility = pageKey == "settings" ? Visibility.Visible : Visibility.Collapsed;

        if (pageKey == "settings")
        {
            DynamicPageHost.Visibility = Visibility.Collapsed;
        }
        else
        {
            DynamicPageHost.Visibility = Visibility.Visible;
            if (pageKey == "dashboard") DynamicPageHost.Content = DashboardPage;
            else if (pageKey.StartsWith("sub2:", StringComparison.Ordinal) && _controller.FindSub2Site(pageKey[5..]) is { } site)
            {
                var view = GetOrCreateSub2View(site);
                DynamicPageHost.Content = view;
                if (pageChanged) view.ApplyAccountListOrder();
            }
            else if (pageKey.StartsWith("newapi:", StringComparison.Ordinal) && _controller.FindNewApiSite(pageKey[7..]) is { } newApiSite)
                DynamicPageHost.Content = GetOrCreateNewApiView(newApiSite);
            else if (CreditPageIndex(pageKey) is var ci and >= 0)
            {
                DynamicPageHost.Content = CreditPages[ci];
                if (ci == 2) _credits[CreditProvider.Doubao].RefreshDoubaoSilentState();
            }
        }
        ScheduleTabEntrance();
    }

    private async Task TrySwitchPageAsync(string targetKey, bool focusSearch = false)
    {
        if (!IsPageKeyValid(targetKey)) return;
        if (string.Equals(targetKey, _currentPageKey, StringComparison.Ordinal))
        {
            if (focusSearch) FocusSub2SearchLater();
            return;
        }
        if (_promptingNavigation) return;
        if (!HasUnsavedChanges(_currentPageKey))
        {
            SelectPageDirect(targetKey);
            if (focusSearch) FocusSub2SearchLater();
            return;
        }
        _promptingNavigation = true;
        try
        {
            var pageName = PageDisplayName(_currentPageKey);
            var choice = GlassDialog.ShowUnsavedChanges(this, pageName);
            if (choice == GlassDialogChoice.Cancel) return;
            if (choice == GlassDialogChoice.Primary)
            {
                if (!await SavePageChangesAsync(_currentPageKey)) return;
            }
            else
            {
                DiscardPageChanges(_currentPageKey);
            }
            SelectPageDirect(targetKey);
            if (focusSearch) FocusSub2SearchLater();
        }
        finally { _promptingNavigation = false; }
    }

    private string PageDisplayName(string key) => key switch
    {
        "dashboard" => "仪表盘",
        "trae" => "TRAE监控",
        "workbuddy" => "WorkBuddy监控",
        "doubao" => "豆包监控",
        "minimax" => "MiniMax监控",
        "settings" => "显示设置",
        _ when key.StartsWith("sub2:", StringComparison.Ordinal) => _controller.FindSub2Site(key[5..])?.DisplayTitle ?? "sub2监控",
        _ when key.StartsWith("newapi:", StringComparison.Ordinal) => _controller.FindNewApiSite(key[7..])?.DisplayTitle ?? "New-API 监控",
        _ => "当前页面"
    };

    internal void PreviewDashboard() => SelectPageDirect("dashboard");
    internal void PreviewSub2(string? siteId = null)
    {
        var site = siteId is not null ? _controller.FindSub2Site(siteId) : _controller.PrimarySub2Site;
        if (site is not null) SelectPageDirect("sub2:" + site.SiteId);
        else SelectPageDirect("dashboard");
    }
    internal void PreviewNewApi(string? siteId = null)
    {
        var site = siteId is not null ? _controller.FindNewApiSite(siteId) : _controller.NewApiSites.FirstOrDefault();
        if (site is not null) SelectPageDirect("newapi:" + site.SiteId);
        else SelectPageDirect("dashboard");
    }
    internal void PreviewSettings(bool show)
    {
        if (show) SelectPageDirect("settings");
        else PreviewSub2();
    }
    internal void PreviewCredits(CreditProvider provider) =>
        SelectPageDirect(MonitorSettings.MonitorKey(MonitorSettings.CreditToMonitorKind(provider)!.Value));

    private bool ExpectedCreditTaskbar(CreditProvider provider, bool? explicitSetting) =>
        explicitSetting ?? _credits.Monitors.FirstOrDefault(m => m.Provider == provider)?.Settings.ShowInTaskbar ?? false;

    internal void RefreshDisplaySettings()
    {
        var s = _controller.Settings;
        CapacityInterval.Text = s.CapacityRefreshSeconds.ToString();
        UsageInterval.Text = s.RefreshSeconds.ToString();
        Offset.Text = s.TrayGap.ToString();
        BarWidth.Text = s.WidgetWidth.ToString();
        ShowWidget.IsChecked = s.ShowWidget;
        WidgetThemeChoice.SelectedValue = string.IsNullOrEmpty(s.WidgetTheme) ? "System" : s.WidgetTheme;
        ThemeChoice.SelectedValue = string.IsNullOrEmpty(s.Theme) ? "System" : s.Theme;
        AutoCheckUpdatesToggle.IsChecked = s.AutoCheckUpdatesEnabled;
        AutoDownloadUpdatesToggle.IsChecked = s.AutoDownloadUpdatesEnabled;

        RebuildDisplayMatrixRows();
    }

    private void RebuildDisplayMatrixRows()
    {
        var s = _controller.Settings;
        DisplayMatrixRows.Clear();
        foreach (var site in _controller.Sub2Sites)
        {
            DisplayMatrixRows.Add(new("sub2:" + site.SiteId, MonitorKind.Sub2, site.DisplayTitle,
                site.DisplayModeText,
                site.StatusDotBrush, site.Config.ShowInTaskbar, site.Config.ShowOnHover, sub2SiteId: site.SiteId));
        }
        foreach (var site in _controller.NewApiSites)
        {
            DisplayMatrixRows.Add(new("newapi:" + site.SiteId, MonitorKind.NewApi, site.DisplayTitle,
                site.IsAdmin ? "New-API 管理员 · 余额 / 渠道" : "New-API 用户 · 余额 / 消耗",
                site.StatusDotBrush, site.Config.ShowInTaskbar, site.Config.ShowOnHover, newApiSiteId: site.SiteId));
        }
        if (_controller.IsTraeEnabled)
            DisplayMatrixRows.Add(new("trae", MonitorKind.Trae, "TRAE", "每日积分",
                _controller.TraeStatusDotBrush, ExpectedCreditTaskbar(CreditProvider.Trae, s.ShowTraeInTaskbar), s.ShowTraeOnHover ?? true));
        if (_controller.IsWorkBuddyEnabled)
            DisplayMatrixRows.Add(new("workbuddy", MonitorKind.WorkBuddy, "WorkBuddy", "每日积分",
                _controller.WorkBuddyStatusDotBrush, ExpectedCreditTaskbar(CreditProvider.WorkBuddy, s.ShowWorkBuddyInTaskbar), s.ShowWorkBuddyOnHover ?? true));
        if (_controller.IsDoubaoEnabled)
            DisplayMatrixRows.Add(new("doubao", MonitorKind.Doubao, "豆包", "每日积分",
                _controller.DoubaoStatusDotBrush, ExpectedCreditTaskbar(CreditProvider.Doubao, s.ShowDoubaoInTaskbar), s.ShowDoubaoOnHover ?? true));
        if (_controller.IsMiniMaxEnabled)
            DisplayMatrixRows.Add(new("minimax", MonitorKind.MiniMax, "MiniMax", "每日积分",
                _controller.MiniMaxStatusDotBrush, ExpectedCreditTaskbar(CreditProvider.MiniMax, s.ShowMiniMaxInTaskbar), s.ShowMiniMaxOnHover ?? true));

        EmptyDisplayMatrixHint.Visibility = DisplayMatrixRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SyncDisplayMatrixRowsPreservingDrafts()
    {
        var drafts = DisplayMatrixRows.ToDictionary(r => r.Key, r => (r.InTaskbar, r.OnHover), StringComparer.Ordinal);
        RebuildDisplayMatrixRows();
        foreach (var row in DisplayMatrixRows)
        {
            if (drafts.TryGetValue(row.Key, out var prev))
            {
                row.InTaskbar = prev.InTaskbar;
                row.OnHover = prev.OnHover;
            }
        }
    }

    internal bool HasUnsavedDisplaySettings()
    {
        var s = _controller.Settings;
        var expectedWidgetTheme = string.IsNullOrEmpty(s.WidgetTheme) ? "System" : s.WidgetTheme;
        var expectedTheme = string.IsNullOrEmpty(s.Theme) ? "System" : s.Theme;
        if (!string.Equals(CapacityInterval.Text, s.CapacityRefreshSeconds.ToString(), StringComparison.Ordinal) ||
            !string.Equals(UsageInterval.Text, s.RefreshSeconds.ToString(), StringComparison.Ordinal) ||
            !string.Equals(Offset.Text, s.TrayGap.ToString(), StringComparison.Ordinal) ||
            !string.Equals(BarWidth.Text, s.WidgetWidth.ToString(), StringComparison.Ordinal) ||
            (ShowWidget.IsChecked == true) != s.ShowWidget ||
            !string.Equals(WidgetThemeChoice.SelectedValue as string ?? "System", expectedWidgetTheme, StringComparison.Ordinal) ||
            !string.Equals(ThemeChoice.SelectedValue as string ?? "System", expectedTheme, StringComparison.Ordinal) ||
            (AutoCheckUpdatesToggle.IsChecked == true) != s.AutoCheckUpdatesEnabled ||
            (AutoDownloadUpdatesToggle.IsChecked == true) != s.AutoDownloadUpdatesEnabled)
            return true;

        foreach (var row in DisplayMatrixRows)
        {
            var (expectedTaskbar, expectedHover) = ExpectedMatrixValues(row, s);
            if (row.InTaskbar != expectedTaskbar || row.OnHover != expectedHover) return true;
        }
        return false;
    }

    private (bool InTaskbar, bool OnHover) ExpectedMatrixValues(DisplayMatrixRow row, MonitorSettings s)
    {
        if (row.Sub2SiteId is { } siteId && _controller.FindSub2Site(siteId) is { } site)
            return (site.Config.ShowInTaskbar, site.Config.ShowOnHover);
        if (row.NewApiSiteId is { } newApiId && _controller.FindNewApiSite(newApiId) is { } newApiSite)
            return (newApiSite.Config.ShowInTaskbar, newApiSite.Config.ShowOnHover);
        return row.Kind switch
        {
            MonitorKind.Trae => (ExpectedCreditTaskbar(CreditProvider.Trae, s.ShowTraeInTaskbar), s.ShowTraeOnHover ?? true),
            MonitorKind.WorkBuddy => (ExpectedCreditTaskbar(CreditProvider.WorkBuddy, s.ShowWorkBuddyInTaskbar), s.ShowWorkBuddyOnHover ?? true),
            MonitorKind.Doubao => (ExpectedCreditTaskbar(CreditProvider.Doubao, s.ShowDoubaoInTaskbar), s.ShowDoubaoOnHover ?? true),
            MonitorKind.MiniMax => (ExpectedCreditTaskbar(CreditProvider.MiniMax, s.ShowMiniMaxInTaskbar), s.ShowMiniMaxOnHover ?? true),
            _ => (false, false)
        };
    }

    internal bool HasUnsavedChanges(string pageKey) => pageKey switch
    {
        "trae" => CreditPages[0].HasUnsavedChanges,
        "workbuddy" => CreditPages[1].HasUnsavedChanges,
        "doubao" => CreditPages[2].HasUnsavedChanges,
        "minimax" => CreditPages[3].HasUnsavedChanges,
        "settings" => HasUnsavedDisplaySettings(),
        _ => false
    };

    private async Task<bool> SavePageChangesAsync(string pageKey)
    {
        switch (pageKey)
        {
            case "settings":
                return TryApplyDisplaySettings();
            default:
                return true;
        }
    }

    internal void DiscardPageChanges(string pageKey)
    {
        switch (pageKey)
        {
            case "settings":
                RefreshDisplaySettings();
                SettingsFeedback.Text = "";
                break;
        }
    }

    private void UpdateWindowStateChrome()
    {
        var maximized = WindowState == WindowState.Maximized;
        if (MaximizeIcon is not null)
            MaximizeIcon.Visibility = maximized ? Visibility.Collapsed : Visibility.Visible;
        if (RestoreIcon is not null)
            RestoreIcon.Visibility = maximized ? Visibility.Visible : Visibility.Collapsed;
        if (MaximizeButton is not null)
        {
            var label = maximized ? "向下还原" : "最大化";
            MaximizeButton.ToolTip = label;
            AutomationProperties.SetName(MaximizeButton, label);
        }
        ThemeManager.ApplyChrome(this);
    }

    private void ScheduleTabEntrance()
    {
        if (!IsLoaded || !MotionEffects.CanAnimate) return;
        var seq = ++_tabEntranceSeq;
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            if (seq != _tabEntranceSeq || !IsVisible) return;
            FrameworkElement? content = _currentPageKey switch
            {
                "settings" => SettingsPanel,
                _ => DynamicPageHost.Content as FrameworkElement
            };
            if (content is not null) MotionEffects.PlayPageEntrance(content, animateSlide: true);
        });
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void Maximize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
    private void Apply_Click(object sender, RoutedEventArgs e) => TryApplyDisplaySettings();

    private bool TryApplyDisplaySettings()
    {
        if (!int.TryParse(CapacityInterval.Text, out var capacity) || capacity is < 5 or > 300 ||
            !int.TryParse(UsageInterval.Text, out var usage) || usage is < 30 or > 3600 ||
            !int.TryParse(Offset.Text, out var offset) || offset is < 4 or > 100 ||
            !int.TryParse(BarWidth.Text, out var width) || width is < 280 or > 600)
        { SettingsFeedback.Text = "请按字段标注的范围填写整数；托盘留白范围为 4–100 DIP。"; return false; }

        var s = _controller.Settings.CopyForEditing();
        s.CapacityRefreshSeconds = capacity; s.RefreshSeconds = usage; s.TrayGap = offset; s.WidgetWidth = width;
        s.ShowWidget = ShowWidget.IsChecked == true;
        s.AutoCheckUpdates = AutoCheckUpdatesToggle.IsChecked == true;
        s.AutoDownloadUpdates = AutoDownloadUpdatesToggle.IsChecked == true;
        s.WidgetTheme = WidgetThemeChoice.SelectedValue as string ?? "System";
        s.Theme = ThemeChoice.SelectedValue as string ?? "System";

        s.Sub2Sites ??= [];
        s.NewApiSites ??= [];
        foreach (var row in DisplayMatrixRows)
        {
            if (row.Sub2SiteId is { } siteId)
            {
                var cfg = s.FindSub2Site(siteId);
                if (cfg is not null)
                {
                    cfg.ShowInTaskbar = row.InTaskbar;
                    cfg.ShowOnHover = row.OnHover;
                }
                continue;
            }
            if (row.NewApiSiteId is { } newApiId)
            {
                var cfg = s.FindNewApiSite(newApiId);
                if (cfg is not null)
                {
                    cfg.ShowInTaskbar = row.InTaskbar;
                    cfg.ShowOnHover = row.OnHover;
                }
                continue;
            }
            switch (row.Kind)
            {
                case MonitorKind.Trae: s.ShowTraeInTaskbar = row.InTaskbar; s.ShowTraeOnHover = row.OnHover; break;
                case MonitorKind.WorkBuddy: s.ShowWorkBuddyInTaskbar = row.InTaskbar; s.ShowWorkBuddyOnHover = row.OnHover; break;
                case MonitorKind.Doubao: s.ShowDoubaoInTaskbar = row.InTaskbar; s.ShowDoubaoOnHover = row.OnHover; break;
                case MonitorKind.MiniMax: s.ShowMiniMaxInTaskbar = row.InTaskbar; s.ShowMiniMaxOnHover = row.OnHover; break;
            }
        }

        if (!_controller.ApplySettings(s))
        {
            SettingsFeedback.Text = _controller.Status;
            return false;
        }
        RefreshDisplaySettings();
        SettingsFeedback.Text = "显示设置已保存。";
        return true;
    }

    private void AppMenu_Click(object sender, RoutedEventArgs e)
    {
        var menu = AppMenuButton.ContextMenu;
        menu.PlacementTarget = AppMenuButton;
        menu.IsOpen = true;
    }

    private async void AppMenuCheckUpdate_Click(object sender, RoutedEventArgs e) =>
        await OpenUpdateSettingsAsync(triggerManualCheck: true);

    private void AppMenuAbout_Click(object sender, RoutedEventArgs e) =>
        GlassDialog.ShowAbout(this, _updater.CurrentVersionText);

    internal async Task OpenUpdateSettingsAsync(bool triggerManualCheck)
    {
        await TrySwitchPageAsync("settings");
        if (_currentPageKey != "settings") return;
        _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () => SettingsScroll.ScrollToEnd());
        if (triggerManualCheck && _updater.CanCheck)
            await _updater.CheckForUpdatesAsync(manual: true);
    }

    private async void OpenUpdateSettings_Click(object sender, RoutedEventArgs e) =>
        await OpenUpdateSettingsAsync(triggerManualCheck: false);
    private async void CheckUpdate_Click(object sender, RoutedEventArgs e) =>
        await _updater.CheckForUpdatesAsync(manual: true);
    private async void DownloadUpdate_Click(object sender, RoutedEventArgs e) =>
        await _updater.DownloadUpdateAsync();

    private async void InstallUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (!_updater.CanInstall || _updater.LatestManifest is not { } manifest) return;
        var hasUnsaved = OrderedPageKeys().Any(HasUnsavedChanges);
        var message = $"即将启动 TokenGauge v{manifest.Version.NormalizedString} 安装向导，并退出当前运行的 TokenGauge 以释放文件锁。\n\n你的本机配置、登录状态、AI Key 和领取记录会完整保留。";
        if (hasUnsaved)
            message += "\n\n注意：当前存在尚未保存的页面修改，退出后这些草稿不会保存。";
        if (!GlassDialog.ShowConfirm(this, "启动安装向导", message, "立即安装", danger: false))
            return;
        await _updater.InstallReadyUpdateAsync();
    }

    private void CancelUpdate_Click(object sender, RoutedEventArgs e) => _updater.CancelCurrentOperation();
    private void OpenUpdatesDir_Click(object sender, RoutedEventArgs e) => _updater.OpenUpdatesDirectory();
}
