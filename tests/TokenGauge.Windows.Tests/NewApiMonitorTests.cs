using System.Net;
using System.Text;
using TokenGauge.Core;
using Xunit;

namespace TokenGauge.Tests;

public class NewApiMonitorTests
{
    [Fact]
    public void NewApiSessionsAndCheckinJournalEncryptWithDpapiAndRoundTrip()
    {
        var dir = TempDir();
        try
        {
            var store = new Storage(false, dir);
            var sessions = new List<NewApiSiteSession>
            {
                new("newapi-1", "https://api-a.example.invalid/", "Site A", "v0.11.4",
                    NewApiAuthMode.DashboardToken, AccessToken: "secret-access-a",
                    AccessExpiresAt: DateTimeOffset.UtcNow.AddMinutes(15),
                    RefreshCookie: "secret-refresh-cookie-a", UserId: 1, Username: "root", Role: NewApiRole.Root),
                new("newapi-2", "https://api-b.example.invalid/", "Site B", "v0.9.0",
                    NewApiAuthMode.SessionCookie, SessionCookie: "secret-session-cookie-b",
                    UserId: 12, Username: "alice", Role: NewApiRole.User),
                new("newapi-3", "https://api-c.example.invalid/", "Site C", "v0.11.4",
                    NewApiAuthMode.AccessToken, AccessToken: "secret-pat-c",
                    UserId: 5, Username: "ops", Role: NewApiRole.Admin)
            };

            store.SaveNewApiSessions(sessions);
            var rawSessionBytes = Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(dir, "newapi-sessions.bin")));
            Assert.DoesNotContain("secret-access-a", rawSessionBytes);
            Assert.DoesNotContain("secret-refresh-cookie-a", rawSessionBytes);
            Assert.DoesNotContain("secret-session-cookie-b", rawSessionBytes);
            Assert.DoesNotContain("secret-pat-c", rawSessionBytes);

            var loaded = store.LoadNewApiSessions();
            Assert.Equal(3, loaded.Count);
            Assert.Equal(NewApiAuthMode.DashboardToken, loaded[0].AuthMode);
            Assert.Equal("secret-refresh-cookie-a", loaded[0].RefreshCookie);
            Assert.Equal(NewApiAuthMode.SessionCookie, loaded[1].AuthMode);
            Assert.Equal("secret-session-cookie-b", loaded[1].SessionCookie);
            Assert.Equal(NewApiAuthMode.AccessToken, loaded[2].AuthMode);
            Assert.Equal("secret-pat-c", loaded[2].AccessToken);

            var journal = new NewApiCheckinJournal();
            journal.RecordServerDate("newapi-1", 1, "2026-12-07");
            journal.AppendAttempt(new NewApiCheckinAttempt("newapi-1", 1, "2026-12-07", NewApiCheckinAttemptState.Confirmed, 100_000, DateTimeOffset.UtcNow, "auto"));
            store.SaveNewApiCheckinJournal(journal);

            var rawJournal = Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(dir, "newapi-checkin-journal.bin")));
            Assert.DoesNotContain("newapi-1", rawJournal);

            var loadedJournal = store.LoadNewApiCheckinJournal();
            Assert.True(store.NewApiCheckinJournalReadable);
            Assert.Equal(NewApiCheckinAttemptState.Confirmed, loadedJournal.GetLatestAttempt("newapi-1", 1, "2026-12-07")?.State);

            // 损坏的签到日账必须把 NewApiCheckinJournalReadable 置为 false，防止误覆写或重复签到
            File.WriteAllBytes(Path.Combine(dir, "newapi-checkin-journal.bin"), [1, 2, 3, 4]);
            _ = store.LoadNewApiCheckinJournal();
            Assert.False(store.NewApiCheckinJournalReadable);
            Assert.Throws<IOException>(() => store.SaveNewApiCheckinJournal(journal));
        }
        finally { Cleanup(dir); }
    }

    [Fact]
    public async Task CheckinBlocksTurnstilePersistsBeforeSendAndPreventsAutoDoubleSend()
    {
        var postCount = 0;
        var today = NewApiFormatting.BeijingTodayDate();
        var savedStates = new List<NewApiCheckinAttemptState>();
        var journal = new NewApiCheckinJournal();

        var handler = new StubHttpHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/user/checkin" && req.Method == HttpMethod.Get)
                return JsonResponse("""{"success":true,"data":{"enabled":true,"min_quota":50000,"max_quota":200000,"stats":{"checked_in_today":false,"checkin_count":0,"total_checkins":0,"total_quota":0,"records":[]}}}""");
            if (req.RequestUri!.AbsolutePath == "/api/user/checkin" && req.Method == HttpMethod.Post)
            {
                postCount++;
                // 发送请求到达服务端之前，本地必须已落盘 Sending 状态
                Assert.Contains(NewApiCheckinAttemptState.Sending, savedStates);
                return JsonResponse($$$"""{"success":true,"data":{"checkin_date":"{{{today}}}","quota_awarded":125000}}""");
            }
            if (req.RequestUri!.AbsolutePath == "/api/user/self")
                return JsonResponse("""{"success":true,"data":{"id":7,"username":"alice","role":1,"status":1,"quota":1125000}}""");
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var cfg = new NewApiSiteConfig { Id = "na-1", Origin = "https://api.example.invalid/", DisplayName = "Demo" };
        var session = new NewApiSiteSession("na-1", "https://api.example.invalid/", "Demo", "v0.11", NewApiAuthMode.AccessToken, AccessToken: "pat-x", UserId: 7, Role: NewApiRole.User);
        using var monitor = new NewApiSiteMonitor(
            cfg, session, isDemo: false, () => 60,
            () => journal, () => true,
            () =>
            {
                if (journal.Attempts.Count > 0) savedStates.Add(journal.Attempts[^1].State);
                return true;
            },
            _ => { }, _ => { }, new HttpClient(handler));

        // 1. 若站点启用 Turnstile，必须拒绝直接/自动签到，绝不发送 POST
        monitor.ApplyPublicInfo(new NewApiPublicSiteInfo(
            new Uri("https://api.example.invalid/"), "Demo", "v0.11", 0, NewApiCurrencyConfig.Default,
            "https://api.example.invalid", [], true, false, TurnstileCheck: true, CheckinEnabled: true, false, false));
        Assert.False(await monitor.PerformCheckinAsync(isAuto: false));
        Assert.Equal(0, postCount);

        // 2. 无 Turnstile 站点：发送前落盘 Sending，成功后记 Confirmed
        monitor.ApplyPublicInfo(new NewApiPublicSiteInfo(
            new Uri("https://api.example.invalid/"), "Demo", "v0.11", 0, NewApiCurrencyConfig.Default,
            "https://api.example.invalid", [], true, false, TurnstileCheck: false, CheckinEnabled: true, false, false));
        Assert.True(await monitor.PerformCheckinAsync(isAuto: false));
        Assert.Equal(1, postCount);
        Assert.Equal(NewApiCheckinAttemptState.Confirmed, savedStates[^1]);

        // 同一来源与账号重新添加后，即使站点的只读状态未更新也不能重复发送。
        var secondConfig = new NewApiSiteConfig { Id = "na-2", Origin = cfg.Origin };
        using var second = new NewApiSiteMonitor(secondConfig, session with { SiteId = secondConfig.Id }, false, () => 60,
            () => journal, () => true, () => true, _ => { }, _ => { }, new HttpClient(handler, disposeHandler: false));
        second.ApplyPublicInfo(new NewApiPublicSiteInfo(monitor.Origin, "Demo", "v0.11", 0, NewApiCurrencyConfig.Default,
            cfg.Origin, [], true, false, false, true, false, false));
        Assert.False(await second.PerformCheckinAsync(isAuto: true));
        Assert.True(await second.PerformCheckinAsync(isAuto: false));
        Assert.Equal(1, postCount);
    }

    [Fact]
    public async Task RestoredNewApiSessionDoesNotSendCredentialsIfPublicProbeFails()
    {
        var requests = new List<string>();
        using var http = new HttpClient(new StubHttpHandler(req =>
        {
            requests.Add(req.RequestUri!.AbsolutePath);
            Assert.Null(req.Headers.Authorization);
            Assert.False(req.Headers.Contains("Cookie"));
            return new HttpResponseMessage(HttpStatusCode.Forbidden);
        }));
        const string origin = "https://api.example.invalid/";
        var session = new NewApiSiteSession("api", origin, "Demo", "", NewApiAuthMode.SessionCookie, SessionCookie: "fictional", UserId: 7, Role: NewApiRole.Admin);
        var journal = new NewApiCheckinJournal();
        using var monitor = new NewApiSiteMonitor(new NewApiSiteConfig { Id = "api", Origin = origin }, session, false,
            () => 60, () => journal, () => true, () => true, _ => { }, _ => { }, http);
        await monitor.RefreshActiveSubTabAsync();
        await monitor.RefreshCoreAsync();
        await monitor.LogoutAsync();
        Assert.Equal(["/api/status"], requests);
        Assert.False(monitor.HasSession);
        Assert.Equal(NewApiRole.Unknown, monitor.Role);
    }

    [Fact]
    public async Task NewApiRoleDowngradeClearsAdminDataAndDoesNotCountUnseenChannelsAsHealthy()
    {
        const string origin = "https://api.example.invalid/";
        var admin = true;
        using var http = new HttpClient(new StubHttpHandler(req => req.RequestUri!.AbsolutePath switch
        {
            "/api/user/self" => JsonResponse($$$"""{"success":true,"data":{"id":7,"username":"alice","role":{{{(admin ? 10 : 1)}}},"status":1}}"""),
            "/api/channel/" => JsonResponse("""{"success":true,"data":{"page":1,"page_size":20,"total":120,"items":[{"id":1,"status":3}]}}"""),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        }));
        var session = new NewApiSiteSession("api", origin, "Demo", "", NewApiAuthMode.AccessToken, AccessToken: "fictional", UserId: 7, Role: NewApiRole.Admin);
        var journal = new NewApiCheckinJournal();
        using var monitor = new NewApiSiteMonitor(new NewApiSiteConfig { Id = "api", Origin = origin }, session, false,
            () => 60, () => journal, () => true, () => true, _ => { }, _ => { }, http);
        monitor.ApplyPublicInfo(new NewApiPublicSiteInfo(monitor.Origin, "Demo", "", 0, NewApiCurrencyConfig.Default,
            origin, [], true, false, false, false, false, false));
        await monitor.RefreshCoreAsync();
        Assert.Single(monitor.Channels);
        Assert.Equal(120, monitor.TotalChannels);
        Assert.Equal(0, monitor.HealthyChannels);
        Assert.Contains("已核对", monitor.ChannelHealthText);

        admin = false;
        await monitor.RefreshCoreAsync();
        Assert.False(monitor.IsAdmin);
        Assert.Empty(monitor.Channels);
        Assert.Equal(0, monitor.TotalChannels);
        Assert.Equal(NewApiSubTab.ApiTokens, monitor.ActiveTab);
    }

    [Fact]
    public async Task AutoCheckinReconsidersPreviousBusinessDaysStatus()
    {
        const string origin = "https://api.example.invalid/";
        using var http = new HttpClient(new StubHttpHandler(req => req.RequestUri!.AbsolutePath switch
        {
            "/api/user/self" => JsonResponse("""{"success":true,"data":{"id":7,"username":"alice","role":1,"status":1}}"""),
            "/api/user/checkin" => JsonResponse("""{"success":true,"data":{"enabled":true,"stats":{"checked_in_today":true,"records":[]}}}"""),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        }));
        var session = new NewApiSiteSession("api", origin, "Demo", "", NewApiAuthMode.AccessToken, AccessToken: "fictional", UserId: 7, Role: NewApiRole.User);
        var journal = new NewApiCheckinJournal();
        using var monitor = new NewApiSiteMonitor(new NewApiSiteConfig { Id = "api", Origin = origin, AutoCheckin = true, CheckinRunAt = "00:00" }, session, false,
            () => 60, () => journal, () => true, () => true, _ => { }, _ => { }, http);
        monitor.ApplyPublicInfo(new NewApiPublicSiteInfo(monitor.Origin, "Demo", "", 0, NewApiCurrencyConfig.Default,
            origin, [], true, false, false, true, false, false));
        await monitor.RefreshCoreAsync();
        var queriedAt = Assert.IsType<NewApiCheckinStatus>(monitor.CheckinStatus).FetchedAt;
        Assert.False(monitor.IsDueForAutoCheckin(queriedAt));
        Assert.True(monitor.IsDueForAutoCheckin(queriedAt.AddDays(1)));
    }

    [Fact]
    public void DemoModeLoadsNewApiSiteRotatesWhenEnabledAndAppliesPerSiteSettings() => OnSta(dir =>
    {
        using var controller = new MonitorController(true, dir);
        var na = Assert.Single(controller.NewApiSites);
        Assert.Equal("demo-newapi-admin", na.SiteId);
        Assert.True(na.IsAdmin);
        Assert.Contains(na, controller.HoverNewApiSites);
        Assert.Equal("$49.30", na.TaskbarPrimaryText);
        Assert.Contains("4/6", na.TaskbarMetaText);

        // 打开该 New-API 站点轮播并关闭其他轮播源，验证任务栏切换到该 New-API 帧
        foreach (var s in controller.Sub2Sites) s.Config.ShowInTaskbar = false;
        na.Config.ShowInTaskbar = true;
        controller.UpdateDisplay();

        Assert.Same(na, controller.CurrentNewApiSite);
        Assert.Null(controller.Current);

        // 验证 ApplySettings 正确合并 NewApiSites 显示开关并保留自动签到计划
        controller.SaveNewApiCheckinSettings(na, autoCheckin: true, runAt: "09:30");
        Assert.True(na.Config.AutoCheckin);
        Assert.Equal("09:30", na.Config.CheckinRunAt);

        var draft = controller.Settings.CopyForEditing();
        draft.FindNewApiSite("demo-newapi-admin")!.ShowOnHover = false;
        Assert.True(controller.ApplySettings(draft));
        Assert.False(na.Config.ShowOnHover);
        Assert.Empty(controller.HoverNewApiSites);
        Assert.True(na.Config.AutoCheckin);
        Assert.Equal("09:30", na.Config.CheckinRunAt);

        // 移除站点应清理集合与配置
        var removed = controller.RemoveNewApiSiteAsync("demo-newapi-admin").GetAwaiter().GetResult();
        Assert.True(removed);
        Assert.Empty(controller.NewApiSites);
        Assert.Null(controller.CurrentNewApiSite);
    });

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private static string TempDir() => Path.Combine(Path.GetTempPath(), "TokenGauge-newapi-test-" + Guid.NewGuid().ToString("N"));
    private static void Cleanup(string dir) { if (Directory.Exists(dir)) Directory.Delete(dir, true); }

    private static Task OnSta(Action<string> action)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dir = TempDir();
            try { action(dir); tcs.SetResult(); }
            catch (Exception ex) { tcs.SetException(ex); }
            finally { Cleanup(dir); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
