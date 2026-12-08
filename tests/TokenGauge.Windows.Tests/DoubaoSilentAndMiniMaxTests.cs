using System.Text.Json;
using TokenGauge.Core;
using Xunit;

namespace TokenGauge.Tests;

public class DoubaoSilentAndMiniMaxTests
{
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 2, 0, 10, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class MemoryStore(CreditSession? session = null, CreditSettings? settings = null) : ICreditStorage
    {
        public CreditSettings Settings = settings ?? new();
        public CreditSession? Session = session;
        private string _journal = "{}";
        public Task<CreditSettings> LoadSettingsAsync(CancellationToken ct) => Task.FromResult(Settings.Copy());
        public Task SaveSettingsAsync(CreditSettings s, CancellationToken ct) { Settings = s.Copy(); return Task.CompletedTask; }
        public Task<CreditSession?> LoadSessionAsync(CancellationToken ct) => Task.FromResult(Session);
        public Task SaveSessionAsync(CreditSession? s, CancellationToken ct) { Session = s; return Task.CompletedTask; }
        public Task<CreditJournal> LoadJournalAsync(CancellationToken ct) => Task.FromResult(JsonSerializer.Deserialize<CreditJournal>(_journal)!);
        public Task SaveJournalAsync(CreditJournal j, CancellationToken ct) { _journal = JsonSerializer.Serialize(j); return Task.CompletedTask; }
        public Task<CreditIdentity> GetIdentityAsync(CancellationToken ct) => Task.FromResult(CreditIdentity.Create());
    }

    private sealed class DoubaoStubClient(TimeProvider clock) : ICreditClient
    {
        public CreditProvider Provider => CreditProvider.Doubao;
        public CreditSession? Session { get; private set; }
        public event Func<CreditSession, Task>? SessionChanged { add { } remove { } }
        public CreditRewardState Reward = CreditRewardState.NotCheckedIn;
        public void SetSession(CreditSession? session) => Session = session;
        public Task<CreditSnapshot> FetchAsync(CancellationToken ct) => Task.FromResult(new CreditSnapshot(
            Session!.AccountId, Session.Name, null, CreditProviders.Day(clock.GetUtcNow()), Reward,
            [new("bonus", "奖励额度", 120, 200)], clock.GetUtcNow()));
        public Task ClaimAsync(CreditSnapshot snapshot, CancellationToken ct) => Task.CompletedTask;
        public void Dispose() { }
    }

    private sealed class TemporaryHandle(Action onClose) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() { onClose(); return ValueTask.CompletedTask; }
    }

    private sealed class SilentAwareDoubaoDesktop : IDoubaoBackgroundCheckIn
    {
        public bool LastSilentFlag { get; private set; }
        public bool HasSilentProfile { get; set; } = true;
        public bool IsSilentProfileLocked { get; set; }
        public bool HasVisibleSilentLoginWindow { get; set; }
        public int OpenLoginCalls { get; private set; }
        public int CleanupCalls { get; private set; }
        public int ResetCalls { get; private set; }
        public int Invokes { get; private set; }
        public int Closes { get; private set; }
        public DoubaoActivityStatus NextStatus { get; set; } = DoubaoActivityStatus.Ready;
        public Func<Task>? AfterInvoke { get; set; }
        public Action? OnOpenSilentLogin { get; set; }
        public bool TryOpenSilentLogin() { OpenLoginCalls++; OnOpenSilentLogin?.Invoke(); return true; }
        public bool TryCleanupHiddenSilentLogin(bool ignoreGracePeriod = false)
        {
            CleanupCalls++;
            if (HasVisibleSilentLoginWindow || !IsSilentProfileLocked) return false;
            IsSilentProfileLocked = false;
            return true;
        }
        public bool TryResetSilentProfile(out string message)
        {
            ResetCalls++;
            if (IsSilentProfileLocked) { message = "独立豆包窗口仍在运行，请先关闭该窗口后再退出独立登录。"; return false; }
            HasSilentProfile = false;
            message = "已退出独立豆包登录，独立配置已清除。";
            return true;
        }
        public Task<DoubaoActivityResult> PrepareAsync(CancellationToken ct) => PrepareAsync(ct, silent: false);
        public Task<DoubaoActivityResult> PrepareAsync(CancellationToken ct, bool silent)
        {
            LastSilentFlag = silent;
            if (NextStatus != DoubaoActivityStatus.Ready)
                return Task.FromResult(new DoubaoActivityResult(NextStatus));
            return Task.FromResult(new DoubaoActivityResult(DoubaoActivityStatus.Ready, new(7, 8, 9, "silent-doc"),
                new TemporaryHandle(() => Closes++)));
        }
        public async Task<bool> InvokeAsync(DoubaoActivityTarget target, DateOnly day, CancellationToken ct)
        {
            Invokes++;
            if (AfterInvoke is not null) await AfterInvoke();
            return true;
        }
    }

    [Theory]
    [InlineData(DoubaoActivityStatus.LoginRequired, "登录独立豆包")]
    [InlineData(DoubaoActivityStatus.ProfileInUse, "关闭该窗口")]
    public async Task DoubaoSilentDesktopModeHandlesMissingLoginAndProfileLockWithoutWritingSending(DoubaoActivityStatus status, string expectedHint)
    {
        var store = new MemoryStore(
            new() { Provider = CreditProvider.Doubao, AccountId = "fictional-user", Name = "虚构用户", Cookie = "sessionid=fictional" },
            new() { DoubaoSilentDesktop = true });
        var clock = new Clock();
        var site = new DoubaoStubClient(clock);
        var desktop = new SilentAwareDoubaoDesktop { NextStatus = status };
        await using var monitor = new CreditMonitor(CreditProvider.Doubao, client: site, storage: store, clock: clock, doubaoCheckIn: desktop);
        await monitor.StartAsync();

        await monitor.ClaimAsync();
        Assert.True(desktop.LastSilentFlag);
        Assert.Equal(0, desktop.Invokes);
        Assert.Contains(expectedHint, monitor.Feedback);
        Assert.Empty((await store.LoadJournalAsync(default)).Attempts);
    }

    [Fact]
    public async Task DoubaoSilentDesktopModeClaimsAndClosesTemporarySession()
    {
        var store = new MemoryStore(
            new() { Provider = CreditProvider.Doubao, AccountId = "fictional-user", Name = "虚构用户", Cookie = "sessionid=fictional" },
            new() { DoubaoSilentDesktop = true });
        var clock = new Clock();
        var site = new DoubaoStubClient(clock);
        var desktop = new SilentAwareDoubaoDesktop { AfterInvoke = () => { site.Reward = CreditRewardState.Claimed; return Task.CompletedTask; } };
        await using var monitor = new CreditMonitor(CreditProvider.Doubao, client: site, storage: store, clock: clock, doubaoCheckIn: desktop);
        await monitor.StartAsync();

        await monitor.ClaimAsync();
        Assert.True(desktop.LastSilentFlag);
        Assert.Equal(1, desktop.Invokes);
        Assert.Equal(1, desktop.Closes);
        Assert.Equal("已领取", monitor.RewardText);

        monitor.OpenDoubaoSilentLogin();
        Assert.Equal(1, desktop.OpenLoginCalls);
    }

    [Fact]
    public async Task DoubaoSilentDesktopToggleTracksUnsavedChangesAndPersists()
    {
        var store = new MemoryStore(
            new() { Provider = CreditProvider.Doubao, AccountId = "fictional-user", Name = "虚构用户", Cookie = "sessionid=fictional" });
        var clock = new Clock();
        var site = new DoubaoStubClient(clock);
        await using var monitor = new CreditMonitor(CreditProvider.Doubao, client: site, storage: store, clock: clock, doubaoCheckIn: new SilentAwareDoubaoDesktop());
        await monitor.StartAsync();
        using var view = new CreditViewModel(monitor);

        Assert.False(view.HasUnsavedChanges);
        view.DoubaoSilentDesktop = true;
        Assert.True(view.HasUnsavedChanges);

        view.DiscardChanges();
        Assert.False(view.HasUnsavedChanges);
        Assert.False(view.DoubaoSilentDesktop);

        view.DoubaoSilentDesktop = true;
        Assert.True(await view.SaveAsync());
        Assert.True(monitor.Settings.DoubaoSilentDesktop);
    }

    [Fact]
    public void DoubaoHiddenDesktopHelpersDetectLoginUrlsStatusesAndLockFile()
    {
        Assert.True(DoubaoHiddenDesktopCheckIn.IsLoginRedirectAddress("chrome://doubao-login/login?locale=zh"));
        Assert.True(DoubaoHiddenDesktopCheckIn.IsLoginRedirectAddress("https://www.doubao.com/chat/?ghh=1&loginSuccessBackUrl=%2Fpc%2Fagent-explore"));
        Assert.False(DoubaoHiddenDesktopCheckIn.IsLoginRedirectAddress("https://www.doubao.com/pc/agent-explore?enter_method=fixed_entry"));
        Assert.Equal(DoubaoActivityStatus.LoginRequired, DoubaoHiddenDesktopCheckIn.ParseStatus("LOGIN_REQUIRED"));
        Assert.Equal(DoubaoActivityStatus.ProfileInUse, DoubaoHiddenDesktopCheckIn.ParseStatus("PROFILE_IN_USE"));

        var dir = Path.Combine(Path.GetTempPath(), "TokenGauge-lock-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            Assert.False(DoubaoHiddenDesktopCheckIn.IsProfileLocked(dir));
            var lockPath = Path.Combine(dir, "lockfile");
            using (var held = new FileStream(lockPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.True(DoubaoHiddenDesktopCheckIn.IsProfileLocked(dir));
            }
            Assert.False(DoubaoHiddenDesktopCheckIn.IsProfileLocked(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    private sealed class MiniMaxStubClient : ICreditClient
    {
        public CreditProvider Provider => CreditProvider.MiniMax;
        public CreditSession? Session { get; private set; }
        public event Func<CreditSession, Task>? SessionChanged { add { } remove { } }
        public bool Claimed;
        public int Claims;
        public void SetSession(CreditSession? session) => Session = session;
        public Task<CreditSnapshot> FetchAsync(CancellationToken ct) => Task.FromResult(new CreditSnapshot(
            Session!.AccountId, Session.Name, "M Plan Pro", new(2026, 12, 2),
            Claimed ? CreditRewardState.Claimed : CreditRewardState.Available,
            [
                new("plan-general-interval", "5h 额度", 76, 100, new DateTimeOffset(2026, 12, 2, 5, 0, 0, TimeSpan.Zero), true, false, "%"),
                new("credits-signin", "签到积分", Claimed ? 1600 : 1200, 1600, new DateTimeOffset(2026, 12, 16, 0, 0, 0, TimeSpan.Zero))
            ],
            DateTimeOffset.UtcNow, null, Claimed ? "连续签到 3 天 · 今日已领 +400 积分" : "本周第 3 天 · 今日可领 +400 积分"));
        public Task ClaimAsync(CreditSnapshot snapshot, CancellationToken ct) { Claims++; Claimed = true; return Task.CompletedTask; }
        public void Dispose() { }
    }

    [Fact]
    public async Task MiniMaxMonitorDisplaysWindowsAndCreditsAndCompletesDailyClaim()
    {
        var store = new MemoryStore(
            new() { Provider = CreditProvider.MiniMax, AccountId = "fictional-mm-uid", Name = "虚构海螺", AccessToken = "fictional-mmoat", Domain = "agent.minimaxi.com" });
        var site = new MiniMaxStubClient();
        await using var monitor = new CreditMonitor(CreditProvider.MiniMax, client: site, storage: store, clock: new Clock());
        await monitor.StartAsync();

        Assert.Equal("MiniMax监控", monitor.Name);
        Assert.Equal("MiniMax积分", monitor.TaskbarTitle);
        Assert.Equal("M Plan Pro", monitor.PlanText);
        Assert.Equal("5h 76% · 1200 积分", monitor.BalanceText);
        Assert.Contains("本周第 3 天", monitor.RewardHint);
        Assert.Equal("76%", monitor.Buckets[0].Remaining);
        Assert.Equal("/ 100%", monitor.Buckets[0].Total);
        Assert.True(monitor.CanClaim);

        await monitor.ClaimAsync();
        Assert.Equal(1, site.Claims);
        Assert.Equal("已领取", monitor.RewardText);
        Assert.Equal("5h 76% · 1600 积分", monitor.BalanceText);
        Assert.False(monitor.CanClaim);
    }

    [Fact]
    public async Task DoubaoSilentWatcherAutoUpdatesToReadyOnWindowCloseAndSupportsReset()
    {
        var store = new MemoryStore(
            new() { Provider = CreditProvider.Doubao, AccountId = "fictional-user", Name = "虚构用户", Cookie = "sessionid=fictional" },
            new() { DoubaoSilentDesktop = true });
        var clock = new Clock();
        var site = new DoubaoStubClient(clock);
        var desktop = new SilentAwareDoubaoDesktop { HasSilentProfile = false, IsSilentProfileLocked = false };
        desktop.OnOpenSilentLogin = () => { desktop.IsSilentProfileLocked = true; desktop.HasSilentProfile = true; };

        await using var monitor = new CreditMonitor(CreditProvider.Doubao, client: site, storage: store, clock: clock, doubaoCheckIn: desktop);
        await monitor.StartAsync();

        // 主账号已登录时隐藏连接按钮，只提供退出，且保存仍可用
        Assert.True(monitor.IsSignedIn);
        Assert.False(monitor.ShowConnectAction);
        Assert.True(monitor.ShowDisconnectOnly);
        Assert.True(monitor.CanSave);
        Assert.Equal("已登录", monitor.AuthBadgeText);

        // 独立豆包初始未登录
        Assert.True(monitor.ShowDoubaoSilentLogin);
        Assert.False(monitor.IsDoubaoSilentReady);
        Assert.Equal("未登录", monitor.DoubaoSilentBadgeText);

        // 打开独立登录窗口后立即进入“登录中”
        var readySignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        monitor.PropertyChanged += (_, _) => { if (monitor.IsDoubaoSilentReady) readySignal.TrySetResult(); };
        monitor.OpenDoubaoSilentLogin();
        Assert.True(monitor.IsDoubaoSilentLoginActive);
        Assert.Equal("登录中", monitor.DoubaoSilentBadgeText);
        Assert.False(monitor.ShowDoubaoSilentLogin);

        // 关闭登录窗口（锁文件释放）后后台监听自动切到“已配置”，无需手动刷新
        desktop.IsSilentProfileLocked = false;
        await readySignal.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(monitor.IsDoubaoSilentReady);
        Assert.False(monitor.ShowDoubaoSilentLogin);
        Assert.True(monitor.ShowDoubaoSilentLogout);
        Assert.Equal("已配置", monitor.DoubaoSilentBadgeText);

        // 独立豆包会话失效时切到“需重登”
        desktop.NextStatus = DoubaoActivityStatus.LoginRequired;
        await monitor.ClaimAsync();
        Assert.True(monitor.DoubaoSilentNeedsRelogin);
        Assert.True(monitor.ShowDoubaoSilentRelogin);
        Assert.Equal("需重登", monitor.DoubaoSilentBadgeText);

        // 退出独立登录清除配置并恢复“登录独立豆包”入口
        Assert.True(monitor.ResetDoubaoSilentLogin());
        Assert.False(monitor.HasDoubaoSilentProfile);
        Assert.True(monitor.ShowDoubaoSilentLogin);
        Assert.Equal("未登录", monitor.DoubaoSilentBadgeText);

        // 主账号退出登录后恢复“连接账号”入口
        await monitor.DisconnectAsync();
        Assert.False(monitor.IsSignedIn);
        Assert.True(monitor.ShowConnectAction);
        Assert.False(monitor.ShowDisconnectAction);
        Assert.Equal("未连接", monitor.AuthBadgeText);
    }

    [Fact]
    public void DoubaoHiddenDesktopResetRespectsLockFileAndClearsDirectory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "TokenGauge-reset-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "Local State"), "{}");
            var hidden = new DoubaoHiddenDesktopCheckIn(dir);
            Assert.True(hidden.HasInitializedProfile);

            var lockPath = Path.Combine(dir, "lockfile");
            using (var held = new FileStream(lockPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.True(hidden.IsProfileInUse);
                Assert.False(hidden.TryResetProfile(out var lockedMsg));
                Assert.Contains("关闭", lockedMsg);
            }

            Assert.False(hidden.IsProfileInUse);
            Assert.True(hidden.TryResetProfile(out _));
            Assert.False(hidden.HasInitializedProfile);
            Assert.False(Directory.Exists(dir));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task DoubaoSilentWatcherAutoExitsTrayResidentInstanceAfterLoginWindowCloses()
    {
        var store = new MemoryStore(
            new() { Provider = CreditProvider.Doubao, AccountId = "fictional-user", Name = "虚构用户", Cookie = "sessionid=fictional" },
            new() { DoubaoSilentDesktop = true });
        var clock = new Clock();
        var site = new DoubaoStubClient(clock);
        var desktop = new SilentAwareDoubaoDesktop { HasSilentProfile = false, IsSilentProfileLocked = false, HasVisibleSilentLoginWindow = false };
        desktop.OnOpenSilentLogin = () =>
        {
            desktop.HasSilentProfile = true;
            desktop.IsSilentProfileLocked = true;
            desktop.HasVisibleSilentLoginWindow = true;
        };

        await using var monitor = new CreditMonitor(CreditProvider.Doubao, client: site, storage: store, clock: clock, doubaoCheckIn: desktop);
        await monitor.StartAsync();

        var readySignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        monitor.PropertyChanged += (_, _) => { if (monitor.IsDoubaoSilentReady) readySignal.TrySetResult(); };

        monitor.OpenDoubaoSilentLogin();
        Assert.True(monitor.IsDoubaoSilentLoginActive);

        // 模拟用户关闭窗口（X）后豆包最小化到系统托盘：主窗口不可见，但 lockfile 仍被占用
        desktop.HasVisibleSilentLoginWindow = false;
        await readySignal.Task.WaitAsync(TimeSpan.FromSeconds(6));

        Assert.Equal(1, desktop.CleanupCalls);
        Assert.False(desktop.IsSilentProfileLocked);
        Assert.True(monitor.IsDoubaoSilentReady);
        Assert.Equal("已配置", monitor.DoubaoSilentBadgeText);
    }

    [Fact]
    public async Task DoubaoMonitorStartCleansUpLingeringTrayResidentInstance()
    {
        var store = new MemoryStore(
            new() { Provider = CreditProvider.Doubao, AccountId = "fictional-user", Name = "虚构用户", Cookie = "sessionid=fictional" },
            new() { DoubaoSilentDesktop = true });
        var clock = new Clock();
        var site = new DoubaoStubClient(clock);
        var desktop = new SilentAwareDoubaoDesktop { HasSilentProfile = true, IsSilentProfileLocked = true, HasVisibleSilentLoginWindow = false };

        await using var monitor = new CreditMonitor(CreditProvider.Doubao, client: site, storage: store, clock: clock, doubaoCheckIn: desktop);
        await monitor.StartAsync();

        Assert.Equal(1, desktop.CleanupCalls);
        Assert.False(desktop.IsSilentProfileLocked);
        Assert.True(monitor.IsDoubaoSilentReady);
    }

    [Fact]
    public void DoubaoMainBrowserWindowClassifierExcludesTrayOverlaysAndKeepsMinimizedWindow()
    {
        Assert.True(DoubaoHiddenDesktopCheckIn.IsMainBrowserWindow("Chrome_WidgetWin_1", "新标签页 - 豆包浏览器", true, false, false, 1200, 800));
        Assert.True(DoubaoHiddenDesktopCheckIn.IsMainBrowserWindow("Chrome_WidgetWin_1", "豆包", true, true, false, 160, 28));
        Assert.False(DoubaoHiddenDesktopCheckIn.IsMainBrowserWindow("Chrome_WidgetWin_1", "", true, false, false, 1200, 800));
        Assert.False(DoubaoHiddenDesktopCheckIn.IsMainBrowserWindow("Chrome_WidgetWin_1", "豆包", false, false, false, 1200, 800));
        Assert.False(DoubaoHiddenDesktopCheckIn.IsMainBrowserWindow("Chrome_WidgetWin_1", "豆包", true, false, true, 400, 300));
        Assert.False(DoubaoHiddenDesktopCheckIn.IsMainBrowserWindow("Doubao_StatusTrayWindow", "", false, false, false, 0, 0));
        Assert.False(DoubaoHiddenDesktopCheckIn.IsMainBrowserWindow("UAC Input Indicator", "", true, false, false, 400, 300));
    }

    [Fact]
    public void DoubaoHiddenWorkerCommandLineAndProtocolFramingIgnoreNoiseLines()
    {
        var singleFileCmd = DoubaoHiddenDesktopCheckIn.BuildSelfWorkerCommandLine(
            @"C:\Apps\TokenGauge.exe", @"C:\Apps\TokenGauge.dll", @"C:\Data\doubao-silent-profile\");
        Assert.Equal("\"C:\\Apps\\TokenGauge.exe\" --doubao-hidden-worker \"C:\\Data\\doubao-silent-profile\"", singleFileCmd);

        var dotnetHostCmd = DoubaoHiddenDesktopCheckIn.BuildSelfWorkerCommandLine(
            @"C:\dotnet\dotnet.exe", @"C:\Apps\TokenGauge.dll", @"C:\Data\doubao-silent-profile");
        Assert.Equal("\"C:\\dotnet\\dotnet.exe\" \"C:\\Apps\\TokenGauge.dll\" --doubao-hidden-worker \"C:\\Data\\doubao-silent-profile\"", dotnetHostCmd);

        Assert.False(DoubaoHiddenDesktopCheckIn.TryUnwrapProtocolLine("[ERROR:chromium] startup diagnostic", out _));
        Assert.False(DoubaoHiddenDesktopCheckIn.TryUnwrapProtocolLine("STATUS|LOGIN_REQUIRED", out _));
        Assert.True(DoubaoHiddenDesktopCheckIn.TryUnwrapProtocolLine("TG_PROTO|STATUS|LOGIN_REQUIRED", out var status));
        Assert.Equal("STATUS|LOGIN_REQUIRED", status);
        Assert.True(DoubaoHiddenDesktopCheckIn.TryUnwrapProtocolLine("TG_PROTO|READY|1|2|3|doc-id", out var ready));
        Assert.Equal("READY|1|2|3|doc-id", ready);
    }

    [Fact]
    public void DoubaoButtonActionableAcceptsScrolledBelowFoldButtonWithBounds()
    {
        Assert.True(DoubaoBackgroundCheckIn.IsButtonActionable(isEnabled: true, isOffscreen: false, 100, 200, 180, 237));
        Assert.True(DoubaoBackgroundCheckIn.IsButtonActionable(isEnabled: true, isOffscreen: true, 1265, 1250, 1345, 1287));
        Assert.False(DoubaoBackgroundCheckIn.IsButtonActionable(isEnabled: true, isOffscreen: true, 0, 0, 0, 0));
        Assert.False(DoubaoBackgroundCheckIn.IsButtonActionable(isEnabled: true, isOffscreen: true, 100, 200, 100, 237));
        Assert.False(DoubaoBackgroundCheckIn.IsButtonActionable(isEnabled: true, isOffscreen: true, 100, 200, 101, 201));
        Assert.False(DoubaoBackgroundCheckIn.IsButtonActionable(isEnabled: false, isOffscreen: false, 100, 200, 180, 237));
        Assert.False(DoubaoBackgroundCheckIn.IsButtonActionable(isEnabled: false, isOffscreen: true, 1265, 1250, 1345, 1287));
    }
}
