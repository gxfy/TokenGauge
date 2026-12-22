using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using TokenGauge.Core;

namespace TokenGauge;

/// <summary>
/// 单个 sub2api 站点的完整只读监控器（支持管理员与普通用户双角色、多平台账号、分页子视图与任务栏摘要）。
/// </summary>
public sealed class Sub2SiteMonitor : ObservableObject, IDisposable
{
    private readonly SiteClient _client;
    private readonly Func<int> _capacityInterval;
    private readonly Func<int> _usageInterval;
    private readonly Action<Sub2SiteMonitor> _onStateChanged;
    private readonly Action<Sub2SiteMonitor> _onSessionUpdated;
    private readonly Action<Sub2SiteMonitor> _onSelectionChanged;
    private readonly HttpClient? _testHttp;
    private bool _changingSession;
    private CancellationTokenSource _sessionCts = new();
    private CancellationTokenSource _subTabCts = new();
    private Task _coreRefresh = Task.CompletedTask;
    private Task _pendingSubTabs = Task.CompletedTask;
    private DateTimeOffset _nextCapacity = DateTimeOffset.MinValue;
    private DateTimeOffset _nextUsage = DateTimeOffset.MinValue;
    private int _failures;
    private bool _disposed, _reconciling, _authBlocked, _isBusy, _isSubTabBusy;
    private int _aliasEditDepth;
    private int _nextAccountSourceOrder;
    private bool _refreshAccountOrder;
    private Sub2Role _role;
    private string _siteName;
    private string _siteVersion;
    private string _email;
    private string _username;
    private long _userId;
    private bool _subscriptionEnabled = true;
    private bool _balanceDisabled;
    private string _status = "等待刷新…";
    private string _subTabError = "";
    private Sub2SubTab _activeTab = Sub2SubTab.Accounts;
    private string _accountSearch = "";
    private string _accountFilter = "全部账号";
    private string _platformFilter = "全部平台";
    private string _usersSearch = "";
    private string _groupsSearch = "";
    private string _keysSearch = "";
    private string _usageModelFilter = "";
    private int _usersPage = 1, _usersTotalPages = 1, _usersTotal;
    private int _groupsPage = 1, _groupsTotalPages = 1, _groupsTotal;
    private int _subsPage = 1, _subsTotalPages = 1, _subsTotal;
    private int _keysPage = 1, _keysTotalPages = 1, _keysTotal;
    private int _usagePage = 1, _usageTotalPages = 1, _usageTotal;
    private bool _usersLoaded, _groupsLoaded, _subsLoaded, _keysLoaded, _mySubsLoaded, _usageLoaded;
    private Sub2PublicSiteInfo? _publicInfo;
    private string? _scopedAccessKey;
    private DateTimeOffset _scopedRetryUntil;

    public string SiteId { get; }
    public Uri Origin => _client.SiteOrigin;
    public string OriginHost => Origin.Host;
    public string WebPortalUrl => new Uri(Origin, IsAdmin ? "admin" : "dashboard").ToString();
    public bool IsDemo { get; }
    public Sub2SiteConfig Config { get; }

    public string SiteName
    {
        get => _siteName;
        private set
        {
            if (Set(ref _siteName, value))
            {
                foreach (var row in Accounts) row.SiteName = DisplayTitle;
                Changed(nameof(DisplayTitle)); Changed(nameof(NavTitle)); Changed(nameof(ConnectionText));
                Changed(nameof(UserTaskbarTitle));
            }
        }
    }
    public string SiteVersion { get => _siteVersion; private set { if (Set(ref _siteVersion, value)) Changed(nameof(VersionBadgeText)); } }
    public string DisplayTitle => string.IsNullOrWhiteSpace(_siteName) ? OriginHost : _siteName;
    public string NavTitle => DisplayTitle;
    public string VersionBadgeText => string.IsNullOrWhiteSpace(_siteVersion) ? OriginHost : $"{OriginHost} · v{_siteVersion}";
    public Sub2Role Role { get => _role; private set { if (Set(ref _role, value)) NotifyRoleChanged(); } }
    public bool IsAdmin => Role == Sub2Role.Admin;
    public bool IsUser => Role == Sub2Role.User;
    public bool IsScoped { get; }
    public bool ShowAccountTabs => !IsScoped;
    public IReadOnlyList<long> ScopedAccountIds { get; }
    public string AccountSearchHint => IsScoped ? "按账号 ID 或本机简称搜索" : "按账号名称、本机简称、平台或分组筛选…";
    public string RoleBadgeText => IsScoped ? "受限密钥" : Role switch { Sub2Role.Admin => "管理员", Sub2Role.User => "普通用户", _ => "身份核对中" };
    public string DisplayModeText => IsScoped ? "受限密钥 · 5h / 7d" : IsAdmin ? "管理员 · 已选账号" : "普通用户 · 余额 / 订阅";
    public string Email => _email;
    public string Username => _username;
    public long UserId => _userId;
    public string AccountIdentityText => !string.IsNullOrWhiteSpace(_email) ? _email : !string.IsNullOrWhiteSpace(_username) ? _username : OriginHost;

    public bool HasSession => IsDemo || _client.Tokens is not null || _scopedAccessKey is not null;
    public bool IsLoggedIn => HasSession && !_authBlocked;
    public bool NeedsRelogin => !IsDemo && HasSession && _authBlocked;
    public bool ShowLoginAction => !HasSession;
    public bool ShowReloginAction => NeedsRelogin;
    public bool ShowLogoutAction => HasSession;
    public bool CanLogout => !IsDemo && HasSession;
    public bool ShowPasswordLoginAction => !IsScoped && ShowLoginAction;
    public bool ShowPasswordReloginAction => !IsScoped && ShowReloginAction;
    public string ScopedConnectText => HasSession ? "更换密钥" : "连接密钥";
    public string DisconnectText => IsScoped ? "断开" : "退出";
    public string AuthStateKey => IsDemo ? "ready" : NeedsRelogin ? "issue" : IsLoggedIn ? "ready" : "idle";
    public string ConnectionText => IsDemo ? $"示例 · {RoleBadgeText}" : NeedsRelogin ? (IsScoped ? "需核对密钥" : "登录已失效") : IsLoggedIn ? $"已连接 · {OriginHost}" : (IsScoped ? "未连接" : "未登录");
    public bool IsBusy { get => _isBusy; private set => Set(ref _isBusy, value); }
    public bool IsSubTabBusy { get => _isSubTabBusy; private set => Set(ref _isSubTabBusy, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string SubTabError { get => _subTabError; private set { if (Set(ref _subTabError, value)) Changed(nameof(HasSubTabError)); } }
    public bool HasSubTabError => !string.IsNullOrWhiteSpace(_subTabError);

    public Sub2UserProfile? Profile { get; private set; }
    public Sub2UserDashboardStats? UserStats { get; private set; }
    public Sub2AdminDashboardStats? AdminStats { get; private set; }

    public ObservableCollection<AccountRow> Accounts { get; } = [];
    public ObservableCollection<AccountRow> SelectedAccounts { get; } = [];
    public ICollectionView AccountsView { get; }
    public string[] AccountFilters => IsScoped ? ["全部账号", "已选账号", "正在轮播", "异常/限流"] :
        ["全部账号", "已选账号", "容量非零", "正在轮播", "异常/限流"];
    public ObservableCollection<string> PlatformFilters { get; } = ["全部平台"];

    public ObservableCollection<Sub2AdminUserItem> AdminUsers { get; } = [];
    public ObservableCollection<Sub2AdminGroupItem> AdminGroups { get; } = [];
    public ObservableCollection<Sub2SubscriptionItem> AdminSubscriptions { get; } = [];
    public ObservableCollection<Sub2ApiKeyItem> ApiKeys { get; } = [];
    public ObservableCollection<Sub2ApiEndpoint> ApiEndpoints { get; } = [];
    public ObservableCollection<Sub2SubscriptionItem> MySubscriptions { get; } = [];
    public ObservableCollection<Sub2UsageLogItem> MyUsageLogs { get; } = [];

    public Sub2SubTab ActiveTab
    {
        get => _activeTab;
        set
        {
            if (IsScoped) return;
            if (!IsAdmin && value is Sub2SubTab.Accounts or Sub2SubTab.Users or Sub2SubTab.Groups or Sub2SubTab.Subscriptions)
                value = _subscriptionEnabled ? Sub2SubTab.MySubscriptions : Sub2SubTab.ApiKeys;
            if (!Set(ref _activeTab, value)) return;
            _subTabCts.Cancel();
            Changed(nameof(IsAccountsTab)); Changed(nameof(IsUsersTab)); Changed(nameof(IsGroupsTab));
            Changed(nameof(IsAdminSubscriptionsTab)); Changed(nameof(IsApiKeysTab)); Changed(nameof(IsMySubscriptionsTab));
            Changed(nameof(IsUsageTab));
            _ = EnsureActiveTabLoadedAsync();
        }
    }

    public bool IsAccountsTab => ActiveTab == Sub2SubTab.Accounts;
    public bool IsUsersTab => ActiveTab == Sub2SubTab.Users;
    public bool IsGroupsTab => ActiveTab == Sub2SubTab.Groups;
    public bool IsAdminSubscriptionsTab => ActiveTab == Sub2SubTab.Subscriptions;
    public bool IsApiKeysTab => ActiveTab == Sub2SubTab.ApiKeys;
    public bool IsMySubscriptionsTab => ActiveTab == Sub2SubTab.MySubscriptions;
    public bool IsUsageTab => ActiveTab == Sub2SubTab.Usage;

    public string Search { get => _accountSearch; set { if (Set(ref _accountSearch, value)) RefreshAccountFilter(); } }
    public string Filter { get => _accountFilter; set { if (Set(ref _accountFilter, value)) RefreshAccountFilter(); } }
    public string PlatformFilter { get => _platformFilter; set { if (Set(ref _platformFilter, value)) RefreshAccountFilter(); } }
    public string UsersSearch { get => _usersSearch; set => Set(ref _usersSearch, value); }
    public string GroupsSearch { get => _groupsSearch; set => Set(ref _groupsSearch, value); }
    public string KeysSearch { get => _keysSearch; set => Set(ref _keysSearch, value); }
    public string UsageModelFilter { get => _usageModelFilter; set => Set(ref _usageModelFilter, value); }

    public int UsersPage => _usersPage;
    public int UsersTotalPages => _usersTotalPages;
    public string UsersPageText => $"第 {_usersPage} / {_usersTotalPages} 页 · 共 {_usersTotal} 位用户";
    public bool CanUsersPrev => _usersPage > 1 && !IsSubTabBusy;
    public bool CanUsersNext => _usersPage < _usersTotalPages && !IsSubTabBusy;

    public int GroupsPage => _groupsPage;
    public int GroupsTotalPages => _groupsTotalPages;
    public string GroupsPageText => $"第 {_groupsPage} / {_groupsTotalPages} 页 · 共 {_groupsTotal} 个分组";
    public bool CanGroupsPrev => _groupsPage > 1 && !IsSubTabBusy;
    public bool CanGroupsNext => _groupsPage < _groupsTotalPages && !IsSubTabBusy;

    public int SubsPage => _subsPage;
    public int SubsTotalPages => _subsTotalPages;
    public string SubsPageText => $"第 {_subsPage} / {_subsTotalPages} 页 · 共 {_subsTotal} 条订阅";
    public bool CanSubsPrev => _subsPage > 1 && !IsSubTabBusy;
    public bool CanSubsNext => _subsPage < _subsTotalPages && !IsSubTabBusy;

    public int KeysPage => _keysPage;
    public int KeysTotalPages => _keysTotalPages;
    public string KeysPageText => $"第 {_keysPage} / {_keysTotalPages} 页 · 共 {_keysTotal} 个密钥";
    public bool CanKeysPrev => _keysPage > 1 && !IsSubTabBusy;
    public bool CanKeysNext => _keysPage < _keysTotalPages && !IsSubTabBusy;

    public int UsagePage => _usagePage;
    public int UsageTotalPages => _usageTotalPages;
    public string UsagePageText => $"第 {_usagePage} / {_usageTotalPages} 页 · 共 {_usageTotal} 条记录";
    public bool CanUsagePrev => _usagePage > 1 && !IsSubTabBusy;
    public bool CanUsageNext => _usagePage < _usageTotalPages && !IsSubTabBusy;

    public int SelectedCount => Accounts.Count(a => a.Selected);
    public List<AccountRow> Eligible => Accounts.Where(a => a.Eligible)
        .OrderBy(a => Config.Accounts.FindIndex(s => s.Id == a.Id)).ToList();
    public int RotatingCount => Config.ShowInTaskbar && IsLoggedIn && (IsAdmin || IsScoped) ? Eligible.Count : 0;
    public int AlertCount => IsAdmin
        ? Accounts.Count(a => a.Selected && a.IsLowQuota) + (int)(AdminStats?.ProblemAccounts ?? 0)
        : MySubscriptions.Count(s => s.IsAttentionNeeded) + ApiKeys.Count(k => k.IsAttentionNeeded);

    public bool HasIssue => _authBlocked || _failures > 0 || (IsScoped && Accounts.Any(a => a.IsStale)) || (IsAdmin
        ? SelectedAccounts.Any(a => a.IsStale || !a.Available || a.Info.Status is "error" or "disabled" || a.IsLowQuota) || (AdminStats?.ProblemAccounts > 0)
        : MySubscriptions.Any(s => s.IsAttentionNeeded) || ApiKeys.Any(k => k.IsAttentionNeeded));

    public Brush StatusDotBrush => ThemeManager.Brush(!HasSession ? "MutedBrush" : HasIssue ? "DangerBrush" : "AccentBrush");

    public string BalanceText => _balanceDisabled ? "—" : Sub2Formatting.FormatUsd(Profile?.Balance);
    public string TodayCostText => UserStats is { } s ? Sub2Formatting.FormatUsdCompact(s.TodayActualCost) : "—";
    public string TodayRequestsText => UserStats is { } s ? s.TodayRequests.ToString("N0", CultureInfo.InvariantCulture) : "—";
    public string TodayTokensText => UserStats is { } s ? Sub2Formatting.FormatTokens(s.TodayTokens) : "—";
    public string ActiveKeysText => UserStats is { } s ? $"{s.ActiveApiKeys} / {s.TotalApiKeys}" : ApiKeys.Count.ToString();
    public int ActiveSubscriptionsCount => MySubscriptions.Count(s => string.Equals(s.Status, "active", StringComparison.OrdinalIgnoreCase));

    public string AdminTodayRequestsText => AdminStats is { } s ? s.TodayRequests.ToString("N0", CultureInfo.InvariantCulture) : "—";
    public string AdminTodayTokensText => AdminStats is { } s ? Sub2Formatting.FormatTokens(s.TodayTokens) : "—";
    public string AdminTodayCostText => AdminStats is { } s ? Sub2Formatting.FormatUsdCompact(s.TodayActualCost) : "—";
    public string AdminAccountHealthText => AdminStats is { } s
        ? $"{s.NormalAccounts} / {s.TotalAccounts}"
        : $"{Accounts.Count(a => a.Info.Status == "active")} / {Accounts.Count}";
    public string AdminRpmText => AdminStats is { } s ? $"{s.Rpm:0.#} RPM" : "—";
    public string AdminTpmText => AdminStats is { } s ? $"{Sub2Formatting.FormatTokens((long)s.Tpm)} TPM" : "—";
    public string AdminAccountCostSubText => AdminStats is { } s ? $"账号成本 {Sub2Formatting.FormatUsdCompact(s.TodayAccountCost)}" : "今日计费";
    public string AdminProblemSubText => AdminStats is { } s && s.ProblemAccounts > 0
        ? $"异常 {s.ErrorAccounts} · 限流 {s.RateLimitAccounts} · 过载 {s.OverloadAccounts}"
        : "全部运行正常";

    public string HeroSummary => IsScoped ? $"{Accounts.Count} 个账号 · 5h / 7d 额度" : IsAdmin
        ? $"{AccountIdentityText} · 全站账号 {AdminAccountHealthText} · 已选 {SelectedCount} 个 · 轮播 {RotatingCount} 个"
        : $"{AccountIdentityText} · 余额 {BalanceText} · 活跃订阅 {ActiveSubscriptionsCount} · 活跃密钥 {ActiveKeysText}";

    public string LastRefreshText
    {
        get
        {
            var latest = new[]
            {
                Accounts.Select(a => a.Usage?.FetchedAt).Where(t => t.HasValue).DefaultIfEmpty().Max(),
                Profile?.FetchedAt,
                AdminStats?.FetchedAt,
                UserStats?.FetchedAt
            }.Where(t => t.HasValue).DefaultIfEmpty().Max();
            return latest is { } time ? time.ToLocalTime().ToString("HH:mm:ss") : "尚未刷新";
        }
    }

    // 普通用户任务栏 / 悬停摘要属性
    public Sub2SubscriptionItem? PrimaryActiveSubscription =>
        MySubscriptions.Where(s => string.Equals(s.Status, "active", StringComparison.OrdinalIgnoreCase))
            .OrderBy(s => s.TightestRemainingPercent ?? 101d)
            .ThenBy(s => s.DaysRemaining ?? int.MaxValue)
            .FirstOrDefault();

    public bool HasUserTaskbarValue => IsUser && IsLoggedIn &&
        ((!_balanceDisabled && Profile?.Balance is not null) || PrimaryActiveSubscription?.TightestRemainingPercent is not null);
    public string UserTaskbarTitle => IsDemo && !DisplayTitle.StartsWith("示例", StringComparison.Ordinal)
        ? "示例 · " + DisplayTitle
        : DisplayTitle;
    public double? UserTaskbarPercent => PrimaryActiveSubscription?.TightestRemainingPercent;
    public string UserTaskbarPrimaryText => !_balanceDisabled && Profile?.Balance is { } bal
        ? Sub2Formatting.FormatUsd(bal)
        : PrimaryActiveSubscription?.TightestRemainingPercent is { } pct
            ? $"{pct:0}%"
            : "—";
    public string UserTaskbarQuotaLabel => !_balanceDisabled && Profile?.Balance is not null ? "账户余额" : "订阅剩余";
    public string UserTaskbarMetaText
    {
        get
        {
            if (PrimaryActiveSubscription is { } sub)
            {
                var remain = sub.TightestRemainingPercent is { } pct ? $"剩 {pct:0}%" : sub.GroupName;
                var days = sub.DaysRemaining is { } d ? $"{d}天" : "";
                return string.IsNullOrEmpty(days) ? $"{sub.GroupName} · {remain}" : $"{sub.GroupName} · {remain} · {days}";
            }
            return UserStats is { } s ? $"今日 {Sub2Formatting.FormatUsdCompact(s.TodayActualCost)} · {s.TodayRequests} 次" : AccountIdentityText;
        }
    }
    public string UserHoverPrimaryValue => !_balanceDisabled && Profile?.Balance is { } bal
        ? Sub2Formatting.FormatUsd(bal)
        : PrimaryActiveSubscription?.TightestRemainingPercent is { } pct ? $"剩 {pct:0.#}%" : "—";
    public string UserHoverDetailText => UserTaskbarMetaText;
    public string UserHoverStateText => NeedsRelogin ? "需登录" : HasIssue ? "需关注" : IsLoggedIn ? "正常" : "未登录";
    public Brush UserHoverBadgeBackground => ThemeManager.Brush(HasIssue || NeedsRelogin ? "DangerBadgeBackground" : IsLoggedIn ? "GreenBadgeBackground" : "NeutralBadgeBackground");
    public Brush UserHoverBadgeForeground => ThemeManager.Brush(HasIssue || NeedsRelogin ? "DangerBrush" : IsLoggedIn ? "SuccessBrush" : "MutedBrush");

    public string DashboardTileValue => IsScoped ? $"{Accounts.Count} 个账号" : IsAdmin
        ? $"{SelectedCount} / {Accounts.Count}"
        : !_balanceDisabled && Profile?.Balance is { } bal ? Sub2Formatting.FormatUsd(bal) : $"{ActiveSubscriptionsCount} 订阅";
    public string DashboardTileDetail => IsScoped ? $"已选 {SelectedCount} · 轮播 {RotatingCount} · {Status}" : IsAdmin
        ? $"轮播 {RotatingCount} · 今日 {AdminTodayCostText} · {LastRefreshText}"
        : $"今日 {TodayCostText} ({TodayRequestsText}次) · 密钥 {ActiveKeysText} · 订阅 {ActiveSubscriptionsCount}";

    public Sub2SiteMonitor(
        Sub2SiteConfig config,
        Sub2SiteSession? session,
        bool isDemo,
        Func<int> capacityInterval,
        Func<int> usageInterval,
        Action<Sub2SiteMonitor> onStateChanged,
        Action<Sub2SiteMonitor> onSessionUpdated,
        Action<Sub2SiteMonitor> onSelectionChanged,
        HttpClient? http = null)
    {
        _testHttp = http;
        if (session is not null && (!string.Equals(session.SiteId, config.Id, StringComparison.Ordinal) ||
            !Sub2Discovery.TryNormalizeOrigin(session.Origin, out var savedOrigin, out _) ||
            !Sub2Discovery.IsSameOrigin(new Uri(config.Origin), savedOrigin)))
            session = null;

        Config = config;
        IsScoped = config.ScopedAccountIds is not null || config.ScopedAccountId is not null;
        Sub2ScopedTargets.TryRestore(config.ScopedAccountIds, config.ScopedAccountId, out var scopedIds);
        ScopedAccountIds = Array.AsReadOnly(scopedIds);
        if (IsScoped)
        {
            if (session is null || !Sub2ScopedTargets.TryRestore(session.ScopedAccountIds, session.ScopedAccountId, out var savedIds) ||
                !scopedIds.SequenceEqual(savedIds) || session.Tokens is not null ||
                !SiteClient.IsScopedAccessKeyFormat(session.ScopedAccessKey)) session = null;
            _scopedAccessKey = session?.ScopedAccessKey;
            if (config.ScopedAccountIds is null)
                config.Accounts = scopedIds.Select(id => new SelectedAccount { Id = id }).ToList();
            config.ScopedAccountId = null;
            config.ScopedAccountIds = scopedIds;
        }
        else if (session?.ScopedAccessKey is not null || session?.ScopedAccountId is not null || session?.ScopedAccountIds is not null) session = null;
        SiteId = config.Id;
        IsDemo = isDemo;
        _capacityInterval = capacityInterval;
        _usageInterval = usageInterval;
        _onStateChanged = onStateChanged;
        _onSessionUpdated = onSessionUpdated;
        _onSelectionChanged = onSelectionChanged;
        _siteName = string.IsNullOrWhiteSpace(config.DisplayName) ? new Uri(config.Origin).Host : config.DisplayName;
        _siteVersion = session?.SiteVersion ?? "";
        _email = session?.Email ?? "";
        _username = session?.Username ?? "";
        _userId = session?.UserId ?? 0;
        _role = IsScoped ? Sub2Role.Unknown : session?.Role ?? Sub2Role.Unknown;

        _client = new SiteClient(new Uri(config.Origin), http);
        if (session is not null) _client.SetTokens(session.Tokens);
        _client.TokensChanged += OnClientTokensChanged;

        AccountsView = new ListCollectionView(Accounts)
        {
            CustomSort = Comparer<AccountRow>.Create(CompareAccountListRows),
            Filter = item => item is AccountRow row && MatchesAccount(row)
        };

        if (IsScoped)
            foreach (var id in ScopedAccountIds)
                AddAccountRow(new AccountInfo(id, $"账号 #{id}", "", "", ""), Config.Accounts.Find(a => a.Id == id));
        else
            foreach (var selected in Config.Accounts)
                AddAccountRow(new AccountInfo(selected.Id, $"账号 #{selected.Id}", "openai", "oauth", ""), selected);
        SyncSelectedAccounts();
        ApiEndpoints.Add(new Sub2ApiEndpoint("默认", Origin.ToString(), true));

        if (_role == Sub2Role.User) _activeTab = Sub2SubTab.MySubscriptions;
    }

    public Sub2SiteSession? ExportSession() =>
        IsScoped && _scopedAccessKey is { } key
            ? new Sub2SiteSession(SiteId, Origin.ToString(), DisplayTitle, _siteVersion, null,
                ScopedAccessKey: key, ScopedAccountIds: [.. ScopedAccountIds])
            : _client.Tokens is { } tokens
            ? new Sub2SiteSession(SiteId, Origin.ToString(), DisplayTitle, _siteVersion, tokens, _userId, _email, _username, _role)
            : null;

    public void ApplyPublicInfo(Sub2PublicSiteInfo info)
    {
        if (!Sub2Discovery.IsSameOrigin(Origin, info.Origin))
            throw new ArgumentException("站点公开信息与当前来源不一致。", nameof(info));

        if (!string.IsNullOrWhiteSpace(info.SiteName))
        {
            SiteName = info.SiteName.Trim();
            Config.DisplayName = SiteName;
        }
        if (!string.IsNullOrWhiteSpace(info.Version)) SiteVersion = info.Version.Trim();
        _subscriptionEnabled = info.SubscriptionEnabled;
        _balanceDisabled = info.PaymentBalanceDisabled;
        _publicInfo = info;
        if (IsScoped) return;
        var endpoints = new List<Sub2ApiEndpoint> { new("默认", info.EffectiveApiBaseUrl, true) };
        if (info.CustomEndpoints is not null)
        {
            foreach (var ep in info.CustomEndpoints)
            {
                if (!endpoints.Any(existing => string.Equals(existing.Url, ep.Url, StringComparison.OrdinalIgnoreCase)))
                    endpoints.Add(ep);
            }
        }
        ReplaceCollection(ApiEndpoints, endpoints);
        if (!IsAdmin && !_subscriptionEnabled && ActiveTab == Sub2SubTab.MySubscriptions)
            ActiveTab = Sub2SubTab.ApiKeys;
        NotifyMetricsChanged();
    }

    public async Task AcceptSessionAsync(SessionTokens tokens, Sub2UserProfile? knownProfile = null, Sub2PublicSiteInfo? publicInfo = null)
    {
        if (_disposed || _changingSession || IsScoped) return;
        if (publicInfo is not null && !Sub2Discovery.IsSameOrigin(Origin, publicInfo.Origin))
            throw new ArgumentException("登录会话与当前站点不一致。", nameof(publicInfo));

        _changingSession = true;
        try
        {
            await CancelRequestsAsync();
            if (_disposed) return;
            _client.SetTokens(null);
            ClearAccountState();
            _publicInfo = null;
            if (publicInfo is not null) ApplyPublicInfo(publicInfo);
            _client.SetTokens(tokens);
            if (knownProfile is not null) ApplyProfile(knownProfile);
            Status = "正在核对登录状态…";
            _onSessionUpdated(this);
            NotifyAuthChanged();
            _onStateChanged(this);
        }
        finally { _changingSession = false; }
        await RefreshCoreAsync(forceUsage: true);
    }

    internal async Task AcceptScopedSessionAsync(Sub2PublicSiteInfo verifiedSite, string key, IReadOnlyDictionary<long, AccountUsage> usages)
    {
        if (_disposed || _changingSession || !IsScoped) return;
        if (ScopedAccountIds.Count != usages.Count || ScopedAccountIds.Any(id => !usages.ContainsKey(id)) ||
            !SiteClient.IsScopedAccessKeyFormat(key) ||
            !Sub2Discovery.IsSameOrigin(Origin, verifiedSite.Origin))
            throw new ArgumentException("密钥连接与当前监控不一致。", nameof(verifiedSite));
        _changingSession = true;
        try
        {
            await CancelRequestsAsync();
            if (_disposed) return;
            ClearAccountState();
            ApplyPublicInfo(verifiedSite);
            _scopedAccessKey = key;
            foreach (var row in Accounts) row.SetUsage(usages[row.Id]);
            CompleteScopedRefresh(Accounts.Count(row => row.Usage?.HasData == true));
            _onSessionUpdated(this);
            NotifyAuthChanged();
            NotifyMetricsChanged();
            _onStateChanged(this);
        }
        finally { _changingSession = false; }
    }

    public async Task LogoutAsync()
    {
        if (_disposed || _changingSession) return;
        _changingSession = true;
        try
        {
            await CancelRequestsAsync();
            if (_disposed) return;
            if (!IsScoped && _publicInfo is not null) await _client.LogoutAsync(_sessionCts.Token);
            if (_disposed) return;
            _client.SetTokens(null);
            _scopedAccessKey = null;
            ClearAccountState();
            Status = IsScoped ? "已清除本机保存的密钥。" : "已退出本机登录。";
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
        _nextUsage = _nextCapacity = DateTimeOffset.MinValue;
        _scopedRetryUntil = DateTimeOffset.MinValue;
        Profile = null;
        UserStats = null;
        _userId = 0;
        _email = _username = "";
        SubTabError = "";
        if (IsScoped)
            foreach (var row in Accounts) row.ClearUsage();
        else
            ClearAdminState();
        ApiKeys.Clear(); MySubscriptions.Clear(); MyUsageLogs.Clear();
        _keysPage = _keysTotalPages = _usagePage = _usageTotalPages = 1;
        _keysTotal = _usageTotal = 0;
        ResetLazyFlags();
        Role = Sub2Role.Unknown;
        ActiveTab = _subscriptionEnabled ? Sub2SubTab.MySubscriptions : Sub2SubTab.ApiKeys;
        Changed(nameof(AccountIdentityText));
        NotifyMetricsChanged();
        NotifyPagingChanged();
    }

    private void ClearAdminState()
    {
        AdminStats = null;
        foreach (var row in Accounts) row.PropertyChanged -= AccountRowChanged;
        Accounts.Clear(); SelectedAccounts.Clear();
        PlatformFilter = "全部平台";
        ReplaceCollection(PlatformFilters, [PlatformFilter]);
        AdminUsers.Clear(); AdminGroups.Clear(); AdminSubscriptions.Clear();
        _usersPage = _usersTotalPages = _groupsPage = _groupsTotalPages = _subsPage = _subsTotalPages = 1;
        _usersTotal = _groupsTotal = _subsTotal = 0;
        _usersLoaded = _groupsLoaded = _subsLoaded = false;
    }

    public bool IsDueForBackgroundRefresh(DateTimeOffset now) =>
        !_disposed && !_changingSession && !IsDemo && IsLoggedIn && _coreRefresh.IsCompleted && now >= _nextCapacity && now >= _scopedRetryUntil;

    public Task RefreshCoreAsync(bool forceUsage = false)
    {
        if (_disposed || _changingSession || _sessionCts.IsCancellationRequested || !_coreRefresh.IsCompleted) return _coreRefresh;
        if (!IsLoggedIn || IsDemo)
        {
            NotifyMetricsChanged();
            _onStateChanged(this);
            return Task.CompletedTask;
        }
        if (IsScoped && DateTimeOffset.UtcNow < _scopedRetryUntil) return Task.CompletedTask;
        var dueUsage = forceUsage || DateTimeOffset.UtcNow >= _nextUsage;
        _coreRefresh = RunCoreRefreshAsync(dueUsage, _sessionCts.Token);
        return _coreRefresh;
    }

    public Task RefreshActiveSubTabAsync(bool resetPage = false)
    {
        if (_disposed || _changingSession || IsScoped || _sessionCts.IsCancellationRequested || _publicInfo is null || Profile is null || !IsLoggedIn) return Task.CompletedTask;
        if (ActiveTab == Sub2SubTab.Accounts) return RefreshCoreAsync(forceUsage: true);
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
        if (!IsLoggedIn || IsDemo || IsScoped) return Task.CompletedTask;
        var loaded = ActiveTab switch
        {
            Sub2SubTab.Accounts => true,
            Sub2SubTab.Users => _usersLoaded,
            Sub2SubTab.Groups => _groupsLoaded,
            Sub2SubTab.Subscriptions => _subsLoaded,
            Sub2SubTab.ApiKeys => _keysLoaded,
            Sub2SubTab.MySubscriptions => _mySubsLoaded,
            Sub2SubTab.Usage => _usageLoaded,
            _ => true
        };
        return loaded ? Task.CompletedTask : RefreshActiveSubTabAsync();
    }

    public Task NavigateSubTabPageAsync(int delta)
    {
        switch (ActiveTab)
        {
            case Sub2SubTab.Users: _usersPage = Math.Clamp(_usersPage + delta, 1, _usersTotalPages); break;
            case Sub2SubTab.Groups: _groupsPage = Math.Clamp(_groupsPage + delta, 1, _groupsTotalPages); break;
            case Sub2SubTab.Subscriptions: _subsPage = Math.Clamp(_subsPage + delta, 1, _subsTotalPages); break;
            case Sub2SubTab.ApiKeys: _keysPage = Math.Clamp(_keysPage + delta, 1, _keysTotalPages); break;
            case Sub2SubTab.Usage: _usagePage = Math.Clamp(_usagePage + delta, 1, _usageTotalPages); break;
            default: return Task.CompletedTask;
        }
        return RefreshActiveSubTabAsync();
    }

    public void ResetRefreshSchedule()
    {
        _nextCapacity = DateTimeOffset.MinValue;
        _nextUsage = DateTimeOffset.MinValue;
    }

    public void RefreshCountdowns()
    {
        foreach (var row in IsScoped ? Accounts : SelectedAccounts) row.RefreshCountdown();
    }

    public void RefreshPresentation()
    {
        foreach (var row in Accounts) row.RefreshPresentation();
        NotifyMetricsChanged();
    }

    public void BeginAliasEdit() => _aliasEditDepth++;
    public void EndAliasEdit()
    {
        if (_aliasEditDepth > 0) _aliasEditDepth--;
        if (_aliasEditDepth == 0) RefreshAccountFilter();
    }

    private async Task RunCoreRefreshAsync(bool usageDue, CancellationToken ct)
    {
        IsBusy = true;
        try
        {
            // 首次同步公开站点配置（获取最新名称、版本与 api_base_url / custom_endpoints）
            if (_publicInfo is null)
            {
                var info = await Sub2Discovery.ProbeAsync(Origin, _testHttp, ct);
                ct.ThrowIfCancellationRequested();
                ApplyPublicInfo(info);
            }

            if (IsScoped)
            {
                await RefreshScopedAccountsAsync(ct);
                return;
            }

            // 首次或周期性核对当前身份与角色
            if (Profile is null || Role == Sub2Role.Unknown || usageDue)
            {
                var me = await _client.GetCurrentUserAsync(ct);
                ct.ThrowIfCancellationRequested();
                if (ApplyProfile(me)) _onSessionUpdated(this);
                usageDue |= DateTimeOffset.UtcNow >= _nextUsage;
            }

            if (IsAdmin)
            {
                var accounts = await _client.ListAccountsAsync(openAiOAuthOnly: false, ct);
                ct.ThrowIfCancellationRequested();
                ReconcileAccounts(accounts);
                _failures = 0;
                _nextCapacity = DateTimeOffset.UtcNow.AddSeconds(_capacityInterval());

                if (usageDue)
                {
                    await TryFetchAdminAndUserSummariesAsync(ct);
                    foreach (var row in Accounts.Where(a => a.Selected && a.Available).ToArray())
                    {
                        try
                        {
                            var usage = await _client.GetUsageAsync(row.Id, ct);
                            ct.ThrowIfCancellationRequested();
                            row.SetUsage(usage);
                        }
                        catch (ApiException ex) when (ex.StatusCode is 400 or 404 && !row.SupportsQuotaWindows)
                        {
                            // 非 OAuth/无 5h-7d 周期窗口的平台账号不报错，保留清晰状态
                            row.ClearUsage();
                        }
                        catch (ApiException ex) when (!ex.RequiresLogin && ex.StatusCode is not (403 or 429))
                        {
                            row.SetFailure(ex.Message);
                        }
                        catch (HttpRequestException) { row.SetFailure("网络连接失败，保留上次额度。"); }
                        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { row.SetFailure("查询超时，保留上次额度。"); }
                    }
                    _nextUsage = DateTimeOffset.UtcNow.AddSeconds(_usageInterval());
                }
                Status = $"更新于 {DateTime.Now:HH:mm:ss} · 账号容量 {_capacityInterval()}s / 额度 {_usageInterval()}s";
            }
            else
            {
                // 普通用户：仅按额度周期刷新个人资料、用量统计与我的订阅进度，避免高频触发重查询限流
                await TryFetchUserSummariesAsync(ct);
                _failures = 0;
                var interval = _usageInterval();
                _nextCapacity = DateTimeOffset.UtcNow.AddSeconds(interval);
                _nextUsage = _nextCapacity;
                Status = $"更新于 {DateTime.Now:HH:mm:ss} · 每 {interval} 秒自动同步";
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or TaskCanceledException)
        {
            if (ct.IsCancellationRequested) return;
            var error = ex as ApiException;
            var message = error?.Message ?? "网络连接失败，稍后自动重试。";
            if (_publicInfo is not null && IsScoped && error?.StatusCode is 401 or 403)
            {
                _authBlocked = true;
                foreach (var row in Accounts) row.ClearUsage();
                NotifyAuthChanged();
            }
            else if (_publicInfo is not null && error?.RequiresLogin == true)
            {
                _authBlocked = true;
                NotifyAuthChanged();
            }
            else if (error?.StatusCode == 403 && _publicInfo is not null && IsAdmin)
            {
                // 若账号被降级为普通用户，重新探测 /auth/me 自动切换视图
                try
                {
                    var me = await _client.GetCurrentUserAsync(ct);
                    ct.ThrowIfCancellationRequested();
                    if (ApplyProfile(me)) _onSessionUpdated(this);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
                catch (ApiException profileError) when (profileError.RequiresLogin) { _authBlocked = true; NotifyAuthChanged(); }
                catch (Exception profileError) when (profileError is ApiException or HttpRequestException or TaskCanceledException) { }
            }
            var delay = error?.RetryAfter ?? NextFailureDelay();
            _nextCapacity = DateTimeOffset.UtcNow.Add(delay < TimeSpan.FromSeconds(5) ? TimeSpan.FromSeconds(5) : delay);
            if (IsScoped && error?.StatusCode == 429) _scopedRetryUntil = _nextCapacity;
            foreach (var row in Accounts)
            {
                row.UpdateInfo(row.Info, row.Available, false);
                if (row.Selected || IsScoped) row.SetFailure(message);
            }
            Status = message;
        }
        finally
        {
            IsBusy = false;
            SyncSelectedAccounts();
            NotifyMetricsChanged();
            RefreshAccountFilter();
            _onStateChanged(this);
        }
    }

    private async Task RefreshScopedAccountsAsync(CancellationToken ct)
    {
        var withData = 0;
        var denied = 0;
        for (var i = 0; i < Accounts.Count; i++)
        {
            var row = Accounts[i];
            try
            {
                var usage = await _client.GetScopedUsageAsync(_publicInfo!, row.Id, _scopedAccessKey!, ct);
                ct.ThrowIfCancellationRequested();
                row.SetUsage(usage);
                if (usage.HasData) withData++;
            }
            catch (ApiException ex) when (ex.StatusCode is not (401 or 403 or 429))
            {
                ct.ThrowIfCancellationRequested();
                if (ex.StatusCode == 404)
                {
                    row.ClearUsage();
                    denied++;
                }
                row.SetFailure(ex.Message);
            }
            catch (ApiException ex) when (ex.StatusCode == 429)
            {
                ct.ThrowIfCancellationRequested();
                DeferScopedRefresh(i, ex.Message, ex.RetryAfter ?? TimeSpan.FromSeconds(30), rateLimited: true);
                return;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
            {
                ct.ThrowIfCancellationRequested();
                var message = ex is OperationCanceledException ? "查询超时，稍后重试。" : "网络连接失败，稍后重试。";
                DeferScopedRefresh(i, message, NextFailureDelay(), rateLimited: false);
                return;
            }
        }
        if (denied == Accounts.Count && denied > 0)
        {
            _authBlocked = true;
            NotifyAuthChanged();
            Status = "这些账号都不可查，请核对账号 ID 和密钥权限。";
            return;
        }
        CompleteScopedRefresh(withData);
    }

    private TimeSpan NextFailureDelay() =>
        TimeSpan.FromSeconds(Math.Min(300, 5 * Math.Pow(2, Math.Min(++_failures, 6))));

    private void DeferScopedRefresh(int firstPendingRow, string message, TimeSpan delay, bool rateLimited)
    {
        _nextCapacity = DateTimeOffset.UtcNow.Add(delay < TimeSpan.FromSeconds(5) ? TimeSpan.FromSeconds(5) : delay);
        if (rateLimited) _scopedRetryUntil = _nextCapacity;
        for (var i = firstPendingRow; i < Accounts.Count; i++) Accounts[i].SetFailure(message);
        Status = message;
    }

    private void CompleteScopedRefresh(int accountsWithData)
    {
        _failures = 0;
        _scopedRetryUntil = DateTimeOffset.MinValue;
        _nextCapacity = _nextUsage = DateTimeOffset.UtcNow.AddSeconds(_usageInterval());
        Status = Accounts.Any(row => row.IsStale)
            ? $"已读到 {accountsWithData} / {Accounts.Count} 个账号的额度，请查看各行状态。"
            : accountsWithData > 0 ? $"更新于 {DateTime.Now:HH:mm:ss}" : "站点暂未返回 5h / 7d 额度。";
    }

    private async Task TryFetchAdminAndUserSummariesAsync(CancellationToken ct)
    {
        try
        {
            var stats = await _client.GetAdminDashboardStatsAsync(ct);
            ct.ThrowIfCancellationRequested();
            AdminStats = stats;
        }
        catch (ApiException ex) when (ex.StatusCode is 404 or 403) { }
        await TryFetchUserSummariesAsync(ct);
    }

    private async Task TryFetchUserSummariesAsync(CancellationToken ct)
    {
        try
        {
            var stats = await _client.GetUserDashboardStatsAsync(ct);
            ct.ThrowIfCancellationRequested();
            UserStats = stats;
        }
        catch (ApiException ex) when (ex.StatusCode is 404 or 403) { }
        if (_subscriptionEnabled)
        {
            try
            {
                var subs = await _client.ListMySubscriptionsAsync(ct);
                ct.ThrowIfCancellationRequested();
                ReplaceCollection(MySubscriptions, subs);
                _mySubsLoaded = true;
            }
            catch (ApiException ex) when (ex.StatusCode is 404 or 403) { }
        }
        if (!IsAdmin && !_keysLoaded && !IsSubTabBusy)
        {
            try
            {
                var keys = await _client.ListApiKeysAsync(1, 20, null, null, ct);
                ct.ThrowIfCancellationRequested();
                ReplaceCollection(ApiKeys, keys.Items);
                _keysTotal = keys.Total; _keysPage = keys.Page; _keysTotalPages = keys.TotalPages;
                _keysLoaded = true;
            }
            catch (ApiException ex) when (ex.StatusCode is 404 or 403) { }
        }
    }

    private async Task RunSubTabRefreshAsync(Sub2SubTab tab, CancellationTokenSource linked, CancellationTokenSource pageRequest)
    {
        IsSubTabBusy = true;
        SubTabError = "";
        NotifyPagingChanged();
        try
        {
            var ct = linked.Token;
            switch (tab)
            {
                case Sub2SubTab.Users:
                    var users = await _client.ListAdminUsersAsync(_usersPage, 20, _usersSearch, null, null, ct);
                    ct.ThrowIfCancellationRequested();
                    ReplaceCollection(AdminUsers, users.Items);
                    _usersPage = users.Page; _usersTotalPages = users.TotalPages; _usersTotal = users.Total;
                    _usersLoaded = true;
                    break;
                case Sub2SubTab.Groups:
                    var groups = await _client.ListAdminGroupsAsync(_groupsPage, 20, _groupsSearch, null, null, ct);
                    ct.ThrowIfCancellationRequested();
                    ReplaceCollection(AdminGroups, groups.Items);
                    _groupsPage = groups.Page; _groupsTotalPages = groups.TotalPages; _groupsTotal = groups.Total;
                    _groupsLoaded = true;
                    break;
                case Sub2SubTab.Subscriptions:
                    var adminSubs = await _client.ListAdminSubscriptionsAsync(_subsPage, 20, null, null, ct);
                    ct.ThrowIfCancellationRequested();
                    ReplaceCollection(AdminSubscriptions, adminSubs.Items);
                    _subsPage = adminSubs.Page; _subsTotalPages = adminSubs.TotalPages; _subsTotal = adminSubs.Total;
                    _subsLoaded = true;
                    break;
                case Sub2SubTab.ApiKeys:
                    var keys = await _client.ListApiKeysAsync(_keysPage, 20, _keysSearch, null, ct);
                    ct.ThrowIfCancellationRequested();
                    ReplaceCollection(ApiKeys, keys.Items);
                    _keysPage = keys.Page; _keysTotalPages = keys.TotalPages; _keysTotal = keys.Total;
                    _keysLoaded = true;
                    break;
                case Sub2SubTab.MySubscriptions:
                    var mySubs = await _client.ListMySubscriptionsAsync(ct);
                    ct.ThrowIfCancellationRequested();
                    ReplaceCollection(MySubscriptions, mySubs);
                    _mySubsLoaded = true;
                    break;
                case Sub2SubTab.Usage:
                    var logs = await _client.ListMyUsageAsync(_usagePage, 20, _usageModelFilter, null, ct);
                    ct.ThrowIfCancellationRequested();
                    ReplaceCollection(MyUsageLogs, logs.Items);
                    _usagePage = logs.Page; _usageTotalPages = logs.TotalPages; _usageTotal = logs.Total;
                    _usageLoaded = true;
                    break;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is ApiException or HttpRequestException or TaskCanceledException)
        {
            if (linked.IsCancellationRequested) return;
            if (ex is ApiException api && api.StatusCode == 401)
            {
                _authBlocked = true;
                NotifyAuthChanged();
            }
            SubTabError = ex is ApiException a ? a.Message : "读取列表失败，请稍后重试。";
        }
        finally
        {
            linked.Dispose();
            if (ReferenceEquals(pageRequest, _subTabCts))
            {
                IsSubTabBusy = false;
                NotifyPagingChanged();
            }
            NotifyMetricsChanged();
            _onStateChanged(this);
        }
    }

    private bool ApplyProfile(Sub2UserProfile profile)
    {
        var changed = profile.Role != _role || profile.Id != _userId || profile.Email != _email;
        var previousRole = Role;
        if (_userId != 0 && _userId != profile.Id)
        {
            _subTabCts.Cancel();
            ClearAccountState();
        }
        else if (IsAdmin && profile.Role != Sub2Role.Admin)
        {
            _subTabCts.Cancel();
            ClearAdminState();
        }
        Profile = profile;
        _userId = profile.Id;
        _email = profile.Email;
        _username = profile.Username;
        Role = profile.Role;
        if (IsAdmin && previousRole != Role) ActiveTab = Sub2SubTab.Accounts;
        if (Role == Sub2Role.User && ActiveTab is Sub2SubTab.Accounts or Sub2SubTab.Users or Sub2SubTab.Groups or Sub2SubTab.Subscriptions)
            ActiveTab = _subscriptionEnabled ? Sub2SubTab.MySubscriptions : Sub2SubTab.ApiKeys;
        Changed(nameof(AccountIdentityText));
        NotifyMetricsChanged();
        return changed;
    }

    private void ReconcileAccounts(IReadOnlyList<AccountInfo> info)
    {
        _reconciling = true;
        try
        {
            var live = info.ToDictionary(a => a.Id);
            foreach (var row in Accounts.ToArray())
            {
                if (live.Remove(row.Id, out var account)) row.UpdateInfo(account, true, true);
                else if (row.Selected) row.UpdateInfo(row.Info, false, false);
                else { row.PropertyChanged -= AccountRowChanged; Accounts.Remove(row); }
            }
            foreach (var account in live.Values)
                AddAccountRow(account, Config.Accounts.Find(s => s.Id == account.Id));

            var platforms = new List<string> { "全部平台" };
            platforms.AddRange(Accounts.Select(a => a.PlatformText).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct().OrderBy(p => p));
            ReplaceCollection(PlatformFilters, platforms);
            if (!PlatformFilters.Contains(_platformFilter)) PlatformFilter = "全部平台";
        }
        finally { _reconciling = false; }
    }

    private void AddAccountRow(AccountInfo info, SelectedAccount? preference)
    {
        var row = new AccountRow(info)
        {
            SiteId = SiteId,
            SiteName = DisplayTitle,
            AccountListSourceOrder = _nextAccountSourceOrder++,
            PinnedInAccountList = preference is not null,
            IsScopedQuota = IsScoped,
            Selected = preference is not null,
            Alias = preference?.Alias ?? ""
        };
        row.UpdateInfo(info, true, IsDemo);
        row.PropertyChanged += AccountRowChanged;
        Accounts.Add(row);
    }

    private void AccountRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_reconciling || e.PropertyName is not (nameof(AccountRow.Selected) or nameof(AccountRow.Alias))) return;
        var order = Config.Accounts.Select(a => a.Id).ToList();
        Config.Accounts = Accounts.Where(a => a.Selected)
            .OrderBy(a => order.IndexOf(a.Id) is var n && n >= 0 ? n : int.MaxValue)
            .Select(a => new SelectedAccount { Id = a.Id, Alias = a.Alias }).ToList();
        _nextUsage = DateTimeOffset.MinValue;
        SyncSelectedAccounts();
        NotifyMetricsChanged();
        RefreshAccountFilter();
        _onSelectionChanged(this);
        _onStateChanged(this);
    }

    private void SyncSelectedAccounts()
    {
        var desired = Accounts.Where(a => a.Selected).OrderBy(a => Config.Accounts.FindIndex(s => s.Id == a.Id)).ToArray();
        for (var i = 0; i < desired.Length; i++)
        {
            if (i < SelectedAccounts.Count && ReferenceEquals(SelectedAccounts[i], desired[i])) continue;
            var existing = SelectedAccounts.IndexOf(desired[i]);
            if (existing >= 0) SelectedAccounts.Move(existing, i);
            else SelectedAccounts.Insert(i, desired[i]);
        }
        while (SelectedAccounts.Count > desired.Length) SelectedAccounts.RemoveAt(SelectedAccounts.Count - 1);
    }

    private bool MatchesAccount(AccountRow row)
    {
        var query = Search.Trim();
        var textMatch = query.Length == 0 || $"{row.Name} {row.Alias} {row.Id} {row.Groups} {row.PlatformText}".Contains(query, StringComparison.OrdinalIgnoreCase);
        var platformMatch = _platformFilter == "全部平台" || string.Equals(row.PlatformText, _platformFilter, StringComparison.OrdinalIgnoreCase);
        var statusMatch = Filter switch
        {
            "已选账号" => row.Selected,
            "容量非零" => row.Info.CurrentConcurrency > 0,
            "正在轮播" => Config.ShowInTaskbar && row.Eligible,
            "异常/限流" => !row.Available || row.Info.Status is "error" or "disabled" or "rate_limited" or "overloaded" || row.IsLowQuota || (IsScoped && row.IsStale),
            _ => true
        };
        return textMatch && platformMatch && statusMatch;
    }

    internal void PrioritizeSelectedAccounts()
    {
        _refreshAccountOrder = true;
        RefreshAccountFilter();
    }

    private int CompareAccountListRows(AccountRow? left, AccountRow? right)
    {
        if (left is null || right is null) return left is null ? (right is null ? 0 : -1) : 1;
        var pinnedOrder = right.PinnedInAccountList.CompareTo(left.PinnedInAccountList);
        if (pinnedOrder != 0) return pinnedOrder;
        var sourceOrder = left.AccountListSourceOrder.CompareTo(right.AccountListSourceOrder);
        return sourceOrder != 0 ? sourceOrder : Accounts.IndexOf(left).CompareTo(Accounts.IndexOf(right));
    }

    public void RefreshAccountFilter()
    {
        if (_aliasEditDepth > 0) return;
        if (_refreshAccountOrder)
        {
            // 切回账号管理或点击刷新时更新置顶状态，勾选和后台刷新不改变排序。
            foreach (var row in Accounts) row.PinnedInAccountList = row.Selected;
            _refreshAccountOrder = false;
        }
        var ordered = Accounts.Where(row => row.PinnedInAccountList)
            .Concat(Accounts.Where(row => !row.PinnedInAccountList));
        if (!AccountsView.Cast<AccountRow>().SequenceEqual(ordered.Where(MatchesAccount)))
            AccountsView.Refresh();
    }

    private void ResetLazyFlags() =>
        _usersLoaded = _groupsLoaded = _subsLoaded = _keysLoaded = _mySubsLoaded = _usageLoaded = false;

    private void ResetCurrentSubTabPage()
    {
        switch (ActiveTab)
        {
            case Sub2SubTab.Users: _usersPage = 1; break;
            case Sub2SubTab.Groups: _groupsPage = 1; break;
            case Sub2SubTab.Subscriptions: _subsPage = 1; break;
            case Sub2SubTab.ApiKeys: _keysPage = 1; break;
            case Sub2SubTab.Usage: _usagePage = 1; break;
        }
    }

    private void OnClientTokensChanged(SessionTokens tokens) => _onSessionUpdated(this);

    private void NotifyAuthChanged()
    {
        Changed(nameof(HasSession)); Changed(nameof(IsLoggedIn)); Changed(nameof(NeedsRelogin));
        Changed(nameof(ShowLoginAction)); Changed(nameof(ShowReloginAction)); Changed(nameof(ShowLogoutAction));
        Changed(nameof(ShowPasswordLoginAction)); Changed(nameof(ShowPasswordReloginAction)); Changed(nameof(ScopedConnectText));
        Changed(nameof(CanLogout)); Changed(nameof(AuthStateKey)); Changed(nameof(ConnectionText));
        Changed(nameof(StatusDotBrush));
    }

    private void NotifyRoleChanged()
    {
        Changed(nameof(IsAdmin)); Changed(nameof(IsUser)); Changed(nameof(RoleBadgeText));
        Changed(nameof(DisplayModeText));
        Changed(nameof(WebPortalUrl)); Changed(nameof(HeroSummary));
    }

    private void NotifyPagingChanged()
    {
        Changed(nameof(UsersPage)); Changed(nameof(UsersTotalPages)); Changed(nameof(UsersPageText)); Changed(nameof(CanUsersPrev)); Changed(nameof(CanUsersNext));
        Changed(nameof(GroupsPage)); Changed(nameof(GroupsTotalPages)); Changed(nameof(GroupsPageText)); Changed(nameof(CanGroupsPrev)); Changed(nameof(CanGroupsNext));
        Changed(nameof(SubsPage)); Changed(nameof(SubsTotalPages)); Changed(nameof(SubsPageText)); Changed(nameof(CanSubsPrev)); Changed(nameof(CanSubsNext));
        Changed(nameof(KeysPage)); Changed(nameof(KeysTotalPages)); Changed(nameof(KeysPageText)); Changed(nameof(CanKeysPrev)); Changed(nameof(CanKeysNext));
        Changed(nameof(UsagePage)); Changed(nameof(UsageTotalPages)); Changed(nameof(UsagePageText)); Changed(nameof(CanUsagePrev)); Changed(nameof(CanUsageNext));
    }

    private void NotifyMetricsChanged()
    {
        Changed(nameof(SelectedCount)); Changed(nameof(RotatingCount)); Changed(nameof(AlertCount));
        Changed(nameof(HasIssue)); Changed(nameof(StatusDotBrush)); Changed(nameof(BalanceText));
        Changed(nameof(TodayCostText)); Changed(nameof(TodayRequestsText)); Changed(nameof(TodayTokensText));
        Changed(nameof(ActiveKeysText)); Changed(nameof(ActiveSubscriptionsCount));
        Changed(nameof(AdminTodayRequestsText)); Changed(nameof(AdminTodayTokensText)); Changed(nameof(AdminTodayCostText));
        Changed(nameof(AdminAccountHealthText)); Changed(nameof(AdminRpmText)); Changed(nameof(AdminTpmText));
        Changed(nameof(AdminAccountCostSubText)); Changed(nameof(AdminProblemSubText));
        Changed(nameof(HeroSummary)); Changed(nameof(LastRefreshText));
        Changed(nameof(PrimaryActiveSubscription)); Changed(nameof(HasUserTaskbarValue));
        Changed(nameof(UserTaskbarTitle)); Changed(nameof(UserTaskbarPercent)); Changed(nameof(UserTaskbarPrimaryText));
        Changed(nameof(UserTaskbarQuotaLabel)); Changed(nameof(UserTaskbarMetaText));
        Changed(nameof(UserHoverPrimaryValue)); Changed(nameof(UserHoverDetailText)); Changed(nameof(UserHoverStateText));
        Changed(nameof(UserHoverBadgeBackground)); Changed(nameof(UserHoverBadgeForeground));
        Changed(nameof(DashboardTileValue)); Changed(nameof(DashboardTileDetail));
    }

    public async Task CancelRequestsAsync()
    {
        if (_disposed) return;
        var session = _sessionCts;
        session.Cancel();
        _subTabCts.Cancel();
        try { await Task.WhenAll(_coreRefresh, _pendingSubTabs); } catch { }
        if (_disposed || !ReferenceEquals(_sessionCts, session)) return;
        _sessionCts.Dispose(); _sessionCts = new();
        _subTabCts.Dispose(); _subTabCts = new();
        IsSubTabBusy = false;
        NotifyPagingChanged();
    }

    public static void ReplaceCollection<T>(ObservableCollection<T> target, IEnumerable<T> items)
    {
        target.Clear();
        foreach (var item in items) target.Add(item);
    }

    public void LoadDemoAdminData()
    {
        _reconciling = true;
        try
        {
            Accounts.Clear();
            SiteName = "示例站点 · 管理端";
            SiteVersion = "0.2.27";
            Config.DisplayName = SiteName;
            ApplyProfile(new Sub2UserProfile(1, "demo-admin", "admin@example.invalid", Sub2Role.Admin, 128.50m, 0m, 10, 120, "active", "standard", DateTimeOffset.UtcNow));
            AdminStats = new Sub2AdminDashboardStats(28, 3, 14, 64, 52, 6, 4, 1, 1, 0, 1284, 4820000, 14.62m, 10.40m, 42100, 520.80m, 18.4, 62400, 840, 259200, DateTimeOffset.UtcNow);
            UserStats = new Sub2UserDashboardStats(3, 2, 86, 210000, 1.42m, 1240, 3200000, 24.5m, 2.4, 6800, 720, DateTimeOffset.UtcNow);

            var examples = new[]
            {
                new AccountInfo(101, "开发主账号", "openai", "oauth", "active", 2, 10, "Business", "开发组"),
                new AccountInfo(102, "日常备用", "openai", "oauth", "active", 1, 10, "Free", "个人"),
                new AccountInfo(103, "项目测试", "openai", "oauth", "active", 0, 10, "Plus", "测试组"),
                new AccountInfo(104, "临时账号", "openai", "oauth", "inactive", 3, 10, "Business", "开发组"),
                new AccountInfo(105, "Claude Max 池", "anthropic", "oauth", "active", 2, 5, "Max", "Claude Pro"),
                new AccountInfo(106, "Gemini 通道", "gemini", "apikey", "rate_limited", 0, 8, "API", "Gemini")
            };
            Config.Accounts =
            [
                new SelectedAccount { Id = 101, Alias = "主号" },
                new SelectedAccount { Id = 102, Alias = "备用" },
                new SelectedAccount { Id = 103, Alias = "测试" }
            ];
            foreach (var info in examples)
            {
                var pref = Config.Accounts.Find(s => s.Id == info.Id);
                AddAccountRow(info, pref);
                if (info.Type == "oauth")
                {
                    Accounts.Last().SetUsage(new AccountUsage(
                        new QuotaWindow(info.Id == 102 ? 78 : info.Id == 105 ? 18 : 4, DateTimeOffset.Now.AddHours(3)),
                        new QuotaWindow(info.Id == 102 ? 91 : info.Id == 105 ? 32 : 45, DateTimeOffset.Now.AddDays(4)),
                        null, DateTimeOffset.UtcNow));
                }
            }
            ReplaceCollection(PlatformFilters, ["全部平台", "Anthropic", "Gemini", "OpenAI"]);
            ReplaceCollection(AdminUsers,
            [
                new Sub2AdminUserItem(1, "demo-admin", "admin@example.invalid", Sub2Role.Admin, "active", 128.50m, 0m, 2, 10, 120, DateTimeOffset.UtcNow.AddMinutes(-3), "站点维护者"),
                new Sub2AdminUserItem(2, "member-a", "member-a@example.invalid", Sub2Role.User, "active", 36.20m, 1.20m, 1, 5, 60, DateTimeOffset.UtcNow.AddMinutes(-12), "研发成员"),
                new Sub2AdminUserItem(3, "member-b", "member-b@example.invalid", Sub2Role.User, "disabled", 0m, 0m, 0, 2, 30, DateTimeOffset.UtcNow.AddDays(-5), "已停用测试号")
            ]);
            _usersTotal = AdminUsers.Count; _usersLoaded = true;

            ReplaceCollection(AdminGroups,
            [
                new Sub2AdminGroupItem(1, "开发组", "OpenAI 主力通道", "openai", 1.0, "standard", false, "active", 120, null, null, null, 4),
                new Sub2AdminGroupItem(2, "Claude Pro", "Anthropic 订阅组", "anthropic", 1.2, "subscription", true, "active", 60, 10m, 50m, 150m, 1),
                new Sub2AdminGroupItem(3, "Gemini", "多模态备用通道", "gemini", 0.8, "standard", false, "active", 100, null, null, null, 1)
            ]);
            _groupsTotal = AdminGroups.Count; _groupsLoaded = true;

            var demoSub = new Sub2SubscriptionItem(11, 2, "member-a", "member-a@example.invalid", 2, "Claude Pro", "anthropic", "active",
                DateTimeOffset.UtcNow.AddDays(-12), DateTimeOffset.UtcNow.AddDays(18), 18, 3.20m, 14.50m, 28.00m,
                new Sub2SubscriptionWindow(3.20m, 10m, 32, 21600),
                new Sub2SubscriptionWindow(14.50m, 50m, 29, 345600),
                new Sub2SubscriptionWindow(28.00m, 150m, 18.7, 1555200));
            ReplaceCollection(AdminSubscriptions, [demoSub]);
            _subsTotal = AdminSubscriptions.Count; _subsLoaded = true;

            ReplaceCollection(MySubscriptions, [demoSub]);
            _mySubsLoaded = true;

            ReplaceCollection(ApiEndpoints, [new Sub2ApiEndpoint("默认", Origin.ToString(), true)]);
            ReplaceCollection(ApiKeys,
            [
                new Sub2ApiKeyItem(1, "工作台主力 Key", "sk-demo-000000000000abcd", Sub2Formatting.MaskApiKey("sk-demo-000000000000abcd"),
                    "开发组", "active", 100m, 24.5m, 1, 15m, 2.1m, DateTimeOffset.UtcNow.AddHours(3), 40m, 6.4m, DateTimeOffset.UtcNow.AddHours(10), 0m, 0m, null,
                    DateTimeOffset.UtcNow.AddMinutes(-4), DateTimeOffset.UtcNow.AddDays(60)),
                new Sub2ApiKeyItem(2, "测试脚本 Key", "sk-demo-111111111111efgh", Sub2Formatting.MaskApiKey("sk-demo-111111111111efgh"),
                    "Claude Pro", "active", 20m, 17.8m, 0, 0m, 0m, null, 0m, 0m, null, 0m, 0m, null,
                    DateTimeOffset.UtcNow.AddHours(-2), DateTimeOffset.UtcNow.AddDays(5))
            ]);
            _keysTotal = ApiKeys.Count; _keysLoaded = true;

            ReplaceCollection(MyUsageLogs,
            [
                new Sub2UsageLogItem(901, "gpt-5.4", "gpt-5.4", 12400, 1850, 0, 6200, 0.042m, 0.042m, 1.0, 2340, 410, true, DateTimeOffset.UtcNow.AddMinutes(-5)),
                new Sub2UsageLogItem(902, "claude-sonnet-4", "claude-sonnet-4", 8200, 2100, 1200, 4800, 0.068m, 0.068m, 1.2, 3120, 520, true, DateTimeOffset.UtcNow.AddMinutes(-19))
            ]);
            _usageTotal = MyUsageLogs.Count; _usageLoaded = true;
            Status = "示例数据 · 已选 3 个，容量为 0 的账号不会轮播。";
        }
        finally { _reconciling = false; }
        SyncSelectedAccounts();
        NotifyAuthChanged();
        NotifyMetricsChanged();
        NotifyPagingChanged();
        RefreshAccountFilter();
    }

    public void LoadDemoUserData()
    {
        SiteName = "示例站点 · 用户端";
        SiteVersion = "0.2.27";
        Config.DisplayName = SiteName;
        ApplyProfile(new Sub2UserProfile(2, "demo-user", "user@example.invalid", Sub2Role.User, 36.50m, 0m, 5, 60, "active", "standard", DateTimeOffset.UtcNow));
        UserStats = new Sub2UserDashboardStats(2, 2, 142, 410000, 1.85m, 1920, 6800000, 31.40m, 3.2, 9500, 680, DateTimeOffset.UtcNow);
        ReplaceCollection(MySubscriptions,
        [
            new Sub2SubscriptionItem(21, 2, "demo-user", "user@example.invalid", 2, "Claude Pro 组", "anthropic", "active",
                DateTimeOffset.UtcNow.AddDays(-12), DateTimeOffset.UtcNow.AddDays(18), 18, 3.20m, 18.0m, 42.0m,
                new Sub2SubscriptionWindow(3.20m, 10m, 32, 21600),
                new Sub2SubscriptionWindow(18.0m, 50m, 36, 345600),
                new Sub2SubscriptionWindow(42.0m, 150m, 28, 1555200)),
            new Sub2SubscriptionItem(22, 2, "demo-user", "user@example.invalid", 4, "OpenAI 订阅组", "openai", "active",
                DateTimeOffset.UtcNow.AddDays(-25), DateTimeOffset.UtcNow.AddDays(3), 3, 8.60m, 32.0m, 78.0m,
                new Sub2SubscriptionWindow(8.60m, 10m, 86, 14400),
                new Sub2SubscriptionWindow(32.0m, 50m, 64, 172800),
                new Sub2SubscriptionWindow(78.0m, 120m, 65, 259200))
        ]);
        _mySubsLoaded = true;
        ReplaceCollection(ApiEndpoints, [new Sub2ApiEndpoint("默认", Origin.ToString(), true)]);
        ReplaceCollection(ApiKeys,
        [
            new Sub2ApiKeyItem(10, "IDE 专用 Key", "sk-user-0000000000001234", Sub2Formatting.MaskApiKey("sk-user-0000000000001234"),
                "Claude Pro 组", "active", 50m, 18.2m, 1, 10m, 3.2m, DateTimeOffset.UtcNow.AddHours(2), 0m, 0m, null, 0m, 0m, null,
                DateTimeOffset.UtcNow.AddMinutes(-8), null)
        ]);
        _keysTotal = ApiKeys.Count; _keysLoaded = true;
        ReplaceCollection(MyUsageLogs,
        [
            new Sub2UsageLogItem(951, "claude-opus-4", "claude-opus-4", 6500, 1400, 0, 3200, 0.095m, 0.095m, 1.0, 2900, 480, true, DateTimeOffset.UtcNow.AddMinutes(-7))
        ]);
        _usageTotal = MyUsageLogs.Count; _usageLoaded = true;
        ActiveTab = Sub2SubTab.MySubscriptions;
        Status = "示例数据 · 普通用户只读视图";
        NotifyAuthChanged();
        NotifyMetricsChanged();
        NotifyPagingChanged();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _client.TokensChanged -= OnClientTokensChanged;
        _sessionCts.Cancel(); _subTabCts.Cancel();
        _sessionCts.Dispose(); _subTabCts.Dispose();
        _client.Dispose();
    }
}
