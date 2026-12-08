using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Media;
using TokenGauge.Core;

namespace TokenGauge;

/// <summary>
/// 单个 New-API 站点的只读监控与每日签到控制器（支持管理员/普通用户双角色、多认证方式、端点复制与防重签到）。
/// </summary>
public sealed class NewApiSiteMonitor : ObservableObject, IDisposable
{
    private readonly NewApiClient _client;
    private readonly Func<int> _refreshInterval;
    private readonly Func<NewApiCheckinJournal> _getJournal;
    private readonly Func<bool> _isJournalReadable;
    private readonly Func<bool> _saveJournal;
    private readonly Action<NewApiSiteMonitor> _onStateChanged;
    private readonly Action<NewApiSiteMonitor> _onSessionUpdated;
    private Task<bool>? _checkinTask;
    private DateTimeOffset _nextCheckinAttemptAt;

    private readonly HttpClient? _testHttp;
    private bool _changingSession;
    private CancellationTokenSource _sessionCts = new();
    private CancellationTokenSource _subTabCts = new();
    private Task _coreRefresh = Task.CompletedTask;
    private Task _pendingSubTabs = Task.CompletedTask;
    private DateTimeOffset _nextRefresh = DateTimeOffset.MinValue;
    private int _failures;
    private bool _disposed, _authBlocked, _isBusy, _isSubTabBusy, _isCheckinBusy, _publicInfoLoaded;
    private bool _checkinEnabled, _turnstileCheck;
    private string _siteName;
    private string _siteVersion;
    private string _username;
    private string _displayName;
    private string _email;
    private int _userId;
    private NewApiRole _role;
    private NewApiAuthMode _authMode;
    private NewApiCurrencyConfig _currency = NewApiCurrencyConfig.Default;
    private string _status = "等待刷新…";
    private string _subTabError = "";
    private string _checkinMessage = "";
    private NewApiSubTab _activeTab = NewApiSubTab.ApiTokens;

    private string _channelsSearch = "";
    private string _channelsStatusFilter = "全部状态";
    private string _usersSearch = "";
    private string _tokensSearch = "";
    private string _logsModelFilter = "";
    private string _adminLogsModelFilter = "";
    private string _adminLogsUserFilter = "";

    private int _channelsPage = 1, _channelsTotalPages = 1, _channelsTotal;
    private int _usersPage = 1, _usersTotalPages = 1, _usersTotal;
    private int _tokensPage = 1, _tokensTotalPages = 1, _tokensTotal;
    private int _logsPage = 1, _logsTotalPages = 1, _logsTotal;
    private int _adminLogsPage = 1, _adminLogsTotalPages = 1, _adminLogsTotal;
    private bool _channelsLoaded, _usersLoaded, _dataGroupsLoaded, _adminLogsLoaded, _tokensLoaded, _mySubsLoaded, _myLogsLoaded;
    private int _verifiedChannels;
    private int _healthyChannels, _disabledChannels, _autoDisabledChannels, _totalChannelsSnapshot;
    private string _lastAutoCheckinDate = "";

    public string SiteId { get; }
    public Uri Origin => _client.SiteOrigin;
    public string OriginHost => Origin.Host;
    public string WebPortalUrl => new Uri(Origin, IsAdmin ? "console/channel" : "console/token").ToString();
    public bool IsDemo { get; }
    public NewApiSiteConfig Config { get; }

    public string SiteName
    {
        get => _siteName;
        private set
        {
            if (Set(ref _siteName, value))
            {
                Changed(nameof(DisplayTitle));
                Changed(nameof(NavTitle));
                Changed(nameof(TaskbarTitle));
                Changed(nameof(ConnectionText));
            }
        }
    }
    public string SiteVersion { get => _siteVersion; private set { if (Set(ref _siteVersion, value)) Changed(nameof(VersionBadgeText)); } }
    public string DisplayTitle => string.IsNullOrWhiteSpace(_siteName) ? OriginHost : _siteName;
    public string NavTitle => DisplayTitle;
    public string VersionBadgeText => string.IsNullOrWhiteSpace(_siteVersion) ? OriginHost : $"{OriginHost} · {_siteVersion}";
    public NewApiRole Role { get => _role; private set { if (Set(ref _role, value)) NotifyRoleChanged(); } }
    public bool IsAdmin => NewApiFormatting.IsAdminRole(Role);
    public bool IsUser => Role == NewApiRole.User;
    public string RoleBadgeText => NewApiFormatting.RoleLabel(Role);
    public string AuthModeLabel => _client.Session?.AuthModeLabel ?? _authMode switch
    {
        NewApiAuthMode.DashboardToken => "会话令牌",
        NewApiAuthMode.SessionCookie => "会话 Cookie",
        NewApiAuthMode.AccessToken => "访问令牌",
        _ => ""
    };
    public int UserId => _userId;
    public string AccountIdentityText =>
        !string.IsNullOrWhiteSpace(_displayName) ? _displayName :
        !string.IsNullOrWhiteSpace(_username) ? _username :
        !string.IsNullOrWhiteSpace(_email) ? _email : OriginHost;

    public bool HasSession => IsDemo || (_client.Session?.HasCredentials == true);
    public bool IsLoggedIn => IsDemo || (_client.Session?.HasCredentials == true && !_authBlocked);
    public bool NeedsRelogin => !IsDemo && _client.Session?.HasCredentials == true && _authBlocked;
    public bool ShowLoginAction => !HasSession;
    public bool ShowReloginAction => NeedsRelogin;
    public bool ShowLogoutAction => HasSession;
    public bool CanLogout => !IsDemo && _client.Session?.HasCredentials == true;
    public string AuthStateKey => IsDemo ? "ready" : NeedsRelogin ? "issue" : IsLoggedIn ? "ready" : "idle";
    public string ConnectionText => IsDemo ? $"示例 · {RoleBadgeText}" : NeedsRelogin ? "登录已失效" : IsLoggedIn ? $"已连接 · {OriginHost}" : "未登录";
    public bool IsBusy { get => _isBusy; private set => Set(ref _isBusy, value); }
    public bool IsSubTabBusy { get => _isSubTabBusy; private set => Set(ref _isSubTabBusy, value); }
    public bool IsCheckinBusy { get => _isCheckinBusy; private set { if (Set(ref _isCheckinBusy, value)) NotifyCheckinChanged(); } }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string SubTabError { get => _subTabError; private set { if (Set(ref _subTabError, value)) Changed(nameof(HasSubTabError)); } }
    public bool HasSubTabError => !string.IsNullOrWhiteSpace(_subTabError);
    public string CheckinMessage { get => _checkinMessage; private set { if (Set(ref _checkinMessage, value)) Changed(nameof(HasCheckinMessage)); } }
    public bool HasCheckinMessage => !string.IsNullOrWhiteSpace(_checkinMessage);
    public bool CheckinEnabled => _checkinEnabled;
    public bool TurnstileCheck => _turnstileCheck;
    public NewApiCurrencyConfig Currency => _currency;

    public NewApiUserProfile? Profile { get; private set; }
    public NewApiQuotaSummary? MyTodayStats { get; private set; }
    public NewApiQuotaSummary? SiteTodayStats { get; private set; }
    public NewApiCheckinStatus? CheckinStatus { get; private set; }

    public ObservableCollection<NewApiApiEndpoint> ApiEndpoints { get; } = [];
    public ObservableCollection<NewApiChannelItem> Channels { get; } = [];
    public ObservableCollection<NewApiUserItem> AdminUsers { get; } = [];
    public ObservableCollection<NewApiGroupItem> Groups { get; } = [];
    public ObservableCollection<NewApiModelAggregate> TopModels { get; } = [];
    public ObservableCollection<NewApiTokenItem> ApiTokens { get; } = [];
    public ObservableCollection<NewApiSubscriptionItem> MySubscriptions { get; } = [];
    public ObservableCollection<NewApiLogItem> MyLogs { get; } = [];
    public ObservableCollection<NewApiLogItem> AdminLogs { get; } = [];

    public string[] ChannelStatusFilters { get; } = ["全部状态", "正常启用", "已禁用"];

    public NewApiSubTab ActiveTab
    {
        get => _activeTab;
        set
        {
            if (!IsAdmin && value is NewApiSubTab.Channels or NewApiSubTab.Users or NewApiSubTab.DataAndGroups or NewApiSubTab.AdminLogs)
                value = NewApiSubTab.ApiTokens;
            if (!Set(ref _activeTab, value)) return;
            _subTabCts.Cancel();
            Changed(nameof(IsChannelsTab)); Changed(nameof(IsUsersTab)); Changed(nameof(IsDataGroupsTab));
            Changed(nameof(IsAdminLogsTab)); Changed(nameof(IsApiTokensTab)); Changed(nameof(IsMySubscriptionsTab));
            Changed(nameof(IsUsageLogsTab));
            _ = EnsureActiveTabLoadedAsync();
        }
    }

    public bool IsChannelsTab => ActiveTab == NewApiSubTab.Channels;
    public bool IsUsersTab => ActiveTab == NewApiSubTab.Users;
    public bool IsDataGroupsTab => ActiveTab == NewApiSubTab.DataAndGroups;
    public bool IsAdminLogsTab => ActiveTab == NewApiSubTab.AdminLogs;
    public bool IsApiTokensTab => ActiveTab == NewApiSubTab.ApiTokens;
    public bool IsMySubscriptionsTab => ActiveTab == NewApiSubTab.MySubscriptions;
    public bool IsUsageLogsTab => ActiveTab == NewApiSubTab.UsageLogs;

    public string ChannelsSearch { get => _channelsSearch; set => Set(ref _channelsSearch, value); }
    public string ChannelsStatusFilter { get => _channelsStatusFilter; set { if (Set(ref _channelsStatusFilter, value)) _ = RefreshActiveSubTabAsync(resetPage: true); } }
    public string UsersSearch { get => _usersSearch; set => Set(ref _usersSearch, value); }
    public string TokensSearch { get => _tokensSearch; set => Set(ref _tokensSearch, value); }
    public string LogsModelFilter { get => _logsModelFilter; set => Set(ref _logsModelFilter, value); }
    public string AdminLogsModelFilter { get => _adminLogsModelFilter; set => Set(ref _adminLogsModelFilter, value); }
    public string AdminLogsUserFilter { get => _adminLogsUserFilter; set => Set(ref _adminLogsUserFilter, value); }

    public string ChannelsPageText => $"第 {_channelsPage} / {_channelsTotalPages} 页 · 共 {_channelsTotal} 个渠道";
    public bool CanChannelsPrev => _channelsPage > 1 && !IsSubTabBusy;
    public bool CanChannelsNext => _channelsPage < _channelsTotalPages && !IsSubTabBusy;

    public string UsersPageText => $"第 {_usersPage} / {_usersTotalPages} 页 · 共 {_usersTotal} 位用户";
    public bool CanUsersPrev => _usersPage > 1 && !IsSubTabBusy;
    public bool CanUsersNext => _usersPage < _usersTotalPages && !IsSubTabBusy;

    public string TokensPageText => $"第 {_tokensPage} / {_tokensTotalPages} 页 · 共 {_tokensTotal} 个令牌";
    public bool CanTokensPrev => _tokensPage > 1 && !IsSubTabBusy;
    public bool CanTokensNext => _tokensPage < _tokensTotalPages && !IsSubTabBusy;

    public string LogsPageText => $"第 {_logsPage} / {_logsTotalPages} 页 · 共 {_logsTotal} 条日志";
    public bool CanLogsPrev => _logsPage > 1 && !IsSubTabBusy;
    public bool CanLogsNext => _logsPage < _logsTotalPages && !IsSubTabBusy;

    public string AdminLogsPageText => $"第 {_adminLogsPage} / {_adminLogsTotalPages} 页 · 共 {_adminLogsTotal} 条全站日志";
    public bool CanAdminLogsPrev => _adminLogsPage > 1 && !IsSubTabBusy;
    public bool CanAdminLogsNext => _adminLogsPage < _adminLogsTotalPages && !IsSubTabBusy;

    // 渠道健康统计
    public int HealthyChannels => _healthyChannels;
    public int DisabledChannels => _disabledChannels;
    public int AutoDisabledChannels => _autoDisabledChannels;
    public int TotalChannels => _totalChannelsSnapshot;
    private bool HasPartialChannelHealth => _verifiedChannels < _totalChannelsSnapshot;
    public string ChannelHealthText => _totalChannelsSnapshot <= 0 ? "—"
        : HasPartialChannelHealth ? $"{_healthyChannels} / {_verifiedChannels}（已核对）" : $"{_healthyChannels} / {_totalChannelsSnapshot}";
    public string ChannelHealthSubText => HasPartialChannelHealth
        ? $"已核对 {_verifiedChannels} / {_totalChannelsSnapshot} 个渠道 · 自动禁用 {_autoDisabledChannels} · 手动禁用 {_disabledChannels}"
        : _autoDisabledChannels > 0
        ? $"自动禁用 {_autoDisabledChannels} · 手动禁用 {_disabledChannels}"
        : _disabledChannels > 0
            ? $"手动禁用 {_disabledChannels}"
            : _totalChannelsSnapshot > 0 ? "全部运行正常" : "暂无渠道数据";

    // 余额与用量指标
    public string BalanceText => Profile is { } p ? _currency.FormatQuota(p.Quota) : "—";
    public string TotalUsedText => Profile is { } p ? _currency.FormatQuotaCompact(p.UsedQuota) : "—";
    public string TotalRequestsText => Profile is { } p ? p.RequestCount.ToString("N0", CultureInfo.InvariantCulture) : "—";
    public string MyTodayCostText => MyTodayStats is { } s ? s.TotalQuotaText : "—";
    public string MyTodayRequestsText => MyTodayStats is { } s ? s.TotalRequestsText : "—";
    public string MyTodayTokensText => MyTodayStats is { } s ? s.TotalTokensText : "—";
    public string SiteTodayCostText => SiteTodayStats is { } s ? s.TotalQuotaText : "—";
    public string SiteTodayRequestsText => SiteTodayStats is { } s ? s.TotalRequestsText : "—";
    public string SiteTodayTokensText => SiteTodayStats is { } s ? s.TotalTokensText : "—";
    public int ActiveSubscriptionsCount => MySubscriptions.Count(s => s.IsActive);
    public string UnitBadgeText => _currency.UnitBadgeText;

    // 每日签到展示属性
    public bool ShowCheckinBar => IsLoggedIn && _checkinEnabled;
    public bool IsCheckedInToday =>
        CheckinStatus is { CheckedInToday: true } status && status.IsForBusinessDay(DateTimeOffset.UtcNow) ||
        (_userId > 0 && GetAttempt(_getJournal(), _userId, NewApiFormatting.BeijingTodayDate())?.State == NewApiCheckinAttemptState.Confirmed);
    public bool CanManualCheckin => IsLoggedIn && _checkinEnabled && !IsCheckinBusy && !IsCheckedInToday;
    public bool HasPendingCheckin => IsLoggedIn && _checkinEnabled && !IsCheckedInToday && CheckinStatus is { CheckedInToday: false } status && status.IsForBusinessDay(DateTimeOffset.UtcNow);
    public string CheckinBadgeText =>
        !_checkinEnabled ? "未开启签到" :
        IsCheckedInToday ? (CheckinStatus?.TodayAwardedQuota is > 0 and var q ? $"今日已签 +{Currency.FormatQuotaCompact(q)}" : "今日已签到") :
        _turnstileCheck ? "今日待签（需网页验证）" :
        HasPendingCheckin ? $"今日待签 · {CheckinStatus!.RangeText}" : "签到待查询";
    public string CheckinSummaryText => CheckinStatus is { } st
        ? $"本月 {st.MonthCheckinCount} 次 · 累计 {st.TotalCheckins} 次 · 共获 {st.TotalQuotaText}"
        : "站点已开启每日签到";
    public string CheckinButtonText => IsCheckinBusy ? "签到中…" : IsCheckedInToday ? "今日已签" : _turnstileCheck ? "网页签到 ↗" : "立即签到";
    public string AutoCheckinScheduleText => Config.AutoCheckin
        ? (_turnstileCheck ? $"自动签到已暂停（站点含 Turnstile）" : $"每日 {Config.CheckinRunAt} 自动签到")
        : "自动签到已关闭";

    // 状态告警
    public int AlertCount =>
        (IsAdmin ? _autoDisabledChannels : 0) +
        ApiTokens.Count(t => t.IsAttentionNeeded) +
        MySubscriptions.Count(s => s.IsAttentionNeeded);

    public bool HasIssue =>
        _authBlocked || _failures > 0 ||
        (IsAdmin && _autoDisabledChannels > 0) ||
        ApiTokens.Any(t => t.IsAttentionNeeded) ||
        MySubscriptions.Any(s => s.IsAttentionNeeded);

    public Brush StatusDotBrush => ThemeManager.Brush(!HasSession ? "MutedBrush" : HasIssue ? "DangerBrush" : "AccentBrush");

    public string HeroSummary => IsAdmin
        ? $"{AccountIdentityText} · 余额 {BalanceText} · 渠道正常 {ChannelHealthText} · 今日全站 {SiteTodayCostText}"
        : $"{AccountIdentityText} · 余额 {BalanceText} · 今日消耗 {MyTodayCostText} · 活跃订阅 {ActiveSubscriptionsCount}";

    public string LastRefreshText
    {
        get
        {
            var latest = new[] { Profile?.FetchedAt, MyTodayStats?.FetchedAt, SiteTodayStats?.FetchedAt, CheckinStatus?.FetchedAt }
                .Where(t => t.HasValue).DefaultIfEmpty().Max();
            return latest is { } time ? time.ToLocalTime().ToString("HH:mm:ss") : "尚未刷新";
        }
    }

    // 任务栏与悬停浮层摘要属性（管理员：余额 + 渠道健康；普通用户：余额 + 今日消耗/活跃订阅）
    public NewApiSubscriptionItem? PrimaryActiveSubscription =>
        MySubscriptions.Where(s => s.IsActive)
            .OrderBy(s => s.IsUnlimited ? 101d : s.RemainingPercent)
            .ThenBy(s => s.DaysRemaining ?? int.MaxValue)
            .FirstOrDefault();

    public bool HasTaskbarValue => (IsLoggedIn || IsDemo) && Profile is not null;
    public string TaskbarTitle => IsDemo && !DisplayTitle.StartsWith("示例", StringComparison.Ordinal)
        ? "示例 · " + DisplayTitle
        : DisplayTitle;
    public string TaskbarPrimaryText => BalanceText;
    public string TaskbarQuotaLabel => IsAdmin ? "余额 · 渠道" : "账户余额";
    public string TaskbarMetaText
    {
        get
        {
            if (IsAdmin)
            {
                if (HasPartialChannelHealth)
                    return $"正常 {_healthyChannels}/{_verifiedChannels} · 共 {_totalChannelsSnapshot} 渠道";
                if (_totalChannelsSnapshot > 0)
                {
                    return _autoDisabledChannels > 0
                        ? $"{_healthyChannels}/{_totalChannelsSnapshot} 正常 · {_autoDisabledChannels}异常"
                        : $"{_healthyChannels}/{_totalChannelsSnapshot} 渠道正常";
                }
                return $"今日 {SiteTodayCostText}";
            }
            if (PrimaryActiveSubscription is { } sub && !sub.IsUnlimited)
                return $"{sub.DisplayTitle} · 剩 {sub.RemainingPercent:0}%";
            return MyTodayStats is { } s ? $"今日 {s.TotalQuotaText} · {s.TotalRequests}次" : AccountIdentityText;
        }
    }

    public string HoverPrimaryValue => BalanceText;
    public string HoverDetailText => HasPendingCheckin ? $"{TaskbarMetaText} · 待签到" : TaskbarMetaText;
    public string HoverStateText => NeedsRelogin ? "需登录"
        : (IsAdmin && _autoDisabledChannels > 0) ? $"{_autoDisabledChannels} 渠道异常"
        : HasIssue ? "需关注"
        : IsLoggedIn ? "正常" : "未登录";
    public Brush HoverBadgeBackground => ThemeManager.Brush(HasIssue || NeedsRelogin ? "DangerBadgeBackground" : IsLoggedIn ? "GreenBadgeBackground" : "NeutralBadgeBackground");
    public Brush HoverBadgeForeground => ThemeManager.Brush(HasIssue || NeedsRelogin ? "DangerBrush" : IsLoggedIn ? "SuccessBrush" : "MutedBrush");

    public string DashboardTileValue => BalanceText;
    public string DashboardTileDetail => IsAdmin
        ? $"渠道 {ChannelHealthText} · 今日全站 {SiteTodayCostText} · {LastRefreshText}"
        : $"今日 {MyTodayCostText} ({MyTodayRequestsText}次) · 订阅 {ActiveSubscriptionsCount} · {LastRefreshText}";

    public NewApiSiteMonitor(
        NewApiSiteConfig config,
        NewApiSiteSession? session,
        bool isDemo,
        Func<int> refreshInterval,
        Func<NewApiCheckinJournal> getJournal,
        Func<bool> isJournalReadable,
        Func<bool> saveJournal,
        Action<NewApiSiteMonitor> onStateChanged,
        Action<NewApiSiteMonitor> onSessionUpdated,
        HttpClient? http = null)
    {
        _testHttp = http;
        if (session is not null && (!string.Equals(session.SiteId, config.Id, StringComparison.Ordinal) ||
            !NewApiDiscovery.TryNormalizeOrigin(session.Origin, out var savedOrigin, out _) ||
            !NewApiDiscovery.IsSameOrigin(new Uri(config.Origin), savedOrigin)))
            session = null;

        Config = config;
        SiteId = config.Id;
        IsDemo = isDemo;
        _refreshInterval = refreshInterval;
        _getJournal = getJournal;
        _isJournalReadable = isJournalReadable;
        _saveJournal = saveJournal;
        _onStateChanged = onStateChanged;
        _onSessionUpdated = onSessionUpdated;

        _siteName = string.IsNullOrWhiteSpace(config.DisplayName) ? new Uri(config.Origin).Host : config.DisplayName;
        _siteVersion = session?.SiteVersion ?? "";
        _username = session?.Username ?? "";
        _displayName = session?.DisplayName ?? "";
        _email = session?.Email ?? "";
        _userId = session?.UserId ?? 0;
        _role = session?.Role ?? NewApiRole.Unknown;
        _authMode = session?.AuthMode ?? NewApiAuthMode.DashboardToken;

        _client = new NewApiClient(new Uri(config.Origin), http);
        if (session is not null) _client.SetSession(session);
        _client.SessionChanged += OnClientSessionChanged;

        ApiEndpoints.Add(new NewApiApiEndpoint("默认", Origin.ToString().TrimEnd('/'), true, "主接口地址"));
        _activeTab = IsAdmin ? NewApiSubTab.Channels : NewApiSubTab.ApiTokens;
    }

    public NewApiSiteSession? ExportSession() => _client.Session;

    public void ApplyPublicInfo(NewApiPublicSiteInfo info)
    {
        if (!NewApiDiscovery.IsSameOrigin(Origin, info.Origin))
            throw new ArgumentException("站点公开信息与当前来源不一致。", nameof(info));

        if (!string.IsNullOrWhiteSpace(info.SystemName))
        {
            SiteName = info.SystemName.Trim();
            Config.DisplayName = SiteName;
        }
        if (!string.IsNullOrWhiteSpace(info.Version)) SiteVersion = info.Version.Trim();
        _currency = info.Currency;
        _client.SetCurrency(_currency);
        _checkinEnabled = info.CheckinEnabled;
        _turnstileCheck = info.TurnstileCheck;
        _publicInfoLoaded = true;

        var endpoints = info.ApiEndpoints.Count > 0
            ? info.ApiEndpoints.ToList()
            : [new NewApiApiEndpoint("默认", info.EffectiveApiBaseUrl.TrimEnd('/'), true, "主接口地址")];
        ReplaceCollection(ApiEndpoints, endpoints);
        NotifyMetricsChanged();
        NotifyCheckinChanged();
    }

    public async Task AcceptSessionAsync(NewApiSiteSession session, NewApiUserProfile? knownProfile = null, NewApiPublicSiteInfo? publicInfo = null)
    {
        if (_disposed || _changingSession) return;
        if (!string.Equals(SiteId, session.SiteId, StringComparison.Ordinal) ||
            !NewApiDiscovery.TryNormalizeOrigin(session.Origin, out var candidate, out _) ||
            !NewApiDiscovery.IsSameOrigin(Origin, candidate) ||
            (publicInfo is not null && !NewApiDiscovery.IsSameOrigin(Origin, publicInfo.Origin)))
            throw new ArgumentException("登录会话与当前站点不一致。", nameof(session));

        _changingSession = true;
        try
        {
            await CancelRequestsAsync();
            if (_disposed) return;
            _client.SetSession(null);
            ClearAccountState();
            _publicInfoLoaded = false;
            if (publicInfo is not null) ApplyPublicInfo(publicInfo);
            _authMode = session.AuthMode;
            _client.SetSession(session);
            if (knownProfile is not null) ApplyProfile(knownProfile);
            Status = "正在核对登录状态…";
            _onSessionUpdated(this);
            NotifyAuthChanged();
            _onStateChanged(this);
        }
        finally { _changingSession = false; }
        await RefreshCoreAsync();
    }

    public async Task LogoutAsync()
    {
        if (_disposed || _changingSession) return;
        _changingSession = true;
        try
        {
            await CancelRequestsAsync();
            if (_disposed) return;
            if (_publicInfoLoaded) await _client.LogoutAsync(_sessionCts.Token);
            if (_disposed) return;
            _client.SetSession(null);
            ClearAccountState();
            Status = "已退出本机登录。";
            _onSessionUpdated(this);
            NotifyAuthChanged();
            _onStateChanged(this);
        }
        finally { _changingSession = false; }
    }

    private void ClearAccountState()
    {
        _authBlocked = false;
        _failures = 0;
        _nextRefresh = DateTimeOffset.MinValue;
        _lastAutoCheckinDate = "";
        _nextCheckinAttemptAt = DateTimeOffset.MinValue;
        Profile = null;
        _userId = 0;
        _username = _displayName = _email = "";
        _authMode = NewApiAuthMode.DashboardToken;
        CheckinStatus = null;
        CheckinMessage = SubTabError = "";
        MyTodayStats = null;
        ClearAdminState();
        ApiTokens.Clear(); MySubscriptions.Clear(); MyLogs.Clear();
        _tokensPage = _tokensTotalPages = _logsPage = _logsTotalPages = 1;
        _tokensTotal = _logsTotal = 0;
        ResetLazyFlags();
        Role = NewApiRole.Unknown;
        ActiveTab = NewApiSubTab.ApiTokens;
        Changed(nameof(AccountIdentityText));
        NotifyMetricsChanged();
        NotifyPagingChanged();
        NotifyCheckinChanged();
    }

    private void ClearAdminState()
    {
        SiteTodayStats = null;
        TopModels.Clear();
        _verifiedChannels = _healthyChannels = _disabledChannels = _autoDisabledChannels = _totalChannelsSnapshot = 0;
        Channels.Clear(); AdminUsers.Clear(); Groups.Clear(); AdminLogs.Clear();
        _channelsPage = _channelsTotalPages = _usersPage = _usersTotalPages = _adminLogsPage = _adminLogsTotalPages = 1;
        _channelsTotal = _usersTotal = _adminLogsTotal = 0;
        _channelsLoaded = _usersLoaded = _dataGroupsLoaded = _adminLogsLoaded = false;
    }

    public bool IsDueForBackgroundRefresh(DateTimeOffset now) =>
        !_disposed && !_changingSession && !IsDemo && IsLoggedIn && _coreRefresh.IsCompleted && now >= _nextRefresh;

    public bool IsDueForAutoCheckin(DateTimeOffset now)
    {
        if (_disposed || _changingSession || IsDemo || !IsLoggedIn || _userId <= 0 || !Config.AutoCheckin || !_checkinEnabled || _turnstileCheck || _isCheckinBusy || now < _nextCheckinAttemptAt)
            return false;
        if (!_isJournalReadable()) return false;
        if (CheckinStatus is { CheckedInToday: true } status && status.IsForBusinessDay(now)) return false;

        var beijingNow = now.ToUniversalTime().ToOffset(TimeSpan.FromHours(8));
        var today = beijingNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (string.Equals(_lastAutoCheckinDate, today, StringComparison.Ordinal)) return false;

        if (!TimeSpan.TryParseExact(NewApiSiteConfig.NormalizeRunAt(Config.CheckinRunAt), @"hh\:mm", CultureInfo.InvariantCulture, out var runAt))
            runAt = new TimeSpan(8, 15, 0);
        if (beijingNow.TimeOfDay < runAt) return false;

        var journal = _getJournal();
        if (journal.HasAttemptAfter(JournalOrigin, _userId, today)) return false;
        return GetAttempt(journal, _userId, today)?.State is not
            (NewApiCheckinAttemptState.Sending or NewApiCheckinAttemptState.Confirmed or NewApiCheckinAttemptState.Uncertain);
    }

    public Task RefreshCoreAsync(bool forcePublicInfo = false)
    {
        if (_disposed || _changingSession || _sessionCts.IsCancellationRequested || _isCheckinBusy || !_coreRefresh.IsCompleted)
            return _coreRefresh;
        if (!IsLoggedIn || IsDemo)
        {
            NotifyMetricsChanged();
            _onStateChanged(this);
            return Task.CompletedTask;
        }
        _coreRefresh = RunCoreRefreshAsync(forcePublicInfo, _sessionCts.Token);
        return _coreRefresh;
    }

    public Task RefreshActiveSubTabAsync(bool resetPage = false)
    {
        if (_disposed || _changingSession || _sessionCts.IsCancellationRequested || !_publicInfoLoaded || Profile is null || !IsLoggedIn) return Task.CompletedTask;
        if (IsDemo) return Task.CompletedTask;
        if (resetPage) ResetCurrentSubTabPage();
        _subTabCts.Cancel();
        _subTabCts.Dispose();
        _subTabCts = new CancellationTokenSource();
        var linked = CancellationTokenSource.CreateLinkedTokenSource(_sessionCts.Token, _subTabCts.Token);
        var refresh = RunSubTabRefreshAsync(ActiveTab, linked, _subTabCts);
        _pendingSubTabs = _pendingSubTabs.IsCompleted ? refresh : Task.WhenAll(_pendingSubTabs, refresh);
        return refresh;
    }

    public Task EnsureActiveTabLoadedAsync()
    {
        if (!IsLoggedIn || IsDemo) return Task.CompletedTask;
        var loaded = ActiveTab switch
        {
            NewApiSubTab.Channels => _channelsLoaded,
            NewApiSubTab.Users => _usersLoaded,
            NewApiSubTab.DataAndGroups => _dataGroupsLoaded,
            NewApiSubTab.AdminLogs => _adminLogsLoaded,
            NewApiSubTab.ApiTokens => _tokensLoaded,
            NewApiSubTab.MySubscriptions => _mySubsLoaded,
            NewApiSubTab.UsageLogs => _myLogsLoaded,
            _ => true
        };
        return loaded ? Task.CompletedTask : RefreshActiveSubTabAsync();
    }

    public Task NavigateSubTabPageAsync(int delta)
    {
        switch (ActiveTab)
        {
            case NewApiSubTab.Channels: _channelsPage = Math.Clamp(_channelsPage + delta, 1, _channelsTotalPages); break;
            case NewApiSubTab.Users: _usersPage = Math.Clamp(_usersPage + delta, 1, _usersTotalPages); break;
            case NewApiSubTab.ApiTokens: _tokensPage = Math.Clamp(_tokensPage + delta, 1, _tokensTotalPages); break;
            case NewApiSubTab.UsageLogs: _logsPage = Math.Clamp(_logsPage + delta, 1, _logsTotalPages); break;
            case NewApiSubTab.AdminLogs: _adminLogsPage = Math.Clamp(_adminLogsPage + delta, 1, _adminLogsTotalPages); break;
            default: return Task.CompletedTask;
        }
        return RefreshActiveSubTabAsync();
    }

    public async Task<string> RevealTokenKeyAsync(int tokenId, CancellationToken ct = default)
    {
        if (IsDemo)
            return $"sk-demo-newapi-token-{tokenId:D4}-readonly-sample";
        if (_disposed || _changingSession || !_publicInfoLoaded || Profile is null || !IsLoggedIn)
            throw new OperationCanceledException();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(_sessionCts.Token, ct);
        var key = await _client.RevealTokenKeyAsync(tokenId, linked.Token);
        linked.Token.ThrowIfCancellationRequested();
        return key;
    }

    /// <summary>
    /// 执行每日签到（手动或自动计划共用互斥，发送前落盘，严格尊重 Turnstile 与日期回退保护）。
    /// </summary>
    public Task<bool> PerformCheckinAsync(bool isAuto, CancellationToken ct = default)
    {
        if (_disposed || _changingSession || _sessionCts.IsCancellationRequested || _isCheckinBusy ||
            !IsLoggedIn || !_checkinEnabled || (!_publicInfoLoaded && !IsDemo))
            return Task.FromResult(false);
        _checkinTask = RunCheckinAsync(isAuto, _sessionCts.Token, ct);
        return _checkinTask;
    }

    private string JournalOrigin => Origin.AbsoluteUri;

    private NewApiCheckinAttempt? GetAttempt(NewApiCheckinJournal journal, int userId, string date) =>
        journal.GetLatestAttempt(JournalOrigin, userId, date) ?? journal.GetLatestAttempt(SiteId, userId, date);

    private async Task<bool> RunCheckinAsync(bool isAuto, CancellationToken sessionToken, CancellationToken ct)
    {
        if (IsDemo)
        {
            CheckinStatus = new NewApiCheckinStatus(
                true, 50_000, 200_000, true,
                (CheckinStatus?.MonthCheckinCount ?? 5) + 1,
                (CheckinStatus?.TotalCheckins ?? 12) + 1,
                (CheckinStatus?.TotalQuota ?? 1_200_000) + 125_000,
                [new NewApiCheckinRecord(NewApiFormatting.BeijingTodayDate(), 125_000), .. (CheckinStatus?.Records ?? [])],
                DateTimeOffset.UtcNow,
                _currency);
            CheckinMessage = $"示例签到成功：+{_currency.FormatQuotaCompact(125_000)}";
            NotifyCheckinChanged();
            NotifyMetricsChanged();
            _onStateChanged(this);
            return true;
        }

        if (_turnstileCheck)
        {
            CheckinMessage = "该站点开启了 Turnstile 人机验证，无法自动签到，请前往网页端手动签到。";
            NotifyCheckinChanged();
            return false;
        }
        if (!_isJournalReadable())
        {
            CheckinMessage = "本地签到记录损坏，已暂停签到以防重复提交。";
            NotifyCheckinChanged();
            return false;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(sessionToken, ct);
        var token = linked.Token;
        IsCheckinBusy = true;
        var today = NewApiFormatting.BeijingTodayDate();
        var journal = _getJournal();
        var uid = 0;
        var reserved = false;
        var sent = false;
        var source = isAuto ? "auto" : "manual";

        void SaveAttempt(NewApiCheckinAttemptState state, long? quota = null) =>
            journal.AppendAttempt(new NewApiCheckinAttempt(JournalOrigin, uid, today, state, quota, DateTimeOffset.UtcNow, source));

        try
        {
            await _coreRefresh.WaitAsync(token);
            if (!_checkinEnabled || _turnstileCheck || !IsLoggedIn) return false;

            if (DateTimeOffset.UtcNow < _nextCheckinAttemptAt)
            {
                CheckinMessage = "网站要求稍后重试。";
                return false;
            }

            var profile = await _client.GetSelfAsync(token);
            token.ThrowIfCancellationRequested();
            ApplyProfile(profile);
            uid = profile.Id;
            if (uid <= 0 || !(reserved = journal.TryBegin(JournalOrigin, uid)))
                return false;

            var preStatus = await _client.GetCheckinStatusAsync(null, token);
            token.ThrowIfCancellationRequested();
            if (!preStatus.IsForBusinessDay(DateTimeOffset.UtcNow) || today != NewApiFormatting.BeijingTodayDate())
            {
                CheckinMessage = "签到核对时日期已变更，请重试。";
                return false;
            }

            CheckinStatus = preStatus;
            // 计划按北京时间运行。服务端业务日可能使用其他时区，只与服务端记录比较。
            var latestSiteDate = preStatus.Records.Select(r => r.CheckinDate).Max(StringComparer.Ordinal);
            if (journal.HasAttemptAfter(JournalOrigin, uid, today) ||
                (latestSiteDate is not null && journal.HasDateRollback(JournalOrigin, uid, latestSiteDate)))
            {
                CheckinMessage = "检测到日期回退，已暂停签到。";
                return false;
            }

            if (!preStatus.Enabled)
            {
                _checkinEnabled = false;
                CheckinMessage = "该站点已关闭每日签到。";
                return false;
            }

            var latestAttempt = GetAttempt(journal, uid, today);
            if (preStatus.CheckedInToday || latestAttempt?.State == NewApiCheckinAttemptState.Confirmed)
            {
                CheckinMessage = preStatus.CheckedInToday ? "站点显示今日已签到。" : "本机已有今日签到成功记录。";
                if (isAuto) _lastAutoCheckinDate = today;
                return !isAuto;
            }
            if (isAuto && latestAttempt?.State is NewApiCheckinAttemptState.Sending or NewApiCheckinAttemptState.Uncertain)
            {
                CheckinMessage = "上次签到结果待核对，自动计划已跳过。";
                return false;
            }

            SaveAttempt(NewApiCheckinAttemptState.Sending);
            if (!_saveJournal())
            {
                CheckinMessage = "无法保存本机签到记录，本次请求未发送。";
                return false;
            }

            token.ThrowIfCancellationRequested();
            sent = true;
            var result = await _client.DoCheckinAsync(token);
            // 请求已发出后即使会话被取消，也按发送时的账号记录服务器结果。
            journal.RecordServerDate(JournalOrigin, uid, result.CheckinDate);
            SaveAttempt(NewApiCheckinAttemptState.Confirmed, result.QuotaAwarded);
            _saveJournal();
            sent = false;
            token.ThrowIfCancellationRequested();

            _nextRefresh = DateTimeOffset.MinValue;
            CheckinMessage = $"签到成功，获得 {_currency.FormatQuotaCompact(result.QuotaAwarded)}。";
            return true;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // 保留已落盘的 Sending，后续先读取站点状态。
            return false;
        }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or OperationCanceledException)
        {
            if (token.IsCancellationRequested) return false;
            var api = ex as ApiException;
            if (sent)
            {
                var failed = api?.StatusCode is 401 or 403 or 404 or 429;
                SaveAttempt(failed ? NewApiCheckinAttemptState.Failed : NewApiCheckinAttemptState.Uncertain);
                _saveJournal();
            }

            if (api?.RequiresLogin == true)
            {
                _authBlocked = true;
                NotifyAuthChanged();
            }
            if (api?.Message.Contains("Turnstile", StringComparison.OrdinalIgnoreCase) == true)
                _turnstileCheck = true;

            var delay = api?.RetryAfter ?? TimeSpan.FromSeconds(60);
            _nextCheckinAttemptAt = DateTimeOffset.UtcNow.Add(delay < TimeSpan.FromSeconds(30) ? TimeSpan.FromSeconds(30) : delay);
            CheckinMessage = sent && api?.StatusCode is not (401 or 403 or 404 or 429)
                ? "签到结果待核对，请稍后刷新。"
                : api?.Message ?? "无法读取签到状态，请稍后重试。";
            return false;
        }
        finally
        {
            if (reserved) journal.End(JournalOrigin, uid);
            if (!_disposed)
            {
                IsCheckinBusy = false;
                NotifyCheckinChanged();
                NotifyMetricsChanged();
                _onStateChanged(this);
            }
        }
    }

    public void UpdateCheckinScheduleDisplay()
    {
        NotifyCheckinChanged();
    }

    public void ResetRefreshSchedule() => _nextRefresh = DateTimeOffset.MinValue;

    public void RefreshPresentation()
    {
        Changed(nameof(StatusDotBrush));
        Changed(nameof(HoverBadgeBackground));
        Changed(nameof(HoverBadgeForeground));
        NotifyMetricsChanged();
        NotifyCheckinChanged();
    }

    public async Task CancelRequestsAsync()
    {
        if (_disposed) return;
        var session = _sessionCts;
        session.Cancel();
        _subTabCts.Cancel();
        try { await Task.WhenAll(_coreRefresh, _pendingSubTabs, _checkinTask ?? Task.CompletedTask); } catch { }
        if (_disposed || !ReferenceEquals(_sessionCts, session)) return;
        _sessionCts.Dispose();
        _subTabCts.Dispose();
        _sessionCts = new CancellationTokenSource();
        _subTabCts = new CancellationTokenSource();
        IsSubTabBusy = false;
        NotifyPagingChanged();
    }

    private async Task RunCoreRefreshAsync(bool forcePublicInfo, CancellationToken ct)
    {
        IsBusy = true;
        try
        {
            if (!_publicInfoLoaded || forcePublicInfo)
            {
                _publicInfoLoaded = false;
                var info = await NewApiDiscovery.ProbeAsync(Origin, _testHttp, ct);
                ct.ThrowIfCancellationRequested();
                ApplyPublicInfo(info);
            }

            var profile = await _client.GetSelfAsync(ct);
            ct.ThrowIfCancellationRequested();
            ApplyProfile(profile);

            var (todayStart, todayEnd) = TodayUnixRange();

            try
            {
                var stats = await _client.GetMyQuotaDataAsync(todayStart, todayEnd, ct);
                ct.ThrowIfCancellationRequested();
                MyTodayStats = stats;
                if (!IsAdmin) ReplaceCollection(TopModels, MyTodayStats.TopModels);
            }
            catch (ApiException ex) when (ex.StatusCode is 404 or 403 or 400) { }

            try
            {
                var subs = await _client.ListMySubscriptionsAsync(ct);
                ct.ThrowIfCancellationRequested();
                ReplaceCollection(MySubscriptions, subs);
                _mySubsLoaded = true;
            }
            catch (ApiException ex) when (ex.StatusCode is 404 or 403 or 400) { }

            if (_checkinEnabled && !_isCheckinBusy)
            {
                try
                {
                    var checkin = await _client.GetCheckinStatusAsync(null, ct);
                    ct.ThrowIfCancellationRequested();
                    CheckinStatus = checkin;
                    _checkinEnabled = checkin.Enabled;
                }
                catch (ApiException ex) when (ex.StatusCode is 404 or 403 or 400) { }
            }

            if (IsAdmin)
            {
                try
                {
                    var chPage = await _client.ListChannelsAsync(1, 20, null, null, ct);
                    ct.ThrowIfCancellationRequested();
                    UpdateChannelHealthMetrics(chPage);
                    if (!IsSubTabBusy && ActiveTab == NewApiSubTab.Channels && string.IsNullOrWhiteSpace(_channelsSearch) && _channelsStatusFilter == "全部状态" && _channelsPage == 1)
                    {
                        ReplaceCollection(Channels, chPage.Items);
                        _channelsTotal = chPage.Total;
                        _channelsTotalPages = chPage.TotalPages;
                        _channelsLoaded = true;
                    }
                }
                catch (ApiException ex) when (ex.StatusCode is 404 or 403) { }

                try
                {
                    var stats = await _client.GetSiteQuotaDataAsync(todayStart, todayEnd, ct);
                    ct.ThrowIfCancellationRequested();
                    SiteTodayStats = stats;
                    ReplaceCollection(TopModels, SiteTodayStats.TopModels);
                }
                catch (ApiException ex) when (ex.StatusCode is 404 or 403 or 400) { }
            }
            else if (!_tokensLoaded && !IsSubTabBusy && _tokensPage == 1 && string.IsNullOrWhiteSpace(_tokensSearch))
            {
                try
                {
                    var tokPage = await _client.ListTokensAsync(1, 20, null, ct);
                    ct.ThrowIfCancellationRequested();
                    ReplaceCollection(ApiTokens, tokPage.Items);
                    _tokensPage = tokPage.Page;
                    _tokensTotal = tokPage.Total;
                    _tokensTotalPages = tokPage.TotalPages;
                    _tokensLoaded = true;
                }
                catch (ApiException ex) when (ex.StatusCode is 404 or 403) { }
            }

            _failures = 0;
            _authBlocked = false;
            _nextRefresh = DateTimeOffset.UtcNow.AddSeconds(Math.Max(30, _refreshInterval()));
            Status = $"已同步 · {DateTimeOffset.Now:HH:mm:ss}";
            NotifyAuthChanged();
            NotifyMetricsChanged();
            NotifyCheckinChanged();
            NotifyPagingChanged();
            _onStateChanged(this);

            _ = EnsureActiveTabLoadedAsync();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (ct.IsCancellationRequested && ex is ApiException or HttpRequestException) { }
        catch (ApiException ex)
        {
            Status = ex.Message;
            if (_publicInfoLoaded && ex.RequiresLogin)
            {
                _authBlocked = true;
                NotifyAuthChanged();
            }
            var delay = ex.StatusCode == 429
                ? ex.RetryAfter ?? TimeSpan.FromSeconds(60)
                : TimeSpan.FromSeconds(Math.Min(300, Math.Max(30, _refreshInterval()) * Math.Pow(2, Math.Min(++_failures, 4))));
            _nextRefresh = DateTimeOffset.UtcNow.Add(delay);
            NotifyMetricsChanged();
            _onStateChanged(this);
        }
        catch (HttpRequestException)
        {
            _failures++;
            Status = "无法连接站点，已保留上次数据。";
            _nextRefresh = DateTimeOffset.UtcNow.AddSeconds(60);
            NotifyMetricsChanged();
            _onStateChanged(this);
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            _failures++;
            Status = "站点查询超时，已保留上次数据。";
            _nextRefresh = DateTimeOffset.UtcNow.AddSeconds(60);
            NotifyMetricsChanged();
            _onStateChanged(this);
        }
        finally { IsBusy = false; }
    }

    private async Task RunSubTabRefreshAsync(NewApiSubTab tab, CancellationTokenSource linkedCts, CancellationTokenSource pageRequest)
    {
        IsSubTabBusy = true;
        SubTabError = "";
        NotifyPagingChanged();
        try
        {
            var ct = linkedCts.Token;
            switch (tab)
            {
                case NewApiSubTab.Channels when IsAdmin:
                    var statusQuery = _channelsStatusFilter switch
                    {
                        "正常启用" => "enabled",
                        "已禁用" => "disabled",
                        _ => null
                    };
                    var ch = await _client.ListChannelsAsync(_channelsPage, 20, _channelsSearch, statusQuery, ct);
                    ct.ThrowIfCancellationRequested();
                    ReplaceCollection(Channels, ch.Items);
                    _channelsPage = ch.Page; _channelsTotal = ch.Total; _channelsTotalPages = ch.TotalPages;
                    _channelsLoaded = true;
                    break;
                case NewApiSubTab.Users when IsAdmin:
                    var users = await _client.ListUsersAsync(_usersPage, 20, _usersSearch, ct);
                    ct.ThrowIfCancellationRequested();
                    ReplaceCollection(AdminUsers, users.Items);
                    _usersPage = users.Page; _usersTotal = users.Total; _usersTotalPages = users.TotalPages;
                    _usersLoaded = true;
                    break;
                case NewApiSubTab.DataAndGroups when IsAdmin:
                    var (s, e) = TodayUnixRange();
                    try
                    {
                        var stats = await _client.GetSiteQuotaDataAsync(s, e, ct);
                        ct.ThrowIfCancellationRequested();
                        SiteTodayStats = stats;
                        ReplaceCollection(TopModels, SiteTodayStats.TopModels);
                    }
                    catch (ApiException ex) when (ex.StatusCode is 404 or 403 or 400) { }
                    var groups = await _client.ListGroupsAsync(ct);
                    ct.ThrowIfCancellationRequested();
                    ReplaceCollection(Groups, groups);
                    _dataGroupsLoaded = true;
                    break;
                case NewApiSubTab.AdminLogs when IsAdmin:
                    var alogs = await _client.ListAdminLogsAsync(_adminLogsPage, 20, _adminLogsModelFilter, _adminLogsUserFilter, ct);
                    ct.ThrowIfCancellationRequested();
                    ReplaceCollection(AdminLogs, alogs.Items);
                    _adminLogsPage = alogs.Page; _adminLogsTotal = alogs.Total; _adminLogsTotalPages = alogs.TotalPages;
                    _adminLogsLoaded = true;
                    break;
                case NewApiSubTab.ApiTokens:
                    var tokens = await _client.ListTokensAsync(_tokensPage, 20, _tokensSearch, ct);
                    ct.ThrowIfCancellationRequested();
                    ReplaceCollection(ApiTokens, tokens.Items);
                    _tokensPage = tokens.Page; _tokensTotal = tokens.Total; _tokensTotalPages = tokens.TotalPages;
                    _tokensLoaded = true;
                    break;
                case NewApiSubTab.MySubscriptions:
                    var subs = await _client.ListMySubscriptionsAsync(ct);
                    ct.ThrowIfCancellationRequested();
                    ReplaceCollection(MySubscriptions, subs);
                    _mySubsLoaded = true;
                    break;
                case NewApiSubTab.UsageLogs:
                    var logs = await _client.ListMyLogsAsync(_logsPage, 20, _logsModelFilter, null, ct);
                    ct.ThrowIfCancellationRequested();
                    ReplaceCollection(MyLogs, logs.Items);
                    _logsPage = logs.Page; _logsTotal = logs.Total; _logsTotalPages = logs.TotalPages;
                    _myLogsLoaded = true;
                    break;
            }
            NotifyMetricsChanged();
            _onStateChanged(this);
        }
        catch (OperationCanceledException) when (linkedCts.IsCancellationRequested) { }
        catch (Exception ex) when (linkedCts.IsCancellationRequested && ex is ApiException or HttpRequestException) { }
        catch (ApiException ex)
        {
            if (ex.RequiresLogin) { _authBlocked = true; NotifyAuthChanged(); }
            SubTabError = ex.Message;
        }
        catch (HttpRequestException) when (!linkedCts.IsCancellationRequested) { SubTabError = "无法连接站点，请稍后重试。"; }
        catch (TaskCanceledException) when (!linkedCts.IsCancellationRequested) { SubTabError = "加载超时，请点击刷新重试。"; }
        finally
        {
            linkedCts.Dispose();
            if (ReferenceEquals(pageRequest, _subTabCts))
            {
                IsSubTabBusy = false;
                NotifyPagingChanged();
            }
        }
    }

    private void UpdateChannelHealthMetrics(NewApiPagedResult<NewApiChannelItem> page)
    {
        _totalChannelsSnapshot = Math.Max(page.Total, page.Items.Count);
        _healthyChannels = page.Items.Count(c => c.IsEnabled);
        _autoDisabledChannels = page.Items.Count(c => c.IsAutoDisabled);
        _disabledChannels = page.Items.Count(c => c.Status == 2);
        _verifiedChannels = page.Items.Count;
    }

    private void ApplyProfile(NewApiUserProfile profile)
    {
        var prevRole = _role;
        var previousUserId = _userId;
        if (_userId != 0 && _userId != profile.Id)
        {
            _subTabCts.Cancel();
            ClearAccountState();
        }
        else if (IsAdmin && profile.Role is not (NewApiRole.Admin or NewApiRole.Root))
        {
            _subTabCts.Cancel();
            ClearAdminState();
        }
        Profile = profile;
        _userId = profile.Id;
        _username = profile.Username;
        _displayName = profile.DisplayName;
        _email = profile.Email;
        Role = profile.Role;
        if (prevRole != profile.Role || previousUserId != profile.Id)
        {
            ActiveTab = IsAdmin ? NewApiSubTab.Channels : NewApiSubTab.ApiTokens;
        }
        Changed(nameof(AccountIdentityText));
        NotifyMetricsChanged();
    }

    private void OnClientSessionChanged(NewApiSiteSession updated)
    {
        _authMode = updated.AuthMode;
        if (!IsDemo) _onSessionUpdated(this);
        Changed(nameof(AuthModeLabel));
    }

    private void ResetLazyFlags() =>
        _channelsLoaded = _usersLoaded = _dataGroupsLoaded = _adminLogsLoaded = _tokensLoaded = _mySubsLoaded = _myLogsLoaded = false;

    private void ResetCurrentSubTabPage()
    {
        switch (ActiveTab)
        {
            case NewApiSubTab.Channels: _channelsPage = 1; break;
            case NewApiSubTab.Users: _usersPage = 1; break;
            case NewApiSubTab.ApiTokens: _tokensPage = 1; break;
            case NewApiSubTab.UsageLogs: _logsPage = 1; break;
            case NewApiSubTab.AdminLogs: _adminLogsPage = 1; break;
        }
    }

    private void NotifyRoleChanged()
    {
        Changed(nameof(IsAdmin)); Changed(nameof(IsUser)); Changed(nameof(RoleBadgeText));
        Changed(nameof(WebPortalUrl)); Changed(nameof(ConnectionText)); Changed(nameof(HeroSummary));
        Changed(nameof(TaskbarQuotaLabel)); Changed(nameof(TaskbarMetaText));
    }

    private void NotifyAuthChanged()
    {
        Changed(nameof(HasSession)); Changed(nameof(IsLoggedIn)); Changed(nameof(NeedsRelogin));
        Changed(nameof(ShowLoginAction)); Changed(nameof(ShowReloginAction)); Changed(nameof(ShowLogoutAction));
        Changed(nameof(CanLogout)); Changed(nameof(AuthStateKey)); Changed(nameof(ConnectionText));
        Changed(nameof(StatusDotBrush)); Changed(nameof(AuthModeLabel)); Changed(nameof(ShowCheckinBar));
    }

    private void NotifyMetricsChanged()
    {
        Changed(nameof(BalanceText)); Changed(nameof(TotalUsedText)); Changed(nameof(TotalRequestsText));
        Changed(nameof(MyTodayCostText)); Changed(nameof(MyTodayRequestsText)); Changed(nameof(MyTodayTokensText));
        Changed(nameof(SiteTodayCostText)); Changed(nameof(SiteTodayRequestsText)); Changed(nameof(SiteTodayTokensText));
        Changed(nameof(ChannelHealthText)); Changed(nameof(ChannelHealthSubText));
        Changed(nameof(HealthyChannels)); Changed(nameof(DisabledChannels)); Changed(nameof(AutoDisabledChannels)); Changed(nameof(TotalChannels));
        Changed(nameof(ActiveSubscriptionsCount)); Changed(nameof(UnitBadgeText));
        Changed(nameof(AlertCount)); Changed(nameof(HasIssue)); Changed(nameof(StatusDotBrush));
        Changed(nameof(HeroSummary)); Changed(nameof(LastRefreshText));
        Changed(nameof(HasTaskbarValue)); Changed(nameof(TaskbarTitle)); Changed(nameof(TaskbarPrimaryText));
        Changed(nameof(TaskbarQuotaLabel)); Changed(nameof(TaskbarMetaText));
        Changed(nameof(HoverPrimaryValue)); Changed(nameof(HoverDetailText)); Changed(nameof(HoverStateText));
        Changed(nameof(HoverBadgeBackground)); Changed(nameof(HoverBadgeForeground));
        Changed(nameof(DashboardTileValue)); Changed(nameof(DashboardTileDetail));
    }

    private void NotifyCheckinChanged()
    {
        Changed(nameof(CheckinEnabled)); Changed(nameof(TurnstileCheck)); Changed(nameof(ShowCheckinBar));
        Changed(nameof(IsCheckedInToday)); Changed(nameof(CanManualCheckin)); Changed(nameof(HasPendingCheckin));
        Changed(nameof(CheckinBadgeText)); Changed(nameof(CheckinSummaryText)); Changed(nameof(CheckinButtonText));
        Changed(nameof(AutoCheckinScheduleText)); Changed(nameof(HoverDetailText));
    }

    private void NotifyPagingChanged()
    {
        Changed(nameof(ChannelsPageText)); Changed(nameof(CanChannelsPrev)); Changed(nameof(CanChannelsNext));
        Changed(nameof(UsersPageText)); Changed(nameof(CanUsersPrev)); Changed(nameof(CanUsersNext));
        Changed(nameof(TokensPageText)); Changed(nameof(CanTokensPrev)); Changed(nameof(CanTokensNext));
        Changed(nameof(LogsPageText)); Changed(nameof(CanLogsPrev)); Changed(nameof(CanLogsNext));
        Changed(nameof(AdminLogsPageText)); Changed(nameof(CanAdminLogsPrev)); Changed(nameof(CanAdminLogsNext));
    }

    private static (long Start, long End) TodayUnixRange()
    {
        var nowLocal = DateTimeOffset.Now;
        var start = new DateTimeOffset(nowLocal.Year, nowLocal.Month, nowLocal.Day, 0, 0, 0, nowLocal.Offset);
        return (start.ToUnixTimeSeconds(), nowLocal.ToUnixTimeSeconds());
    }

    private static void ReplaceCollection<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var item in items) target.Add(item);
    }

    public void LoadDemoAdminData()
    {
        var now = DateTimeOffset.UtcNow;
        _currency = new NewApiCurrencyConfig(500_000, true, "USD", 7.25, "", 1.0);
        _siteName = "示例 New-API · 聚合网关";
        _siteVersion = "v0.11.4";
        _checkinEnabled = true;
        _turnstileCheck = false;
        _publicInfoLoaded = true;

        ReplaceCollection(ApiEndpoints,
        [
            new NewApiApiEndpoint("默认", "https://newapi-demo.example.invalid", true, "主接口地址"),
            new NewApiApiEndpoint("直连加速", "https://fast.newapi-demo.example.invalid", false, "亚太低延迟线路")
        ]);

        ApplyProfile(new NewApiUserProfile(1, "demo_admin", "示例管理员", "admin@example.invalid", NewApiRole.Root, 1, "vip", 24_650_000, 18_420_000, 3420, 500_000, now));

        var demoChannels = new[]
        {
            new NewApiChannelItem(1, 1, "OpenAI 官方主线", 1, "default,vip", 420, now.AddMinutes(-5).ToUnixTimeSeconds(), 126.50, now.AddHours(-1).ToUnixTimeSeconds(), 8_400_000, 10, 5, "官方", "gpt-4o,gpt-4.1,o3-mini", "稳定主渠道", true, 3, _currency),
            new NewApiChannelItem(2, 14, "Anthropic Claude 主线", 1, "vip", 580, now.AddMinutes(-3).ToUnixTimeSeconds(), 84.20, now.AddHours(-2).ToUnixTimeSeconds(), 5_200_000, 10, 4, "高优", "claude-3-7-sonnet,claude-sonnet-4", "", false, 0, _currency),
            new NewApiChannelItem(3, 24, "Gemini 2.5 Pro", 1, "default", 310, now.AddMinutes(-8).ToUnixTimeSeconds(), 0, 0, 2_100_000, 8, 3, "亚太", "gemini-2.5-pro,gemini-2.5-flash", "", false, 0, _currency),
            new NewApiChannelItem(4, 36, "DeepSeek 官方直连", 1, "default", 260, now.AddMinutes(-4).ToUnixTimeSeconds(), 45.80, now.AddHours(-1).ToUnixTimeSeconds(), 1_900_000, 8, 5, "", "deepseek-chat,deepseek-reasoner", "", false, 0, _currency),
            new NewApiChannelItem(5, 20, "OpenRouter 备用", 3, "default", 0, now.AddHours(-3).ToUnixTimeSeconds(), 2.10, now.AddHours(-3).ToUnixTimeSeconds(), 620_000, 2, 1, "备用", "gpt-4o,claude-3-7-sonnet", "上游限流自动禁用", false, 0, _currency),
            new NewApiChannelItem(6, 3, "Azure EastUS 归档", 2, "enterprise", 0, 0, 0, 0, 200_000, 1, 1, "", "gpt-4o-mini", "维护中手动关闭", false, 0, _currency)
        };
        ReplaceCollection(Channels, demoChannels);
        _channelsPage = 1; _channelsTotal = 6; _channelsTotalPages = 1; _channelsLoaded = true;
        _verifiedChannels = _totalChannelsSnapshot = 6; _healthyChannels = 4; _autoDisabledChannels = 1; _disabledChannels = 1;

        SiteTodayStats = new NewApiQuotaSummary(
            14_250_000, 48_920_000, 2_184,
            [
                new NewApiModelAggregate("claude-sonnet-4", 6_100_000, 18_400_000, 720, _currency),
                new NewApiModelAggregate("gpt-4o", 4_350_000, 15_200_000, 840, _currency),
                new NewApiModelAggregate("gemini-2.5-pro", 2_300_000, 9_120_000, 390, _currency),
                new NewApiModelAggregate("deepseek-reasoner", 1_500_000, 6_200_000, 234, _currency)
            ],
            now, _currency);
        MyTodayStats = new NewApiQuotaSummary(920_000, 3_420_000, 128, SiteTodayStats.TopModels.Take(2).ToArray(), now, _currency);
        ReplaceCollection(TopModels, SiteTodayStats.TopModels);

        ReplaceCollection(AdminUsers,
        [
            new NewApiUserItem(1, "demo_admin", "示例管理员", "admin@example.invalid", NewApiRole.Root, 1, "vip", 24_650_000, 18_420_000, 3420, _currency),
            new NewApiUserItem(2, "team_dev", "开发成员 A", "dev-a@example.invalid", NewApiRole.User, 1, "default", 6_200_000, 3_800_000, 812, _currency),
            new NewApiUserItem(3, "qa_bot", "自动化测试", "qa@example.invalid", NewApiRole.User, 2, "default", 150_000, 850_000, 210, _currency)
        ]);
        _usersPage = 1; _usersTotal = 3; _usersTotalPages = 1; _usersLoaded = true;

        ReplaceCollection(Groups,
        [
            new NewApiGroupItem("default", 1.0, "标准按量分组，开放主流模型"),
            new NewApiGroupItem("vip", 0.6, "高优先级直连分组，享受 0.6x 优惠倍率"),
            new NewApiGroupItem("enterprise", 1.2, "专属低延迟通道分组")
        ]);
        _dataGroupsLoaded = true;

        ReplaceCollection(ApiTokens,
        [
            new NewApiTokenItem(101, "主力编码令牌", "", "sk-demo••••9f21", 1, 15_000_000, 3_250_000, false, -1, now.AddMinutes(-9).ToUnixTimeSeconds(), "vip", false, "", _currency),
            new NewApiTokenItem(102, "不限量个人令牌", "", "sk-demo••••3a8c", 1, 0, 1_120_000, true, now.AddDays(18).ToUnixTimeSeconds(), now.AddHours(-2).ToUnixTimeSeconds(), "default", true, "gpt-4o,claude-sonnet-4", _currency),
            new NewApiTokenItem(103, "短期体验令牌", "", "sk-demo••••7e04", 1, 120_000, 880_000, false, now.AddDays(2).ToUnixTimeSeconds(), now.AddDays(-1).ToUnixTimeSeconds(), "default", false, "", _currency)
        ]);
        _tokensPage = 1; _tokensTotal = 3; _tokensTotalPages = 1; _tokensLoaded = true;

        ReplaceCollection(MySubscriptions,
        [
            new NewApiSubscriptionItem(11, 2, "Pro 月付订阅包", 10_000_000, 3_600_000, now.AddDays(-12).ToUnixTimeSeconds(), now.AddDays(18).ToUnixTimeSeconds(), now.AddDays(1).ToUnixTimeSeconds(), "active", "vip", true, _currency)
        ]);
        _mySubsLoaded = true;

        ReplaceCollection(MyLogs,
        [
            new NewApiLogItem(501, now.AddMinutes(-6).ToUnixTimeSeconds(), 2, "", "demo_admin", "主力编码令牌", "claude-sonnet-4", 115_000, 8420, 1980, 6, true, 2, "Anthropic Claude 主线", "vip", _currency),
            new NewApiLogItem(502, now.AddMinutes(-18).ToUnixTimeSeconds(), 2, "", "demo_admin", "主力编码令牌", "gpt-4o", 62_000, 4100, 1250, 4, true, 1, "OpenAI 官方主线", "vip", _currency)
        ]);
        _logsPage = 1; _logsTotal = 2; _logsTotalPages = 1; _myLogsLoaded = true;

        ReplaceCollection(AdminLogs,
        [
            new NewApiLogItem(601, now.AddMinutes(-2).ToUnixTimeSeconds(), 2, "", "team_dev", "CLI 助手", "deepseek-reasoner", 45_000, 6200, 2100, 8, true, 4, "DeepSeek 官方直连", "default", _currency),
            new NewApiLogItem(602, now.AddMinutes(-6).ToUnixTimeSeconds(), 2, "", "demo_admin", "主力编码令牌", "claude-sonnet-4", 115_000, 8420, 1980, 6, true, 2, "Anthropic Claude 主线", "vip", _currency)
        ]);
        _adminLogsPage = 1; _adminLogsTotal = 2; _adminLogsTotalPages = 1; _adminLogsLoaded = true;

        CheckinStatus = new NewApiCheckinStatus(
            true, 50_000, 200_000, false, 6, 18, 2_150_000,
            [new NewApiCheckinRecord(DateTimeOffset.Now.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), 140_000)],
            now, _currency);

        _activeTab = NewApiSubTab.Channels;
        Status = "示例 New-API 模式 · 展示管理员全模块、API 端点复制与每日签到";
        NotifyAuthChanged();
        NotifyMetricsChanged();
        NotifyCheckinChanged();
        NotifyPagingChanged();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _sessionCts.Cancel(); _sessionCts.Dispose();
        _subTabCts.Cancel(); _subTabCts.Dispose();
        _client.SessionChanged -= OnClientSessionChanged;
        _client.Dispose();
    }
}
