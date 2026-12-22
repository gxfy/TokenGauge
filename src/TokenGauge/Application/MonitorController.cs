using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Threading;
using TokenGauge.Core;

namespace TokenGauge;

public sealed class MonitorController : ObservableObject, IDisposable
{
    private readonly Storage _storage;
    private readonly CreditHub? _credits;
    private readonly ObservableCollection<AccountRow> _emptyAccounts = [];
    private readonly ObservableCollection<AccountRow> _emptySelectedAccounts = [];
    private readonly ICollectionView _emptyAccountsView;
    private CreditProvider? _currentCredit;
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _save = new() { Interval = TimeSpan.FromMilliseconds(600) };
    private DateTimeOffset _nextRotation = DateTimeOffset.UtcNow.AddSeconds(5);
    private bool _disposed;
    private string _status = "可点击左侧「添加监控」接入 sub2api 或其他服务。";
    private AccountRow? _current;
    private Sub2SiteMonitor? _currentSub2UserSite;
    private NewApiSiteMonitor? _currentNewApiSite;
    private NewApiCheckinJournal _newApiCheckinJournal = new();
    private DateTimeOffset _nextAutoCheckinCheck = DateTimeOffset.MinValue;

    public MonitorSettings Settings { get; private set; }
    public bool IsDemo { get; }
    public IReadOnlyList<CreditMonitor> Credits => _credits?.Monitors ?? [];
    public CreditMonitor? CurrentCredit => _currentCredit is { } p ? _credits?[p] : null;
    public IReadOnlyList<CreditMonitor> VisibleCredits => Credits.Where(m => IsCreditHoverEnabled(m.Provider) && m.HasDisplayValue).ToArray();
    public bool HasCreditSummary => VisibleCredits.Count > 0;
    private CreditProvider[] RotatingCredits => Credits.Where(IsCreditRotationEnabled).Select(m => m.Provider).ToArray();

    // 多站点 sub2api 监控集合
    public ObservableCollection<Sub2SiteMonitor> Sub2Sites { get; } = [];
    public Sub2SiteMonitor? PrimarySub2Site => Sub2Sites.FirstOrDefault();
    public Sub2SiteMonitor? FindSub2Site(string? siteId) =>
        string.IsNullOrWhiteSpace(siteId) ? null : Sub2Sites.FirstOrDefault(s => string.Equals(s.SiteId, siteId, StringComparison.Ordinal));

    // 多站点 New-API 监控集合
    public ObservableCollection<NewApiSiteMonitor> NewApiSites { get; } = [];
    public NewApiSiteMonitor? FindNewApiSite(string? siteId) =>
        string.IsNullOrWhiteSpace(siteId) ? null : NewApiSites.FirstOrDefault(s => string.Equals(s.SiteId, siteId, StringComparison.Ordinal));

    // 动态启用的单例监控
    public bool IsMonitorEnabled(MonitorKind kind) => kind switch
    {
        MonitorKind.Sub2 => Sub2Sites.Count > 0,
        MonitorKind.NewApi => NewApiSites.Count > 0,
        _ => Settings.IsMonitorEnabled(kind)
    };
    public bool IsTraeEnabled => Settings.IsMonitorEnabled(MonitorKind.Trae);
    public bool IsWorkBuddyEnabled => Settings.IsMonitorEnabled(MonitorKind.WorkBuddy);
    public bool IsDoubaoEnabled => Settings.IsMonitorEnabled(MonitorKind.Doubao);
    public bool IsMiniMaxEnabled => Settings.IsMonitorEnabled(MonitorKind.MiniMax);
    public bool HasAnyMonitor => Sub2Sites.Count > 0 || NewApiSites.Count > 0 || (Settings.EnabledMonitors?.Count ?? 0) > 0;

    // 兼容主站点快捷访问与已有单元测试
    public ObservableCollection<AccountRow> Accounts => PrimarySub2Site?.Accounts ?? _emptyAccounts;
    public ObservableCollection<AccountRow> SelectedAccounts => PrimarySub2Site?.SelectedAccounts ?? _emptySelectedAccounts;
    public ObservableCollection<AccountRow> HoverAccounts { get; } = [];
    public ObservableCollection<Sub2SiteMonitor> HoverSub2UserSites { get; } = [];
    public ObservableCollection<NewApiSiteMonitor> HoverNewApiSites { get; } = [];
    public bool HasHoverSub2UserSites => HoverSub2UserSites.Count > 0;
    public bool HasHoverNewApiSites => HoverNewApiSites.Count > 0;
    public bool HasMultipleAdminSub2Sites => Sub2Sites.Count(s => s.IsAdmin) > 1;
    public string HoverSummary => IsAccountsHoverEnabled ? $"已选账号 · {HoverAccounts.Count}" : "任务栏监控详情";
    public string HoverEmptyText => Sub2Sites.Any(s => (s.IsAdmin || s.IsScoped) && s.HasSession)
        ? "请在主界面勾选需要查看的账号。"
        : "请先在主界面添加或登录 sub2 站点。";
    public bool HasHoverAssetRows => HasHoverSub2UserSites || HasHoverNewApiSites || HasCreditSummary;
    public bool CanShowHoverDetails => IsAccountsHoverEnabled || HasHoverAssetRows;
    public ICollectionView AccountsView => PrimarySub2Site?.AccountsView ?? _emptyAccountsView;
    public string[] Filters => PrimarySub2Site?.AccountFilters ?? ["全部账号", "已选账号", "容量非零", "正在轮播"];
    public string Status { get => _status; private set => Set(ref _status, value); }
    public bool IsBusy => Sub2Sites.Any(s => s.IsBusy) || NewApiSites.Any(s => s.IsBusy);
    public bool HasSession => PrimarySub2Site?.HasSession ?? false;
    public bool IsLoggedIn => PrimarySub2Site?.IsLoggedIn ?? false;
    public bool NeedsRelogin => PrimarySub2Site?.NeedsRelogin ?? false;
    public bool ShowLoginAction => !HasSession;
    public bool ShowReloginAction => NeedsRelogin;
    public bool ShowLogoutAction => HasSession;
    public bool CanLogout => PrimarySub2Site?.CanLogout ?? false;
    public string AuthStateKey => PrimarySub2Site?.AuthStateKey ?? "idle";
    public bool HasSub2Issue => Sub2Sites.Any(s => s.HasIssue);
    public System.Windows.Media.Brush Sub2StatusDotBrush => PrimarySub2Site?.StatusDotBrush ?? ThemeManager.Brush("MutedBrush");
    public System.Windows.Media.Brush TraeStatusDotBrush => _credits?[CreditProvider.Trae].StatusDotBrush ?? ThemeManager.Brush("MutedBrush");
    public System.Windows.Media.Brush WorkBuddyStatusDotBrush => _credits?[CreditProvider.WorkBuddy].StatusDotBrush ?? ThemeManager.Brush("MutedBrush");
    public System.Windows.Media.Brush DoubaoStatusDotBrush => _credits?[CreditProvider.Doubao].StatusDotBrush ?? ThemeManager.Brush("MutedBrush");
    public System.Windows.Media.Brush MiniMaxStatusDotBrush => _credits?[CreditProvider.MiniMax].StatusDotBrush ?? ThemeManager.Brush("MutedBrush");
    public string ConnectionText => PrimarySub2Site?.ConnectionText ?? "未添加 sub2 站点";

    public bool IsAccountsRotationEnabled => Sub2Sites.Any(s => s.IsAdmin && s.Config.ShowInTaskbar);
    public bool IsAccountsHoverEnabled => Sub2Sites.Any(s => s.Config.ShowOnHover && (s.IsAdmin || s.IsScoped && s.HasSession));
    public string Search
    {
        get => PrimarySub2Site?.Search ?? "";
        set { if (PrimarySub2Site is { } s) { s.Search = value; Changed(nameof(Search)); } }
    }
    public string Filter
    {
        get => PrimarySub2Site?.Filter ?? "全部账号";
        set { if (PrimarySub2Site is { } s) { s.Filter = value; Changed(nameof(Filter)); } }
    }
    public string Summary => $"已选 {SelectedCount} 个 · 容量非零 {Eligible.Count} 个 · 5 秒轮换";
    public int SelectedCount => PrimarySub2Site?.SelectedCount ?? 0;
    public int RotatingCount => Sub2Sites.Sum(s => s.RotatingCount);
    public int AlertCount => Sub2Sites.Sum(s => s.AlertCount) + NewApiSites.Sum(s => s.AlertCount);
    public string AlertText => AlertCount == 0 ? "没有需要优先关注的异常或低额度项" : $"{AlertCount} 项需要优先关注";
    public string SelectedRatioText => $"/ {SelectedCount} 已选";
    public double SelectedRatio => SelectedCount == 0 ? 0 : (double)Eligible.Count / SelectedCount * 100;
    public string LastRefreshText => PrimarySub2Site?.LastRefreshText ?? "尚未刷新";
    public List<AccountRow> Eligible => PrimarySub2Site?.Eligible ?? [];

    public AccountRow? Current { get => _current; private set { if (Set(ref _current, value)) Changed(nameof(WidgetMessage)); } }
    public Sub2SiteMonitor? CurrentSub2UserSite { get => _currentSub2UserSite; private set { if (Set(ref _currentSub2UserSite, value)) Changed(nameof(WidgetMessage)); } }
    public NewApiSiteMonitor? CurrentNewApiSite { get => _currentNewApiSite; private set { if (Set(ref _currentNewApiSite, value)) Changed(nameof(WidgetMessage)); } }
    public bool HoverPaused { get; set; }

    public string WidgetMessage
    {
        get
        {
            if (!HasAnyMonitor) return "TokenGauge · 请右键添加监控";
            if (Sub2Sites.Count == 0) return "TokenGauge · 监控已就绪";
            if (Sub2Sites.All(s => !s.IsLoggedIn))
                return Sub2Sites.All(s => s.IsScoped) ? "TokenGauge · 请打开主界面连接密钥" : "TokenGauge · 请右键登录";
            var adminSites = Sub2Sites.Where(s => s.IsAdmin).ToArray();
            if (adminSites.Length > 0)
            {
                if (adminSites.All(s => s.SelectedCount == 0)) return "TokenGauge · 请选择账号";
                if (adminSites.SelectMany(s => s.SelectedAccounts).All(a => !a.CapacityFresh)) return "TokenGauge · 容量待更新";
                return "所选账号当前无并发";
            }
            return "TokenGauge · 监控已就绪";
        }
    }

    public event Action? DisplayChanged;
    public event Action? CountdownChanged;
    public event Action? MonitorsChanged;

    public MonitorController(bool demo, string? directoryOverride = null, CreditHub? credits = null)
    {
        _credits = credits;
        IsDemo = demo;
        _storage = new(demo, directoryOverride);
        Settings = _storage.LoadSettings();
        _emptyAccountsView = CollectionViewSource.GetDefaultView(_emptyAccounts);

        foreach (var monitor in Credits) monitor.PropertyChanged += CreditChanged;

        _save.Tick += (_, _) => { _save.Stop(); SaveSettings(); };
        _tick.Tick += Tick;
        Status = _storage.Warning ?? Status;

        if (demo) LoadDemo();
        else LoadPersistedSites();
    }

    private void LoadPersistedSites()
    {
        var savedSessions = _storage.LoadSub2Sessions().GroupBy(s => s.SiteId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var savedNewApiSessions = _storage.LoadNewApiSessions().GroupBy(s => s.SiteId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        _newApiCheckinJournal = _storage.LoadNewApiCheckinJournal();

        if (Settings.MonitorsInitialized == true)
        {
            foreach (var config in Settings.Sub2Sites ?? [])
            {
                savedSessions.TryGetValue(config.Id, out var session);
                AttachSub2Site(config, session);
            }
            var journalMigrated = false;
            foreach (var config in Settings.NewApiSites ?? [])
            {
                savedNewApiSessions.TryGetValue(config.Id, out var session);
                var monitor = AttachNewApiSite(config, session);
                // 只迁移能由已保存会话确认来源的旧监控记录。
                if (_storage.NewApiCheckinJournalReadable && monitor.HasSession)
                    journalMigrated |= _newApiCheckinJournal.MigrateAttempts(monitor.SiteId, monitor.Origin.AbsoluteUri);
            }
            if (journalMigrated) PersistNewApiCheckinJournal();
        }
        UpdateDisplay();
    }

    public void InitializeDisplaySettingsFromCredits()
    {
        var legacy = Credits.ToDictionary(m => m.Provider, m => m.Settings.ShowInTaskbar);
        Settings.InitializeDisplayDefaults(legacy);

        if (!IsDemo && Settings.MonitorsInitialized != true)
        {
            Settings.EnabledMonitors ??= [];
            Settings.Sub2Sites ??= [];
            foreach (var monitor in Credits)
            {
                if (monitor.HasSession && MonitorSettings.CreditToMonitorKind(monitor.Provider) is { } kind)
                    Settings.EnableMonitor(kind);
            }
            Settings.MonitorsInitialized = true;
            NotifyMonitorEnablementChanged();
        }
        SaveSettings();
        UpdateDisplay();
    }

    private Sub2SiteMonitor AttachSub2Site(Sub2SiteConfig config, Sub2SiteSession? session)
    {
        var monitor = new Sub2SiteMonitor(
            config,
            session,
            IsDemo,
            () => Settings.CapacityRefreshSeconds,
            () => Settings.RefreshSeconds,
            OnSub2SiteStateChanged,
            OnSub2SiteSessionUpdated,
            OnSub2SiteSelectionChanged);
        Sub2Sites.Add(monitor);
        return monitor;
    }

    private NewApiSiteMonitor AttachNewApiSite(NewApiSiteConfig config, NewApiSiteSession? session)
    {
        var monitor = new NewApiSiteMonitor(
            config,
            session,
            IsDemo,
            () => Settings.RefreshSeconds,
            () => _newApiCheckinJournal,
            () => _storage.NewApiCheckinJournalReadable,
            PersistNewApiCheckinJournal,
            OnNewApiSiteStateChanged,
            OnNewApiSiteSessionUpdated);
        NewApiSites.Add(monitor);
        return monitor;
    }

    private void OnNewApiSiteStateChanged(NewApiSiteMonitor site)
    {
        if (_disposed) return;
        UpdateDisplay();
    }

    private void OnNewApiSiteSessionUpdated(NewApiSiteMonitor site)
    {
        if (_disposed || IsDemo) return;
        PersistNewApiSessions();
        if (site.Config.DisplayName != site.DisplayTitle)
        {
            site.Config.DisplayName = site.DisplayTitle;
            QueueSaveSettings();
        }
    }

    private void PersistNewApiSessions()
    {
        if (IsDemo) return;
        try
        {
            var sessions = NewApiSites.Select(s => s.ExportSession()).Where(s => s is not null).Select(s => s!).ToList();
            _storage.SaveNewApiSessions(sessions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            Status = "本次 New-API 登录可用，但未能保存；下次启动需要重新登录。";
        }
    }

    private bool PersistNewApiCheckinJournal()
    {
        if (IsDemo) return true;
        try
        {
            _storage.SaveNewApiCheckinJournal(_newApiCheckinJournal);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            return false;
        }
    }

    public async Task<NewApiSiteMonitor> AddNewApiSiteAsync(NewApiPublicSiteInfo siteInfo, NewApiSiteSession session, NewApiUserProfile? profile = null)
    {
        var siteId = string.IsNullOrWhiteSpace(session.SiteId) ? "newapi-" + Guid.NewGuid().ToString("N")[..10] : session.SiteId;
        var config = new NewApiSiteConfig
        {
            Id = siteId,
            Origin = siteInfo.Origin.ToString(),
            DisplayName = string.IsNullOrWhiteSpace(siteInfo.SystemName) ? siteInfo.Origin.Host : siteInfo.SystemName.Trim(),
            ShowInTaskbar = true,
            ShowOnHover = true,
            AutoCheckin = false,
            CheckinRunAt = "08:15"
        };
        Settings.NewApiSites ??= [];
        Settings.NewApiSites.Add(config);
        Settings.MonitorsInitialized = true;

        var monitor = AttachNewApiSite(config, null);
        monitor.ApplyPublicInfo(siteInfo);
        SaveSettings();
        NotifyMonitorEnablementChanged();
        UpdateDisplay();

        await monitor.AcceptSessionAsync(session with { SiteId = siteId }, profile, siteInfo);
        PersistNewApiSessions();
        SaveSettings();
        MonitorsChanged?.Invoke();
        UpdateDisplay();
        return monitor;
    }

    public async Task ReloginNewApiSiteAsync(string siteId, NewApiSiteSession session, NewApiUserProfile? profile = null, NewApiPublicSiteInfo? siteInfo = null)
    {
        var monitor = FindNewApiSite(siteId);
        if (monitor is null) return;
        await monitor.AcceptSessionAsync(session with { SiteId = siteId }, profile, siteInfo);
        PersistNewApiSessions();
        SaveSettings();
        UpdateDisplay();
    }

    public async Task<bool> RemoveNewApiSiteAsync(string siteId)
    {
        var monitor = FindNewApiSite(siteId);
        if (monitor is null) return false;
        if (!IsDemo) await monitor.LogoutAsync();
        NewApiSites.Remove(monitor);
        monitor.Dispose();

        Settings.NewApiSites?.RemoveAll(s => string.Equals(s.Id, siteId, StringComparison.Ordinal));
        Settings.MonitorsInitialized = true;
        if (!IsDemo)
        {
            PersistNewApiSessions();
            SaveSettings();
        }
        NotifyMonitorEnablementChanged();
        UpdateDisplay();
        return true;
    }

    public void SaveNewApiCheckinSettings(NewApiSiteMonitor site, bool autoCheckin, string runAt)
    {
        site.Config.AutoCheckin = autoCheckin;
        site.Config.CheckinRunAt = NewApiSiteConfig.NormalizeRunAt(runAt);
        site.UpdateCheckinScheduleDisplay();
        if (!IsDemo) SaveSettings();
        UpdateDisplay();
    }

    private void OnSub2SiteStateChanged(Sub2SiteMonitor site)
    {
        if (_disposed) return;
        if (ReferenceEquals(site, PrimarySub2Site)) Status = site.Status;
        UpdateDisplay();
    }

    private void OnSub2SiteSessionUpdated(Sub2SiteMonitor site)
    {
        if (_disposed || IsDemo) return;
        PersistSub2Sessions();
        if (site.Config.DisplayName != site.DisplayTitle)
        {
            site.Config.DisplayName = site.DisplayTitle;
            QueueSaveSettings();
        }
        NotifyAuthChanged();
    }

    private void OnSub2SiteSelectionChanged(Sub2SiteMonitor site)
    {
        if (_disposed) return;
        // 同步主站点的勾选到旧字段以保持配置文件向后兼容
        if (ReferenceEquals(site, PrimarySub2Site))
            Settings.Accounts = site.Config.Accounts.Select(a => new SelectedAccount { Id = a.Id, Alias = a.Alias }).ToList();
        QueueSaveSettings();
    }

    private void QueueSaveSettings()
    {
        _save.Stop();
        _save.Start();
    }

    private void PersistSub2Sessions()
    {
        if (IsDemo) return;
        try
        {
            var sessions = Sub2Sites.Select(s => s.ExportSession()).Where(s => s is not null).Select(s => s!).ToList();
            _storage.SaveSub2Sessions(sessions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            Status = "本次登录可用，但未能保存；下次启动需要重新登录。";
        }
    }

    public async Task<Sub2SiteMonitor> AddSub2SiteAsync(Sub2PublicSiteInfo siteInfo, SessionTokens tokens, Sub2UserProfile? profile = null)
    {
        var siteId = "sub2-" + Guid.NewGuid().ToString("N")[..10];
        var config = new Sub2SiteConfig
        {
            Id = siteId,
            Origin = siteInfo.Origin.ToString(),
            DisplayName = string.IsNullOrWhiteSpace(siteInfo.SiteName) ? siteInfo.Origin.Host : siteInfo.SiteName.Trim(),
            ShowInTaskbar = true,
            ShowOnHover = true,
            Accounts = []
        };
        Settings.Sub2Sites ??= [];
        Settings.Sub2Sites.Add(config);
        Settings.MonitorsInitialized = true;

        var monitor = AttachSub2Site(config, null);
        monitor.ApplyPublicInfo(siteInfo);
        SaveSettings();
        NotifyMonitorEnablementChanged();
        UpdateDisplay();

        await monitor.AcceptSessionAsync(tokens, profile, siteInfo);
        PersistSub2Sessions();
        SaveSettings();
        MonitorsChanged?.Invoke();
        UpdateDisplay();
        return monitor;
    }

    public async Task ReloginSub2SiteAsync(string siteId, SessionTokens tokens, Sub2UserProfile? profile = null, Sub2PublicSiteInfo? siteInfo = null)
    {
        var monitor = FindSub2Site(siteId);
        if (monitor is null) return;
        await monitor.AcceptSessionAsync(tokens, profile, siteInfo);
        PersistSub2Sessions();
        SaveSettings();
        UpdateDisplay();
    }

    internal async Task<Sub2SiteMonitor> AddSub2ScopedSiteAsync(Sub2PublicSiteInfo siteInfo, string key, IReadOnlyDictionary<long, AccountUsage> usages)
    {
        if (!Sub2ScopedTargets.TryRestore(usages.Keys.ToArray(), null, out var ids) || !SiteClient.IsScopedAccessKeyFormat(key))
            throw new ArgumentException("受限密钥连接缺少有效的账号 ID 或密钥。", nameof(usages));
        var config = new Sub2SiteConfig
        {
            Id = "sub2-" + Guid.NewGuid().ToString("N")[..10],
            Origin = siteInfo.Origin.ToString(),
            DisplayName = siteInfo.DisplayTitle,
            ScopedAccountIds = ids,
            Accounts = ids.Select(id => new SelectedAccount { Id = id }).ToList()
        };
        (Settings.Sub2Sites ??= []).Add(config);
        Settings.MonitorsInitialized = true;
        var monitor = AttachSub2Site(config, null);
        await monitor.AcceptScopedSessionAsync(siteInfo, key, usages);
        SaveSettings();
        NotifyMonitorEnablementChanged();
        UpdateDisplay();
        return monitor;
    }

    internal async Task ReloginSub2ScopedSiteAsync(string siteId, Sub2PublicSiteInfo siteInfo, string key, IReadOnlyDictionary<long, AccountUsage> usages)
    {
        if (FindSub2Site(siteId) is not { IsScoped: true } monitor) return;
        await monitor.AcceptScopedSessionAsync(siteInfo, key, usages);
        SaveSettings();
        UpdateDisplay();
    }

    public async Task<bool> RemoveSub2SiteAsync(string siteId)
    {
        var monitor = FindSub2Site(siteId);
        if (monitor is null) return false;
        if (!IsDemo) await monitor.LogoutAsync();
        Sub2Sites.Remove(monitor);
        monitor.Dispose();

        Settings.Sub2Sites?.RemoveAll(s => string.Equals(s.Id, siteId, StringComparison.Ordinal));
        Settings.MonitorsInitialized = true;
        if (Sub2Sites.Count == 0) Settings.Accounts = [];
        else if (PrimarySub2Site is { } first)
            Settings.Accounts = first.Config.Accounts.Select(a => new SelectedAccount { Id = a.Id, Alias = a.Alias }).ToList();

        PersistSub2Sessions();
        SaveSettings();
        NotifyMonitorEnablementChanged();
        NotifyAuthChanged();
        UpdateDisplay();
        return true;
    }

    public bool EnableMonitor(MonitorKind kind)
    {
        if (kind is MonitorKind.Sub2 or MonitorKind.NewApi) return false;
        if (!Settings.EnableMonitor(kind)) return false;
        if (!IsDemo) SaveSettings();
        _credits?.Wake();
        NotifyMonitorEnablementChanged();
        UpdateDisplay();
        return true;
    }

    public async Task<bool> DisableMonitorAsync(MonitorKind kind, bool disconnectCredentials = true)
    {
        if (kind is MonitorKind.Sub2 or MonitorKind.NewApi) return false;
        if (!Settings.DisableMonitor(kind)) return false;

        if (!IsDemo && disconnectCredentials)
        {
            switch (kind)
            {
                case MonitorKind.Trae:
                    if (_credits is not null) await _credits[CreditProvider.Trae].DisconnectAsync();
                    break;
                case MonitorKind.WorkBuddy:
                    if (_credits is not null) await _credits[CreditProvider.WorkBuddy].DisconnectAsync();
                    break;
                case MonitorKind.Doubao:
                    if (_credits is not null) await _credits[CreditProvider.Doubao].DisconnectAsync();
                    break;
                case MonitorKind.MiniMax:
                    if (_credits is not null) await _credits[CreditProvider.MiniMax].DisconnectAsync();
                    break;
            }
        }
        if (!IsDemo) SaveSettings();
        NotifyMonitorEnablementChanged();
        UpdateDisplay();
        return true;
    }

    private void NotifyMonitorEnablementChanged()
    {
        Changed(nameof(IsTraeEnabled)); Changed(nameof(IsWorkBuddyEnabled));
        Changed(nameof(IsDoubaoEnabled)); Changed(nameof(IsMiniMaxEnabled));
        Changed(nameof(HasAnyMonitor)); Changed(nameof(PrimarySub2Site));
        Changed(nameof(Accounts)); Changed(nameof(SelectedAccounts)); Changed(nameof(AccountsView));
        Changed(nameof(HasMultipleAdminSub2Sites));
        MonitorsChanged?.Invoke();
    }

    private bool IsCreditRotationEnabled(CreditMonitor monitor) =>
        MonitorSettings.CreditToMonitorKind(monitor.Provider) is { } kind && Settings.IsMonitorEnabled(kind) &&
        Settings.CreditInTaskbar(monitor.Provider, monitor.Settings.ShowInTaskbar) &&
        monitor.HasDisplayValue && (monitor.HasSession || monitor.IsDemo);

    private bool IsCreditRotationEnabled(CreditProvider provider) =>
        Credits.FirstOrDefault(m => m.Provider == provider) is { } monitor && IsCreditRotationEnabled(monitor);

    private bool IsCreditHoverEnabled(CreditProvider provider) =>
        MonitorSettings.CreditToMonitorKind(provider) is { } kind && Settings.IsMonitorEnabled(kind) && Settings.CreditOnHover(provider);

    private void CreditChanged(object? sender, PropertyChangedEventArgs e) => UpdateDisplay();

    public Task StartAsync()
    {
        _tick.Start();
        return RefreshAsync(true);
    }

    public Task RefreshAsync(bool forceUsage = false)
    {
        if (_disposed) return Task.CompletedTask;
        if (IsDemo || (Sub2Sites.Count == 0 && NewApiSites.Count == 0)) { UpdateDisplay(); return Task.CompletedTask; }
        var tasks = Sub2Sites.Where(s => s.IsLoggedIn).Select(s => s.RefreshCoreAsync(forceUsage))
            .Concat(NewApiSites.Where(s => s.IsLoggedIn).Select(s => s.RefreshCoreAsync()))
            .ToArray();
        if (tasks.Length == 0) { UpdateDisplay(); return Task.CompletedTask; }
        return Task.WhenAll(tasks);
    }

    private List<Sub2TaskbarTarget> BuildSub2Targets()
    {
        var list = new List<Sub2TaskbarTarget>();
        foreach (var site in Sub2Sites)
        {
            if (!site.Config.ShowInTaskbar || !site.IsLoggedIn) continue;
            if (site.IsAdmin || site.IsScoped)
            {
                foreach (var row in site.Eligible)
                    list.Add(new Sub2TaskbarTarget(site.SiteId, row.Id, false));
            }
            else if (site.IsUser && site.HasUserTaskbarValue)
            {
                list.Add(new Sub2TaskbarTarget(site.SiteId, null, true));
            }
        }
        return list;
    }

    private List<string> BuildNewApiTaskbarSiteIds() =>
        NewApiSites.Where(s => s.Config.ShowInTaskbar && s.HasTaskbarValue).Select(s => s.SiteId).ToList();

    private TaskbarFrame CurrentFrame() =>
        CurrentNewApiSite is { } newApiSite ? TaskbarFrame.ForNewApiSite(newApiSite.SiteId) :
        CurrentSub2UserSite is { } userSite ? new TaskbarFrame(null, Sub2SiteId: userSite.SiteId, Sub2UserSummary: true) :
        Current is { } row ? new TaskbarFrame(row.Id, Sub2SiteId: row.SiteId) :
        new TaskbarFrame(null, _currentCredit);

    private void ApplyFrame(TaskbarFrame frame)
    {
        _currentCredit = frame.Credit;
        if (!string.IsNullOrEmpty(frame.NewApiSiteId))
        {
            CurrentNewApiSite = FindNewApiSite(frame.NewApiSiteId);
            CurrentSub2UserSite = null;
            Current = null;
        }
        else if (frame.Sub2UserSummary && !string.IsNullOrEmpty(frame.Sub2SiteId))
        {
            CurrentNewApiSite = null;
            CurrentSub2UserSite = FindSub2Site(frame.Sub2SiteId);
            Current = null;
        }
        else if (frame.AccountId is { } accId && !string.IsNullOrEmpty(frame.Sub2SiteId))
        {
            CurrentNewApiSite = null;
            CurrentSub2UserSite = null;
            Current = FindSub2Site(frame.Sub2SiteId)?.Eligible.FirstOrDefault(a => a.Id == accId);
        }
        else
        {
            CurrentNewApiSite = null;
            CurrentSub2UserSite = null;
            Current = null;
        }
    }

    private void Tick(object? sender, EventArgs e)
    {
        if (_disposed) return;
        foreach (var site in Sub2Sites) site.RefreshCountdowns();
        CountdownChanged?.Invoke();

        var now = DateTimeOffset.UtcNow;
        if (!HoverPaused && now >= _nextRotation)
        {
            var next = TaskbarRotation.NextMultiSite(CurrentFrame(), BuildSub2Targets(),
                RotatingCredits, BuildNewApiTaskbarSiteIds());
            ApplyFrame(next);
            _nextRotation = now.AddSeconds(5);
            DisplayChanged?.Invoke();
        }
        if (!IsDemo)
        {
            foreach (var site in Sub2Sites.ToArray())
            {
                if (site.IsDueForBackgroundRefresh(now))
                    _ = site.RefreshCoreAsync();
            }
            foreach (var site in NewApiSites.ToArray())
            {
                if (site.IsDueForBackgroundRefresh(now))
                    _ = site.RefreshCoreAsync();
            }
            if (now >= _nextAutoCheckinCheck)
            {
                _nextAutoCheckinCheck = now.AddSeconds(30);
                foreach (var site in NewApiSites.ToArray())
                {
                    site.UpdateCheckinScheduleDisplay();
                    if (site.IsDueForAutoCheckin(now))
                        _ = site.PerformCheckinAsync(isAuto: true);
                }
            }
        }
    }

    public void UpdateDisplay()
    {
        var frame = TaskbarRotation.ReconcileMultiSite(CurrentFrame(), BuildSub2Targets(),
            RotatingCredits, BuildNewApiTaskbarSiteIds());
        ApplyFrame(frame);
        SyncHoverCollections();

        Changed(nameof(Summary)); Changed(nameof(WidgetMessage));
        Changed(nameof(SelectedCount)); Changed(nameof(RotatingCount)); Changed(nameof(AlertCount));
        Changed(nameof(AlertText)); Changed(nameof(SelectedRatioText)); Changed(nameof(SelectedRatio)); Changed(nameof(LastRefreshText));
        Changed(nameof(IsAccountsRotationEnabled)); Changed(nameof(IsAccountsHoverEnabled));
        Changed(nameof(VisibleCredits));
        Changed(nameof(HoverEmptyText)); Changed(nameof(HasHoverSub2UserSites)); Changed(nameof(HasHoverNewApiSites));
        Changed(nameof(HasCreditSummary)); Changed(nameof(CurrentCredit)); Changed(nameof(CurrentNewApiSite));
        Changed(nameof(HasHoverAssetRows)); Changed(nameof(CanShowHoverDetails));
        Changed(nameof(HasSub2Issue)); Changed(nameof(Sub2StatusDotBrush));
        Changed(nameof(TraeStatusDotBrush)); Changed(nameof(WorkBuddyStatusDotBrush)); Changed(nameof(DoubaoStatusDotBrush)); Changed(nameof(MiniMaxStatusDotBrush));
        Changed(nameof(IsBusy)); Changed(nameof(HasMultipleAdminSub2Sites));
        foreach (var site in Sub2Sites) site.RefreshAccountFilter();
        DisplayChanged?.Invoke();
    }

    private void SyncHoverCollections()
    {
        var hoverAccounts = Sub2Sites
            .Where(s => s.Config.ShowOnHover && (s.IsAdmin && s.IsLoggedIn || s.IsScoped && s.HasSession))
            .SelectMany(s => s.SelectedAccounts)
            .ToArray();
        SyncCollectionInPlace(HoverAccounts, hoverAccounts);

        var hoverUserSites = Sub2Sites
            .Where(s => s.IsUser && s.Config.ShowOnHover && (s.IsLoggedIn || s.NeedsRelogin))
            .ToArray();
        SyncCollectionInPlace(HoverSub2UserSites, hoverUserSites);

        var hoverNewApi = NewApiSites
            .Where(s => s.Config.ShowOnHover && (s.IsLoggedIn || s.NeedsRelogin))
            .ToArray();
        SyncCollectionInPlace(HoverNewApiSites, hoverNewApi);

        Changed(nameof(HoverSummary));
    }

    private static void SyncCollectionInPlace<T>(ObservableCollection<T> target, T[] desired) where T : class
    {
        for (var i = 0; i < desired.Length; i++)
        {
            if (i < target.Count && ReferenceEquals(target[i], desired[i])) continue;
            var existing = target.IndexOf(desired[i]);
            if (existing >= 0) target.Move(existing, i);
            else target.Insert(i, desired[i]);
        }
        while (target.Count > desired.Length) target.RemoveAt(target.Count - 1);
    }

    public void BeginAliasEdit() => PrimarySub2Site?.BeginAliasEdit();
    public void EndAliasEdit() => PrimarySub2Site?.EndAliasEdit();

    public void ResumeRotation() { HoverPaused = false; _nextRotation = DateTimeOffset.UtcNow.AddSeconds(5); }

    internal void PreviewAccountFrame()
    {
        _currentCredit = null; CurrentSub2UserSite = null; CurrentNewApiSite = null;
        Current = Sub2Sites.Where(s => s.IsAdmin).SelectMany(s => s.Eligible).FirstOrDefault();
        DisplayChanged?.Invoke();
    }

    internal void PreviewSub2UserFrame(string? siteId = null)
    {
        var site = siteId is not null ? FindSub2Site(siteId) : Sub2Sites.FirstOrDefault(s => s.IsUser);
        if (site is null) return;
        _currentCredit = null; Current = null; CurrentSub2UserSite = site; CurrentNewApiSite = null;
        DisplayChanged?.Invoke();
    }

    internal void PreviewNewApiFrame(string? siteId = null)
    {
        var site = siteId is not null ? FindNewApiSite(siteId) : NewApiSites.FirstOrDefault();
        if (site is null) return;
        _currentCredit = null; Current = null; CurrentSub2UserSite = null; CurrentNewApiSite = site;
        DisplayChanged?.Invoke();
    }

    internal void PreviewCreditFrame(CreditProvider provider)
    {
        if (!IsDemo) return;
        _currentCredit = provider; Current = null; CurrentSub2UserSite = null; CurrentNewApiSite = null;
        DisplayChanged?.Invoke();
    }

    public void SaveSettings()
    {
        try { _storage.SaveSettings(Settings); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status = "设置未能保存，原文件已保留。请检查本机目录权限。"; }
    }

    private void NotifyAuthChanged()
    {
        Changed(nameof(HasSession)); Changed(nameof(IsLoggedIn)); Changed(nameof(NeedsRelogin));
        Changed(nameof(ShowLoginAction)); Changed(nameof(ShowReloginAction)); Changed(nameof(ShowLogoutAction));
        Changed(nameof(CanLogout)); Changed(nameof(AuthStateKey)); Changed(nameof(ConnectionText));
    }

    public bool ApplySettings(MonitorSettings draft)
    {
        draft.InitializeDisplayDefaults(Credits.ToDictionary(m => m.Provider, m => m.Settings.ShowInTaskbar));

        // 保留运行期最新的监控列表与各站点已选账号，仅合并显示与开关字段
        draft.MonitorsInitialized = Settings.MonitorsInitialized;
        draft.EnabledMonitors = Settings.EnabledMonitors?.ToList();
        var draftSites = (draft.Sub2Sites ?? []).ToDictionary(s => s.Id, StringComparer.Ordinal);
        var mergedSites = new List<Sub2SiteConfig>();
        foreach (var liveSite in Sub2Sites)
        {
            var config = liveSite.Config.Clone();
            if (draftSites.TryGetValue(liveSite.SiteId, out var edited))
            {
                config.ShowInTaskbar = edited.ShowInTaskbar;
                config.ShowOnHover = edited.ShowOnHover;
            }
            mergedSites.Add(config);
        }
        draft.Sub2Sites = mergedSites;
        var draftNewApiSites = (draft.NewApiSites ?? []).ToDictionary(s => s.Id, StringComparer.Ordinal);
        var mergedNewApi = new List<NewApiSiteConfig>();
        foreach (var liveSite in NewApiSites)
        {
            var config = liveSite.Config.Clone();
            if (draftNewApiSites.TryGetValue(liveSite.SiteId, out var edited))
            {
                config.ShowInTaskbar = edited.ShowInTaskbar;
                config.ShowOnHover = edited.ShowOnHover;
            }
            mergedNewApi.Add(config);
        }
        draft.NewApiSites = mergedNewApi;
        draft.Accounts = PrimarySub2Site?.Config.Accounts.Select(a => new SelectedAccount { Id = a.Id, Alias = a.Alias }).ToList() ?? [];

        try { _storage.SaveSettings(draft); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = "显示设置未能保存，请检查本机目录权限。";
            return false;
        }
        foreach (var (site, config) in Sub2Sites.Zip(mergedSites))
        {
            site.Config.ShowInTaskbar = config.ShowInTaskbar;
            site.Config.ShowOnHover = config.ShowOnHover;
        }
        foreach (var (site, config) in NewApiSites.Zip(mergedNewApi))
        {
            site.Config.ShowInTaskbar = config.ShowInTaskbar;
            site.Config.ShowOnHover = config.ShowOnHover;
        }
        draft.Sub2Sites = Sub2Sites.Select(site => site.Config).ToList();
        draft.NewApiSites = NewApiSites.Select(site => site.Config).ToList();
        Settings = draft;
        Changed(nameof(Settings));
        ThemeManager.Apply(Settings.Theme);
        foreach (var site in Sub2Sites)
        {
            site.RefreshPresentation();
            site.ResetRefreshSchedule();
        }
        foreach (var site in NewApiSites)
        {
            site.RefreshPresentation();
            site.ResetRefreshSchedule();
        }
        foreach (var monitor in Credits) monitor.RefreshPresentation();
        UpdateDisplay();
        return true;
    }

    private void LoadDemo()
    {
        Settings.MonitorsInitialized = true;
        Settings.EnabledMonitors = ["trae", "workbuddy", "doubao", "minimax"];
        Settings.Sub2Sites = [];
        Sub2Sites.Clear();

        var adminConfig = new Sub2SiteConfig
        {
            Id = "demo-admin",
            Origin = "https://sub2-admin.example.invalid/",
            DisplayName = "示例站点 · 管理端",
            ShowInTaskbar = true,
            ShowOnHover = true
        };
        Settings.Sub2Sites.Add(adminConfig);
        var adminSite = AttachSub2Site(adminConfig, null);
        adminSite.LoadDemoAdminData();

        var userConfig = new Sub2SiteConfig
        {
            Id = "demo-user",
            Origin = "https://sub2-user.example.invalid/",
            DisplayName = "示例站点 · 用户端",
            ShowInTaskbar = false,
            ShowOnHover = true
        };
        Settings.Sub2Sites.Add(userConfig);
        var userSite = AttachSub2Site(userConfig, null);
        userSite.LoadDemoUserData();

        Settings.NewApiSites = [];
        NewApiSites.Clear();
        var newApiConfig = new NewApiSiteConfig
        {
            Id = "demo-newapi-admin",
            Origin = "https://newapi-demo.example.invalid/",
            DisplayName = "示例 New-API · 聚合网关",
            ShowInTaskbar = false,
            ShowOnHover = true,
            AutoCheckin = false,
            CheckinRunAt = "08:15"
        };
        Settings.NewApiSites.Add(newApiConfig);
        var newApiSite = AttachNewApiSite(newApiConfig, null);
        newApiSite.LoadDemoAdminData();

        Settings.Accounts = adminConfig.Accounts.Select(a => new SelectedAccount { Id = a.Id, Alias = a.Alias }).ToList();
        Status = adminSite.Status;
        UpdateDisplay();
    }

    public async Task StopAsync()
    {
        _disposed = true; _tick.Stop(); _save.Stop();
        var tasks = Sub2Sites.Select(s => s.CancelRequestsAsync())
            .Concat(NewApiSites.Select(s => s.CancelRequestsAsync()))
            .ToArray();
        try { await Task.WhenAll(tasks); } catch { }
        SaveSettings();
        foreach (var monitor in Credits) monitor.PropertyChanged -= CreditChanged;
    }

    public void Dispose()
    {
        _tick.Stop(); _save.Stop();
        foreach (var site in Sub2Sites) site.Dispose();
        Sub2Sites.Clear();
        foreach (var site in NewApiSites) site.Dispose();
        NewApiSites.Clear();
        foreach (var monitor in Credits) monitor.PropertyChanged -= CreditChanged;
    }
}
