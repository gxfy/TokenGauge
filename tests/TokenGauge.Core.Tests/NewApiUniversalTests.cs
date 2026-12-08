using System.Net;
using System.Text;
using TokenGauge.Core;
using Xunit;

namespace TokenGauge.Tests;

public class NewApiUniversalTests
{
    [Theory]
    [InlineData("api.example.com", true, "https://api.example.com/")]
    [InlineData("https://api.example.com:8443/console/token", true, "https://api.example.com:8443/")]
    [InlineData("localhost:3000", true, "http://localhost:3000/")]
    [InlineData("http://127.0.0.1:3000/login", true, "http://127.0.0.1:3000/")]
    [InlineData("http://api.example.com", false, "")]
    [InlineData("https://user:pass@api.example.com", false, "")]
    [InlineData("", false, "")]
    public void NormalizeOriginEnforcesHttpsForRemoteHostsAndAllowsLoopbackHttp(string raw, bool expectedOk, string expectedUri)
    {
        var ok = NewApiDiscovery.TryNormalizeOrigin(raw, out var origin, out var error);
        Assert.Equal(expectedOk, ok);
        if (expectedOk)
        {
            Assert.NotNull(origin);
            Assert.Equal(expectedUri, origin!.ToString());
        }
        else
        {
            Assert.False(string.IsNullOrWhiteSpace(error));
        }
    }

    [Fact]
    public async Task ProbeAsyncVerifiesNewApiFingerprintCurrencyAndEndpoints()
    {
        var handler = new StubHttpHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/status")
                return JsonResponse("""
                {
                  "success": true,
                  "message": "",
                  "data": {
                    "system_name": "Demo New-API",
                    "version": "v0.11.4",
                    "start_time": 1730000000,
                    "quota_per_unit": 500000,
                    "display_in_currency": true,
                    "quota_display_type": "CNY",
                    "usd_exchange_rate": 7.2,
                    "server_address": "https://gateway.example.com",
                    "api_info_enabled": true,
                    "api_info": [
                      {"route": "海外直连", "url": "https://us.example.com", "description": "低延迟节点"},
                      {"route": "非法跳过", "url": "http://insecure.example.com", "description": "应忽略"}
                    ],
                    "password_login_enabled": true,
                    "password_login_encryption_enabled": false,
                    "turnstile_check": true,
                    "checkin_enabled": true,
                    "passkey_login": true,
                    "github_oauth": true
                  }
                }
                """);
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var http = new HttpClient(handler);
        var info = await NewApiDiscovery.ProbeAsync(new Uri("https://panel.example.com/"), http);

        Assert.Equal("Demo New-API", info.SystemName);
        Assert.Equal("v0.11.4", info.Version);
        Assert.True(info.CheckinEnabled);
        Assert.True(info.TurnstileCheck);
        Assert.True(info.RecommendsWebLogin);
        Assert.True(info.HasOAuthProviders);
        Assert.Equal("CNY", info.Currency.QuotaDisplayType);
        Assert.Equal("¥7.20", info.Currency.FormatQuota(500_000));
        Assert.Equal(2, info.ApiEndpoints.Count);
        Assert.Equal("https://gateway.example.com", info.ApiEndpoints[0].Url);
        Assert.True(info.ApiEndpoints[0].IsDefault);
        Assert.Equal("https://us.example.com", info.ApiEndpoints[1].Url);
    }

    [Fact]
    public async Task ProbeAsyncRejectsNonNewApiRedirectsAndHtml()
    {
        var nonNewApi = new StubHttpHandler(_ => JsonResponse("""{"success":true,"data":{"hello":"world"}}"""));
        using var http1 = new HttpClient(nonNewApi);
        await Assert.ThrowsAsync<ApiException>(() => NewApiDiscovery.ProbeAsync(new Uri("https://other.example.com/"), http1));

        var redirect = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.Found));
        using var http2 = new HttpClient(redirect);
        await Assert.ThrowsAsync<ApiException>(() => NewApiDiscovery.ProbeAsync(new Uri("https://redirect.example.com/"), http2));

        var html = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html>not json</html>", Encoding.UTF8, "text/html")
        });
        using var http3 = new HttpClient(html);
        await Assert.ThrowsAsync<ApiException>(() => NewApiDiscovery.ProbeAsync(new Uri("https://html.example.com/"), http3));
    }

    [Fact]
    public async Task ModernLoginTwoFactorAndOriginGuardedRefreshRotateSession()
    {
        var sawOriginOnRefresh = false;
        var sawRefreshCookie = false;
        var selfCalls = 0;

        var handler = new StubHttpHandler(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            if (path == "/api/user/login")
            {
                return JsonResponse("""
                {"success":true,"data":{
                  "require_verification":true,
                  "flow_token":"flow-abc",
                  "methods":[{"method":"twofa","available":true}]
                }}
                """);
            }
            if (path == "/api/user/login/2fa")
            {
                var resp = JsonResponse("""
                {"success":true,"data":{
                  "access_token":"acc-1",
                  "access_expires_at":1700000000,
                  "user":{"id":7,"username":"alice","display_name":"Alice","email":"a@example.invalid","role":100,"status":1,"group":"vip","quota":2500000,"used_quota":500000,"request_count":12}
                }}
                """);
                resp.Headers.TryAddWithoutValidation("Set-Cookie", "new_api_refresh=ref-1; Path=/api/user/auth; HttpOnly; SameSite=Lax");
                return resp;
            }
            if (path == "/api/user/auth/refresh")
            {
                sawOriginOnRefresh = req.Headers.TryGetValues("Origin", out var origins) && origins.Contains("https://api.example.com");
                sawRefreshCookie = req.Headers.TryGetValues("Cookie", out var cookies) && cookies.Any(c => c.Contains("new_api_refresh=ref-1"));
                var resp = JsonResponse("""
                {"success":true,"data":{
                  "access_token":"acc-2",
                  "expires_in":900,
                  "user":{"id":7,"username":"alice","display_name":"Alice","role":100,"status":1,"quota":3000000}
                }}
                """);
                resp.Headers.TryAddWithoutValidation("Set-Cookie", "new_api_refresh=ref-2; Path=/api/user/auth; HttpOnly");
                return resp;
            }
            if (path == "/api/user/self")
            {
                selfCalls++;
                Assert.Equal("Bearer", req.Headers.Authorization?.Scheme);
                Assert.Equal("acc-2", req.Headers.Authorization?.Parameter);
                Assert.True(req.Headers.TryGetValues("New-Api-User", out var uids) && uids.Contains("7"));
                return JsonResponse("""{"success":true,"data":{"id":7,"username":"alice","display_name":"Alice","role":100,"status":1,"group":"vip","quota":3000000,"used_quota":500000,"request_count":15}}""");
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var client = new NewApiClient(new Uri("https://api.example.com/"), new HttpClient(handler));
        var first = await client.LoginAsync("site-1", "Demo", "v0.11", "alice", "secret");
        Assert.True(first.RequiresVerification);
        Assert.True(first.SupportsTwoFactor);
        Assert.Equal("flow-abc", first.FlowToken);
        Assert.Null(client.Session);

        var second = await client.VerifyLogin2FAAsync("site-1", "Demo", "v0.11", "flow-abc", "123456");
        Assert.False(second.RequiresVerification);
        Assert.NotNull(client.Session);
        Assert.Equal("ref-1", client.Session!.RefreshCookie);
        Assert.Equal(NewApiRole.Root, second.User!.Role);

        // AccessExpiresAt 已过期，GetSelfAsync 应先自动走同源 Origin + refresh cookie 刷新
        var profile = await client.GetSelfAsync();
        Assert.True(sawOriginOnRefresh);
        Assert.True(sawRefreshCookie);
        Assert.Equal(1, selfCalls);
        Assert.Equal("acc-2", client.Session!.AccessToken);
        Assert.Equal("ref-2", client.Session!.RefreshCookie);
        Assert.Equal(3_000_000, profile.Quota);
    }

    [Fact]
    public async Task ClassicSessionCookieAndPatAuthModesSendExpectedHeaders()
    {
        var seenCookie = false;
        var seenUserHeader = false;
        var handler = new StubHttpHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/user/login")
            {
                var resp = JsonResponse("""{"success":true,"data":{"id":42,"username":"bob","role":1,"status":1,"quota":1000000}}""");
                resp.Headers.TryAddWithoutValidation("Set-Cookie", "session=legacy-sess-xyz; Path=/; HttpOnly");
                return resp;
            }
            if (req.RequestUri!.AbsolutePath == "/api/user/self")
            {
                seenCookie = req.Headers.TryGetValues("Cookie", out var c) && c.Any(x => x.Contains("session=legacy-sess-xyz"));
                seenUserHeader = req.Headers.TryGetValues("New-Api-User", out var u) && u.Contains("42");
                return JsonResponse("""{"success":true,"data":{"id":42,"username":"bob","role":1,"status":1,"quota":1000000}}""");
            }
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var client = new NewApiClient(new Uri("https://legacy.example.com/"), new HttpClient(handler));
        var res = await client.LoginAsync("site-2", "Legacy", "v0.5", "bob", "pw");
        Assert.Equal(NewApiAuthMode.SessionCookie, res.Session!.AuthMode);
        Assert.Equal("legacy-sess-xyz", res.Session.SessionCookie);

        var profile = await client.GetSelfAsync();
        Assert.True(seenCookie);
        Assert.True(seenUserHeader);
        Assert.Equal(NewApiRole.User, profile.Role);
    }

    [Fact]
    public async Task ReadOnlyEndpointsTokenRevealAndCheckinParseCleanly()
    {
        var handler = new StubHttpHandler(req =>
        {
            var path = req.RequestUri!.AbsolutePath;
            return path switch
            {
                "/api/channel/" => JsonResponse("""
                {"success":true,"data":{"page":1,"page_size":20,"total":2,"items":[
                  {"id":1,"type":1,"name":"OpenAI-主通道","status":1,"group":"default","response_time":420,"balance":50.5,"used_quota":2500000,"priority":10,"weight":5,"models":"gpt-4o,o3-mini","key":"SHOULD_NOT_BE_READ"},
                  {"id":2,"type":14,"name":"Claude-备用","status":3,"group":"vip","response_time":0,"balance":0,"used_quota":500000,"priority":0,"weight":1,"models":"claude-3-7-sonnet"}
                ]}}
                """),
                "/api/token/" => JsonResponse("""
                {"success":true,"data":{"page":1,"page_size":20,"total":1,"items":[
                  {"id":11,"name":"主开发密钥","key":"sk-abc...9999","status":1,"remain_quota":1500000,"used_quota":500000,"unlimited_quota":false,"expired_time":-1,"accessed_time":1733500000,"group":"default"}
                ]}}
                """),
                "/api/token/11/key" => JsonResponse("""{"success":true,"data":{"key":"rawtokenvalue123456"}}"""),
                "/api/subscription/self" => JsonResponse("""
                {"success":true,"data":{"billing_preference":"subscription_first","all_subscriptions":[
                  {"subscription":{"id":5,"plan_id":2,"amount_total":5000000,"amount_used":1000000,"start_time":1730000000,"end_time":1900000000,"next_reset_time":1800000000,"status":"active","upgrade_group":"pro","allow_wallet_overflow":true}}
                ]}}
                """),
                "/api/subscription/plans" => JsonResponse("""{"success":true,"data":[{"plan":{"id":2,"title":"Pro 月付套餐"}}]}"""),
                "/api/data/self" => JsonResponse("""
                {"success":true,"data":[
                  {"model_name":"gpt-4o","quota":300000,"token_used":120000,"count":8,"created_at":1733500000},
                  {"model_name":"gpt-4o","quota":200000,"token_used":80000,"count":4,"created_at":1733503600}
                ]}
                """),
                "/api/user/self/groups" => JsonResponse("""{"success":true,"data":{"default":{"ratio":1.0,"desc":"标准分组"},"vip":{"ratio":0.5,"desc":"VIP 优惠"}}}"""),
                "/api/user/checkin" when req.Method == HttpMethod.Get => JsonResponse("""
                {"success":true,"data":{"enabled":true,"min_quota":50000,"max_quota":200000,"stats":{
                  "checked_in_today":false,"checkin_count":4,"total_checkins":12,"total_quota":1500000,
                  "records":[{"checkin_date":"2026-12-06","quota_awarded":100000}]
                }}}
                """),
                "/api/user/checkin" when req.Method == HttpMethod.Post => JsonResponse("""{"success":true,"data":{"checkin_date":"2026-12-07","quota_awarded":125000}}"""),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
        });

        using var client = new NewApiClient(new Uri("https://api.example.com/"), new HttpClient(handler));
        client.SetSession(new NewApiSiteSession("site-1", "https://api.example.com/", "Demo", "v0.11", NewApiAuthMode.AccessToken, AccessToken: "pat-123", UserId: 1, Role: NewApiRole.Admin));

        var channels = await client.ListChannelsAsync();
        Assert.Equal(2, channels.Items.Count);
        Assert.True(channels.Items[0].IsEnabled);
        Assert.True(channels.Items[1].IsAutoDisabled);
        Assert.Equal("OpenAI", channels.Items[0].TypeLabel);

        var tokens = await client.ListTokensAsync();
        Assert.Single(tokens.Items);
        Assert.Equal("$3.00", tokens.Items[0].RemainText);
        var fullKey = await client.RevealTokenKeyAsync(11);
        Assert.Equal("sk-rawtokenvalue123456", fullKey);

        var subs = await client.ListMySubscriptionsAsync();
        Assert.Single(subs);
        Assert.Equal("Pro 月付套餐", subs[0].DisplayTitle);
        Assert.Equal(80d, subs[0].RemainingPercent);

        var quotaSummary = await client.GetMyQuotaDataAsync(1733400000, 1733600000);
        Assert.Equal(500_000, quotaSummary.TotalQuota);
        Assert.Equal(12, quotaSummary.TotalRequests);
        Assert.Single(quotaSummary.TopModels);

        var groups = await client.ListGroupsAsync();
        Assert.Equal(2, groups.Count);

        var checkin = await client.GetCheckinStatusAsync("2026-12");
        Assert.True(checkin.Enabled);
        Assert.False(checkin.CheckedInToday);
        var done = await client.DoCheckinAsync();
        Assert.Equal("2026-12-07", done.CheckinDate);
        Assert.Equal(125_000, done.QuotaAwarded);
    }

    [Theory]
    [InlineData("""{"enabled":true,"stats":{}}""", false)]
    [InlineData("""{"enabled":true,"stats":{"checked_in_today":"false"}}""", false)]
    [InlineData("""{"quota_awarded":50000}""", true)]
    [InlineData("""{"checkin_date":"2026-12-32","quota_awarded":50000}""", true)]
    public async Task CheckinRejectsIncompleteOrInvalidResponse(string data, bool isPost)
    {
        var handler = new StubHttpHandler(req => JsonResponse($$"""{"success":true,"data":{{data}}}"""));
        using var client = new NewApiClient(new Uri("https://api.example.invalid/"), new HttpClient(handler));
        client.SetSession(new NewApiSiteSession("site", "https://api.example.invalid/", "Demo", "", NewApiAuthMode.AccessToken,
            AccessToken: "fictional", UserId: 7));
        if (isPost) await Assert.ThrowsAsync<ApiException>(() => client.DoCheckinAsync());
        else await Assert.ThrowsAsync<ApiException>(() => client.GetCheckinStatusAsync());
    }

    [Fact]
    public void CheckinJournalGuardsDateRollbackAndTracksPerSiteAndUser()
    {
        var journal = new NewApiCheckinJournal();
        journal.RecordServerDate("site-a", 1, "2026-12-07");
        Assert.True(journal.HasDateRollback("site-a", 1, "2026-12-06"));
        Assert.False(journal.HasDateRollback("site-a", 1, "2026-12-07"));
        Assert.False(journal.HasDateRollback("site-b", 1, "2026-12-06"));

        journal.AppendAttempt(new NewApiCheckinAttempt("site-a", 1, "2026-12-07", NewApiCheckinAttemptState.Sending, null, DateTimeOffset.UtcNow, "auto"));
        Assert.Equal(NewApiCheckinAttemptState.Sending, journal.GetLatestAttempt("site-a", 1, "2026-12-07")?.State);
        journal.AppendAttempt(new NewApiCheckinAttempt("site-a", 1, "2026-12-07", NewApiCheckinAttemptState.Confirmed, 100_000, DateTimeOffset.UtcNow, "auto"));
        Assert.Equal(NewApiCheckinAttemptState.Confirmed, journal.GetLatestAttempt("site-a", 1, "2026-12-07")?.State);

        journal.PruneSite("site-a");
        Assert.Null(journal.GetLatestAttempt("site-a", 1, "2026-12-07"));
        Assert.False(journal.HasDateRollback("site-a", 1, "2026-12-06"));
    }

    [Fact]
    public void MultiSiteTaskbarRotationOrdersSub2ThenNewApiThenCredits()
    {
        var sub2 = new[] { new Sub2TaskbarTarget("sub2-1", 10, false) };
        var newApi = new[] { "newapi-1", "newapi-2" };
        var credits = new[] { CreditProvider.MiniMax, CreditProvider.Trae };

        var f0 = TaskbarRotation.ReconcileMultiSite(TaskbarFrame.Empty, sub2, credits: credits, newApiSiteIds: newApi);
        Assert.Equal("sub2-1", f0.Sub2SiteId);
        var f1 = TaskbarRotation.NextMultiSite(f0, sub2, credits, newApi);
        Assert.Equal("newapi-1", f1.NewApiSiteId);
        var f2 = TaskbarRotation.NextMultiSite(f1, sub2, credits, newApi);
        Assert.Equal("newapi-2", f2.NewApiSiteId);
        var f3 = TaskbarRotation.NextMultiSite(f2, sub2, credits, newApi);
        Assert.Equal(CreditProvider.Trae, f3.Credit);
        var f4 = TaskbarRotation.NextMultiSite(f3, sub2, credits, newApi);
        Assert.Equal(CreditProvider.MiniMax, f4.Credit);
        Assert.Equal(f0, TaskbarRotation.NextMultiSite(f4, sub2, credits, newApi));
    }

    [Fact]
    public async Task SiteAutoDiscoveryDetectsSub2ApiNewApiAndRejectsUnknownSites()
    {
        var sub2Handler = new StubHttpHandler(req => req.RequestUri!.AbsolutePath switch
        {
            "/api/v1/settings/public" => JsonResponse("""
            {"code":0,"data":{"site_name":"Auto Sub2","version":"0.2.27","api_base_url":"https://s.example.com","registration_enabled":false,"totp_enabled":true,"turnstile_enabled":false,"backend_mode_enabled":false,"subscription_enabled":true}}
            """),
            "/health" => JsonResponse("""{"status":"ok"}"""),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        });
        using var sub2Http = new HttpClient(sub2Handler);
        var detectedSub2 = await SiteAutoDiscovery.DetectAsync(new Uri("https://s.example.com/"), sub2Http);
        Assert.Equal(DetectedSiteKind.Sub2Api, detectedSub2.Kind);
        Assert.Equal("Auto Sub2", detectedSub2.Sub2Site?.SiteName);

        var newApiHandler = new StubHttpHandler(req => req.RequestUri!.AbsolutePath switch
        {
            "/api/status" => JsonResponse("""
            {"success":true,"data":{"system_name":"Auto New-API","version":"v0.11.4","start_time":1730000000,"quota_per_unit":500000,"server_address":"https://n.example.com","display_in_currency":true,"checkin_enabled":true}}
            """),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        });
        using var newApiHttp = new HttpClient(newApiHandler);
        var detectedNewApi = await SiteAutoDiscovery.DetectAsync(new Uri("https://n.example.com/"), newApiHttp);
        Assert.Equal(DetectedSiteKind.NewApi, detectedNewApi.Kind);
        Assert.Equal("Auto New-API", detectedNewApi.NewApiSite?.SystemName);

        var unknownHandler = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        using var unknownHttp = new HttpClient(unknownHandler);
        await Assert.ThrowsAsync<ApiException>(() => SiteAutoDiscovery.DetectAsync(new Uri("https://unknown.example.com/"), unknownHttp));
    }

    private static HttpResponseMessage JsonResponse(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
