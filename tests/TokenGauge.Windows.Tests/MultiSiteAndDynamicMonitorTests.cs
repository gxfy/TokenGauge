using System.Net;
using System.Text;
using TokenGauge.Core;
using Xunit;

namespace TokenGauge.Tests;

public class MultiSiteAndDynamicMonitorTests
{
    [Fact]
    public void MultiSiteSub2SessionsEncryptWithDpapiAndRoundTrip()
    {
        var dir = TempDir();
        try
        {
            var store = new Storage(false, dir);
            var sessions = new List<Sub2SiteSession>
            {
                new("site-a", "https://alpha.example.invalid/", "Alpha", "0.2.27",
                    new SessionTokens("fictional-token-a", "fictional-refresh-a", DateTimeOffset.UtcNow.AddHours(2)),
                    1, "admin@alpha.invalid", "alpha-admin", Sub2Role.Admin),
                new("site-b", "https://beta.example.invalid:8443/", "Beta", "0.2.28",
                    new SessionTokens("fictional-token-b", "", DateTimeOffset.UtcNow.AddHours(1)),
                    9, "user@beta.invalid", "beta-user", Sub2Role.User)
            };

            store.SaveSub2Sessions(sessions);
            var raw = Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(dir, "sub2-sessions.bin")));
            Assert.DoesNotContain("fictional-token-a", raw);
            Assert.DoesNotContain("fictional-token-b", raw);

            var loaded = store.LoadSub2Sessions();
            Assert.Equal(2, loaded.Count);
            Assert.Equal("site-a", loaded[0].SiteId);
            Assert.Equal(Sub2Role.Admin, loaded[0].Role);
            Assert.Equal("fictional-token-a", Assert.IsType<SessionTokens>(loaded[0].Tokens).AccessToken);
            Assert.Equal("site-b", loaded[1].SiteId);
            Assert.Equal("https://beta.example.invalid:8443/", loaded[1].Origin);
            Assert.Equal(Sub2Role.User, loaded[1].Role);
        }
        finally { Cleanup(dir); }
    }

    [Fact]
    public Task RestoredSub2SessionRequiresMatchingOriginAndSuccessfulProbe() => OnSta(_ =>
    {
        var requests = new List<string>();
        var config = new Sub2SiteConfig { Id = "site", Origin = "https://api.example.invalid:8443/" };
        var session = new Sub2SiteSession("site", "https://api.example.invalid/", "Demo", "",
            new SessionTokens("fictional-token", "fictional-refresh", DateTimeOffset.UtcNow.AddHours(1)), 1, "", "", Sub2Role.Admin);

        using (var mismatch = new Sub2SiteMonitor(config, session, false, () => 60, () => 60, _ => { }, _ => { }, _ => { }))
        {
            Assert.False(mismatch.HasSession);
            Assert.False(mismatch.IsAdmin);
        }

        using var monitor = new Sub2SiteMonitor(config, session with { Origin = config.Origin }, false, () => 60, () => 60,
            _ => { }, _ => { }, _ => { }, new HttpClient(new RejectProbeHandler(requests)));
        monitor.ActiveTab = Sub2SubTab.Users;
        monitor.RefreshActiveSubTabAsync().GetAwaiter().GetResult();
        monitor.RefreshCoreAsync().GetAwaiter().GetResult();
        monitor.LogoutAsync().GetAwaiter().GetResult();

        Assert.Equal(["/api/v1/settings/public"], requests);
        Assert.False(monitor.HasSession);
        Assert.Equal(Sub2Role.Unknown, monitor.Role);
    });

    private sealed class RejectProbeHandler(List<string> requests) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Null(request.Headers.Authorization);
            requests.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
        }
    }

    [Fact]
    public Task ScopedConnectionPersistsSeparatelyAndUsesQuotaOnlyForDisplay() => OnSta(dir =>
    {
        const string key = "adm_sc_fictional_windows_fixture";
        var origin = new Uri("https://panel.example.invalid");
        var site = new Sub2PublicSiteInfo(origin, "Example", "", "", "", false, true, false, false, false, false, false, false, false);
        var usage = new AccountUsage(new QuotaWindow(45, null), new QuotaWindow(70, null), null, DateTimeOffset.UtcNow);
        string siteId;
        using (var controller = new MonitorController(false, dir))
        {
            var monitor = controller.AddSub2ScopedSiteAsync(site, key, new Dictionary<long, AccountUsage>
                { [42] = usage, [43] = usage }).GetAwaiter().GetResult();
            siteId = monitor.SiteId;
            Assert.False(monitor.IsAdmin);
            Assert.Equal([42L, 43L], monitor.Accounts.Select(row => row.Id));
            Assert.Equal([42L, 43L], controller.HoverAccounts.Select(row => row.Id));
            Assert.Equal("55%", monitor.Accounts[0].FiveHourText);
            Assert.All(controller.HoverAccounts, row =>
            {
                Assert.Empty(row.PlanText);
                Assert.Empty(row.Groups);
                Assert.Empty(row.CapacityText);
                Assert.True(row.Eligible);
            });
            Assert.Same(monitor.Accounts[0], controller.Current);
            monitor.Accounts[0].Selected = false;
            Assert.Same(monitor.Accounts[1], controller.Current);
            Assert.Same(monitor.Accounts[1], Assert.Single(controller.HoverAccounts));
            monitor.Config.ShowOnHover = false;
            controller.UpdateDisplay();
            new Storage(false, dir).SaveSettings(controller.Settings);
            Assert.False(controller.CanShowHoverDetails);
        }

        Assert.DoesNotContain(key, File.ReadAllText(Path.Combine(dir, "settings.json")));
        Assert.DoesNotContain(key, Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(dir, "sub2-sessions.bin"))));
        var saved = Assert.Single(new Storage(false, dir).LoadSub2Sessions());
        Assert.Equal(key, saved.ScopedAccessKey);
        Assert.Equal([42L, 43L], Assert.IsType<long[]>(saved.ScopedAccountIds));
        Assert.Null(saved.Tokens);

        using var restored = new MonitorController(false, dir);
        var restoredMonitor = Assert.Single(restored.Sub2Sites);
        Assert.True(restoredMonitor.IsScoped);
        Assert.True(restoredMonitor.HasSession);
        Assert.All(restoredMonitor.Accounts, row => Assert.Null(row.Usage));
        Assert.Equal(43L, Assert.Single(restoredMonitor.SelectedAccounts).Id);
        Assert.False(restoredMonitor.Config.ShowOnHover);
        var wrongTarget = new Sub2SiteConfig { Id = siteId, Origin = site.Origin.ToString(), ScopedAccountId = 43 };
        using var mismatch = new Sub2SiteMonitor(wrongTarget, saved, false, () => 60, () => 60, _ => { }, _ => { }, _ => { });
        Assert.False(mismatch.HasSession);
    });

    [Fact]
    public Task ScopedMonitorReprobesOnRestoreAndClearsQuotaWhenAccessIsRevoked() => OnSta(dir =>
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "settings.json"), """
            {"SchemaVersion":1,"MonitorsInitialized":true,"Sub2Sites":[{"Id":"scoped","Origin":"https://panel.example.invalid/","ScopedAccountId":42,"Accounts":[]}]}
            """);
        var storage = new Storage(false, dir);
        storage.SaveSub2Sessions([new Sub2SiteSession("scoped", "https://panel.example.invalid/", "Example", "", null,
            ScopedAccessKey: "adm_sc_fictional_windows_fixture", ScopedAccountId: 42)]);
        var config = Assert.Single(storage.LoadSettings().Sub2Sites!);
        var session = Assert.Single(storage.LoadSub2Sessions());
        var handler = new ScopedUsageHandler();
        using var monitor = new Sub2SiteMonitor(config, session, false, () => 5, () => 60, _ => { }, _ => { }, _ => { },
            new HttpClient(handler));
        monitor.RefreshCoreAsync().GetAwaiter().GetResult();
        var row = Assert.Single(monitor.Eligible);
        Assert.Equal("65%", row.FiveHourText);
        monitor.RefreshCoreAsync(true).GetAwaiter().GetResult();
        Assert.True(row.IsStale);
        Assert.Equal("65%", row.FiveHourText);
        Assert.Empty(monitor.Eligible);
        monitor.RefreshCoreAsync(true).GetAwaiter().GetResult();
        Assert.True(monitor.NeedsRelogin);
        Assert.Null(row.Usage);
        monitor.LogoutAsync().GetAwaiter().GetResult();
        Assert.Null(monitor.ExportSession());
        Assert.Equal(["/api/v1/settings/public", "/health", "/api/v1/admin/accounts/42/usage",
            "/api/v1/admin/accounts/42/usage", "/api/v1/admin/accounts/42/usage"], handler.Paths);
    });

    [Fact]
    public Task ScopedMonitorKeepsAllowedAccountsWhenOneTargetLosesAccess() => OnSta(_ =>
    {
        long[] ids = [42, 43];
        var config = new Sub2SiteConfig { Id = "scoped", Origin = "https://panel.example.invalid/", ScopedAccountIds = ids,
            Accounts = [new SelectedAccount { Id = 42 }, new SelectedAccount { Id = 43 }] };
        var session = new Sub2SiteSession(config.Id, config.Origin, "Example", "", null,
            ScopedAccessKey: "adm_sc_fictional_windows_fixture", ScopedAccountIds: ids);
        var handler = new ScopedUsageHandler();
        using var monitor = new Sub2SiteMonitor(config, session, false, () => 5, () => 60, _ => { }, _ => { }, _ => { },
            new HttpClient(handler));
        for (var i = 0; i < 3; i++) monitor.RefreshCoreAsync(true).GetAwaiter().GetResult();

        Assert.False(monitor.NeedsRelogin);
        Assert.Null(monitor.Accounts[0].Usage);
        Assert.True(monitor.Accounts[0].IsStale);
        Assert.Equal("80%", Assert.Single(monitor.Eligible).SevenDayText);
        Assert.Equal(3, handler.Paths.Count(p => p == "/api/v1/admin/accounts/43/usage"));
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ScopedRefreshKeepsFreshRowsWhenLaterRequestsAreInterrupted(bool rateLimited) => OnSta(_ =>
    {
        long[] ids = [42, 43, 44];
        var config = new Sub2SiteConfig { Id = "scoped", Origin = "https://panel.example.invalid/", ScopedAccountIds = ids,
            Accounts = ids.Select(id => new SelectedAccount { Id = id }).ToList() };
        var session = new Sub2SiteSession(config.Id, config.Origin, "Example", "", null,
            ScopedAccessKey: "adm_sc_fictional_windows_fixture", ScopedAccountIds: ids);
        var interrupted = false;
        var handler = new ScopedUsageHandler(path =>
        {
            if (interrupted && path == "/api/v1/admin/accounts/43/usage")
            {
                if (!rateLimited) throw new HttpRequestException("fictional connection loss");
                var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                response.Headers.RetryAfter = new(TimeSpan.FromMinutes(1));
                return response;
            }
            var json = interrupted ? """{"code":0,"data":{"five_hour":{"utilization":60}}}""" :
                """{"code":0,"data":{"five_hour":{"utilization":25}}}""";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        });
        using var monitor = new Sub2SiteMonitor(config, session, false, () => 5, () => 60, _ => { }, _ => { }, _ => { },
            new HttpClient(handler));
        monitor.RefreshCoreAsync().GetAwaiter().GetResult();
        Assert.Equal(3, monitor.Eligible.Count);

        interrupted = true;
        monitor.RefreshCoreAsync(true).GetAwaiter().GetResult();
        Assert.Equal("40%", Assert.Single(monitor.Eligible).FiveHourText);
        Assert.All(monitor.Accounts.Skip(1), row =>
        {
            Assert.True(row.IsStale);
            Assert.Equal("75%", row.FiveHourText);
        });
        Assert.Equal("/api/v1/admin/accounts/43/usage", handler.Paths.Last());
        Assert.Single(handler.Paths, path => path == "/api/v1/admin/accounts/44/usage");
        if (rateLimited)
        {
            var sent = handler.Paths.Count;
            monitor.RefreshCoreAsync(true).GetAwaiter().GetResult();
            Assert.Equal(sent, handler.Paths.Count);
        }
    });

    private sealed class ScopedUsageHandler(Func<string, HttpResponseMessage>? respond = null) : HttpMessageHandler
    {
        private int _reads;
        public List<string> Paths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Headers.Authorization);
            var path = request.RequestUri!.PathAndQuery;
            Paths.Add(path);
            if (path is "/api/v1/settings/public" or "/health")
            {
                Assert.False(request.Headers.Contains("x-api-key"));
                return Ok(path == "/health" ? """{"status":"ok"}""" :
                    """{"code":0,"data":{"site_name":"Example","version":"0.2.20","registration_enabled":false,"totp_enabled":false,"subscription_enabled":false}}""");
            }
            Assert.Equal("adm_sc_fictional_windows_fixture", Assert.Single(request.Headers.GetValues("x-api-key")));
            if (respond is not null) return Task.FromResult(respond(path));
            if (path == "/api/v1/admin/accounts/43/usage")
                return Ok("""{"code":0,"data":{"seven_day":{"utilization":20}}}""");
            Assert.Equal("/api/v1/admin/accounts/42/usage", path);
            return ++_reads switch
            {
                1 => Ok("""{"code":0,"data":{"five_hour":{"utilization":35},"seven_day":{"utilization":60}}}"""),
                2 => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway)),
                _ => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound))
            };
        }

        private static Task<HttpResponseMessage> Ok(string json) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
    }

    [Fact]
    public Task OriginlessLegacySessionIsNeverAttached() => OnSta(dir =>
    {
        var store = new Storage(false, dir);
        store.SaveSession(new SessionTokens("legacy-access", "legacy-refresh", DateTimeOffset.UtcNow.AddHours(1)));
        store.SaveSettings(new MonitorSettings { Accounts = [new SelectedAccount { Id = 42, Alias = "主力" }] });
        using var controller = new MonitorController(false, dir);
        controller.InitializeDisplaySettingsFromCredits();
        Assert.Empty(controller.Sub2Sites);
        Assert.NotNull(store.LoadSession());
    });

    [Fact]
    public void FreshInstallStartsWithEmptyMonitorListAndGatesTaskbar() => OnSta(dir =>
    {
        using var controller = new MonitorController(false, dir);
        controller.InitializeDisplaySettingsFromCredits();

        Assert.True(controller.Settings.MonitorsInitialized);
        Assert.Empty(controller.Sub2Sites);
        Assert.False(controller.HasAnyMonitor);
        Assert.False(controller.IsTraeEnabled);
    });

    [Fact]
    public Task RetiredMonitorsAreIgnoredWithoutChangingOtherPreferences() => OnSta(dir =>
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "settings.json"), """
            {"SchemaVersion":1,"MonitorsInitialized":true,
             "EnabledMonitors":["retired-a","retired-b","trae","workbuddy","doubao","minimax"],
             "ShowTraeInTaskbar":true,"ShowDoubaoOnHover":false,
             "Sub2Sites":[{"Id":"sub2","Origin":"https://sub2.example.invalid/","ShowOnHover":false}],
             "NewApiSites":[{"Id":"api","Origin":"https://api.example.invalid/","AutoCheckin":true}]}
            """);
        using var controller = new MonitorController(false, dir);
        controller.InitializeDisplaySettingsFromCredits();

        Assert.Equal(["trae", "workbuddy", "doubao", "minimax"], controller.Settings.EnabledMonitors);
        Assert.True(controller.Settings.ShowTraeInTaskbar);
        Assert.False(controller.Settings.ShowDoubaoOnHover);
        Assert.False(Assert.Single(controller.Sub2Sites).Config.ShowOnHover);
        Assert.True(Assert.Single(controller.NewApiSites).Config.AutoCheckin);
        Assert.False(controller.EnableMonitor(MonitorKind.Trae));
        Assert.True(controller.DisableMonitorAsync(MonitorKind.Trae, disconnectCredentials: false).GetAwaiter().GetResult());
        Assert.False(controller.IsTraeEnabled);
        Assert.True(controller.EnableMonitor(MonitorKind.Trae));
    });

    [Fact]
    public void DemoModeLoadsBothAdminAndUserSub2SitesAndRotatesUserFrameWhenEnabled() => OnSta(dir =>
    {
        using var controller = new MonitorController(true, dir);
        Assert.Equal(2, controller.Sub2Sites.Count);

        var admin = controller.FindSub2Site("demo-admin")!;
        var user = controller.FindSub2Site("demo-user")!;
        Assert.True(admin.IsAdmin);
        Assert.True(user.IsUser);
        Assert.Contains(admin.Accounts, a => a.PlatformText == "Anthropic");
        Assert.Contains(admin.Accounts, a => a.PlatformText == "Gemini");
        Assert.Contains(user, controller.HoverSub2UserSites);

        // 开启普通用户站点轮播并关闭管理端账号轮播时，任务栏应切到普通用户摘要帧
        admin.Config.ShowInTaskbar = false;
        user.Config.ShowInTaskbar = true;
        controller.UpdateDisplay();

        Assert.Same(user, controller.CurrentSub2UserSite);
        Assert.Null(controller.Current);
        Assert.Equal("$36.50", user.UserTaskbarPrimaryText);
    });

    [Fact]
    public void ApplySettingsPreservesLiveSiteSelectionsWhileUpdatingPerSiteDisplayFlags() => OnSta(dir =>
    {
        using var controller = new MonitorController(true, dir);
        var admin = controller.FindSub2Site("demo-admin")!;
        var user = controller.FindSub2Site("demo-user")!;

        var draft = controller.Settings.CopyForEditing();
        // 在草稿打开后模拟用户新增勾选一个账号
        admin.Accounts.First(a => a.Id == 105).Selected = true;

        draft.FindSub2Site("demo-user")!.ShowInTaskbar = true;
        draft.FindSub2Site("demo-admin")!.ShowOnHover = false;

        Assert.True(controller.ApplySettings(draft));
        Assert.True(user.Config.ShowInTaskbar);
        Assert.False(admin.Config.ShowOnHover);
        Assert.Empty(controller.HoverAccounts);
        Assert.Contains(admin.Config.Accounts, a => a.Id == 105);
    });

    [Fact]
    public Task FailedSettingsSaveLeavesSiteDisplayFlagsUnchanged() => OnSta(dir =>
    {
        var store = new Storage(false, dir);
        store.SaveSettings(new MonitorSettings
        {
            MonitorsInitialized = true,
            Sub2Sites = [new Sub2SiteConfig { Id = "sub2", Origin = "https://sub2.example.invalid/" }],
            NewApiSites = [new NewApiSiteConfig { Id = "api", Origin = "https://api.example.invalid/" }]
        });
        using var controller = new MonitorController(false, dir);
        var draft = controller.Settings.CopyForEditing();
        draft.FindSub2Site("sub2")!.ShowInTaskbar = false;
        draft.FindNewApiSite("api")!.ShowOnHover = false;
        using var locked = File.Open(Path.Combine(dir, "settings.json"), FileMode.Open, FileAccess.Read, FileShare.None);

        Assert.False(controller.ApplySettings(draft));
        Assert.True(Assert.Single(controller.Sub2Sites).Config.ShowInTaskbar);
        Assert.True(Assert.Single(controller.NewApiSites).Config.ShowOnHover);
    });

    private static string TempDir() => Path.Combine(Path.GetTempPath(), "TokenGauge-multi-test-" + Guid.NewGuid().ToString("N"));

    private static void Cleanup(string dir)
    {
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
    }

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
}
