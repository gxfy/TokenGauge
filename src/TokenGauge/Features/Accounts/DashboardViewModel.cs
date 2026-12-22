using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Media;
using TokenGauge.Core;

namespace TokenGauge;

public sealed class DashboardViewModel : ObservableObject, IDisposable
{
    private const string PendingRewardLabel = "待领取";
    private readonly MonitorController _controller;
    private readonly CreditHub _credits;
    private string? _focusedSub2SiteId;
    private bool _disposed;

    public ObservableCollection<DashboardSourceRow> Sources { get; } = [];
    public ObservableCollection<DashboardCreditRow> CreditRows { get; } = [];
    public ObservableCollection<DashboardAccountRow> Accounts { get; } = [];
    public ObservableCollection<DashboardSub2SubRow> FocusedUserSubscriptions { get; } = [];
    public ObservableCollection<DashboardSub2KeyRow> FocusedUserKeys { get; } = [];
    public ObservableCollection<DashboardSub2TabChoice> Sub2Choices { get; } = [];
    public ObservableCollection<DashboardAttentionRow> Attention { get; } = [];

    public IReadOnlyList<CreditMonitor> CreditMonitors => _credits.Monitors;
    public MonitorController Controller => _controller;
    public bool IsDemo => _controller.IsDemo;

    public bool HasNoMonitors => Sources.Count == 0;
    public bool HasMonitors => Sources.Count > 0;
    public bool HasSub2Sites => _controller.Sub2Sites.Count > 0;
    public bool HasMultipleSub2Sites => _controller.Sub2Sites.Count > 1;
    public bool HasCreditRows => CreditRows.Count > 0;

    public Sub2SiteMonitor? FocusedSub2Site =>
        _controller.FindSub2Site(_focusedSub2SiteId) ?? _controller.Sub2Sites.FirstOrDefault();

    public bool ShowFocusedAdminPanel => FocusedSub2Site is { IsAdmin: true };
    public bool ShowFocusedUserPanel => FocusedSub2Site is { IsUser: true };
    public bool ShowFocusedAccountPanel => FocusedSub2Site is { IsAdmin: true } or { IsScoped: true };
    public bool ShowFocusedUserSubscriptions => ShowFocusedUserPanel && FocusedUserSubscriptions.Count > 0;
    public bool ShowFocusedUserKeysFallback => ShowFocusedUserPanel && FocusedUserSubscriptions.Count == 0 && FocusedUserKeys.Count > 0;
    public bool ShowFocusedUserEmpty => ShowFocusedUserPanel && FocusedUserSubscriptions.Count == 0 && FocusedUserKeys.Count == 0;
    public string FocusedSitePageKey => FocusedSub2Site is { } s ? "sub2:" + s.SiteId : "dashboard";
    public string FocusedSiteTitle => FocusedSub2Site is { } s ? $"{s.DisplayTitle} · {(s.IsScoped ? "账号额度" : s.IsAdmin ? "站点与额度跑道" : "个人用量与订阅")}" : "sub2api 实时概览";

    public int AddedMonitorCount => _controller.Sub2Sites.Count
        + _controller.NewApiSites.Count
        + _credits.Monitors.Count(m => IsCreditEnabled(m.Provider));

    public int ConnectedCount => _controller.Sub2Sites.Count(s => s.IsLoggedIn)
        + _controller.NewApiSites.Count(s => s.IsLoggedIn)
        + _credits.Monitors.Count(m => IsCreditEnabled(m.Provider) && (m.HasSession || m.IsDemo));

    public int TotalSelectedAccounts => _controller.Sub2Sites.Where(s => s.IsAdmin).Sum(s => s.SelectedCount);
    public int TotalAdminAccounts => _controller.Sub2Sites.Where(s => s.IsAdmin).Sum(s => s.Accounts.Count);

    public string ConnectionSummary => AddedMonitorCount == 0
        ? "尚未添加监控项"
        : $"{ConnectedCount} / {AddedMonitorCount} 项监控已连接";

    public string UpdatedSummary => FocusedSub2Site is { } site && site.LastRefreshText != "尚未刷新"
        ? $"{site.DisplayTitle} 更新于 {site.LastRefreshText}"
        : _controller.NewApiSites.FirstOrDefault(s => s.LastRefreshText != "尚未刷新") is { } newApi
            ? $"{newApi.DisplayTitle} 更新于 {newApi.LastRefreshText}"
            : AddedMonitorCount == 0
                ? "点击「添加监控」自由组合需要关注的服务"
                : "等待首次数据更新";

    public string SelectedAccountsText => _controller.Sub2Sites.Any(s => s.IsAdmin)
        ? $"{TotalSelectedAccounts} / {TotalAdminAccounts}"
        : $"{AddedMonitorCount} 项";

    public string HeroFirstPillLabel => _controller.Sub2Sites.Any(s => s.IsAdmin) ? "已选账号 " : "已添加 ";
    public string RotatingAccountsText => _controller.RotatingCount.ToString();
    public string ConnectedText => ConnectedCount.ToString();
    public string AttentionText => AttentionCount.ToString();

    public string SelectedAccountsHint => !ShowFocusedAccountPanel || FocusedSub2Site is not { } site
        ? ""
        : site.SelectedCount == 0
            ? "在站点页面中勾选要关注的账号"
            : $"显示 {site.SelectedCount} 个已选账号中的前 {Math.Min(site.SelectedCount, 5)} 个";

    public string CreditHint => CreditRows.Count == 0
        ? "按需添加积分监控"
        : _credits.Monitors.Any(m => IsCreditEnabled(m.Provider) && (m.HasSession || m.IsDemo))
            ? "按北京时间核对今日领取"
            : "连接账号后显示每日领取状态";

    public int AttentionCount => _controller.AlertCount
        + _controller.Sub2Sites.Count(s => s.NeedsRelogin)
        + _controller.NewApiSites.Count(s => s.NeedsRelogin)
        + _controller.NewApiSites.Count(s => s.HasPendingCheckin)
        + _credits.Monitors.Count(m => IsCreditEnabled(m.Provider) && m.HasPendingDailyReward);

    public event Action<string>? NavigateRequested;
    public event Action? AddMonitorRequested;

    public DashboardViewModel(MonitorController controller, CreditHub credits)
    {
        _controller = controller;
        _credits = credits;
        _controller.DisplayChanged += Refresh;
        _controller.MonitorsChanged += Refresh;
        _controller.PropertyChanged += ControllerChanged;
        foreach (var monitor in _credits.Monitors) monitor.PropertyChanged += CreditChanged;
        ThemeManager.ThemeApplied += Refresh;
        Refresh();
    }

    public void SelectFocusedSub2Site(string siteId)
    {
        if (string.Equals(_focusedSub2SiteId, siteId, StringComparison.Ordinal)) return;
        _focusedSub2SiteId = siteId;
        Refresh();
    }

    public async Task RefreshAllAsync()
    {
        var tasks = new List<Task>();
        if (_controller.Sub2Sites.Count > 0 || _controller.NewApiSites.Count > 0) tasks.Add(_controller.RefreshAsync(true));
        foreach (var monitor in _credits.Monitors)
        {
            if (IsCreditEnabled(monitor.Provider)) tasks.Add(monitor.RefreshAsync());
        }
        if (tasks.Count > 0) await Task.WhenAll(tasks);
    }

    public void Navigate(string pageKey) => NavigateRequested?.Invoke(pageKey);
    public void RequestAddMonitor() => AddMonitorRequested?.Invoke();

    private bool IsCreditEnabled(CreditProvider provider) =>
        MonitorSettings.CreditToMonitorKind(provider) is { } kind && _controller.IsMonitorEnabled(kind);

    private void ControllerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or nameof(MonitorController.LastRefreshText) or nameof(MonitorController.IsLoggedIn) or
            nameof(MonitorController.SelectedCount) or nameof(MonitorController.RotatingCount) or nameof(MonitorController.AlertCount) or
            nameof(MonitorController.HasAnyMonitor))
            Refresh();
    }

    private void CreditChanged(object? sender, PropertyChangedEventArgs e) => Refresh();

    private void Refresh()
    {
        if (_disposed) return;

        // 校验焦点站点是否仍存在
        if (_focusedSub2SiteId is not null && _controller.FindSub2Site(_focusedSub2SiteId) is null)
            _focusedSub2SiteId = null;
        var focused = FocusedSub2Site;
        if (_focusedSub2SiteId is null && focused is not null)
            _focusedSub2SiteId = focused.SiteId;

        // 1. 监控总览磁贴（严格仅展示用户已添加的监控项）
        var sources = new List<DashboardSourceRow>();
        foreach (var site in _controller.Sub2Sites)
        {
            var badge = site.IsScoped ? (site.NeedsRelogin ? "需核对密钥" : site.IsLoggedIn ? site.RoleBadgeText : "未连接")
                : site.NeedsRelogin ? "需重登" : site.IsLoggedIn ? site.RoleBadgeText : "未登录";
            var healthy = site.IsLoggedIn && !site.HasIssue;
            var statusBg = site.NeedsRelogin ? ThemeManager.Brush("DangerBadgeBackground") : StatusBadgeBg(healthy);
            var statusFg = site.NeedsRelogin ? ThemeManager.Brush("DangerBadgeForeground") : StatusBrush(healthy);
            sources.Add(new(site.DisplayTitle, site.DashboardTileValue, badge, site.DashboardTileDetail,
                site.StatusDotBrush, statusFg, statusBg, "sub2:" + site.SiteId));
        }

        foreach (var site in _controller.NewApiSites)
        {
            var badge = site.NeedsRelogin ? "需重登" : site.IsLoggedIn ? site.RoleBadgeText : "未登录";
            var healthy = site.IsLoggedIn && !site.HasIssue;
            var statusBg = site.NeedsRelogin ? ThemeManager.Brush("DangerBadgeBackground") : StatusBadgeBg(healthy);
            var statusFg = site.NeedsRelogin ? ThemeManager.Brush("DangerBadgeForeground") : StatusBrush(healthy);
            sources.Add(new(site.DisplayTitle, site.DashboardTileValue, badge, site.DashboardTileDetail,
                site.StatusDotBrush, statusFg, statusBg, "newapi:" + site.SiteId));
        }

        var creditRows = new List<DashboardCreditRow>();
        foreach (var monitor in _credits.Monitors)
        {
            if (!IsCreditEnabled(monitor.Provider)) continue;
            var key = MonitorSettings.MonitorKey(MonitorSettings.CreditToMonitorKind(monitor.Provider)!.Value);
            var dot = monitor.StatusDotBrush;
            var connected = (monitor.HasSession || monitor.IsDemo) && !monitor.Stale && !monitor.NeedsLogin;
            sources.Add(new(monitor.ProviderName, monitor.BalanceText, monitor.StatusText,
                $"{monitor.RewardText} · {monitor.UpdatedText}", dot, StatusBrush(connected), StatusBadgeBg(connected), key));
            var (rewardBg, rewardFg) = RewardBadge(monitor);
            var radarRewardText = monitor.HasPendingDailyReward ? PendingRewardLabel : monitor.RewardText;
            creditRows.Add(new(monitor.ProviderName, monitor.BalanceText, radarRewardText, monitor.UpdatedText,
                dot, rewardBg, rewardFg, key));
        }

        // 2. 多站点切换器与当前焦点 sub2 站点数据
        var choices = _controller.Sub2Sites
            .Select(s => new DashboardSub2TabChoice(s.SiteId, s.DisplayTitle, s.RoleBadgeText, ReferenceEquals(s, focused)))
            .ToList();

        var accounts = new List<DashboardAccountRow>();
        var userSubs = new List<DashboardSub2SubRow>();
        var userKeys = new List<DashboardSub2KeyRow>();
        if (focused is { IsAdmin: true } or { IsScoped: true })
        {
            foreach (var account in focused.SelectedAccounts.Take(5))
            {
                accounts.Add(new(account.DisplayName, account.FiveHourText, account.SevenDayText,
                    account.FiveHourValue, account.SevenDayValue, account.FiveHourBrush, account.SevenDayBrush,
                    account.StatusText, account.IsLowQuota, account.StatusForeground));
            }
        }
        else if (focused is { IsUser: true })
        {
            foreach (var sub in focused.MySubscriptions.Where(s => s.Status == "active").Take(4))
            {
                var usedPct = sub.TightestRemainingPercent is { } rem ? Math.Clamp(100 - rem, 0, 100) : 0;
                var barBrush = ThemeManager.Brush(usedPct >= 85 ? "DangerBrush" : usedPct >= 65 ? "WarningBrush" : "AccentBrush");
                userSubs.Add(new(sub.GroupName, sub.PlatformText, sub.DaysRemainingText, sub.PrimaryRemainSummary,
                    sub.UsageSummaryText, usedPct, barBrush, sub.IsAttentionNeeded));
            }
            foreach (var key in focused.ApiKeys.Take(4))
            {
                userKeys.Add(new(key.Name, key.GroupLabel, key.MaskedKey, key.QuotaText, key.QuotaUsedPercent, key.HasQuotaLimit, key.StatusText));
            }
        }

        // 3. 角色感知优先关注列表
        var attention = new List<DashboardAttentionRow>();
        foreach (var site in _controller.Sub2Sites)
        {
            var siteKey = "sub2:" + site.SiteId;
            if (site.NeedsRelogin)
            {
                attention.Add(new(site.DisplayTitle, "登录状态已失效，需重新登录", "需重登",
                    ThemeManager.Brush("DangerBadgeBackground"), ThemeManager.Brush("DangerBrush"), siteKey));
            }
            if (site.IsAdmin)
            {
                if (site.AdminStats is { ProblemAccounts: > 0 } st)
                {
                    attention.Add(new($"{site.DisplayTitle} · 异常账号",
                        $"异常 {st.ErrorAccounts} · 限流 {st.RateLimitAccounts} · 过载 {st.OverloadAccounts}",
                        $"{st.ProblemAccounts} 异常",
                        ThemeManager.Brush("DangerBadgeBackground"), ThemeManager.Brush("DangerBrush"), siteKey));
                }
                foreach (var account in site.SelectedAccounts.Where(a => a.IsLowQuota).Take(3))
                {
                    attention.Add(new(account.DisplayName, $"{site.DisplayTitle} · 5h {account.FiveHourText} · 7d {account.SevenDayText}",
                        "额度偏低", ThemeManager.Brush("DangerBadgeBackground"), ThemeManager.Brush("DangerBrush"), siteKey));
                }
            }
            else if (site.IsUser)
            {
                foreach (var sub in site.MySubscriptions.Where(s => s.IsAttentionNeeded).Take(2))
                {
                    attention.Add(new($"{sub.GroupName} 订阅", $"{site.DisplayTitle} · {sub.DaysRemainingText} · {sub.PrimaryRemainSummary}",
                        "需关注", ThemeManager.Brush("WarningBadgeBackground"), ThemeManager.Brush("WarningBadgeForeground"), siteKey));
                }
                foreach (var key in site.ApiKeys.Where(k => k.IsAttentionNeeded).Take(2))
                {
                    attention.Add(new($"密钥 {key.Name}", $"{site.DisplayTitle} · {key.StatusText} · {key.ExpiresText}",
                        key.StatusText, ThemeManager.Brush("DangerBadgeBackground"), ThemeManager.Brush("DangerBrush"), siteKey));
                }
            }
        }

        foreach (var site in _controller.NewApiSites)
        {
            var siteKey = "newapi:" + site.SiteId;
            if (site.NeedsRelogin)
            {
                attention.Add(new(site.DisplayTitle, "New-API 登录状态已失效，需重新登录", "需重登",
                    ThemeManager.Brush("DangerBadgeBackground"), ThemeManager.Brush("DangerBrush"), siteKey));
            }
            if (site.IsAdmin && site.AutoDisabledChannels > 0)
            {
                attention.Add(new($"{site.DisplayTitle} · 异常渠道",
                    $"共有 {site.AutoDisabledChannels} 个渠道被自动禁用，正常渠道 {site.ChannelHealthText}",
                    $"{site.AutoDisabledChannels} 异常",
                    ThemeManager.Brush("DangerBadgeBackground"), ThemeManager.Brush("DangerBrush"), siteKey));
            }
            if (site.HasPendingCheckin)
            {
                attention.Add(new($"{site.DisplayTitle} · 每日签到",
                    site.TurnstileCheck ? "今日尚未签到（站点含人机验证，请前往网页端签到）" : "今日免费额度签到待领取",
                    "待签到", ThemeManager.Brush("WarningBadgeBackground"), ThemeManager.Brush("WarningBadgeForeground"), siteKey));
            }
            foreach (var sub in site.MySubscriptions.Where(s => s.IsAttentionNeeded).Take(2))
            {
                attention.Add(new($"{sub.DisplayTitle}", $"{site.DisplayTitle} · {sub.DaysRemainingText} · {sub.RemainingText}",
                    "需关注", ThemeManager.Brush("WarningBadgeBackground"), ThemeManager.Brush("WarningBadgeForeground"), siteKey));
            }
            foreach (var tok in site.ApiTokens.Where(t => t.IsAttentionNeeded).Take(2))
            {
                attention.Add(new($"令牌 {tok.Name}", $"{site.DisplayTitle} · {tok.StatusText} · {tok.ExpiresText}",
                    tok.StatusText, ThemeManager.Brush("DangerBadgeBackground"), ThemeManager.Brush("DangerBrush"), siteKey));
            }
        }

        foreach (var monitor in _credits.Monitors.Where(m => IsCreditEnabled(m.Provider) && m.HasPendingDailyReward))
        {
            var key = MonitorSettings.MonitorKey(MonitorSettings.CreditToMonitorKind(monitor.Provider)!.Value);
            attention.Add(new(monitor.ProviderName, monitor.UsesDoubaoDesktop ? "豆包今天尚未签到" : "今日免费积分可以领取",
                PendingRewardLabel, ThemeManager.Brush("WarningBadgeBackground"), ThemeManager.Brush("WarningBadgeForeground"), key));
        }

        if (attention.Count == 0)
        {
            attention.Add(new(AddedMonitorCount == 0 ? "尚未添加监控项" : "当前没有待处理事项",
                AddedMonitorCount == 0 ? "点击左侧「添加监控」开始监控你的服务" : "已读取的数据中没有异常、低额度或待领取提醒",
                "无提醒", ThemeManager.Brush("NeutralBadgeBackground"), ThemeManager.Brush("NeutralBadgeForeground"), ""));
        }

        UpdateRows(Sources, sources);
        UpdateRows(CreditRows, creditRows);
        UpdateRows(Sub2Choices, choices);
        UpdateRows(Accounts, accounts);
        UpdateRows(FocusedUserSubscriptions, userSubs);
        UpdateRows(FocusedUserKeys, userKeys);
        UpdateRows(Attention, attention);
        Changed(null);
    }

    private static void UpdateRows<T>(ObservableCollection<T> rows, List<T> next)
    {
        for (var i = 0; i < next.Count; i++)
        {
            if (i == rows.Count) rows.Add(next[i]);
            else if (!EqualityComparer<T>.Default.Equals(rows[i], next[i])) rows[i] = next[i];
        }
        while (rows.Count > next.Count) rows.RemoveAt(rows.Count - 1);
    }

    private static Brush StatusBrush(bool healthy) => ThemeManager.Brush(healthy ? "GreenBadgeForeground" : "NeutralBadgeForeground");
    private static Brush StatusBadgeBg(bool healthy) => ThemeManager.Brush(healthy ? "GreenBadgeBackground" : "NeutralBadgeBackground");

    private static (Brush Background, Brush Foreground) RewardBadge(CreditMonitor monitor) => monitor switch
    {
        { HasPendingDailyReward: true } => (ThemeManager.Brush("WarningBadgeBackground"), ThemeManager.Brush("WarningBadgeForeground")),
        { ConfirmedToday: true } => (ThemeManager.Brush("GreenBadgeBackground"), ThemeManager.Brush("GreenBadgeForeground")),
        _ => (ThemeManager.Brush("NeutralBadgeBackground"), ThemeManager.Brush("NeutralBadgeForeground"))
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        ThemeManager.ThemeApplied -= Refresh;
        _controller.DisplayChanged -= Refresh;
        _controller.MonitorsChanged -= Refresh;
        _controller.PropertyChanged -= ControllerChanged;
        foreach (var monitor in _credits.Monitors) monitor.PropertyChanged -= CreditChanged;
    }
}

public sealed record DashboardSourceRow(string Name, string ValueText, string StatusText, string DetailText, Brush BrandBrush, Brush StatusBrush, Brush BadgeBackground, string PageKey);
public sealed record DashboardCreditRow(string Name, string BalanceText, string RewardText, string UpdatedText, Brush BrandBrush, Brush RewardBadgeBackground, Brush RewardBadgeForeground, string PageKey);
public sealed record DashboardAccountRow(string Name, string FiveHourText, string SevenDayText, double FiveHourValue, double SevenDayValue, Brush FiveHourBrush, Brush SevenDayBrush, string StatusText, bool IsLowQuota, Brush StatusBrush);
public sealed record DashboardSub2SubRow(string GroupName, string PlatformText, string DaysText, string RemainSummary, string UsageSummary, double UsedPercent, Brush BarBrush, bool IsAttention);
public sealed record DashboardSub2KeyRow(string Name, string GroupLabel, string MaskedKey, string QuotaText, double QuotaUsedPercent, bool HasQuotaLimit, string StatusText);
public sealed record DashboardSub2TabChoice(string SiteId, string Title, string RoleText, bool IsActive);
public sealed record DashboardAttentionRow(string Name, string DetailText, string StatusText, Brush BadgeBackground, Brush StatusBrush, string PageKey);
