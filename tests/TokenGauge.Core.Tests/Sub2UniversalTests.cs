using System.Net;
using System.Text;
using TokenGauge.Core;
using Xunit;

namespace TokenGauge.Tests;

public class Sub2UniversalTests
{
    [Theory]
    [InlineData("sub2.example.com", true, "https://sub2.example.com/")]
    [InlineData("https://sub2.example.com:8443/admin/accounts?foo=1", true, "https://sub2.example.com:8443/")]
    [InlineData("localhost:8080", true, "http://localhost:8080/")]
    [InlineData("http://127.0.0.1:8080/login", true, "http://127.0.0.1:8080/")]
    [InlineData("http://sub2.example.com", false, "")]
    [InlineData("https://user:pass@sub2.example.com", false, "")]
    [InlineData("ftp://sub2.example.com", false, "")]
    [InlineData("", false, "")]
    public void NormalizeOriginEnforcesHttpsForRemoteHostsAndAllowsLoopbackHttp(string raw, bool expectedOk, string expectedUri)
    {
        var ok = Sub2Discovery.TryNormalizeOrigin(raw, out var origin, out var error);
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
    public async Task ProbeAsyncVerifiesSub2ApiFingerprintAndCapabilities()
    {
        var handler = new StubHttpHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/v1/settings/public")
                return JsonResponse("""
                {"code":0,"message":"success","data":{
                    "site_name":"Demo Sub2",
                    "site_subtitle":"Relay",
                    "version":"0.2.27",
                    "api_base_url":"https://sub2.example.com/",
                    "server_timezone":"Asia/Shanghai",
                    "registration_enabled":false,
                    "totp_enabled":true,
                    "turnstile_enabled":true,
                    "backend_mode_enabled":false,
                    "subscription_enabled":true,
                    "payment_balance_disabled":false,
                    "linuxdo_oauth_enabled":true,
                    "table_default_page_size":20
                }}
                """);
            if (req.RequestUri!.AbsolutePath == "/health")
                return JsonResponse("""{"status":"ok"}""");
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var http = new HttpClient(handler);
        var info = await Sub2Discovery.ProbeAsync(new Uri("https://sub2.example.com/"), http);

        Assert.Equal("Demo Sub2", info.SiteName);
        Assert.Equal("0.2.27", info.Version);
        Assert.True(info.TotpEnabled);
        Assert.True(info.RequiresCaptcha);
        Assert.True(info.HasOAuthProviders);
        Assert.True(info.SubscriptionEnabled);
        Assert.False(info.BackendModeEnabled);
    }

    [Fact]
    public async Task ProbeAsyncRejectsNonSub2ApiSitesAndRedirects()
    {
        var nonSub2 = new StubHttpHandler(_ => JsonResponse("""{"code":0,"data":{"hello":"world"}}"""));
        using var http1 = new HttpClient(nonSub2);
        await Assert.ThrowsAsync<ApiException>(() => Sub2Discovery.ProbeAsync(new Uri("https://other.example.com/"), http1));

        var redirect = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.Found));
        using var http2 = new HttpClient(redirect);
        await Assert.ThrowsAsync<ApiException>(() => Sub2Discovery.ProbeAsync(new Uri("https://redirect.example.com/"), http2));

        var html = new StubHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html>not json</html>", Encoding.UTF8, "text/html")
        });
        using var http3 = new HttpClient(html);
        await Assert.ThrowsAsync<ApiException>(() => Sub2Discovery.ProbeAsync(new Uri("https://html.example.com/"), http3));
    }

    [Fact]
    public async Task LoginSupportsDirectTokenAndTwoFactorStep()
    {
        var handler = new StubHttpHandler(req =>
        {
            if (req.RequestUri!.AbsolutePath == "/api/v1/auth/login")
                return JsonResponse("""{"code":0,"data":{"requires_2fa":true,"temp_token":"tmp-123","user_email_masked":"a***@example.invalid"}}""");
            if (req.RequestUri!.AbsolutePath == "/api/v1/auth/login/2fa")
                return JsonResponse("""{"code":0,"data":{"access_token":"tok-1","refresh_token":"ref-1","expires_in":3600,"user":{"id":9,"username":"alice","email":"alice@example.invalid","role":"admin","balance":88.5,"concurrency":5,"status":"active"}}}""");
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        using var client = new SiteClient(new Uri("https://sub2.example.com/"), new HttpClient(handler));
        var first = await client.LoginAsync("alice@example.invalid", "pw");
        Assert.True(first.RequiresTwoFactor);
        Assert.Equal("tmp-123", first.TempToken);
        Assert.Null(client.Tokens);

        var second = await client.Login2FAAsync("tmp-123", "123456");
        Assert.False(second.RequiresTwoFactor);
        Assert.Equal("tok-1", client.Tokens?.AccessToken);
        Assert.Equal(Sub2Role.Admin, second.User?.Role);
        Assert.Equal(88.5m, second.User?.Balance);
    }

    [Fact]
    public async Task ReadOnlyEndpointsParseUserAndAdminModelsAcrossAllPlatforms()
    {
        var methods = new List<(HttpMethod Method, string Path)>();
        var handler = new StubHttpHandler(req =>
        {
            methods.Add((req.Method, req.RequestUri!.PathAndQuery));
            return req.RequestUri.AbsolutePath switch
            {
                "/api/v1/auth/me" => JsonResponse("""{"code":0,"data":{"id":7,"username":"ops","email":"ops@example.invalid","role":"admin","balance":42.25,"frozen_balance":1.5,"concurrency":10,"rpm_limit":120,"status":"active"}}"""),
                "/api/v1/usage/dashboard/stats" => JsonResponse("""{"code":0,"data":{"total_api_keys":4,"active_api_keys":3,"today_requests":120,"today_tokens":250000,"today_actual_cost":2.45,"total_requests":900,"total_tokens":1800000,"total_actual_cost":18.9,"rpm":4.5,"tpm":12000,"average_duration_ms":850}}"""),
                "/api/v1/keys" => JsonResponse("""{"code":0,"data":{"items":[{"id":1,"name":"dev-key","key":"sk-1234567890abcdef","status":"active","quota":50,"quota_used":12.5,"current_concurrency":1,"rate_limit_5h":10,"usage_5h":3,"group":{"id":2,"name":"Claude Pro"}}],"total":1,"page":1,"page_size":20}}"""),
                "/api/v1/subscriptions" => JsonResponse("""{"code":0,"data":[{"id":11,"user_id":7,"group_id":2,"status":"active","daily_usage_usd":4.2,"weekly_usage_usd":12.0,"monthly_usage_usd":20.0,"group":{"id":2,"name":"Claude Pro","platform":"anthropic","daily_limit_usd":10,"weekly_limit_usd":50,"monthly_limit_usd":150}}]}"""),
                "/api/v1/subscriptions/progress" => JsonResponse("""{"code":0,"data":[{"subscription_id":11,"daily":{"used":4.2,"limit":10,"percentage":42,"reset_in_seconds":3600},"weekly":{"used":12,"limit":50,"percentage":24,"reset_in_seconds":86400},"monthly":{"used":20,"limit":150,"percentage":13.3,"reset_in_seconds":864000},"days_remaining":19}]}"""),
                "/api/v1/usage" => JsonResponse("""{"code":0,"data":{"items":[{"id":101,"model":"claude-sonnet-4","input_tokens":1000,"output_tokens":500,"cache_creation_tokens":200,"cache_read_tokens":300,"actual_cost":0.015,"total_cost":0.015,"rate_multiplier":1.0,"duration_ms":1200,"first_token_ms":320,"stream":true,"created_at":"2026-12-07T02:00:00Z"}],"total":1,"page":1,"page_size":20}}"""),
                "/api/v1/admin/dashboard/stats" => JsonResponse("""{"code":0,"data":{"total_users":30,"today_new_users":2,"active_users":12,"total_api_keys":80,"active_api_keys":65,"total_accounts":10,"normal_accounts":8,"error_accounts":1,"ratelimit_accounts":1,"overload_accounts":0,"today_requests":1500,"today_tokens":5000000,"today_actual_cost":28.4,"today_account_cost":21.0,"total_requests":50000,"total_actual_cost":880.5,"rpm":18.5,"tpm":64000,"average_duration_ms":910,"uptime":86400}}"""),
                "/api/v1/admin/accounts" => JsonResponse("""{"code":0,"data":{"items":[{"id":1,"name":"oa-1","platform":"openai","type":"oauth","status":"active","current_concurrency":2,"concurrency":5,"credentials":{"plan_type":"team","access_token":"secret-never-keep"},"groups":[{"name":"Default"}]},{"id":2,"name":"claude-1","platform":"anthropic","type":"oauth","status":"active","current_concurrency":1,"concurrency":3,"credentials":{"plan_type":"max"},"groups":[{"name":"Claude"}]},{"id":3,"name":"gem-1","platform":"gemini","type":"apikey","status":"rate_limited","current_concurrency":0,"concurrency":4,"groups":[{"name":"Gemini"}]}],"total":3,"page_size":100}}"""),
                "/api/v1/admin/users" => JsonResponse("""{"code":0,"data":{"items":[{"id":7,"username":"ops","email":"ops@example.invalid","role":"admin","status":"active","balance":42.25,"frozen_balance":0,"current_concurrency":1,"concurrency":10,"rpm_limit":120,"notes":"core"}],"total":1,"page":1,"page_size":20}}"""),
                "/api/v1/admin/groups" => JsonResponse("""{"code":0,"data":{"items":[{"id":2,"name":"Claude Pro","description":"Anthropic pool","platform":"anthropic","rate_multiplier":1.5,"subscription_type":"subscription","is_exclusive":true,"status":"active","rpm_limit":60,"daily_limit_usd":10,"weekly_limit_usd":50,"monthly_limit_usd":150,"account_count":4}],"total":1,"page":1,"page_size":20}}"""),
                "/api/v1/admin/subscriptions" => JsonResponse("""{"code":0,"data":{"items":[{"id":11,"user_id":7,"group_id":2,"status":"active","daily_usage_usd":4.2,"weekly_usage_usd":12,"monthly_usage_usd":20,"user":{"id":7,"username":"ops","email":"ops@example.invalid"},"group":{"id":2,"name":"Claude Pro","platform":"anthropic","daily_limit_usd":10}}],"total":1,"page":1,"page_size":20}}"""),
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            };
        });

        using var client = new SiteClient(new Uri("https://sub2.example.com/"), new HttpClient(handler));
        client.SetTokens(new SessionTokens("tok", "ref", DateTimeOffset.UtcNow.AddHours(1)));

        var me = await client.GetCurrentUserAsync();
        var userStats = await client.GetUserDashboardStatsAsync();
        var keys = await client.ListApiKeysAsync();
        var mySubs = await client.ListMySubscriptionsAsync();
        var usage = await client.ListMyUsageAsync();
        var adminStats = await client.GetAdminDashboardStatsAsync();
        var allAccounts = await client.ListAccountsAsync(openAiOAuthOnly: false);
        var adminUsers = await client.ListAdminUsersAsync();
        var adminGroups = await client.ListAdminGroupsAsync();
        var adminSubs = await client.ListAdminSubscriptionsAsync();

        Assert.All(methods, call => Assert.Equal(HttpMethod.Get, call.Method));
        Assert.Equal(Sub2Role.Admin, me.Role);
        Assert.Equal(42.25m, me.Balance);
        Assert.Equal(120, userStats.TodayRequests);
        Assert.Single(keys.Items);
        Assert.Equal("sk-1234••••cdef", keys.Items[0].MaskedKey);
        Assert.Equal("sk-1234567890abcdef", keys.Items[0].FullKey);
        Assert.Single(mySubs);
        Assert.Equal(19, mySubs[0].DaysRemaining);
        Assert.Equal(42, mySubs[0].Daily?.Percentage);
        Assert.Single(usage.Items);
        Assert.Equal(2000, usage.Items[0].TotalTokens);
        Assert.Equal(2, adminStats.ProblemAccounts);
        Assert.Equal(3, allAccounts.Count);
        Assert.Contains(allAccounts, a => a.Platform == "anthropic");
        Assert.Contains(allAccounts, a => a.Platform == "gemini");
        Assert.Single(adminUsers.Items);
        Assert.Single(adminGroups.Items);
        Assert.Equal(1.5, adminGroups.Items[0].RateMultiplier);
        Assert.Single(adminSubs.Items);
    }

    [Fact]
    public void MultiSiteTaskbarRotationCyclesAdminAccountsUserSummariesAndOtherSources()
    {
        var targets = new[]
        {
            new Sub2TaskbarTarget("site-a", 101, false),
            new Sub2TaskbarTarget("site-b", null, true)
        };
        var f0 = TaskbarRotation.ReconcileMultiSite(TaskbarFrame.Empty, targets, [CreditProvider.Trae]);
        Assert.Equal(new TaskbarFrame(101, Sub2SiteId: "site-a"), f0);

        var f1 = TaskbarRotation.NextMultiSite(f0, targets, [CreditProvider.Trae]);
        Assert.Equal(new TaskbarFrame(null, Sub2SiteId: "site-b", Sub2UserSummary: true), f1);

        var f2 = TaskbarRotation.NextMultiSite(f1, targets, [CreditProvider.Trae]);
        Assert.Equal(CreditProvider.Trae, f2.Credit);
        Assert.Equal(f0, TaskbarRotation.NextMultiSite(f2, targets, [CreditProvider.Trae]));
    }

    [Fact]
    public async Task DiscoveryParsesApiBaseUrlAndSanitizesCustomEndpoints()
    {
        var handler = new StubHttpHandler(req => req.RequestUri!.AbsolutePath switch
        {
            "/api/v1/settings/public" => JsonResponse("""
            {
              "code": 0,
              "data": {
                "site_name": "EndpointSite",
                "version": "0.2.27",
                "api_base_url": "https://api.example.invalid/",
                "registration_enabled": false,
                "totp_enabled": false,
                "turnstile_enabled": false,
                "backend_mode_enabled": false,
                "subscription_enabled": true,
                "table_default_page_size": 20,
                "server_timezone": "Asia/Shanghai",
                "custom_endpoints": [
                  {"name": "直连节点", "endpoint": "https://cn.example.invalid/", "description": "低延迟"},
                  {"name": "非法明文", "endpoint": "http://insecure.example.invalid/", "description": "应忽略"}
                ]
              }
            }
            """),
            "/health" => JsonResponse("""{"status":"ok"}"""),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        });
        using var http = new HttpClient(handler);
        var info = await Sub2Discovery.ProbeAsync(new Uri("https://panel.example.invalid/"), http);

        Assert.Equal("https://api.example.invalid/", info.EffectiveApiBaseUrl);
        var custom = Assert.Single(info.CustomEndpoints!);
        Assert.Equal("直连节点", custom.Label);
        Assert.Equal("https://cn.example.invalid/", custom.Url);
        Assert.Equal("低延迟", custom.Description);
    }

    [Fact]
    public void ScopedIdsAcceptFourSeparatorsAndKeepFirstOccurrenceOrder()
    {
        Assert.True(Sub2ScopedTargets.TryParse(" 42; 43；44，45, 42 ", out var ids));
        Assert.Equal([42L, 43L, 44L, 45L], ids);
        Assert.True(Sub2ScopedTargets.TryParse("42", out var single));
        Assert.Equal([42L], single);
    }

    [Theory]
    [InlineData("1，0")]
    [InlineData("1;-2")]
    [InlineData("账号 #42")]
    [InlineData("1;9223372036854775808")]
    [InlineData("；，;")]
    [InlineData("1;2;3;4;5;6;7;8;9;10;11;12;13;14;15;16;17;18;19;20;21")]
    public void ScopedIdsRejectInvalidInputAsAWhole(string input)
    {
        Assert.False(Sub2ScopedTargets.TryParse(input, out var ids));
        Assert.Empty(ids);
    }

    [Fact]
    public async Task ScopedUsageUsesOnlyVerifiedOriginAndFixedReadRoute()
    {
        var origin = new Uri("https://panel.example.invalid:8443");
        const string key = "adm_sc_fictional_example";
        var requests = new List<string>();
        var handler = new StubHttpHandler(req =>
        {
            Assert.Null(req.Headers.Authorization);
            Assert.False(req.Headers.Contains("Cookie"));
            Assert.Equal(HttpMethod.Get, req.Method);
            requests.Add(req.RequestUri!.PathAndQuery);
            if (req.RequestUri.AbsolutePath == "/api/v1/settings/public")
            {
                Assert.False(req.Headers.Contains("x-api-key"));
                return JsonResponse("""{"code":0,"data":{"site_name":"Example","version":"0.2.20","registration_enabled":false,"totp_enabled":false,"subscription_enabled":false}}""");
            }
            if (req.RequestUri.AbsolutePath == "/health")
            {
                Assert.False(req.Headers.Contains("x-api-key"));
                return JsonResponse("""{"status":"ok"}""");
            }
            Assert.Equal("panel.example.invalid", req.RequestUri.Host);
            Assert.Equal(8443, req.RequestUri.Port);
            Assert.Equal(key, Assert.Single(req.Headers.GetValues("x-api-key")));
            return JsonResponse("""{"code":0,"data":{"five_hour":{"utilization":35.5,"resets_at":"2026-11-01T12:00:00Z"},"seven_day":{"utilization":-1},"error":"","unrelated":"ignored"}}""");
        });
        using var probeHttp = new HttpClient(handler, disposeHandler: false);
        var site = await Sub2Discovery.ProbeAsync(origin, probeHttp);
        using var client = new SiteClient(origin, new HttpClient(handler));

        await Assert.ThrowsAsync<ApiException>(() =>
            client.GetScopedUsageAsync(site with { Origin = new Uri("https://panel.example.invalid") }, 42, key));
        await Assert.ThrowsAsync<ApiException>(() =>
            client.GetScopedUsageAsync(site, 42, "legacy-fixture"));
        var usage = await client.GetScopedUsageAsync(site, 42, key);

        Assert.Equal(64.5, usage.FiveHour?.RemainingPercent);
        Assert.Equal(DateTimeOffset.Parse("2026-11-01T12:00:00Z"), usage.FiveHour?.ResetsAt);
        Assert.Null(usage.SevenDay);
        Assert.Null(client.Tokens);
        Assert.Equal(["/api/v1/settings/public", "/health", "/api/v1/admin/accounts/42/usage"], requests);
    }

    [Theory]
    [InlineData(302)]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(429)]
    public async Task ScopedUsageDoesNotFollowRedirectsOrFallBack(int status)
    {
        var count = 0;
        var handler = new StubHttpHandler(_ =>
        {
            count++;
            var result = new HttpResponseMessage((HttpStatusCode)status);
            result.Headers.Location = new Uri("https://other.example.invalid");
            if (status == 429) result.Headers.RetryAfter = new(TimeSpan.FromSeconds(40));
            return result;
        });
        var origin = new Uri("https://panel.example.invalid");
        var info = new Sub2PublicSiteInfo(origin, "", "", "", "", false, true, false, false, false, false, false, false, false);
        using var client = new SiteClient(origin, new HttpClient(handler));

        var ex = await Assert.ThrowsAsync<ApiException>(() => client.GetScopedUsageAsync(info, 57, "adm_sc_fictional_example"));
        Assert.Equal(status, ex.StatusCode);
        if (status == 429) Assert.Equal(TimeSpan.FromSeconds(40), ex.RetryAfter);
        Assert.Equal(1, count);
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
