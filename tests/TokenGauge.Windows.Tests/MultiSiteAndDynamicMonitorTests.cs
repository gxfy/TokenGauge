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
            Assert.Equal("fictional-token-a", loaded[0].Tokens.AccessToken);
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
