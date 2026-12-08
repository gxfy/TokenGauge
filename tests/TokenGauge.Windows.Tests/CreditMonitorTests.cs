using System.Text.Json;
using TokenGauge.Core;
using Xunit;

namespace TokenGauge.Tests;

public class CreditMonitorTests
{
    private sealed class Clock : TimeProvider
    { public DateTimeOffset Now = new(2026, 11, 16, 0, 10, 0, TimeSpan.Zero); public override DateTimeOffset GetUtcNow() => Now; }
    private sealed class Site : ICreditClient
    {
        public CreditProvider Provider => CreditProvider.WorkBuddy;
        public CreditSession? Session { get; private set; }
        public event Func<CreditSession, Task>? SessionChanged { add { } remove { } }
        public int Fetches, Claims; public bool Claimed; public Exception? FetchFailure, ClaimFailure;
        public CreditRewardState? RewardOverride;
        public Func<CancellationToken, Task>? FetchWait, ClaimWait; public DateOnly Date = new(2026, 11, 16);
        public void SetSession(CreditSession? session) => Session = session;
        public async Task<CreditSnapshot> FetchAsync(CancellationToken ct)
        { Fetches++; if (FetchWait is not null) await FetchWait(ct); if (FetchFailure is not null) throw FetchFailure; return new(Session!.AccountId, Session.Name, null, Date, RewardOverride ?? (Claimed ? CreditRewardState.Claimed : CreditRewardState.Available), [new("base", "基础积分", 40, 100)], DateTimeOffset.UtcNow); }
        public async Task ClaimAsync(CreditSnapshot snapshot, CancellationToken ct)
        { Claims++; if (ClaimWait is not null) await ClaimWait(ct); if (ClaimFailure is not null) throw ClaimFailure; Claimed = true; }
        public void Dispose() { }
    }
    private sealed class Store : ICreditStorage
    {
        public CreditSettings Settings = new(); public CreditSession? Session = NewSession("fictional-user");
        public bool FailJournal, FailSettings, FailSession; private string _journal = "{}";
        public Task<CreditSettings> LoadSettingsAsync(CancellationToken ct) => Task.FromResult(Settings.Copy());
        public Task SaveSettingsAsync(CreditSettings settings, CancellationToken ct) { if (FailSettings) throw new IOException(); Settings = settings.Copy(); return Task.CompletedTask; }
        public Task<CreditSession?> LoadSessionAsync(CancellationToken ct) => Task.FromResult(Session);
        public Task SaveSessionAsync(CreditSession? session, CancellationToken ct) { ct.ThrowIfCancellationRequested(); if (FailSession) throw new IOException(); Session = session; return Task.CompletedTask; }
        public Task<CreditJournal> LoadJournalAsync(CancellationToken ct) => Task.FromResult(JsonSerializer.Deserialize<CreditJournal>(_journal)!);
        public Task SaveJournalAsync(CreditJournal journal, CancellationToken ct) { if (FailJournal) throw new IOException(); _journal = JsonSerializer.Serialize(journal); return Task.CompletedTask; }
        public Task<CreditIdentity> GetIdentityAsync(CancellationToken ct) => Task.FromResult(CreditIdentity.Create());
    }
    private static CreditSession NewSession(string id) => new() { Provider = CreditProvider.WorkBuddy, AccountId = id, Name = "虚构用户", Domain = "www.codebuddy.cn", AccessToken = "fictional-access" };
    private static CreditMonitor Create(Store store, Site site, Clock? clock = null) => new(CreditProvider.WorkBuddy, client: site, storage: store, clock: clock ?? new Clock());
    private sealed class TemporaryActivityPage(Func<ValueTask> close) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => close();
    }
    private sealed class DoubaoDesktop : IDoubaoBackgroundCheckIn
    {
        public bool PageAvailable, Ready, Disappears;
        public int Discoveries, Probes, Invokes;
        public Func<CancellationToken, Task<DoubaoActivityResult>>? PreparePage;
        public Func<Task>? AfterInvoke;
        public IAsyncDisposable? TemporaryPage;
        public Task<DoubaoActivityResult> PrepareAsync(CancellationToken ct)
        {
            Discoveries++;
            if (PreparePage is not null) return PreparePage(ct);
            if (!PageAvailable) return Task.FromResult(new DoubaoActivityResult(DoubaoActivityStatus.PageMissing));
            Probes++;
            return Task.FromResult(Ready
                ? new DoubaoActivityResult(DoubaoActivityStatus.Ready, new(1, 2, 3, "fixture"), TemporaryPage)
                : new DoubaoActivityResult(DoubaoActivityStatus.WaitingForButton, TemporaryPage: TemporaryPage));
        }
        public async Task<bool> InvokeAsync(DoubaoActivityTarget target, DateOnly day, CancellationToken ct)
        {
            if (Disappears) return false;
            Invokes++;
            if (AfterInvoke is not null) await AfterInvoke();
            return true;
        }
    }

    [Fact]
    public void DoubaoLoginCapturesOnlyItsOwnWebsiteRequestIdsAndKeepsThemStable()
    {
        var metadata = new DoubaoLoginMetadata();
        metadata.Observe(new("https://www.doubao.com/alice/user/launch?device_id=0&web_id=123456"));
        Assert.Equal("", metadata.DeviceId); Assert.Equal("123456", metadata.WebId);
        metadata.Observe(new("https://www.doubao.com/samantha/user?device_id=654321&web_id=999999&sessionid=fictional-secret"));
        Assert.Equal("654321", metadata.DeviceId); Assert.Equal("123456", metadata.WebId);
        metadata.Observe(new("https://www.doubao.com/alice/user/launch?device_id=111111")); Assert.Equal("654321", metadata.DeviceId);
    }
    [Theory]
    [InlineData("http://www.doubao.com/alice/user/launch?device_id=123")]
    [InlineData("https://www.doubao.com.evil.test/alice/user/launch?device_id=123")]
    [InlineData("https://www.doubao.com:444/alice/user/launch?device_id=123")]
    [InlineData("https://user@www.doubao.com/alice/user/launch?device_id=123")]
    [InlineData("https://www.doubao.com/chat/?device_id=123")]
    [InlineData("https://www.doubao.com/alice/user/launch?device_id=fictional-secret&web_id=1234567890123456789012345")]
    [InlineData("https://www.doubao.com/alice/user/launch?device_id=000&web_id=123%0d%0a456")]
    public void DoubaoLoginIgnoresOtherOriginsAndInvalidIds(string uri)
    {
        var metadata = new DoubaoLoginMetadata(); metadata.Observe(new(uri)); Assert.Equal("", metadata.DeviceId); Assert.Equal("", metadata.WebId);
    }

    [Fact]
    public async Task FailedClaimCanBeRetriedManuallyAfterFreshEligibilityAndRetainsBothAttempts()
    {
        var store = new Store(); var site = new Site { ClaimFailure = new CreditException("模拟拒绝", businessCode: "9074") };
        var clock = new Clock(); await using var monitor = Create(store, site, clock); await monitor.StartAsync();
        await monitor.ClaimAsync(); Assert.Equal(1, site.Claims); Assert.False(monitor.CanClaim);
        clock.Now = clock.Now.AddMinutes(1); await monitor.RefreshAsync();
        Assert.True(monitor.CanClaim); Assert.Equal("重试领取", monitor.ClaimLabel); Assert.Equal("可重试", monitor.RewardText);
        site.ClaimWait = async _ =>
        {
            var saved = Assert.Single((await store.LoadJournalAsync(default)).Attempts).Value;
            Assert.Equal(CreditAttemptState.Sending, saved.State); Assert.Equal(clock.Now, saved.At);
            Assert.Equal("9074", Assert.Single(saved.PreviousAttempts).Error!.BusinessCode);
        };
        site.ClaimFailure = null; await monitor.ClaimAsync();
        Assert.Equal(2, site.Claims); Assert.Equal("已领取", monitor.RewardText); Assert.False(monitor.CanClaim);
        Assert.Equal(2, monitor.Records.Count); Assert.Contains(monitor.Records, record => record.Message.Contains("9074"));
        Assert.Equal(CreditAttemptState.Confirmed, Assert.Single((await store.LoadJournalAsync(default)).Attempts).Value.State);
        await monitor.ClaimAsync(); Assert.Equal(2, site.Claims);
    }
    [Theory]
    [InlineData(CreditAttemptState.Uncertain)]
    [InlineData(CreditAttemptState.Sending)]
    public async Task LegacyUnconfirmedAttemptCanRetryAfterRestartAndPreflightCanStillBlockIt(CreditAttemptState state)
    {
        var store = new Store(); var journal = new CreditJournal();
        journal.Attempts.Add(CreditJournal.Key("fictional-user", new(2026, 11, 16)), new() { State = state, At = new Clock().Now, Message = "请求结果待核对，请刷新状态；不会重复发送。" });
        await store.SaveJournalAsync(journal, default);
        var site = new Site(); await using var monitor = Create(store, site); await monitor.StartAsync();
        Assert.True(monitor.CanClaim); Assert.DoesNotContain("不会重复发送", Assert.Single(monitor.Records).Message);
        site.Claimed = true; await monitor.ClaimAsync();
        Assert.Equal(0, site.Claims); Assert.Equal("已领取", monitor.RewardText); Assert.False(monitor.CanClaim);
    }
    [Fact]
    public async Task ManualRetryNeverSendsWhenTheFreshCheckFails()
    {
        var store = new Store(); var site = new Site { ClaimFailure = new CreditException("模拟拒绝") };
        await using var monitor = Create(store, site); await monitor.StartAsync(); await monitor.ClaimAsync();
        await monitor.RefreshAsync(); Assert.True(monitor.CanClaim);
        site.FetchFailure = new CreditException("模拟网络失败", 408); await monitor.ClaimAsync();
        Assert.Equal(1, site.Claims); Assert.False(monitor.CanClaim);
    }
    [Theory]
    [InlineData(CreditRewardState.Unknown)]
    [InlineData(CreditRewardState.Claimed)]
    [InlineData(CreditRewardState.DeviceClaimed)]
    [InlineData(CreditRewardState.Unavailable)]
    public async Task ManualRetryRequiresAvailableFromTheNewPreflight(CreditRewardState state)
    {
        var store = new Store(); var site = new Site { ClaimFailure = new CreditException("模拟拒绝") };
        await using var monitor = Create(store, site); await monitor.StartAsync(); await monitor.ClaimAsync();
        await monitor.RefreshAsync(); Assert.True(monitor.CanClaim); var fetches = site.Fetches;
        site.RewardOverride = state; await monitor.ClaimAsync();
        Assert.Equal(fetches + 1, site.Fetches); Assert.Equal(1, site.Claims); Assert.False(monitor.CanClaim);
        Assert.Empty(Assert.Single((await store.LoadJournalAsync(default)).Attempts).Value.PreviousAttempts);
    }
    [Fact]
    public async Task AutomaticPlanDoesNotResendAnUncertainClaimButManualRetryRemainsAvailable()
    {
        var store = new Store { Settings = new() { AutoClaim = true } };
        var site = new Site { ClaimFailure = new CreditException("模拟超时", 408) }; var clock = new Clock();
        await using var monitor = Create(store, site, clock); await monitor.StartAsync(); await monitor.CheckScheduleAsync(); Assert.Equal(1, site.Claims);
        clock.Now = clock.Now.AddMinutes(10); await monitor.CheckScheduleAsync(); Assert.Equal(1, site.Claims); Assert.True(monitor.CanClaim);
        site.ClaimFailure = null; await monitor.ClaimAsync(); Assert.Equal(2, site.Claims);
    }

    [Fact]
    public async Task JournalIsSavedBeforeSendingAndSurvivesReconnectAndRestart()
    {
        var store = new Store(); var site = new Site { ClaimFailure = new CreditException("模拟超时", 408) };
        site.ClaimWait = async _ => Assert.Equal(CreditAttemptState.Sending, Assert.Single((await store.LoadJournalAsync(default)).Attempts).Value.State);
        await using (var monitor = Create(store, site))
        {
            await monitor.StartAsync(); await monitor.ClaimAsync(); Assert.Equal(1, site.Claims); Assert.False(monitor.CanClaim); Assert.Equal("先刷新核对", monitor.ClaimLabel);
            Assert.Equal(CreditRewardState.Available, monitor.Snapshot!.Reward); Assert.Equal("待核对", monitor.RewardText);
            Assert.Contains("先刷新核对", monitor.RewardHint); Assert.Contains("先刷新核对", monitor.ClaimToolTip);
            await monitor.DisconnectAsync(); Assert.True(await monitor.ConnectAsync(NewSession("fictional-user")));
            Assert.True(monitor.CanClaim); Assert.Equal(1, site.Claims);
        }
        var restarted = new Site(); await using var second = Create(store, restarted); await second.StartAsync(); await second.ClaimAsync();
        Assert.Equal(1, restarted.Claims); var saved = Assert.Single((await store.LoadJournalAsync(default)).Attempts).Value;
        Assert.Equal(CreditAttemptState.Confirmed, saved.State); Assert.Equal(CreditAttemptState.Uncertain, Assert.Single(saved.PreviousAttempts).State);
    }
    [Fact]
    public async Task ClaimPresentationRestoresAfterTheBusinessDayChangesAndRetainsHistory()
    {
        var store = new Store(); var site = new Site { ClaimFailure = new CreditException("模拟超时", 408) }; var clock = new Clock();
        await using var monitor = Create(store, site, clock); await monitor.StartAsync(); await monitor.ClaimAsync();
        Assert.False(monitor.CanClaim); Assert.Equal("先刷新核对", monitor.ClaimLabel);
        site.Date = site.Date.AddDays(1); clock.Now = clock.Now.AddDays(1);
        await monitor.RefreshAsync();
        Assert.True(monitor.CanClaim); Assert.Equal("领取今日积分", monitor.ClaimLabel); Assert.Equal("可领取", monitor.RewardText);
        Assert.Single((await store.LoadJournalAsync(default)).Attempts); Assert.Equal(1, site.Claims);
        site.ClaimFailure = null; await monitor.ClaimAsync();
        Assert.Equal("已领取", monitor.RewardText); Assert.Equal("今日已领取", monitor.ClaimLabel); Assert.False(monitor.CanClaim);
        Assert.Equal(2, site.Claims); Assert.Equal(2, (await store.LoadJournalAsync(default)).Attempts.Count);
    }
    [Fact]
    public async Task ClaimErrorCodesSurviveRefreshAndRestartWithoutPersistingExceptionMessages()
    {
        var store = new Store(); var site = new Site { ClaimFailure = new CreditException("fictional-secret-message", businessCode: "9074") };
        await using (var monitor = Create(store, site))
        {
            await monitor.StartAsync(); await monitor.ClaimAsync();
            var attempt = Assert.Single((await store.LoadJournalAsync(default)).Attempts).Value;
            Assert.Equal(CreditAttemptState.Uncertain, attempt.State); Assert.Equal("9074", attempt.Error!.BusinessCode);
            Assert.False(attempt.Error.DuringConfirmation); Assert.Contains("9074", Assert.Single(monitor.Records).Message);
            Assert.DoesNotContain("fictional-secret", JsonSerializer.Serialize(attempt));
            await monitor.RefreshAsync(); Assert.Contains("9074", monitor.Feedback); Assert.True(monitor.CanClaim);
            Assert.Equal(1, site.Claims);
        }
        var restartedSite = new Site(); await using var restarted = Create(store, restartedSite);
        await restarted.StartAsync(); Assert.Contains("9074", Assert.Single(restarted.Records).Message); Assert.Contains("9074", restarted.Feedback);
        Assert.True(restarted.CanClaim); Assert.Equal(0, restartedSite.Claims);
        restartedSite.Claimed = true; await restarted.RefreshAsync();
        var confirmed = Assert.Single((await store.LoadJournalAsync(default)).Attempts).Value;
        Assert.Equal(CreditAttemptState.Confirmed, confirmed.State); Assert.Null(confirmed.Error); Assert.Equal("已领取", restarted.RewardText);
    }
    [Fact]
    public async Task DoubaoLegacyAutoClaimNeverSendsAndManualActionChecksInThroughTheClient()
    {
        var store = new Store();
        store.Settings.AutoClaim = true;
        var site = new Site { RewardOverride = CreditRewardState.NotCheckedIn };
        var desktop = new DoubaoDesktop { PageAvailable = true, Ready = true };
        desktop.AfterInvoke = () => { site.RewardOverride = CreditRewardState.Claimed; return Task.CompletedTask; };
        var clock = new Clock();
        await using var monitor = new CreditMonitor(CreditProvider.Doubao, client: site, storage: store, clock: clock,
            doubaoCheckIn: desktop);
        await monitor.StartAsync();
        Assert.False(monitor.Settings.AutoClaim);
        Assert.True(monitor.CanClaim);
        Assert.Equal("未签到", monitor.RewardText);

        // 检查即使旧开关仍为 true，后台和显式自动入口也都不提交。
        monitor.Settings.AutoClaim = true;
        await monitor.CheckScheduleAsync();
        await monitor.ClaimAsync(automatic: true);
        Assert.Equal(0, desktop.Invokes);
        Assert.Equal(0, site.Claims);
        await monitor.ClaimAsync();
        Assert.Equal(1, desktop.Discoveries);
        Assert.Equal(1, desktop.Probes);
        Assert.Equal(1, desktop.Invokes);
        Assert.Equal(0, site.Claims);
        Assert.Equal("已领取", monitor.RewardText);
        await monitor.ClaimAsync();
        Assert.Equal(1, desktop.Invokes);
        await monitor.SaveSettingsAsync(new() { AutoClaim = true, RefreshMinutes = 15 });
        Assert.False(store.Settings.AutoClaim);
        Assert.Equal(15, store.Settings.RefreshMinutes);
    }

    [Fact]
    public async Task DoubaoScheduleRecoversWhenThePageIsNotReadyOrDisappearsBeforeTheClick()
    {
        var store = new Store();
        var site = new Site { RewardOverride = CreditRewardState.NotCheckedIn };
        var desktop = new DoubaoDesktop();
        var clock = new Clock();
        await using var monitor = new CreditMonitor(CreditProvider.Doubao, client: site, storage: store, clock: clock, doubaoCheckIn: desktop);
        await monitor.StartAsync();
        await monitor.SaveSettingsAsync(new() { AutoDoubaoDesktop = true });
        await monitor.CheckScheduleAsync();
        Assert.Equal(1, desktop.Discoveries);
        Assert.Equal(0, desktop.Probes);
        Assert.Empty((await store.LoadJournalAsync(default)).Attempts);

        desktop.PageAvailable = true;
        clock.Now = clock.Now.AddMinutes(5);
        await monitor.CheckScheduleAsync();
        Assert.Equal(1, desktop.Probes);
        Assert.Empty((await store.LoadJournalAsync(default)).Attempts);

        desktop.Ready = true;
        desktop.Disappears = true;
        clock.Now = clock.Now.AddMinutes(5);
        await monitor.CheckScheduleAsync();
        Assert.Empty((await store.LoadJournalAsync(default)).Attempts);

        desktop.Disappears = false;
        desktop.AfterInvoke = async () =>
        {
            Assert.Equal(CreditAttemptState.Sending, Assert.Single((await store.LoadJournalAsync(default)).Attempts).Value.State);
            site.RewardOverride = CreditRewardState.Claimed;
        };
        clock.Now = clock.Now.AddMinutes(5);
        await monitor.CheckScheduleAsync();
        Assert.Equal(1, desktop.Invokes);
        Assert.Equal(0, site.Claims);
        Assert.Equal("已领取", monitor.RewardText);
        Assert.Equal(CreditAttemptState.Confirmed, Assert.Single((await store.LoadJournalAsync(default)).Attempts).Value.State);
        var discoveries = desktop.Discoveries;
        clock.Now = clock.Now.AddMinutes(10);
        await monitor.ClaimAsync(automatic: true);
        Assert.Equal(discoveries, desktop.Discoveries);
        Assert.Equal(1, desktop.Invokes);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DoubaoOpensAClosedPageAndCleansItUpAfterSigningIn(bool scheduled)
    {
        var store = new Store { Settings = new() { AutoDoubaoDesktop = true } };
        var site = new Site { RewardOverride = CreditRewardState.NotCheckedIn };
        var clock = new Clock { Now = new(2026, 11, 16, 0, 9, 0, TimeSpan.Zero) };
        var opens = 0;
        var closed = new List<DoubaoActivityTarget>();
        var target = new DoubaoActivityTarget(1, 2, 3, "rendered");
        var observations = new Queue<DoubaoActivityResult>([
            new(DoubaoActivityStatus.PageMissing),
            new(DoubaoActivityStatus.PageMissing),
            new(DoubaoActivityStatus.WaitingForButton, target),
            new(DoubaoActivityStatus.Ready, target)
        ]);
        var client = new DoubaoBackgroundCheckIn(_ => Task.FromResult(observations.Dequeue()),
            _ => { opens++; return Task.FromResult(true); }, TimeSpan.FromSeconds(10), () => [],
            async page =>
            {
                Assert.Equal(CreditAttemptState.Confirmed, Assert.Single((await store.LoadJournalAsync(default)).Attempts).Value.State);
                closed.Add(page);
            });
        var desktop = new DoubaoDesktop { PreparePage = client.PrepareAsync };
        desktop.AfterInvoke = () =>
        {
            site.RewardOverride = CreditRewardState.Claimed;
            return Task.CompletedTask;
        };
        await using var monitor = new CreditMonitor(CreditProvider.Doubao, client: site, storage: store, clock: clock, doubaoCheckIn: desktop);
        await monitor.StartAsync();
        if (scheduled)
        {
            await monitor.CheckScheduleAsync();
            Assert.Equal(0, opens);
            Assert.Equal(0, desktop.Discoveries);
            clock.Now = clock.Now.AddMinutes(1);
            await monitor.CheckScheduleAsync();
        }
        else await monitor.ClaimAsync();

        Assert.Equal(1, opens);
        Assert.Equal(1, desktop.Invokes);
        Assert.Equal(0, site.Claims);
        Assert.Equal("已领取", monitor.RewardText);
        Assert.Equal(target, Assert.Single(closed));
        Assert.Empty(observations);
        clock.Now = clock.Now.AddMinutes(10);
        await monitor.CheckScheduleAsync();
        Assert.Equal(1, desktop.Discoveries);
    }

    [Fact]
    public async Task DoubaoButtonWaitReportsLoadingOnTimeoutAndHonorsCancellation()
    {
        var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bridge = new DoubaoBackgroundCheckIn(_ =>
        {
            seen.TrySetResult();
            return Task.FromResult(new DoubaoActivityResult(DoubaoActivityStatus.WaitingForButton));
        }, _ => throw new InvalidOperationException("Page is already open"), TimeSpan.FromSeconds(1));
        Assert.Equal(DoubaoActivityStatus.WaitingForButton, (await bridge.PrepareAsync(default)).Status);
        seen = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cancel = new CancellationTokenSource();
        var waiting = bridge.PrepareAsync(cancel.Token);
        await seen.Task;
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DoubaoClosesOnlyANewActivityWindowAfterButtonTimeout(bool preexisting)
    {
        var target = new DoubaoActivityTarget(1, 2, 3, "fixture");
        var reads = 0;
        var closed = new List<DoubaoActivityTarget>();
        var bridge = new DoubaoBackgroundCheckIn(_ => Task.FromResult(++reads == 1
                ? new DoubaoActivityResult(DoubaoActivityStatus.PageMissing)
                : new DoubaoActivityResult(DoubaoActivityStatus.WaitingForButton, target)),
            _ => Task.FromResult(true), TimeSpan.FromSeconds(1),
            () => preexisting ? [target.Window] : [],
            window => { closed.Add(window); return ValueTask.CompletedTask; });
        var result = await bridge.PrepareAsync(default);
        Assert.Equal(DoubaoActivityStatus.WaitingForButton, result.Status);
        Assert.Equal(preexisting, result.TemporaryPage is null);
        if (result.TemporaryPage is { } owned) await owned.DisposeAsync();
        if (preexisting) Assert.Empty(closed);
        else Assert.Equal(target, Assert.Single(closed));
    }

    [Fact]
    public async Task DoubaoDoesNotUseAButtonFoundAfterThePreparationDeadline()
    {
        var bridge = new DoubaoBackgroundCheckIn(token =>
        {
            Assert.True(token.WaitHandle.WaitOne(TimeSpan.FromSeconds(3)));
            return Task.FromResult(new DoubaoActivityResult(DoubaoActivityStatus.Ready, new(1, 2, 3, "fixture")));
        }, _ => throw new InvalidOperationException("No launch expected"), TimeSpan.FromMilliseconds(50));

        var result = await bridge.PrepareAsync(default);
        Assert.NotEqual(DoubaoActivityStatus.Ready, result.Status);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DoubaoClosesItsPageAfterWritingTheConfirmationResult(bool confirmed)
    {
        var site = new Site { RewardOverride = CreditRewardState.NotCheckedIn };
        var store = new Store();
        var desktop = new DoubaoDesktop { PageAvailable = true, Ready = true };
        if (confirmed)
            desktop.AfterInvoke = () => { site.RewardOverride = CreditRewardState.Claimed; return Task.CompletedTask; };
        var closedWith = new List<CreditAttemptState>();
        desktop.TemporaryPage = new TemporaryActivityPage(async () =>
        {
            closedWith.Add(Assert.Single((await store.LoadJournalAsync(default)).Attempts).Value.State);
        });
        await using var monitor = new CreditMonitor(CreditProvider.Doubao, client: site, storage: store, clock: new Clock(), doubaoCheckIn: desktop);
        await monitor.StartAsync();
        await monitor.ClaimAsync();

        Assert.Equal(confirmed ? CreditAttemptState.Confirmed : CreditAttemptState.Uncertain, Assert.Single(closedWith));
        Assert.Equal(1, desktop.Invokes);
    }

    [Fact]
    public async Task DoubaoClosesItsTemporaryPageWhenCancelledWhileWaitingForTheButton()
    {
        var target = new DoubaoActivityTarget(1, 2, 3, "fixture");
        var loading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new List<DoubaoActivityTarget>();
        var reads = 0;
        using var cancel = new CancellationTokenSource();
        var bridge = new DoubaoBackgroundCheckIn(async token =>
        {
            if (++reads == 1) return new(DoubaoActivityStatus.PageMissing);
            if (reads == 2) return new(DoubaoActivityStatus.WaitingForButton, target);
            loading.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
            throw new InvalidOperationException();
        }, _ => Task.FromResult(true), TimeSpan.FromSeconds(5), () => [],
            window => { closed.Add(window); return ValueTask.CompletedTask; });

        var preparation = bridge.PrepareAsync(cancel.Token);
        await loading.Task.WaitAsync(TimeSpan.FromSeconds(3));
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => preparation);
        Assert.Equal(target, Assert.Single(closed));
    }

    [Fact]
    public async Task DoubaoRechecksStatusAfterWaitingForAnAbsentButton()
    {
        var site = new Site { RewardOverride = CreditRewardState.NotCheckedIn };
        var store = new Store();
        var desktop = new DoubaoDesktop { PageAvailable = true };
        await using var monitor = new CreditMonitor(CreditProvider.Doubao, client: site, storage: store, clock: new Clock(), doubaoCheckIn: desktop);
        await monitor.StartAsync();
        site.FetchWait = _ =>
        {
            if (desktop.Probes > 0) site.RewardOverride = CreditRewardState.Claimed;
            return Task.CompletedTask;
        };
        await monitor.ClaimAsync();
        Assert.Equal("已领取", monitor.RewardText);
        Assert.Contains("已领取", monitor.Feedback);
        Assert.Equal(0, desktop.Invokes);
        Assert.Empty((await store.LoadJournalAsync(default)).Attempts);
    }

    [Fact]
    public async Task DoubaoBackgroundPlanDoesNotResubmitWhenConfirmationIsMissing()
    {
        var store = new Store { Settings = new() { AutoDoubaoDesktop = true } };
        var site = new Site { RewardOverride = CreditRewardState.NotCheckedIn };
        var desktop = new DoubaoDesktop { PageAvailable = true, Ready = true };
        var clock = new Clock();
        await using var monitor = new CreditMonitor(CreditProvider.Doubao, client: site, storage: store, clock: clock, doubaoCheckIn: desktop);
        await monitor.StartAsync();
        await monitor.CheckScheduleAsync();
        Assert.Equal(CreditAttemptState.Uncertain, Assert.Single((await store.LoadJournalAsync(default)).Attempts).Value.State);
        clock.Now = clock.Now.AddMinutes(10);
        await monitor.CheckScheduleAsync();
        Assert.Equal(1, desktop.Discoveries);
        Assert.Equal(1, desktop.Invokes);
        Assert.Equal(0, site.Claims);
    }
    [Fact]
    public async Task DoubaoManualRetryRequiresFreshStatusAndButtonAndRetainsThePreviousRecord()
    {
        var store = new Store { Settings = new() { AutoDoubaoDesktop = true } };
        var clock = new Clock();
        var site = new Site { RewardOverride = CreditRewardState.NotCheckedIn };
        var desktop = new DoubaoDesktop { PageAvailable = true, Ready = true };
        await using (var original = new CreditMonitor(CreditProvider.Doubao, client: site, storage: store, clock: clock, doubaoCheckIn: desktop))
        {
            await original.StartAsync();
            await original.ClaimAsync();
        }
        var before = JsonSerializer.Serialize((await store.LoadJournalAsync(default)).Attempts);
        clock.Now = clock.Now.AddMinutes(10);
        await using var monitor = new CreditMonitor(CreditProvider.Doubao, client: site, storage: store, clock: clock, doubaoCheckIn: desktop);
        await monitor.StartAsync();
        await monitor.ClaimAsync(automatic: true);
        site.RewardOverride = CreditRewardState.Unknown;
        await monitor.ClaimAsync();
        Assert.Equal(1, desktop.Discoveries);
        site.RewardOverride = CreditRewardState.NotCheckedIn;
        desktop.Disappears = true;
        await monitor.ClaimAsync();
        Assert.Equal(2, desktop.Discoveries);
        Assert.Equal(1, desktop.Invokes);
        Assert.Equal(before, JsonSerializer.Serialize((await store.LoadJournalAsync(default)).Attempts));

        desktop.Disappears = false;
        desktop.AfterInvoke = () => { site.RewardOverride = CreditRewardState.Claimed; return Task.CompletedTask; };
        await monitor.ClaimAsync();
        await monitor.ClaimAsync();
        Assert.Equal(2, desktop.Invokes);
        Assert.Equal(0, site.Claims);
        var latest = Assert.Single((await store.LoadJournalAsync(default)).Attempts).Value;
        Assert.Equal(CreditAttemptState.Confirmed, latest.State);
        Assert.Equal(CreditAttemptState.Uncertain, Assert.Single(latest.PreviousAttempts).State);
    }

    [Fact]
    public async Task DoubaoRejectsFutureDateWithoutBlockingTodaysCheckIn()
    {
        var clock = new Clock();
        var today = CreditProviders.Day(clock.Now);
        var site = new Site { Date = today.AddDays(1), RewardOverride = CreditRewardState.NotCheckedIn };
        var desktop = new DoubaoDesktop { PageAvailable = true, Ready = true };
        await using var monitor = new CreditMonitor(CreditProvider.Doubao, client: site, storage: new Store(), clock: clock, doubaoCheckIn: desktop);
        await monitor.StartAsync();
        await monitor.ClaimAsync();
        Assert.Equal(0, desktop.Discoveries);
        site.Date = today;
        await monitor.ClaimAsync();
        Assert.Equal(1, desktop.Invokes);
    }

    [Fact]
    public async Task AcceptedClaimWithFailedRecheckRetainsTheConfirmationStage()
    {
        var store = new Store(); var site = new Site();
        site.ClaimWait = _ => { site.FetchFailure = new CreditException("fictional-secret-response", 408); return Task.CompletedTask; };
        await using var monitor = Create(store, site); await monitor.StartAsync(); await monitor.ClaimAsync();
        var attempt = Assert.Single((await store.LoadJournalAsync(default)).Attempts).Value;
        Assert.True(attempt.Error!.DuringConfirmation); Assert.Equal(CreditAttemptFailure.Timeout, attempt.Error.Kind);
        Assert.Contains("领取后的状态核对", Assert.Single(monitor.Records).Message);
        Assert.DoesNotContain("fictional-secret", JsonSerializer.Serialize(attempt));
        site.FetchFailure = null; await monitor.RefreshAsync(); Assert.False(monitor.CanClaim);
        await monitor.ClaimAsync(); Assert.Equal(1, site.Claims);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClaimTransportFailuresStaySafeInTheDailyJournal(bool cancelled)
    {
        var store = new Store(); var site = new Site { ClaimFailure = cancelled ? new OperationCanceledException("fictional-secret-message") : new HttpRequestException("fictional-secret-message") };
        await using var monitor = Create(store, site); await monitor.StartAsync(); await monitor.ClaimAsync();
        var attempt = Assert.Single((await store.LoadJournalAsync(default)).Attempts).Value;
        Assert.Equal(cancelled ? CreditAttemptFailure.Cancelled : CreditAttemptFailure.Network, attempt.Error!.Kind);
        Assert.DoesNotContain("fictional-secret", JsonSerializer.Serialize(attempt));
        await monitor.RefreshAsync(); Assert.Contains(cancelled ? "已取消" : "网络连接失败", monitor.Feedback);
        Assert.True(monitor.CanClaim); Assert.Equal(1, site.Claims);
    }
    [Fact]
    public async Task JournalFailurePreventsRequestAndPausesAutomaticClaim()
    {
        var store = new Store { FailJournal = true }; var site = new Site(); await using var monitor = Create(store, site);
        await monitor.StartAsync(); await monitor.ClaimAsync(); Assert.Equal(0, site.Claims); Assert.False(monitor.Ready);
        await monitor.ClaimAsync(); Assert.Equal(0, site.Claims);
    }
    [Fact]
    public async Task RetryJournalFailurePreservesTheSavedAttemptAndDoesNotSend()
    {
        var store = new Store(); var site = new Site { ClaimFailure = new CreditException("模拟拒绝", businessCode: "9074") };
        await using var monitor = Create(store, site); await monitor.StartAsync(); await monitor.ClaimAsync();
        await monitor.RefreshAsync(); store.FailJournal = true; await monitor.ClaimAsync();
        Assert.Equal(1, site.Claims); Assert.False(monitor.Ready);
        var saved = Assert.Single((await store.LoadJournalAsync(default)).Attempts).Value;
        Assert.Empty(saved.PreviousAttempts); Assert.Equal("9074", saved.Error!.BusinessCode);
    }
    [Fact]
    public async Task ManualRetryHonorsRateLimitBeforeFetchingOrSendingAgain()
    {
        var store = new Store(); var site = new Site { ClaimFailure = new CreditException("模拟限流", 429, TimeSpan.FromMinutes(10)) }; var clock = new Clock();
        await using var monitor = Create(store, site, clock); await monitor.StartAsync(); await monitor.ClaimAsync(); var fetches = site.Fetches;
        await monitor.RefreshAsync(); await monitor.ClaimAsync();
        Assert.Equal(fetches, site.Fetches); Assert.Equal(1, site.Claims);
        clock.Now = clock.Now.AddMinutes(10); site.ClaimFailure = null;
        await monitor.RefreshAsync(); Assert.True(monitor.CanClaim); await monitor.ClaimAsync(); Assert.Equal(2, site.Claims);
        Assert.Equal(429, Assert.Single(Assert.Single((await store.LoadJournalAsync(default)).Attempts).Value.PreviousAttempts).Error!.HttpStatusCode);
    }
    [Fact]
    public async Task LocalConfirmationPreventsRetryEvenIfWebsiteLaterReturnsAvailable()
    {
        var store = new Store(); var site = new Site(); await using var monitor = Create(store, site);
        await monitor.StartAsync(); await monitor.ClaimAsync(); site.Claimed = false; await monitor.RefreshAsync();
        Assert.False(monitor.CanClaim); Assert.Equal("今日已领取", monitor.ClaimLabel);
        await monitor.ClaimAsync(); Assert.Equal(1, site.Claims);
    }
    [Fact]
    public async Task ConcurrentRetryClicksCannotSendMoreThanOneNewRequest()
    {
        var store = new Store(); var site = new Site { ClaimFailure = new CreditException("模拟拒绝") };
        await using var monitor = Create(store, site); await monitor.StartAsync(); await monitor.ClaimAsync(); await monitor.RefreshAsync();
        var started = new TaskCompletionSource(); var release = new TaskCompletionSource(); site.ClaimFailure = null;
        site.ClaimWait = async _ => { started.SetResult(); await release.Task; };
        var retry = monitor.ClaimAsync(); await started.Task;
        try { await monitor.ClaimAsync(); await monitor.RefreshAsync(); Assert.Equal(2, site.Claims); }
        finally { release.SetResult(); await retry; }
        Assert.Equal(2, monitor.Records.Count); Assert.Equal("已领取", monitor.RewardText);
    }
    [Fact]
    public async Task CancellationAfterSendKeepsAttemptAndReadConfirmationCanResolveIt()
    {
        var started = new TaskCompletionSource(); var store = new Store(); var site = new Site();
        site.ClaimWait = async ct => { started.SetResult(); await Task.Delay(Timeout.InfiniteTimeSpan, ct); };
        await using var monitor = Create(store, site); await monitor.StartAsync(); var request = monitor.ClaimAsync(); await started.Task;
        monitor.Cancel(); await request; Assert.False(monitor.CanClaim);
        site.Claimed = true; await monitor.ClaimAsync(); Assert.Equal(1, site.Claims);
        Assert.Equal(CreditAttemptState.Confirmed, Assert.Single((await store.LoadJournalAsync(default)).Attempts).Value.State);
        Assert.Equal("已领取", monitor.RewardText); Assert.Equal("今日已领取", monitor.ClaimLabel); Assert.False(monitor.CanClaim);
    }
    [Fact]
    public async Task ConcurrentEntryPointsCannotOverlap()
    {
        var started = new TaskCompletionSource(); var release = new TaskCompletionSource(); var store = new Store(); var site = new Site();
        await using var monitor = Create(store, site); await monitor.StartAsync(); var before = site.Fetches;
        site.FetchWait = async _ => { started.SetResult(); await release.Task; };
        var request = monitor.RefreshAsync(); await started.Task; await monitor.ClaimAsync(); Assert.Equal(0, site.Claims); Assert.Equal(before + 1, site.Fetches);
        release.SetResult(); await request;
    }
    [Fact]
    public async Task FailedConnectionRestoresOriginalAccountAndDoesNotMarkItExpired()
    {
        var store = new Store(); var site = new Site(); await using var monitor = Create(store, site); await monitor.StartAsync();
        var original = monitor.Snapshot; site.FetchFailure = new CreditException("模拟过期", 401);
        Assert.False(await monitor.ConnectAsync(NewSession("other-fictional-user"))); Assert.Same(original, monitor.Snapshot); Assert.False(monitor.NeedsLogin); Assert.False(monitor.Stale);
        Assert.Equal("fictional-user", site.Session!.AccountId); Assert.Equal("fictional-user", store.Session!.AccountId);
    }
    [Fact]
    public async Task CancelledLateResponseCannotPublishOrReplaceSavedSession()
    {
        var started = new TaskCompletionSource(); var release = new TaskCompletionSource(); var store = new Store(); var site = new Site();
        await using var monitor = Create(store, site); await monitor.StartAsync(); var snapshot = monitor.Snapshot;
        site.FetchWait = async _ => { started.SetResult(); await release.Task; };
        var connection = monitor.ConnectAsync(NewSession("other-fictional-user")); await started.Task; monitor.Cancel(); release.SetResult();
        Assert.False(await connection); Assert.Same(snapshot, monitor.Snapshot); Assert.Equal("fictional-user", store.Session!.AccountId);
    }
    [Fact]
    public async Task LoginWindowCancellationRollsBackALateConnectionWithoutCancellingOtherOperations()
    {
        var started = new TaskCompletionSource(); var release = new TaskCompletionSource(); var store = new Store(); var site = new Site();
        await using var monitor = Create(store, site); await monitor.StartAsync(); var snapshot = monitor.Snapshot;
        using var lifetime = new CancellationTokenSource();
        site.FetchWait = async _ => { started.SetResult(); await release.Task; };
        var connection = monitor.ConnectAsync(NewSession("other-fictional-user"), lifetime.Token);
        await started.Task; lifetime.Cancel(); release.SetResult();
        Assert.False(await connection); Assert.Same(snapshot, monitor.Snapshot);
        Assert.Equal("fictional-user", site.Session!.AccountId); Assert.Equal("fictional-user", store.Session!.AccountId);
        site.FetchWait = null; await monitor.RefreshAsync(); Assert.False(monitor.Stale);
    }
    [Fact]
    public async Task CancelledLoginDoesNotFetchOrSaveAndConnectionMustPersistBeforeSuccess()
    {
        var store = new Store(); var site = new Site(); await using var monitor = Create(store, site); await monitor.StartAsync();
        var snapshot = monitor.Snapshot; var fetches = site.Fetches;
        Assert.False(await monitor.ConnectAsync(NewSession("other-fictional-user"), new CancellationToken(true)));
        Assert.Equal(fetches, site.Fetches); Assert.Same(snapshot, monitor.Snapshot);
        var pending = NewSession("other-fictional-user"); store.FailSession = true;
        Assert.False(await monitor.ConnectAsync(pending)); Assert.Same(snapshot, monitor.Snapshot);
        Assert.Equal("fictional-user", store.Session!.AccountId);
        store.FailSession = false;
        Assert.True(await monitor.ConnectAsync(pending));
        Assert.Equal("other-fictional-user", monitor.Snapshot!.AccountId); Assert.Equal("other-fictional-user", store.Session!.AccountId);
    }
    private sealed class TraeHandler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(send(request)); }

    [Fact]
    public async Task TraeConnectionRetriesThePendingSessionAfterFlatStatusFailureAndSavesOnlyOnSuccess()
    {
        var store = new Store { Session = null }; var failStatus = true; var paths = new List<string>();
        var client = new TraeCreditClient(new TraeHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath; paths.Add(path);
            var body = path.EndsWith("/status") ? failStatus ? "{\"code\":12345}" : "{\"enable\":true,\"checked_in\":false,\"did_checked_in\":false}"
                : "{\"user_entitlement_pack_list\":[]}";
            return new(System.Net.HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
        }));
        await using var monitor = new CreditMonitor(CreditProvider.Trae, client: client, storage: store, clock: new Clock());
        await monitor.StartAsync();
        var pending = new CreditSession { Provider = CreditProvider.Trae, AccountId = "fictional-trae-user", Name = "虚构用户", AccessToken = "fictional-access", Identity = CreditIdentity.Create() };
        var device = pending.Identity.DeviceId; var key = pending.Identity.PublicKey;
        Assert.False(await monitor.ConnectAsync(pending));
        Assert.Null(store.Session); Assert.False(monitor.HasSession); Assert.Contains("TRAE 签到状态读取", monitor.Feedback);
        failStatus = false;
        Assert.True(await monitor.ConnectAsync(pending));
        Assert.Same(pending, store.Session); Assert.Equal("fictional-trae-user", monitor.Snapshot!.AccountId);
        Assert.Equal(CreditRewardState.Available, monitor.Snapshot.Reward); Assert.True(monitor.CanClaim);
        Assert.Equal(device, store.Session!.Identity!.DeviceId); Assert.Equal(key, store.Session.Identity.PublicKey);
        Assert.Equal(4, paths.Count); Assert.DoesNotContain(paths, path => path.EndsWith("/claim") || path.EndsWith("ExchangeToken"));
    }
    [Fact]
    public async Task NetworkBackoffStillAllowsLocalSettingsAndLogout()
    {
        var store = new Store(); var site = new Site(); await using var monitor = Create(store, site); await monitor.StartAsync();
        site.FetchFailure = new CreditException("模拟限流", 429, TimeSpan.FromHours(1)); await monitor.RefreshAsync();
        Assert.True(await monitor.SaveSettingsAsync(new() { ShowInTaskbar = true })); await monitor.DisconnectAsync(); Assert.False(monitor.HasSession); Assert.Null(store.Session);
    }
    [Fact]
    public async Task DraftAndFailedSaveRemainIntactDuringNotifications()
    {
        var store = new Store { FailSettings = true }; var site = new Site(); await using var monitor = Create(store, site); await monitor.StartAsync();
        using var view = new CreditViewModel(monitor); view.RunAt = "09:45"; view.Minutes = "6"; view.ShowInTaskbar = true;
        await monitor.RefreshAsync(); await view.SaveAsync(); Assert.Equal("09:45", view.RunAt); Assert.Equal("6", view.Minutes); Assert.True(view.ShowInTaskbar); Assert.Equal("08:10", monitor.Settings.RunAt);
    }
    [Fact]
    public async Task ScheduleUsesBeijingTimeWithoutWaitingForRefreshAndSkipsPastDays()
    {
        var clock = new Clock { Now = new(2026, 11, 16, 0, 9, 59, TimeSpan.Zero) }; var store = new Store { Settings = new() { AutoClaim = true } }; var site = new Site();
        await using var monitor = Create(store, site, clock); await monitor.StartAsync(); await monitor.CheckScheduleAsync(); Assert.Equal(0, site.Claims);
        clock.Now = clock.Now.AddSeconds(1); await monitor.CheckScheduleAsync(); Assert.Equal(1, site.Claims); await monitor.CheckScheduleAsync(); Assert.Equal(1, site.Claims);
        clock.Now = clock.Now.AddDays(2); site.Date = new(2026, 11, 18); site.Claimed = false; await monitor.CheckScheduleAsync(); Assert.Equal(2, site.Claims);
        Assert.Equal(2, (await store.LoadJournalAsync(default)).Attempts.Count);
    }
    [Fact]
    public async Task BusinessDateRollbackCannotSpendAnotherAttempt()
    {
        var store = new Store(); var site = new Site(); await using var monitor = Create(store, site); await monitor.StartAsync(); await monitor.ClaimAsync();
        site.Date = site.Date.AddDays(-1); site.Claimed = false; await monitor.ClaimAsync(); Assert.Equal(1, site.Claims); Assert.Contains("回退", monitor.Feedback);
    }
    [Fact]
    public async Task MidnightStatusForDifferentDayCannotConfirmOriginalAttempt()
    {
        var store = new Store(); var site = new Site(); site.ClaimWait = _ => { site.Date = site.Date.AddDays(1); return Task.CompletedTask; };
        await using var monitor = Create(store, site); await monitor.StartAsync(); await monitor.ClaimAsync();
        Assert.Equal(CreditAttemptState.Uncertain, Assert.Single((await store.LoadJournalAsync(default)).Attempts).Value.State);
    }
    [Fact]
    public async Task DemoCannotReadSessionOrCallRealClient()
    {
        var store = new Store(); var site = new Site(); await using var monitor = new CreditMonitor(CreditProvider.WorkBuddy, true, site, store);
        await monitor.StartAsync(); await monitor.RefreshAsync(); await monitor.ClaimAsync(); Assert.False(await monitor.ConnectAsync(NewSession("other")));
        Assert.Equal(0, site.Fetches); Assert.Equal(0, site.Claims); Assert.Contains("示例", monitor.AccountName);
    }
    [Theory]
    [InlineData(CreditProvider.Trae, "https://api.trae.cn.evil.test")]
    [InlineData(CreditProvider.WorkBuddy, "https://accounts.feishu.cn")]
    [InlineData(CreditProvider.Doubao, "http://www.doubao.com")]
    public void LoginNavigationIsProviderScoped(CreditProvider provider, string uri) => Assert.False(CreditLoginWindow.AllowedNavigation(provider, new(uri)));

    [Fact]
    public async Task ClearingRecordsEmptiesVisibleHistoryAndPastDaysWhilePreservingTodaysGuard()
    {
        var clock = new Clock { Now = new(2026, 11, 16, 1, 0, 0, TimeSpan.Zero) };
        var store = new Store { Settings = new() { AutoClaim = true } };
        var initial = new CreditJournal();
        initial.Attempts[CreditJournal.Key("fictional-user", new(2026, 11, 12))] = new()
        { State = CreditAttemptState.Confirmed, At = clock.Now.AddDays(-4), Message = "历史记录" };
        initial.Attempts[CreditJournal.Key("fictional-user:child", new(2026, 11, 12))] = new()
        { State = CreditAttemptState.Confirmed, At = clock.Now.AddDays(-4), Message = "其他账号记录" };
        await store.SaveJournalAsync(initial, default);

        var site = new Site { Date = new(2026, 11, 16) };
        site.ClaimFailure = new CreditException("模拟失败", 500);
        await using (var monitor = Create(store, site, clock))
        {
            await monitor.StartAsync();
            await monitor.ClaimAsync();
            Assert.True(monitor.Records.Count >= 2);
            Assert.True(monitor.CanClearRecords);

            store.FailJournal = true;
            await monitor.ClearRecordsAsync();
            Assert.NotEmpty(monitor.Records);
            Assert.Contains(CreditJournal.Key("fictional-user", new(2026, 11, 12)),
                (await store.LoadJournalAsync(default)).Attempts.Keys);

            store.FailJournal = false;
            await monitor.ClearRecordsAsync();
            Assert.Empty(monitor.Records);
            Assert.False(monitor.CanClearRecords);

            var persisted = await store.LoadJournalAsync(default);
            Assert.DoesNotContain(CreditJournal.Key("fictional-user", new(2026, 11, 12)), persisted.Attempts.Keys);
            Assert.Contains(CreditJournal.Key("fictional-user:child", new(2026, 11, 12)), persisted.Attempts.Keys);
            Assert.Contains(CreditJournal.Key("fictional-user", new(2026, 11, 16)), persisted.Attempts.Keys);

            // 自动计划不得因为用户清空了记录就在当天循环重发未确认请求
            site.ClaimFailure = null;
            clock.Now = clock.Now.AddMinutes(10);
            await monitor.CheckScheduleAsync();
            Assert.Equal(1, site.Claims);

            // 下一业务日新的领取记录仍会正常显示
            clock.Now = clock.Now.AddDays(1);
            site.Date = new(2026, 11, 17);
            site.Claimed = false;
            await monitor.ClaimAsync();
            Assert.Single(monitor.Records);
        }
    }

    [Fact]
    public async Task InitialCreditReadFailureIsShownAsAnIssueUntilARefreshSucceeds()
    {
        var store = new Store(); var site = new Site { FetchFailure = new HttpRequestException("模拟网络失败") };
        await using var monitor = Create(store, site);
        await monitor.StartAsync();
        Assert.True(monitor.HasIssue);
        Assert.Equal("读取失败", monitor.StatusText);

        site.FetchFailure = null;
        await monitor.RefreshAsync();
        Assert.False(monitor.HasIssue);
        Assert.Equal("已连接", monitor.StatusText);
    }

    [Fact]
    public async Task CreditViewModelTracksUnsavedChangesAndRestoresSavedSettingsOnDiscard()
    {
        var store = new Store(); var site = new Site();
        await using var monitor = Create(store, site);
        await monitor.StartAsync();
        using var view = new CreditViewModel(monitor);

        Assert.False(view.HasUnsavedChanges);
        view.RunAt = "09:15";
        view.Minutes = "20";
        view.AutoClaim = true;
        Assert.True(view.HasUnsavedChanges);

        view.DiscardChanges();
        Assert.False(view.HasUnsavedChanges);
        Assert.Equal("08:10", view.RunAt);
        Assert.Equal("10", view.Minutes);
        Assert.False(view.AutoClaim);

        view.RunAt = "08:30";
        view.Minutes = "15";
        Assert.True(view.HasUnsavedChanges);
        Assert.True(await view.SaveAsync());
        Assert.False(view.HasUnsavedChanges);
        Assert.Equal("08:30", monitor.Settings.RunAt);
        Assert.Equal(15, monitor.Settings.RefreshMinutes);
    }
}
