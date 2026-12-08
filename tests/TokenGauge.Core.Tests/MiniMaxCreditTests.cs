using System.Net;
using System.Text;
using TokenGauge.Core;
using Xunit;

namespace TokenGauge.Tests;

public class MiniMaxCreditTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 0, 10, 0, TimeSpan.Zero);

    private static HttpResponseMessage Reply(string text, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(text, Encoding.UTF8, "application/json") };

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => send(r, ct);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Current = now;
        public override DateTimeOffset GetUtcNow() => Current;
    }

    private static CreditSession Session(DateTimeOffset? expiresAt = null) => new()
    {
        Provider = CreditProvider.MiniMax,
        AccountId = "fictional-mm-uid",
        Name = "虚构MiniMax用户",
        AccessToken = "fictional-mmoat-token",
        RefreshToken = "fictional-mmort-refresh",
        ExpiresAt = expiresAt ?? Now.AddHours(4),
        Domain = "agent.minimaxi.com"
    };

    [Fact]
    public async Task DeviceCodeAuthPollsPendingAndCompletesWithIdentity()
    {
        var tokenCalls = 0;
        var seenForm = "";
        using var auth = new CreditAuthentication(CreditProvider.MiniMax, new Handler(async (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/oauth2/device/code")
            {
                Assert.Equal("account.minimax.cn", request.RequestUri.Host);
                seenForm = await request.Content!.ReadAsStringAsync();
                return Reply("""{"device_code":"fictional-dev-code","user_code":"ABCD-1234","verification_uri":"https://account.minimax.cn/oauth-authorize","verification_uri_complete":"https://account.minimax.cn/oauth-authorize?user_code=ABCD-1234","expires_in":300,"interval":1}""");
            }
            if (request.RequestUri.AbsolutePath == "/oauth2/token")
            {
                tokenCalls++;
                if (tokenCalls == 1) return Reply("""{"error":"authorization_pending"}""", HttpStatusCode.BadRequest);
                return Reply("""{"access_token":"fictional-mmoat-new","refresh_token":"fictional-mmort-new","token_type":"Bearer","expires_in":7200}""");
            }
            if (request.RequestUri.AbsolutePath == "/v1/api/user/info")
            {
                Assert.Equal("agent.minimaxi.com", request.RequestUri.Host);
                Assert.True(request.Headers.Contains("yy"));
                Assert.True(request.Headers.Contains("x-signature"));
                Assert.True(request.Headers.Contains("x-timestamp"));
                return Reply("""{"statusInfo":{"code":0},"data":{"userInfo":{"realUserID":"fictional-mm-uid","name":"虚构海螺用户"}}}""");
            }
            throw new InvalidOperationException("Unexpected path: " + request.RequestUri);
        }));

        var uri = await auth.BeginAsync(null, default);
        Assert.Equal("https://account.minimax.cn/oauth-authorize?user_code=ABCD-1234", uri.AbsoluteUri);
        Assert.Equal("ABCD-1234", auth.UserCode);
        Assert.Contains("client_id=mcode-public", seenForm);
        Assert.Contains("code_challenge_method=S256", seenForm);

        await Task.Delay(2100);
        Assert.Null(await auth.PollAsync(default));
        await Task.Delay(2100);
        var session = await auth.PollAsync(default);
        Assert.NotNull(session);
        Assert.Equal("fictional-mm-uid", session!.AccountId);
        Assert.Equal("虚构海螺用户", session.Name);
        Assert.Equal("fictional-mmoat-new", session.AccessToken);
        Assert.Equal("fictional-mmort-new", session.RefreshToken);
        Assert.Equal(2, tokenCalls);
    }

    [Fact]
    public async Task FetchReadsPlanWindowsCreditLedgerAndCheckinStatusWithoutClaiming()
    {
        var paths = new List<string>();
        var clock = new FixedClock(Now);
        var futureExp = Now.AddDays(10).ToUnixTimeMilliseconds();
        var pastExp = Now.AddDays(-2).ToUnixTimeMilliseconds();
        var winStart = Now.AddHours(-2).ToUnixTimeMilliseconds();
        var winEnd = Now.AddHours(3).ToUnixTimeMilliseconds();
        var weekStart = Now.AddDays(-3).ToUnixTimeMilliseconds();
        var weekEnd = Now.AddDays(4).ToUnixTimeMilliseconds();

        using var client = new MiniMaxCreditClient(new Handler((request, _) =>
        {
            paths.Add(request.RequestUri!.Host + request.RequestUri.AbsolutePath);
            if (request.RequestUri.AbsolutePath == "/v1/api/user/info")
                return Task.FromResult(Reply("""{"statusInfo":{"code":0},"data":{"userInfo":{"realUserID":"fictional-mm-uid","name":"虚构用户"}}}"""));
            if (request.RequestUri.AbsolutePath == "/matrix/api/v1/user/get_user_extra_info")
                return Task.FromResult(Reply("""{"statusInfo":{"code":0},"data":{"workspaces":[{"workspace_type":0,"workspace_id":1001,"has_token_plan":true,"op_group_id":"grp-42","token_plan_tier":"pro"}]}}"""));
            if (request.RequestUri.AbsolutePath == "/matrix/api/v1/commerce/get_membership_info")
                return Task.FromResult(Reply("""{"statusInfo":{"code":0},"data":{"has_token_plan":true,"op_group_id":"grp-42","token_plan_tier":"pro","op_credit_summary":{"total_remaining_amount":"888"}}}"""));
            if (request.RequestUri.AbsolutePath == "/backend/account/token_plan/remains_percent")
            {
                Assert.Equal("www.minimaxi.com", request.RequestUri.Host);
                Assert.Equal("grp-42", request.Headers.GetValues("X-Group-Id").Single());
                return Task.FromResult(Reply($$"""{"base_resp":{"status_code":0},"model_remains":[{"model_name":"general","start_time":{{winStart}},"end_time":{{winEnd}},"current_interval_used_percent":"24","current_interval_total_percent":"100","current_interval_status":1,"weekly_start_time":{{weekStart}},"weekly_end_time":{{weekEnd}},"current_weekly_used_percent":"20","current_weekly_total_percent":"150","current_weekly_status":1}]}"""));
            }
            if (request.RequestUri.AbsolutePath == "/v1/api/openplatform/charge/combo/cycle_audio_resource_package")
                return Task.FromResult(Reply("""{"current_subscribe":{"current_subscribe_title":"TokenPlanMax-年度会员"}}"""));
            if (request.RequestUri.AbsolutePath == "/minimax-cloud/api/v1/credit/details")
            {
                Assert.Contains("timezone_id=Asia%2FShanghai", request.RequestUri.Query);
                return Task.FromResult(Reply($$"""{"base_resp":{"status_code":0},"data":{"total_count":3,"details":[{"credit_type":2,"granted_amount":"400","remaining_amount":"350.5","expire_at_ms":{{futureExp}} },{"credit_type":1,"granted_amount":"1000","remaining_amount":"600","expire_at_ms":{{futureExp}} },{"credit_type":2,"granted_amount":"200","remaining_amount":"200","expire_at_ms":{{pastExp}} }]} }"""));
            }
            if (request.RequestUri.AbsolutePath == "/minimax-cloud/api/v1/signin/status")
                return Task.FromResult(Reply("""{"base_resp":{"status_code":0},"data":{"days":[{"day_no":1,"points":200,"status":3,"is_today":false},{"day_no":2,"points":200,"status":3,"is_today":false},{"day_no":3,"points":400,"status":2,"is_today":true},{"day_no":4,"points":600,"status":1,"is_today":false},{"day_no":5,"points":200,"status":1,"is_today":false},{"day_no":6,"points":200,"status":1,"is_today":false},{"day_no":7,"points":800,"status":1,"is_today":false}]}}"""));
            throw new InvalidOperationException("Unexpected request: " + request.RequestUri);
        }), clock);

        client.SetSession(Session());
        var snapshot = await client.FetchAsync(default);
        Assert.Equal("TokenPlanMax-年度会员", snapshot.Plan);
        Assert.Equal(CreditRewardState.Available, snapshot.Reward);
        Assert.Contains("第 3 天", snapshot.RewardSummary);
        Assert.Contains("400", snapshot.RewardSummary);
        Assert.DoesNotContain(paths, p => p.Contains("signin/claim"));

        Assert.Equal(4, snapshot.Buckets.Count);
        Assert.Equal(("5h 额度", 76m, 100m, "%"), (snapshot.Buckets[0].Name, snapshot.Buckets[0].Remaining, snapshot.Buckets[0].Total, snapshot.Buckets[0].Unit));
        Assert.Equal(("7d 额度", 130m, 150m, "%"), (snapshot.Buckets[1].Name, snapshot.Buckets[1].Remaining, snapshot.Buckets[1].Total, snapshot.Buckets[1].Unit));
        Assert.Equal(("签到积分", 350.5m, 400m), (snapshot.Buckets[2].Name, snapshot.Buckets[2].Remaining, snapshot.Buckets[2].Total));
        Assert.Equal(("购买积分", 600m, 1000m), (snapshot.Buckets[3].Name, snapshot.Buckets[3].Remaining, snapshot.Buckets[3].Total));
    }

    [Fact]
    public async Task AccountHostFallsBackOnlyOnTransportErrorAndPlanFallsBackToCodingPlan()
    {
        var seenHosts = new List<string>();
        var clock = new FixedClock(Now);
        using var client = new MiniMaxCreditClient(new Handler((request, _) =>
        {
            seenHosts.Add(request.RequestUri!.Host + request.RequestUri.AbsolutePath);
            if (request.RequestUri.Host == "agent.minimaxi.com")
                throw new HttpRequestException("Simulated TLS error");
            if (request.RequestUri.AbsolutePath == "/v1/api/user/info")
                return Task.FromResult(Reply("""{"statusInfo":{"code":0},"data":{"userInfo":{"realUserID":"fictional-mm-uid","name":"虚构用户"}}}"""));
            if (request.RequestUri.AbsolutePath == "/matrix/api/v1/user/get_user_extra_info")
                return Task.FromResult(Reply("""{"statusInfo":{"code":0},"data":{"workspaces":[{"workspace_type":0,"workspace_id":1,"has_token_plan":true,"op_group_id":"grp-1"}]}}"""));
            if (request.RequestUri.AbsolutePath == "/matrix/api/v1/commerce/get_membership_info")
                return Task.FromResult(Reply("""{"statusInfo":{"code":0},"data":{"has_token_plan":true,"op_group_id":"grp-1","opcredit_balance":"500"}}"""));
            if (request.RequestUri.AbsolutePath == "/backend/account/token_plan/remains_percent")
                return Task.FromResult(Reply("""{"error":"not found"}""", HttpStatusCode.NotFound));
            if (request.RequestUri.AbsolutePath == "/v1/api/openplatform/coding_plan/remains")
                return Task.FromResult(Reply("""{"base_resp":{"status_code":0},"model_remains":[{"model_name":"general","current_interval_remaining_percent":65,"current_interval_status":1,"current_weekly_status":3,"current_weekly_total_count":0}]}"""));
            if (request.RequestUri.AbsolutePath == "/v1/api/openplatform/charge/combo/cycle_audio_resource_package")
                return Task.FromResult(Reply("""{}""", HttpStatusCode.NotFound));
            if (request.RequestUri.AbsolutePath == "/minimax-cloud/api/v1/credit/details")
                return Task.FromResult(Reply("""{"base_resp":{"status_code":0},"data":{"total_count":0,"details":[]}}"""));
            if (request.RequestUri.AbsolutePath == "/minimax-cloud/api/v1/signin/status")
                return Task.FromResult(Reply("""{"base_resp":{"status_code":0},"data":{"days":[{"day_no":1,"points":200,"status":3,"is_today":true}]}}"""));
            throw new InvalidOperationException("Unexpected: " + request.RequestUri);
        }), clock);

        client.SetSession(Session());
        var snapshot = await client.FetchAsync(default);
        Assert.Contains("agent.minimaxi.com/v1/api/user/info", seenHosts);
        Assert.Contains("agent.minimax.cn/v1/api/user/info", seenHosts);
        Assert.Contains("www.minimaxi.com/v1/api/openplatform/coding_plan/remains", seenHosts);
        Assert.Equal(CreditRewardState.Claimed, snapshot.Reward);
        Assert.Contains(snapshot.Buckets, b => b.Remaining == 65m && b.Unit == "%");
        Assert.Contains(snapshot.Buckets, b => b.Unlimited);
        Assert.Contains(snapshot.Buckets, b => b.Name == "可用积分" && b.Remaining == 500m);
    }

    [Fact]
    public async Task RefreshRotatesSingleUseTokenAndInvalidGrantTriggers401()
    {
        var clock = new FixedClock(Now);
        var refreshCalls = 0;
        var persisted = new List<CreditSession>();
        using var client = new MiniMaxCreditClient(new Handler(async (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/oauth2/token")
            {
                refreshCalls++;
                var form = await request.Content!.ReadAsStringAsync();
                if (form.Contains("fictional-mmort-expired"))
                    return Reply("""{"error":"invalid_grant"}""", HttpStatusCode.BadRequest);
                return Reply("""{"access_token":"fictional-mmoat-rotated","refresh_token":"fictional-mmort-rotated","expires_in":7200}""");
            }
            if (request.RequestUri.AbsolutePath == "/v1/api/user/info")
                return Reply("""{"statusInfo":{"code":0},"data":{"userInfo":{"realUserID":"fictional-mm-uid","name":"虚构用户"}}}""");
            if (request.RequestUri.AbsolutePath == "/matrix/api/v1/user/get_user_extra_info")
                return Reply("""{"statusInfo":{"code":0},"data":{"workspaces":[]}}""");
            if (request.RequestUri.AbsolutePath == "/matrix/api/v1/commerce/get_membership_info")
                return Reply("""{"statusInfo":{"code":0},"data":{"has_token_plan":false,"opcredit_balance":"100"}}""");
            if (request.RequestUri.AbsolutePath == "/minimax-cloud/api/v1/credit/details")
                return Reply("""{"base_resp":{"status_code":0},"data":{"total_count":0,"details":[]}}""");
            if (request.RequestUri.AbsolutePath == "/minimax-cloud/api/v1/signin/status")
                return Reply("""{"base_resp":{"status_code":0},"data":{"days":[{"day_no":1,"points":200,"status":2,"is_today":true}]}}""");
            throw new InvalidOperationException("Unexpected: " + request.RequestUri);
        }), clock);

        client.SessionChanged += s => { persisted.Add(s); return Task.CompletedTask; };
        client.SetSession(Session(expiresAt: Now.AddMinutes(1)));
        await client.FetchAsync(default);
        Assert.Equal(1, refreshCalls);
        Assert.Single(persisted);
        Assert.Equal("fictional-mmoat-rotated", client.Session!.AccessToken);
        Assert.Equal("fictional-mmort-rotated", client.Session.RefreshToken);

        client.SetSession(new()
        {
            Provider = CreditProvider.MiniMax,
            AccountId = "fictional-mm-uid",
            Name = "虚构用户",
            AccessToken = "fictional-old-access",
            RefreshToken = "fictional-mmort-expired",
            ExpiresAt = Now.AddMinutes(-1),
            Domain = "agent.minimaxi.com"
        });
        var ex = await Assert.ThrowsAsync<CreditException>(() => client.FetchAsync(default));
        Assert.Equal(401, ex.StatusCode);
    }

    [Theory]
    [InlineData("""{"base_resp":{"status_code":0},"data":{"claim_result":1,"points":400}}""", true)]
    [InlineData("""{"base_resp":{"status_code":0},"data":{"claim_result":2,"points":400}}""", true)]
    [InlineData("""{"base_resp":{"status_code":0},"data":{"claim_result":9}}""", false)]
    [InlineData("""{"base_resp":{"status_code":1406010011,"status_msg":"fictional-private-msg"}}""", false)]
    public async Task ClaimValidatesResultWithoutEchoingServerMessages(string responseBody, bool shouldSucceed)
    {
        var calls = 0;
        var postedBody = "";
        using var client = new MiniMaxCreditClient(new Handler(async (request, _) =>
        {
            calls++;
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/minimax-cloud/api/v1/signin/claim", request.RequestUri!.AbsolutePath);
            Assert.True(request.Headers.Contains("yy"));
            Assert.True(request.Headers.Contains("x-signature"));
            postedBody = await request.Content!.ReadAsStringAsync();
            return Reply(responseBody);
        }), new FixedClock(Now));

        client.SetSession(Session());
        var snapshot = new CreditSnapshot("fictional-mm-uid", "虚构用户", "Free", CreditProviders.Day(Now), CreditRewardState.Available, [], Now);
        if (shouldSucceed)
        {
            await client.ClaimAsync(snapshot, default);
        }
        else
        {
            var err = await Assert.ThrowsAsync<CreditException>(() => client.ClaimAsync(snapshot, default));
            Assert.DoesNotContain("fictional-private-msg", err.Message);
        }
        Assert.Equal(1, calls);
        Assert.Equal("{}", postedBody);
    }

    [Fact]
    public async Task ClaimDoesNotFailOverAfterConnectionBreaks()
    {
        var hosts = new List<string>();
        using var client = new MiniMaxCreditClient(new Handler((request, _) =>
        {
            hosts.Add(request.RequestUri!.Host);
            throw new HttpRequestException("Connection closed after sending.");
        }), new FixedClock(Now));
        client.SetSession(Session());
        var snapshot = new CreditSnapshot("fictional-mm-uid", "虚构用户", "Free", CreditProviders.Day(Now), CreditRewardState.Available, [], Now);

        await Assert.ThrowsAsync<HttpRequestException>(() => client.ClaimAsync(snapshot, default));

        Assert.Equal(["agent.minimaxi.com"], hosts);
    }

    [Fact]
    public async Task MembershipRateLimitStopsFurtherRequests()
    {
        using var client = new MiniMaxCreditClient(new Handler((request, _) =>
        {
            return Task.FromResult(request.RequestUri!.AbsolutePath switch
            {
                "/v1/api/user/info" => Reply("""{"statusInfo":{"code":0},"data":{"userInfo":{"realUserID":"fictional-mm-uid"}}}"""),
                "/matrix/api/v1/user/get_user_extra_info" => Reply("{}", HttpStatusCode.TooManyRequests),
                _ => throw new InvalidOperationException("Request continued after rate limit.")
            });
        }), new FixedClock(Now));
        client.SetSession(Session());

        var failure = await Assert.ThrowsAsync<CreditException>(() => client.FetchAsync(default));

        Assert.Equal(429, failure.StatusCode);
        Assert.NotNull(failure.RetryAfter);
    }

    [Fact]
    public void AllowedOriginsRestrictMiniMaxToFixedHttpsHosts()
    {
        Assert.True(CreditOrigins.Allowed(CreditProvider.MiniMax, new("https://account.minimax.cn/oauth2/token")));
        Assert.True(CreditOrigins.Allowed(CreditProvider.MiniMax, new("https://agent.minimaxi.com/v1/api/user/info")));
        Assert.True(CreditOrigins.Allowed(CreditProvider.MiniMax, new("https://agent.minimax.cn/minimax-cloud/api/v1/signin/status")));
        Assert.True(CreditOrigins.Allowed(CreditProvider.MiniMax, new("https://www.minimaxi.com/backend/account/token_plan/remains_percent")));
        Assert.False(CreditOrigins.Allowed(CreditProvider.MiniMax, new("http://agent.minimaxi.com/v1/api/user/info")));
        Assert.False(CreditOrigins.Allowed(CreditProvider.MiniMax, new("https://agent.minimax.io/v1/api/user/info")));
        Assert.False(CreditOrigins.Allowed(CreditProvider.MiniMax, new("https://agent.minimaxi.com.evil.test/v1/api/user/info")));
    }
}
