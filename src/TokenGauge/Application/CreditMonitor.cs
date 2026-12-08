using System.Collections.ObjectModel;
using System.Globalization;
using System.Security.Cryptography;
using TokenGauge.Core;

namespace TokenGauge;

public sealed class CreditMonitor : ObservableObject, IAsyncDisposable
{
    private readonly ICreditClient _client;
    private readonly ICreditStorage _store;
    private readonly TimeProvider _clock;
    private readonly IDoubaoBackgroundCheckIn _doubaoCheckIn;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CancellationTokenSource? _operation, _doubaoSilentWatchCts;
    private Task? _startup, _loop, _doubaoSilentWatchTask;
    private CreditJournal _journal = new();
    private DateTimeOffset _nextRefresh, _retryAt, _nextAutoAttempt;
    private bool _connecting, _disposed, _dataIssue, _doubaoSilentLoggingIn, _doubaoSilentNeedsRelogin;
    private bool _doubaoSilentProfileExists, _doubaoSilentProfileLocked;
    public CreditProvider Provider { get; }
    public bool IsDemo { get; }
    public bool Ready { get; private set; }
    public bool IsBusy { get; private set; }
    public bool NeedsLogin { get; private set; }
    public bool Stale { get; private set; }
    public CreditSettings Settings { get; private set; } = new();
    public CreditSnapshot? Snapshot { get; private set; }
    public bool HasSession => _client.Session is not null;
    public bool HasIssue => NeedsLogin || Stale || _dataIssue || !Ready;
    public System.Windows.Media.Brush StatusDotBrush => ThemeManager.Brush(!HasSession && !IsDemo ? "MutedBrush" : HasIssue ? "DangerBrush" : "AccentBrush");
    public void RefreshPresentation() => Changed(nameof(StatusDotBrush));
    public string Name => Provider.Name() + "监控";
    public string ProviderName => Provider.Name();
    public string TaskbarTitle => ProviderName + "积分";
    public string PlanText => Snapshot?.Plan ?? "";
    public bool HasPlanText => !string.IsNullOrWhiteSpace(Snapshot?.Plan);
    public bool HasDoubaoSilentProfile => _doubaoSilentProfileExists;
    public bool IsDoubaoSilentLoginActive => !IsDemo && (_doubaoSilentLoggingIn || _doubaoSilentProfileLocked);
    public bool DoubaoSilentNeedsRelogin => !IsDemo && _doubaoSilentNeedsRelogin && HasDoubaoSilentProfile;
    public bool IsDoubaoSilentReady => !IsDemo && HasDoubaoSilentProfile && !IsDoubaoSilentLoginActive && !DoubaoSilentNeedsRelogin;
    public bool ShowDoubaoSilentLogin => !IsDoubaoSilentReady && !IsDoubaoSilentLoginActive && !DoubaoSilentNeedsRelogin;
    public bool ShowDoubaoSilentRelogin => DoubaoSilentNeedsRelogin && !IsDoubaoSilentLoginActive;
    public bool ShowDoubaoSilentLogout => !IsDemo && HasDoubaoSilentProfile && !IsDoubaoSilentLoginActive;
    public bool ShowDoubaoSilentActionRow => ShowDoubaoSilentLogin || IsDoubaoSilentLoginActive || ShowDoubaoSilentRelogin;
    public string DoubaoSilentStateKey => IsDemo ? "idle" : IsDoubaoSilentLoginActive ? "working" : DoubaoSilentNeedsRelogin ? "issue" : HasDoubaoSilentProfile ? "ready" : "idle";
    public string DoubaoSilentBadgeText => IsDemo ? "示例" : IsDoubaoSilentLoginActive ? "登录中" : DoubaoSilentNeedsRelogin ? "需重登" : HasDoubaoSilentProfile ? "已配置" : "未登录";
    public string DoubaoSilentProfileText => IsDemo
        ? "示例模式 · 不启动独立豆包"
        : IsDoubaoSilentLoginActive
            ? "独立豆包登录窗口正在运行，完成登录后直接关闭窗口即可，程序会自动退出后台实例。"
            : DoubaoSilentNeedsRelogin
                ? "独立豆包登录已失效，请重新登录同一账号并关闭窗口，或退出后重新配置。"
                : HasDoubaoSilentProfile
                    ? "已保存独立豆包配置。签到时会检查登录状态。切换账号请先退出。"
                    : "尚未登录独立豆包：登录后关闭窗口即可启用无感后台签到（关窗后自动彻底退出，不留托盘图标）。";
    public bool IsSignedIn => HasSession || IsDemo;
    public bool NeedsRelogin => IsSignedIn && NeedsLogin;
    public bool ShowConnectAction => !IsSignedIn;
    public bool ShowReloginAction => NeedsRelogin;
    public bool ShowDisconnectAction => IsSignedIn;
    public bool ShowDisconnectOnly => IsSignedIn && !NeedsRelogin;
    public string AuthStateKey => IsDemo ? "ready" : NeedsRelogin ? "issue" : HasSession ? "ready" : "idle";
    public string AuthBadgeText => IsDemo ? "示例模式" : NeedsRelogin ? "登录已失效" : HasSession ? "已登录" : "未连接";
    public string AuthIdentityText => Snapshot?.Name ?? (HasSession ? "正在核对账号…" : "单账号模式");
    public string AuthSubtext => IsDemo
        ? "示例数据 · 不连接真实站点"
        : NeedsRelogin
            ? "当前登录凭据已失效，请重新登录或退出本机连接。"
            : HasSession
                ? "仅支持单个本机账号，切换账号请先退出登录。"
                : "";
    public string AccountName => Snapshot?.Name ?? "尚未连接账号";
    public string StatusText => NeedsLogin ? "需登录" : Stale ? "旧数据" : _dataIssue ? "读取失败" : HasSession || IsDemo ? "已连接" : "未连接";
    public string Feedback { get; private set; } = "连接账号后，可查询积分并领取每日免费奖励。";
    public string UpdatedText => Snapshot is { } s ? $"{StatusText} · 上次成功读取 {s.FetchedAt.ToLocalTime():MM-dd HH:mm:ss}" : "尚未读取积分";
    private CreditAttempt? CurrentAttempt => Snapshot is { } s ? _journal.Attempts.GetValueOrDefault(CreditJournal.Key(s.AccountId, s.Date)) : null;
    internal bool ConfirmedToday => (SupportsAutoClaim || Snapshot?.Date == CreditProviders.Day(Now)) &&
        (CurrentAttempt?.State == CreditAttemptState.Confirmed || Snapshot?.Reward == CreditRewardState.Claimed);
    private bool CanRetryToday => SupportsAutoClaim && CurrentAttempt is not null && !ConfirmedToday && !Stale && !NeedsLogin && Snapshot?.Reward == CreditRewardState.Available;
    public bool SupportsAutoClaim => Provider != CreditProvider.Doubao;
    public bool UsesDoubaoDesktop => Provider == CreditProvider.Doubao;
    public bool HasPendingDailyReward => !Stale && !NeedsLogin && !ConfirmedToday && Snapshot is { } snapshot &&
        snapshot.Date == CreditProviders.Day(Now) &&
        snapshot.Reward == (UsesDoubaoDesktop ? CreditRewardState.NotCheckedIn : CreditRewardState.Available);
    public string RewardText => ConfirmedToday ? "已领取" : Stale || NeedsLogin ? "待核对" :
        Snapshot?.Reward switch { CreditRewardState.Available => HasAttemptForToday ? "可重试" : "可领取", CreditRewardState.NotCheckedIn when Snapshot.Date == CreditProviders.Day(Now) => "未签到", CreditRewardState.DeviceClaimed => "设备已领", CreditRewardState.Unavailable => "暂不可领", _ => "待核对" };
    public string BalanceText
    {
        get
        {
            if (Snapshot is null) return "—";
            if (Provider == CreditProvider.MiniMax)
            {
                var window = Snapshot.Buckets.FirstOrDefault(b => b.IsWindow && (b.Remaining is not null || b.Unlimited));
                var creditBuckets = Snapshot.Buckets.Where(b => !b.IsWindow && !b.Unlimited && b.Remaining is not null).ToArray();
                var windowText = window is null ? null : window.Unlimited
                    ? window.Name.Replace(" 额度", "", StringComparison.Ordinal) + " 不限"
                    : window.Name.Replace(" 额度", "", StringComparison.Ordinal) + " " + FormatAmount(window.Remaining!.Value, window.Unit);
                var creditText = creditBuckets.Length > 0 ? creditBuckets.Sum(b => b.Remaining!.Value).ToString("0.##", CultureInfo.InvariantCulture) + " 积分" : null;
                return windowText is not null && creditText is not null ? $"{windowText} · {creditText}"
                    : windowText ?? creditText ?? "—";
            }
            if (Provider != CreditProvider.Doubao && Snapshot.Remaining is { } n) return n.ToString("0.##", CultureInfo.InvariantCulture) + " 积分";
            if (Snapshot.Buckets.FirstOrDefault(b => b.Name == "奖励额度") is { Remaining: { } bonus }) return bonus.ToString("0.##", CultureInfo.InvariantCulture) + " 奖励额度";
            return Snapshot.Buckets.FirstOrDefault(b => b.Remaining is not null || b.Unlimited) is { } w
                ? w.Unlimited ? w.Name + " · 不限" : w.Remaining is { } left ? w.Name + " · " + FormatAmount(left, w.Unit) : "—"
                : "—";
        }
    }
    private static string FormatAmount(decimal value, string? unit) => unit switch
    {
        "%" => value.ToString("0.#", CultureInfo.InvariantCulture) + "%",
        { Length: > 0 } => value.ToString("0.##", CultureInfo.InvariantCulture) + " " + unit,
        _ => value.ToString("0.##", CultureInfo.InvariantCulture)
    };
    public double? PrimaryWindowPercent => Provider == CreditProvider.MiniMax
        && Snapshot?.Buckets.FirstOrDefault(b => b.IsWindow && !b.Unlimited && b.Unit == "%" && b.Remaining is not null) is { Remaining: { } rem, Total: var tot }
        ? (double)Math.Clamp(tot is > 0 ? rem / tot.Value * 100m : rem, 0m, 100m)
        : null;
    public string? CompactCreditBalanceText
    {
        get
        {
            if (Snapshot is null) return null;
            var creditBuckets = Snapshot.Buckets.Where(b => !b.IsWindow && !b.Unlimited && b.Remaining is not null).ToArray();
            return creditBuckets.Length > 0
                ? creditBuckets.Sum(b => b.Remaining!.Value).ToString("0.##", CultureInfo.InvariantCulture) + " 积分"
                : null;
        }
    }
    public bool HasDisplayValue => Snapshot?.Buckets.Any(b => b.Remaining is not null || b.Unlimited) == true;
    public bool CanSave => Ready && !IsBusy && !IsDemo;
    public bool CanConnect => Ready && !IsBusy && !IsDemo && (!HasSession || NeedsLogin);
    public bool CanDisconnect => Ready && HasSession && !IsBusy && !IsDemo;
    public bool CanRefresh => Ready && HasSession && !IsBusy && !IsDemo;
    public bool CanClearRecords => Ready && !IsBusy && !IsDemo && Snapshot is not null && Records.Count > 0;
    public bool CanClaim => !SupportsAutoClaim
        ? CanRefresh && !NeedsLogin && !ConfirmedToday
        : CanRefresh && !NeedsLogin && !Stale && !ConfirmedToday && Snapshot?.Reward == CreditRewardState.Available;
    public bool HasAttemptForToday => CurrentAttempt is not null;
    public string ClaimLabel => ConfirmedToday ? "今日已领取" : !SupportsAutoClaim ? "去豆包签到" : HasAttemptForToday ? CanRetryToday ? "重试领取" : "先刷新核对" : "领取今日积分";
    public string ClaimToolTip => ConfirmedToday ? "网站或本机记录已确认今日领取成功。" : !SupportsAutoClaim
        ? Settings.DoubaoSilentDesktop ? "在独立隐藏桌面中打开独立豆包活动页并自动签到，不抢占前台焦点。" : "自动查找或打开豆包活动页，点击签到并核对到账状态。"
        : HasAttemptForToday ? CanRetryToday ? "重试前会再次核对网站资格；已领取不会重复发送。" : "上次结果未确认，请先刷新核对。" : "领取前会核对当前资格。";
    public string RewardHint => !SupportsAutoClaim && !ConfirmedToday
        ? Settings.DoubaoSilentDesktop ? "无感模式：将在独立桌面静默签到，不切前台。" : "点击后会自动打开活动页并尝试签到。"
        : !Stale && !NeedsLogin && Snapshot?.RewardSummary is { Length: > 0 } summary ? summary
        : !ConfirmedToday && HasAttemptForToday
            ? CanRetryToday ? "网站仍显示可领，可手动重试。" : "上次结果未确认，请先刷新核对。" : "按北京时间核对当天";
    public bool RotationEnabled => Settings.ShowInTaskbar && HasDisplayValue && (HasSession || IsDemo);
    public ObservableCollection<CreditBucketRow> Buckets { get; } = [];
    public ObservableCollection<CreditRecordRow> Records { get; } = [];
    private DateTimeOffset Now => _clock.GetUtcNow();
    public CreditMonitor(CreditProvider provider, bool demo = false, ICreditClient? client = null, ICreditStorage? storage = null,
        TimeProvider? clock = null, IDoubaoBackgroundCheckIn? doubaoCheckIn = null)
    {
        Provider = provider; IsDemo = demo; _clock = clock ?? TimeProvider.System; _store = storage ?? new CreditStorage(provider, demo);
        _doubaoCheckIn = doubaoCheckIn ?? new DoubaoBackgroundCheckIn();
        _client = client ?? provider switch
        {
            CreditProvider.Trae => new TraeCreditClient(),
            CreditProvider.WorkBuddy => new WorkBuddyCreditClient(),
            CreditProvider.Doubao => new DoubaoCreditClient(),
            CreditProvider.MiniMax => new MiniMaxCreditClient(),
            _ => throw new ArgumentOutOfRangeException(nameof(provider))
        };
        _client.SessionChanged += SaveRotatedAsync;
    }
    public void OpenDoubaoSilentLogin()
    {
        if (!UsesDoubaoDesktop || IsDemo || IsBusy || IsDoubaoSilentLoginActive) return;
        if (_doubaoCheckIn.TryOpenSilentLogin())
        {
            _doubaoSilentLoggingIn = true;
            _doubaoSilentNeedsRelogin = false;
            Feedback = "已打开独立豆包。请登录同一账号，完成后关闭窗口。";
            StartDoubaoSilentLoginWatch();
        }
        else
        {
            Feedback = "未找到豆包客户端的启动入口，请检查是否已安装豆包电脑版。";
        }
        Changed(nameof(Feedback));
        NotifyDoubaoSilentState();
    }

    public bool ResetDoubaoSilentLogin()
    {
        if (!UsesDoubaoDesktop || IsDemo || IsBusy || IsDoubaoSilentLoginActive) return false;
        CancelDoubaoSilentWatch();
        var ok = _doubaoCheckIn.TryResetSilentProfile(out var message);
        if (ok)
        {
            _doubaoSilentLoggingIn = false;
            _doubaoSilentNeedsRelogin = false;
        }
        Feedback = message;
        Changed(nameof(Feedback));
        NotifyDoubaoSilentState();
        return ok;
    }

    public void RefreshDoubaoSilentState()
    {
        if (!UsesDoubaoDesktop || IsDemo || IsBusy) return;
        NotifyDoubaoSilentState();
        if (!_doubaoSilentLoggingIn && _doubaoSilentProfileLocked)
            _ = CleanupLingeringSilentProfileAsync();
    }

    private async Task CleanupLingeringSilentProfileAsync()
    {
        try
        {
            var cleaned = await Task.Run(() => _doubaoCheckIn.TryCleanupHiddenSilentLogin(), _stop.Token);
            if (cleaned && !_disposed) NotifyDoubaoSilentState();
        }
        catch (OperationCanceledException) { }
    }

    private void StartDoubaoSilentLoginWatch()
    {
        CancelDoubaoSilentWatch();
        var watchCts = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _doubaoSilentWatchCts = watchCts;
        _doubaoSilentWatchTask = WatchDoubaoSilentLoginAsync(watchCts);
    }

    private void CancelDoubaoSilentWatch()
    {
        var previous = Interlocked.Exchange(ref _doubaoSilentWatchCts, null);
        if (previous is null) return;
        try { previous.Cancel(); } catch (ObjectDisposedException) { }
    }

    private async Task WatchDoubaoSilentLoginAsync(CancellationTokenSource watchCts)
    {
        var ct = watchCts.Token;
        var started = Now;
        var sawLock = _doubaoCheckIn.IsSilentProfileLocked;
        var sawVisible = _doubaoCheckIn.HasVisibleSilentLoginWindow;
        var hiddenStreak = 0;
        var lastLocked = sawLock;
        var lastInitialized = _doubaoCheckIn.HasSilentProfile;
        try
        {
            while (!ct.IsCancellationRequested && Now - started < TimeSpan.FromMinutes(15))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(600), _clock, ct);
                var locked = _doubaoCheckIn.IsSilentProfileLocked;
                var initialized = _doubaoCheckIn.HasSilentProfile;
                var visible = _doubaoCheckIn.HasVisibleSilentLoginWindow;
                if (locked) sawLock = true;
                if (visible) { sawVisible = true; hiddenStreak = 0; }

                // 豆包点关闭按钮默认缩进系统托盘而非退出；连续约 1.8 秒无可见主窗口时自动优雅退出该独立实例，避免残留双托盘图标并释放锁文件。
                if (sawVisible && !visible && locked)
                {
                    if (++hiddenStreak >= 3)
                    {
                        await Task.Run(() => _doubaoCheckIn.TryCleanupHiddenSilentLogin(ignoreGracePeriod: true), ct);
                        ct.ThrowIfCancellationRequested();
                        locked = _doubaoCheckIn.IsSilentProfileLocked;
                        initialized = _doubaoCheckIn.HasSilentProfile;
                        hiddenStreak = 0;
                    }
                }

                var elapsed = Now - started;

                if (!locked && initialized && (sawLock || sawVisible || elapsed >= TimeSpan.FromSeconds(4)))
                {
                    _doubaoSilentLoggingIn = false;
                    _doubaoSilentNeedsRelogin = false;
                    Feedback = "独立豆包窗口已关闭。下次签到时会检查独立实例的登录状态。";
                    Changed(nameof(Feedback));
                    NotifyDoubaoSilentState();
                    return;
                }
                if (!locked && !initialized && (sawLock || sawVisible || elapsed >= TimeSpan.FromSeconds(15)))
                {
                    _doubaoSilentLoggingIn = false;
                    NotifyDoubaoSilentState();
                    return;
                }
                if (locked != lastLocked || initialized != lastInitialized)
                {
                    lastLocked = locked;
                    lastInitialized = initialized;
                    NotifyDoubaoSilentState();
                }
            }
            if (!ct.IsCancellationRequested)
            {
                _doubaoSilentLoggingIn = false;
                NotifyDoubaoSilentState();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            Interlocked.CompareExchange(ref _doubaoSilentWatchCts, null, watchCts);
            watchCts.Dispose();
        }
    }

    private void NotifyDoubaoSilentState(bool readProfile = true)
    {
        if (readProfile && UsesDoubaoDesktop && !IsDemo)
        {
            _doubaoSilentProfileExists = _doubaoCheckIn.HasSilentProfile;
            _doubaoSilentProfileLocked = _doubaoCheckIn.IsSilentProfileLocked;
        }
        Changed(nameof(HasDoubaoSilentProfile));
        Changed(nameof(IsDoubaoSilentLoginActive));
        Changed(nameof(DoubaoSilentNeedsRelogin));
        Changed(nameof(IsDoubaoSilentReady));
        Changed(nameof(ShowDoubaoSilentLogin));
        Changed(nameof(ShowDoubaoSilentRelogin));
        Changed(nameof(ShowDoubaoSilentLogout));
        Changed(nameof(ShowDoubaoSilentActionRow));
        Changed(nameof(DoubaoSilentStateKey));
        Changed(nameof(DoubaoSilentBadgeText));
        Changed(nameof(DoubaoSilentProfileText));
    }
    private Task SaveRotatedAsync(CreditSession session) => _connecting ? Task.CompletedTask : _store.SaveSessionAsync(session, _operation?.Token ?? _stop.Token);
    public Task StartAsync() => _startup ??= StartCoreAsync();
    private async Task StartCoreAsync()
    {
        try
        {
            if (IsDemo)
            {
                Ready = true; Settings.ShowInTaskbar = false;
                var buckets = Provider switch
                {
                    CreditProvider.Doubao => new CreditBucket[] { new("5h", "5h 额度", 840, 1000, Now.AddHours(3), true), new("7d", "7d 额度", 6300, 10000, Now.AddDays(4), true), new("bonus", "奖励额度", 120, 200, Now.AddDays(6)) },
                    CreditProvider.MiniMax => new CreditBucket[] { new("plan-general-interval", "5h 额度", 76, 100, Now.AddHours(3), true, false, "%"), new("plan-general-weekly", "7d 额度", 91, 100, Now.AddDays(4), true, false, "%"), new("credits-signin", "签到积分", 1200, 1600, Now.AddDays(14)) },
                    _ => [new("base", "基础积分", 1250, 2000, Now.AddDays(12)), new("reward", "奖励积分", 340, 500, Now.AddDays(6))]
                };
                var reward = SupportsAutoClaim ? CreditRewardState.Available : CreditRewardState.NotCheckedIn;
                var plan = Provider == CreditProvider.MiniMax ? "M Plan Pro" : "示例套餐";
                var rewardSummary = Provider == CreditProvider.MiniMax ? "本周第 3 天 · 今日可领 +400 积分" : null;
                Snapshot = new("demo", "示例" + Provider.Name() + "账号", plan, CreditProviders.Day(Now), reward, buckets, Now, null, rewardSummary);
                Feedback = "示例数据：账号与积分均为虚构，不连接网站、不领取或保存。"; Present(); return;
            }
            Settings = await _store.LoadSettingsAsync(_stop.Token); _journal = await _store.LoadJournalAsync(_stop.Token);
            if (!SupportsAutoClaim) Settings.AutoClaim = false;
            try { _client.SetSession(await _store.LoadSessionAsync(_stop.Token)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or System.Text.Json.JsonException or ArgumentException)
            { Feedback = "登录状态无法读取，请重新连接；原文件已保留。"; }
            _stop.Token.ThrowIfCancellationRequested(); Ready = true; Present();
            if (UsesDoubaoDesktop)
            {
                NotifyDoubaoSilentState();
                if (_doubaoSilentProfileLocked) await CleanupLingeringSilentProfileAsync();
            }
            if (HasSession) await RefreshAsync();
            if (!_stop.IsCancellationRequested) _loop = ScheduleAsync();
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or System.Text.Json.JsonException or ArgumentException)
        { Ready = false; Feedback = "积分数据无法读取，原文件已保留；自动领取已暂停。"; Present(); }
    }
    public Task<CreditIdentity> GetIdentityAsync(CancellationToken ct) => _store.GetIdentityAsync(ct);
    public Task RefreshAsync() => WorkAsync(async ct =>
    {
        await FetchCoreAsync(ct);
        Feedback = CurrentAttempt is { State: not CreditAttemptState.Confirmed } attempt
            ? "积分已刷新。" + AttemptMessage(attempt.State, attempt.Message, attempt.Error) + (CanRetryToday ? "网站仍显示可领，可手动重试。" : "") : "积分与领取状态已更新。";
    });
    private async Task FetchCoreAsync(CancellationToken ct)
    {
        var snapshot = await _client.FetchAsync(ct); ct.ThrowIfCancellationRequested();
        if (snapshot.AccountId != _client.Session?.AccountId) throw new CreditException("账号身份发生变化，请重新连接。", 401);
        Snapshot = snapshot; NeedsLogin = false; Stale = false; _dataIssue = false;
        _nextRefresh = Now.AddMinutes(Settings.RefreshMinutes);
        var key = CreditJournal.Key(snapshot.AccountId, snapshot.Date);
        if (snapshot.Reward == CreditRewardState.Claimed && _journal.Attempts.TryGetValue(key, out var attempt) && attempt.State != CreditAttemptState.Confirmed)
        { attempt.State = CreditAttemptState.Confirmed; attempt.Error = null; attempt.Message = "网站已确认今日奖励已领取。"; await PersistAsync(ct); }
    }
    public Task ClaimAsync(bool automatic = false) => WorkAsync(async ct =>
    {
        if (automatic && (!AutoPlanEnabled || NeedsLogin)) return;
        if (UsesDoubaoDesktop)
        {
            if (!HasSession || NeedsLogin) { Feedback = "请先连接豆包账号。"; return; }
            ShowClaimProgress(automatic ? "自动签到正在核对豆包今日签到状态…" : "正在核对豆包今日签到状态…");
        }
        await FetchCoreAsync(ct); var snapshot = Snapshot!;
        if (automatic && TimeOnly.FromDateTime(Now.ToOffset(TimeSpan.FromHours(8)).DateTime) < TimeOnly.ParseExact(Settings.RunAt, "HH:mm", CultureInfo.InvariantCulture))
        { Feedback = "尚未到计划执行时间。"; return; }
        if (UsesDoubaoDesktop && snapshot.Date != CreditProviders.Day(Now))
        { Feedback = "豆包返回的日期与今天不符，请刷新积分。"; return; }
        if (_journal.LatestDays.TryGetValue(snapshot.AccountId, out var latest) && snapshot.Date < latest) throw new CreditException("网站日期发生回退，领取已暂停，请核对网站日期。");
        _journal.LatestDays[snapshot.AccountId] = snapshot.Date;
        var key = CreditJournal.Key(snapshot.AccountId, snapshot.Date);
        if (UsesDoubaoDesktop)
        {
            if (ConfirmedToday) { Feedback = "已确认今天的豆包奖励已领取。"; return; }
            if (automatic && _journal.Attempts.ContainsKey(key)) { Feedback = "上次签到结果待核对，自动签到只查询状态。"; return; }
            if (snapshot.Reward != CreditRewardState.NotCheckedIn) { Feedback = "豆包尚未确认今天可以签到，请稍后刷新积分。"; return; }
            ShowClaimProgress(Settings.DoubaoSilentDesktop
                ? "正在独立桌面静默打开豆包活动页，等待“立即签到”…"
                : "正在查找或打开豆包活动页，等待“立即签到”…");
        }
        else if (snapshot.Reward != CreditRewardState.Available) { Feedback = "当前状态：" + RewardText + "，没有发送领取请求。"; return; }

        var activity = UsesDoubaoDesktop ? await _doubaoCheckIn.PrepareAsync(ct, Settings.DoubaoSilentDesktop) : null;
        await using var temporaryPage = activity?.TemporaryPage;
        var desktop = activity?.Target;
        if (activity is not null)
        {
            ct.ThrowIfCancellationRequested();
            if (activity.Status != DoubaoActivityStatus.Ready || desktop is null)
            {
                if (activity.Status == DoubaoActivityStatus.LoginRequired)
                {
                    _doubaoSilentNeedsRelogin = true;
                    NotifyDoubaoSilentState();
                }
                if (activity.Status == DoubaoActivityStatus.WaitingForButton)
                {
                    await FetchCoreAsync(ct);
                    if (ConfirmedToday) { Feedback = "已确认今天的豆包奖励已领取。"; return; }
                }
                Feedback = activity.Status switch
                {
                    DoubaoActivityStatus.LoginRequired => "独立豆包实例尚未登录或登录已失效，请先点“登录独立豆包”登录同一账号并关闭窗口后再试。",
                    DoubaoActivityStatus.ProfileInUse => "独立豆包登录窗口仍在运行，请先关闭该窗口后再执行无感签到。",
                    DoubaoActivityStatus.WaitingForButton => "等待结束，活动页仍未显示可用的“立即签到”。可以再次点击“去豆包签到”。",
                    DoubaoActivityStatus.PageMissing => "等待结束，仍未找到豆包活动页。点击“去豆包签到”可重新打开。",
                    DoubaoActivityStatus.MultiplePages => "找到了多个豆包活动页。请保留一个，再点击“去豆包签到”。",
                    DoubaoActivityStatus.ClientMissing => "未找到豆包客户端的启动入口，请检查是否已安装豆包电脑版。",
                    DoubaoActivityStatus.OpenFailed => "豆包活动页未能打开，可以再次点击“去豆包签到”。",
                    _ => "暂时无法读取豆包活动页，可以再次点击“去豆包签到”。"
                };
                return;
            }
            if (Settings.DoubaoSilentDesktop && _doubaoSilentNeedsRelogin)
            {
                _doubaoSilentNeedsRelogin = false;
                NotifyDoubaoSilentState(readProfile: false);
            }
            if (snapshot.Date != CreditProviders.Day(Now)) { Feedback = "已跨过北京时间零点，请重新核对今天的签到状态。"; return; }
        }
        var attempt = new CreditAttempt { State = CreditAttemptState.Sending, At = Now, Message = "领取请求已记录，正在发送。" };
        if (_journal.Attempts.TryGetValue(key, out var previous))
        {
            if (previous.State == CreditAttemptState.Confirmed) { Feedback = "今天已确认领取成功，没有重复发送。"; return; }
            if (automatic) { Feedback = "上次领取结果未确认，自动计划只核对状态；可按当前资格手动重试。"; return; }
            attempt.PreviousAttempts.AddRange(previous.PreviousAttempts);
            attempt.PreviousAttempts.Add(new(previous.State, previous.At, previous.Message, previous.Error));
        }
        _journal.Attempts[key] = attempt;
        void RestorePreviousAttempt()
        {
            if (previous is null) _journal.Attempts.Remove(key);
            else _journal.Attempts[key] = previous;
        }
        try { await PersistAsync(ct); }
        catch { RestorePreviousAttempt(); throw; }
        var confirming = false;
        try
        {
            if (desktop is not null)
            {
                if (snapshot.Date != CreditProviders.Day(Now) || !await _doubaoCheckIn.InvokeAsync(desktop, snapshot.Date, ct))
                {
                    RestorePreviousAttempt();
                    await PersistAsync(CancellationToken.None);
                    Feedback = "豆包活动页已变化，本次未点击签到。可以再次点击“去豆包签到”。";
                    return;
                }
            }
            else await _client.ClaimAsync(snapshot, ct);
            confirming = true; ct.ThrowIfCancellationRequested();
            if (desktop is not null) ShowClaimProgress("已点击豆包签到，正在核对领取结果…");
            await FetchCoreAsync(ct);
            attempt.State = Snapshot!.Date == snapshot.Date && Snapshot.Reward == CreditRewardState.Claimed ? CreditAttemptState.Confirmed : CreditAttemptState.Uncertain;
            attempt.Message = attempt.State == CreditAttemptState.Confirmed ? "网站已确认今日奖励已领取。" : "请求已受理，到账状态待核对；请先刷新。";
            await PersistAsync(ct); Feedback = attempt.Message;
        }
        catch (Exception ex)
        {
            attempt.State = CreditAttemptState.Uncertain;
            attempt.Error = DescribeClaimError(ex, confirming);
            if (!Ready) attempt.Error.Kind = CreditAttemptFailure.Storage;
            attempt.Message = ClaimErrorMessage(attempt.Error) + "请先刷新核对。";
            try { await PersistAsync(CancellationToken.None); }
            catch (CreditException) { Feedback = "领取结果与记录待核对，自动领取已暂停。"; }
            throw;
        }
    });
    private void ShowClaimProgress(string message)
    {
        Feedback = message;
        Changed(nameof(Feedback));
    }
    private static CreditAttemptError DescribeClaimError(Exception ex, bool confirming) => new()
    {
        DuringConfirmation = confirming,
        Kind = ex switch
        {
            OperationCanceledException => CreditAttemptFailure.Cancelled,
            CreditException { StatusCode: 408 } => CreditAttemptFailure.Timeout,
            CreditException => CreditAttemptFailure.Website,
            HttpRequestException => CreditAttemptFailure.Network,
            IOException or UnauthorizedAccessException or CryptographicException => CreditAttemptFailure.Storage,
            _ => CreditAttemptFailure.Unknown
        },
        HttpStatusCode = (ex as CreditException)?.StatusCode is >= 100 and <= 599 ? ((CreditException)ex).StatusCode : null,
        BusinessCode = (ex as CreditException)?.BusinessCode
    };
    private static string ClaimErrorMessage(CreditAttemptError error)
    {
        var phase = error.DuringConfirmation ? "领取后的状态核对" : "领取请求";
        var reason = error.Kind switch
        {
            CreditAttemptFailure.Website => "未获网站确认", CreditAttemptFailure.Timeout => "超时",
            CreditAttemptFailure.Cancelled => "已取消", CreditAttemptFailure.Network => "网络连接失败",
            CreditAttemptFailure.Storage => "本机数据保存失败", _ => "未完成"
        };
        var codes = new List<string>();
        if (error.HttpStatusCode is { } http) codes.Add("HTTP " + http);
        if (error.BusinessCode is { } business) codes.Add("网站错误码 " + business);
        return phase + reason + (codes.Count == 0 ? "" : "（" + string.Join("，", codes) + "）") + "。";
    }
    private static string AttemptMessage(CreditAttemptState state, string message, CreditAttemptError? error) =>
        error is not null ? ClaimErrorMessage(error) : state == CreditAttemptState.Confirmed ? message : "上次领取结果未确认。";
    private async Task PersistAsync(CancellationToken ct)
    {
        try { await _store.SaveJournalAsync(_journal, ct); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        { Ready = false; throw new CreditException("领取记录保存失败，领取已暂停，避免重复请求。"); }
    }
    public async Task<bool> ConnectAsync(CreditSession session, CancellationToken cancellationToken = default)
    {
        var success = false;
        await WorkAsync(async ct =>
        {
            var previous = _client.Session; _connecting = true;
            try
            {
                _client.SetSession(session); var snapshot = await _client.FetchAsync(ct); ct.ThrowIfCancellationRequested();
                if (snapshot.AccountId != session.AccountId) throw new CreditException("登录身份与积分身份不一致，请重新连接。");
                await _store.SaveSessionAsync(_client.Session, ct);
                Snapshot = snapshot; Stale = false; NeedsLogin = false; _dataIssue = false; _nextRefresh = Now.AddMinutes(Settings.RefreshMinutes);
                Feedback = "账号已连接，积分已更新。"; success = true;
            }
            finally { if (!success) _client.SetSession(previous); _connecting = false; }
        }, affectsSnapshot: false, cancellationToken: cancellationToken);
        return success;
    }
    public Task DisconnectAsync() => WorkAsync(async ct =>
    { await _store.SaveSessionAsync(null, ct); _client.SetSession(null); Snapshot = null; NeedsLogin = false; Stale = false; _dataIssue = false; Feedback = "已退出本机连接，领取记录保留。"; }, network: false, affectsSnapshot: false);
    public async Task<bool> SaveSettingsAsync(CreditSettings draft)
    {
        var success = false;
        await WorkAsync(async ct =>
        {
            var saved = draft.Copy();
            if (!SupportsAutoClaim) saved.AutoClaim = false;
            saved.Validate(); await _store.SaveSettingsAsync(saved, ct); Settings = saved;
            _nextRefresh = Now.AddMinutes(saved.RefreshMinutes);
            _nextAutoAttempt = DateTimeOffset.MinValue;
            Feedback = "刷新设置与计划已保存。";
            success = true;
        }, network: false, affectsSnapshot: false);
        return success;
    }
    private async Task WorkAsync(Func<CancellationToken, Task> action, bool network = true, bool affectsSnapshot = true, CancellationToken cancellationToken = default)
    {
        if (_disposed || IsDemo || !Ready) return;
        if (!await _gate.WaitAsync(0)) return;
        try
        {
            if (_stop.IsCancellationRequested || cancellationToken.IsCancellationRequested) return;
            if (network && Now < _retryAt) { Feedback = "请求过于频繁，请等待网站允许后再试。"; return; }
            using var operation = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token, cancellationToken); _operation = operation;
            IsBusy = true; Present(); await action(operation.Token);
        }
        catch (Exception ex) when (ex is CreditException or HttpRequestException or IOException or UnauthorizedAccessException or CryptographicException or OperationCanceledException or ArgumentException or FormatException)
        {
            Feedback = ex switch { CreditException known => known.Message, OperationCanceledException => "请求已取消；已发送的领取结果待核对。", IOException or UnauthorizedAccessException or CryptographicException => "本机数据保存失败，原文件保留，请检查后再试。", ArgumentException or FormatException => "配置格式无法识别，请检查设置或重新连接。", _ => "网络请求失败，请稍后刷新状态。" };
            if (affectsSnapshot) { Stale = Snapshot is not null; _dataIssue = true; }
            if (affectsSnapshot && ex is CreditException { StatusCode: 401 }) NeedsLogin = true;
            if (ex is CreditException { RetryAfter: { } retry }) _retryAt = Now + (retry < DateTimeOffset.MaxValue - Now ? retry : DateTimeOffset.MaxValue - Now);
            if (network) { _nextRefresh = Now.AddMinutes(5); _nextAutoAttempt = Now.AddMinutes(5); }
        }
        finally { IsBusy = false; _operation = null; Present(); _gate.Release(); }
    }
    public void Cancel() => _operation?.Cancel();
    public void Wake() { if (!_disposed) _nextRefresh = DateTimeOffset.MinValue; }
    private bool AutoPlanEnabled => UsesDoubaoDesktop ? Settings.AutoDoubaoDesktop : Settings.AutoClaim;
    private async Task ScheduleAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(30), _clock, _stop.Token);
                await CheckScheduleAsync();
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { }
    }
    internal async Task CheckScheduleAsync()
    {
        if (!Ready || !HasSession || NeedsLogin || Now < _retryAt) return;
        var today = CreditProviders.Day(Now);
        var at = TimeOnly.FromDateTime(Now.ToOffset(TimeSpan.FromHours(8)).DateTime);
        var shouldClaim = AutoPlanEnabled && Now >= _nextAutoAttempt && at >= TimeOnly.ParseExact(Settings.RunAt, "HH:mm", CultureInfo.InvariantCulture) &&
            (Snapshot?.Date != today || Snapshot.Reward is CreditRewardState.Available or CreditRewardState.NotCheckedIn or CreditRewardState.Unknown) &&
            !_journal.Attempts.ContainsKey(CreditJournal.Key(_client.Session!.AccountId, today));
        if (shouldClaim) { _nextAutoAttempt = Now.AddMinutes(5); await ClaimAsync(true); }
        else if (Now >= _nextRefresh) await RefreshAsync();
    }
    public Task ClearRecordsAsync() => WorkAsync(async ct =>
    {
        if (Snapshot is not { } snapshot) return;
        var accountId = snapshot.AccountId;
        var today = CreditProviders.Day(Now);
        var keepDate = snapshot.Date < today ? snapshot.Date : today;
        var next = new CreditJournal
        {
            Attempts = new(_journal.Attempts), LatestDays = new(_journal.LatestDays),
            RecordsClearedBefore = new(_journal.RecordsClearedBefore)
        };
        var cutoff = Now;
        foreach (var (key, attempt) in _journal.Attempts)
        {
            if (!CreditJournal.TryGetDay(key, accountId, out var day)) continue;
            if (day < keepDate) { next.Attempts.Remove(key); continue; }
            next.Attempts[key] = new()
            {
                State = attempt.State, At = attempt.At, Error = attempt.Error, Message = attempt.Message,
                PreviousAttempts = [.. attempt.PreviousAttempts]
            };
            if (attempt.At > cutoff) cutoff = attempt.At;
        }
        if (next.LatestDays.GetValueOrDefault(accountId) < keepDate) next.LatestDays[accountId] = keepDate;
        next.RecordsClearedBefore[accountId] = cutoff;
        await _store.SaveJournalAsync(next, ct);
        _journal = next;
        Feedback = "已清空本地领取记录；当天的防重复状态已保留。";
    }, network: false, affectsSnapshot: false);

    private void Present()
    {
        Buckets.Clear(); foreach (var bucket in Snapshot?.Buckets ?? []) Buckets.Add(new(bucket));
        Records.Clear();
        if (Snapshot is { } snapshot)
        {
            var hasCutoff = _journal.RecordsClearedBefore.TryGetValue(snapshot.AccountId, out var clearedBefore);
            foreach (var attempt in _journal.Attempts.Where(p => CreditJournal.TryGetDay(p.Key, snapshot.AccountId, out _))
                .SelectMany(p => p.Value.PreviousAttempts.AsEnumerable().Reverse().Prepend(new(p.Value.State, p.Value.At, p.Value.Message, p.Value.Error)))
                .Where(a => !hasCutoff || a.At > clearedBefore)
                .OrderByDescending(a => a.At).Take(30))
                Records.Add(new(attempt.At.ToLocalTime().ToString("MM-dd HH:mm:ss"), attempt.State == CreditAttemptState.Confirmed ? "已确认" : "待核对", AttemptMessage(attempt.State, attempt.Message, attempt.Error)));
        }
        Changed(null);
    }
    internal void PreviewSnapshot(CreditSnapshot? snapshot, bool stale = false, bool needsLogin = false)
    { if (!IsDemo) return; Snapshot = snapshot; Stale = stale; NeedsLogin = needsLogin; Present(); }
    internal void PreviewClaimAttempt(CreditAttempt? attempt)
    {
        if (!IsDemo || Snapshot is not { } snapshot) return;
        var key = CreditJournal.Key(snapshot.AccountId, snapshot.Date);
        if (attempt is null) _journal.Attempts.Remove(key); else _journal.Attempts[key] = attempt;
        Present();
    }
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return; _disposed = true; _stop.Cancel(); _operation?.Cancel();
        CancelDoubaoSilentWatch();
        if (_startup is not null) await _startup;
        if (_loop is not null) await _loop;
        if (_doubaoSilentWatchTask is not null) await _doubaoSilentWatchTask;
        await _gate.WaitAsync(); _gate.Release();
        _client.SessionChanged -= SaveRotatedAsync; _client.Dispose(); _gate.Dispose(); _stop.Dispose();
    }
}

public sealed record CreditRecordRow(string Time, string State, string Message);
public sealed class CreditBucketRow(CreditBucket bucket)
{
    public string Name => bucket.Name;
    public string Remaining => bucket.Unlimited ? "不限" : bucket.Remaining is { } left ? Format(left, bucket.Unit) : "—";
    public string Total => bucket.Total is { } total ? "/ " + Format(total, bucket.Unit) : "总量未知";
    public string Expiry => bucket.ExpiresAt is { } at ? (bucket.IsWindow ? "重置 " : "到期 ") + at.ToOffset(TimeSpan.FromHours(8)).ToString("MM-dd HH:mm") : "时间待网站确认";
    public double Fraction => bucket.Total > 0 && bucket.Remaining is { } left ? (double)Math.Clamp(left / bucket.Total.Value * 100, 0, 100) : 0;
    private static string Format(decimal value, string? unit) => unit switch
    {
        "%" => value.ToString("0.#", CultureInfo.InvariantCulture) + "%",
        { Length: > 0 } => value.ToString("0.##", CultureInfo.InvariantCulture) + " " + unit,
        _ => value.ToString("0.##", CultureInfo.InvariantCulture)
    };
}
