using System.Net;
using System.Text;
using System.Text.Json;
using TokenGauge.Core;
using Xunit;

namespace TokenGauge.Tests;

public class CreditTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 16, 0, 10, 0, TimeSpan.Zero);
    private static JsonElement Json(string text) { using var doc = JsonDocument.Parse(text); return doc.RootElement.Clone(); }
    private static HttpResponseMessage Reply(string text, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => send(r, ct); }
    private static CreditSession WorkSession() => new() { Provider = CreditProvider.WorkBuddy, AccountId = "fictional-user", Name = "虚构用户", AccessToken = "fictional-access", Domain = "www.codebuddy.cn" };
    private static CreditSession TraeSession() => new() { Provider = CreditProvider.Trae, AccountId = "fictional-user", Name = "虚构用户", AccessToken = "fictional-access", Identity = CreditIdentity.Create() };

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task TraeFetchAcceptsFlatPayloadsAndLegacyCodeData(bool hasCode, bool wrapped)
    {
        var paths = new List<string>();
        using var client = new TraeCreditClient(new Handler((request, _) =>
        {
            Assert.DoesNotContain("Origin", request.Headers.Select(header => header.Key), StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain("Referer", request.Headers.Select(header => header.Key), StringComparer.OrdinalIgnoreCase);
            paths.Add(request.RequestUri!.AbsolutePath);
            var body = request.RequestUri.AbsolutePath.EndsWith("/status")
                ? """{"enable":true,"checked_in":false,"did_checked_in":false}"""
                : """{"user_entitlement_pack_list":[{"entitlement_id":"fictional-pack","entitlement_base_info":{"available_endpoint":0,"currency":0,"product_type":2,"quota":{"credits_limit":100}},"usage":{"credits_amount":25},"group_type":0}]}""";
            if (wrapped) body = "{\"code\":0,\"data\":" + body + "}";
            else if (hasCode) body = "{\"code\":0," + body[1..];
            return Task.FromResult(Reply(body));
        }));
        client.SetSession(TraeSession());
        var snapshot = await client.FetchAsync(default);
        Assert.Equal(CreditRewardState.Available, snapshot.Reward);
        Assert.Equal(75, Assert.Single(snapshot.Buckets).Remaining);
        Assert.Equal(new[] { "/trae/api/v2/pay/ide_user_ent_usage", "/trae/api/v2/ug/checkin_credits/status" }, paths);
    }
    [Theory]
    [InlineData("{\"code\":401,\"message\":\"fictional-private-message\"}", 401)]
    [InlineData("{\"code\":\"10085\"}", 401)]
    [InlineData("{\"ResponseMetadata\":{\"Error\":{\"Code\":\"401\",\"Message\":\"fictional-private-message\"}}}", 401)]
    [InlineData("{\"code\":403}", 403)]
    [InlineData("{\"code\":9095,\"data\":{\"user_entitlement_pack_list\":[]}}", null)]
    [InlineData("{\"code\":0,\"ResponseMetadata\":{\"Error\":{\"Code\":\"12345\"}},\"data\":{\"user_entitlement_pack_list\":[]}}", null)]
    public async Task TraeFetchRejectsBusinessErrorsWithoutEchoingMessages(string body, int? statusCode)
    {
        var calls = 0;
        using var client = new TraeCreditClient(new Handler((_, _) => { calls++; return Task.FromResult(Reply(body)); }));
        client.SetSession(TraeSession());
        var error = await Assert.ThrowsAsync<CreditException>(() => client.FetchAsync(default));
        Assert.Equal(statusCode, error.StatusCode); Assert.Contains("TRAE 积分读取", error.Message);
        Assert.DoesNotContain("fictional-private-message", error.Message); Assert.Equal(1, calls);
    }
    [Theory]
    [InlineData("{}")]
    [InlineData("{\"code\":null,\"user_entitlement_pack_list\":[]}")]
    [InlineData("{\"code\":\"invalid\",\"user_entitlement_pack_list\":[]}")]
    [InlineData("{\"data\":{\"user_entitlement_pack_list\":[]}}")]
    public async Task TraeUnknownPayloadsCannotBecomeSuccessfulEmptyBalances(string body)
    {
        using var client = new TraeCreditClient(new Handler((_, _) => Task.FromResult(Reply(body))));
        client.SetSession(TraeSession());
        var error = await Assert.ThrowsAsync<CreditException>(() => client.FetchAsync(default));
        Assert.Contains("TRAE 积分读取", error.Message);
    }
    [Theory]
    [InlineData("fictional-private-message")]
    [InlineData("1234567890123")]
    public async Task TraeBusinessErrorsDoNotDisplayArbitraryOrOverlongCodes(string code)
    {
        var body = "{\"ResponseMetadata\":{\"Error\":{\"Code\":\"" + code + "\",\"Message\":\"fictional-private-message\"}},\"user_entitlement_pack_list\":[]}";
        using var client = new TraeCreditClient(new Handler((_, _) => Task.FromResult(Reply(body))));
        client.SetSession(TraeSession());
        var error = await Assert.ThrowsAsync<CreditException>(() => client.FetchAsync(default));
        Assert.DoesNotContain(code, error.Message); Assert.DoesNotContain("fictional-private-message", error.Message);
        Assert.Null(error.BusinessCode);
    }
    [Fact]
    public async Task TraeCheckinFailureIdentifiesTheStageAndNeverSendsAClaim()
    {
        var paths = new List<string>();
        using var client = new TraeCreditClient(new Handler((request, _) =>
        {
            paths.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(Reply(request.RequestUri.AbsolutePath.EndsWith("/status") ? "{\"code\":12345}" : "{\"user_entitlement_pack_list\":[]}"));
        }));
        client.SetSession(TraeSession());
        var error = await Assert.ThrowsAsync<CreditException>(() => client.FetchAsync(default));
        Assert.Contains("TRAE 签到状态读取", error.Message); Assert.Contains("12345", error.Message);
        Assert.Equal(2, paths.Count); Assert.DoesNotContain(paths, path => path.EndsWith("/claim"));
    }
    [Theory]
    [InlineData("{\"received_credits\":50}", false)]
    [InlineData("{\"code\":9095}", true)]
    [InlineData("{\"ResponseMetadata\":{\"Error\":{\"Code\":\"9095\"}}}", true)]
    public async Task TraeClaimUsesFlatReceiptAndDistinguishesDeviceClaimed(string body, bool deviceClaimed)
    {
        var calls = 0;
        using var client = new TraeCreditClient(new Handler((request, _) =>
        {
            calls++; Assert.Equal("/trae/api/v2/ug/checkin_credits/claim", request.RequestUri!.AbsolutePath);
            return Task.FromResult(Reply(body));
        }));
        client.SetSession(TraeSession());
        var snapshot = new CreditSnapshot("fictional-user", "虚构用户", null, CreditProviders.Day(Now), CreditRewardState.Available, [], Now);
        if (deviceClaimed) Assert.Contains("这台设备今天已领取", (await Assert.ThrowsAsync<CreditException>(() => client.ClaimAsync(snapshot, default))).Message);
        else await client.ClaimAsync(snapshot, default);
        Assert.Equal(1, calls);
    }
    [Fact]
    public async Task TraeCheckinRequestsIncludeTheDesktopSourceAndDomesticMetadata()
    {
        var identity = CreditIdentity.Create(); var device = identity.DeviceId; var key = identity.PublicKey;
        var paths = new List<string>();
        using var client = new TraeCreditClient(new Handler(async (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath; paths.Add(path);
            Assert.Equal(device, Assert.Single(request.Headers.GetValues("x-device-id")));
            Assert.DoesNotContain("x-cloudide-token", request.Headers.Select(header => header.Key), StringComparer.OrdinalIgnoreCase);
            if (path.Contains("/checkin_credits/", StringComparison.Ordinal))
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
                Assert.Equal(1, body.RootElement.GetProperty("req_source").GetInt32());
                Assert.Single(body.RootElement.EnumerateObject());
                Assert.DoesNotContain("x-app-type", request.Headers.Select(header => header.Key), StringComparer.OrdinalIgnoreCase);
                Assert.DoesNotContain("x-user-region", request.Headers.Select(header => header.Key), StringComparer.OrdinalIgnoreCase);
                Assert.Equal("Cloud-IDE-JWT fictional-access", request.Headers.Authorization!.ToString());
                Assert.DoesNotContain("Origin", request.Headers.Select(header => header.Key), StringComparer.OrdinalIgnoreCase);
                Assert.DoesNotContain("Referer", request.Headers.Select(header => header.Key), StringComparer.OrdinalIgnoreCase);
            }
            else if (path.EndsWith("/ide_user_ent_usage", StringComparison.Ordinal))
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
                Assert.True(body.RootElement.GetProperty("require_usage").GetBoolean());
                Assert.Equal(1, body.RootElement.GetProperty("req_source").GetInt32());
                Assert.Equal(2, body.RootElement.EnumerateObject().Count());
            }
            return Reply(path.EndsWith("/status") ? "{\"code\":0,\"checked_in\":false,\"did_checked_in\":false,\"enable\":true}"
                : path.EndsWith("/claim") ? "{\"code\":0,\"received_credits\":50}" : "{\"user_entitlement_pack_list\":[]}");
        }));
        var session = TraeSession(); session.Identity = identity; client.SetSession(session);
        var snapshot = await client.FetchAsync(default); await client.ClaimAsync(snapshot, default);
        Assert.Equal(3, paths.Count); Assert.Single(paths, path => path.EndsWith("/claim"));
        Assert.Equal(device, identity.DeviceId); Assert.Equal(key, identity.PublicKey);
    }
    [Theory]
    [InlineData(9074, null)]
    [InlineData(1001, 401)]
    public async Task TraeClaimPreservesOnlySafeBusinessDiagnostics(int code, int? statusCode)
    {
        var calls = 0;
        using var client = new TraeCreditClient(new Handler((_, _) =>
        {
            calls++; return Task.FromResult(Reply("{\"code\":" + code + ",\"message\":\"fictional-secret-message\"}"));
        }));
        client.SetSession(TraeSession());
        var error = await Assert.ThrowsAsync<CreditException>(() => client.ClaimAsync(new("fictional-user", "示例", null, CreditProviders.Day(Now), CreditRewardState.Available, [], Now), default));
        Assert.Equal(statusCode, error.StatusCode); Assert.Equal(code.ToString(), error.BusinessCode);
        Assert.DoesNotContain("fictional-secret-message", error.Message); Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("https://www.codebuddy.cn.evil.test/path")]
    [InlineData("http://www.codebuddy.cn/path")]
    [InlineData("https://www.codebuddy.cn:444/path")]
    [InlineData("https://user@www.codebuddy.cn/path")]
    [InlineData("https://www.doubao.com/path")]
    public async Task CredentialsNeverLeaveProviderOrigin(string uri)
    {
        var calls = 0;
        using var http = new CreditHttp(CreditProvider.WorkBuddy, new Handler((_, _) => { calls++; return Task.FromResult(Reply("{}")); }));
        await Assert.ThrowsAsync<CreditException>(() => http.SendAsync(HttpMethod.Get, new(uri), null, new Dictionary<string, string> { ["Authorization"] = "fictional" }, default));
        Assert.Equal(0, calls);
    }
    [Fact]
    public async Task RedirectIsNotAcceptedAsLoginSuccess()
    {
        var calls = 0;
        using var http = new CreditHttp(CreditProvider.Trae, new Handler((_, _) => { calls++; var r = Reply("{}", HttpStatusCode.Found); r.Headers.Location = new("https://evil.test"); return Task.FromResult(r); }));
        Assert.Equal(302, (await Assert.ThrowsAsync<CreditException>(() => http.SendAsync(HttpMethod.Get, CreditOrigins.Origin(CreditProvider.Trae), null, null, default))).StatusCode);
        Assert.Equal(1, calls);
    }
    [Fact]
    public async Task TraeErrorsKeepOnlyNumericCodesAndNeverEchoRemoteMessages()
    {
        using var http = new CreditHttp(CreditProvider.Trae, new Handler((_, _) => Task.FromResult(Reply(
            """{"message":"fictional-access","ResponseMetadata":{"Error":{"Code":"10101","StandardCode":"040004","Message":"fictional-refresh","Data":{"token":"fictional-secret"}}}}""", HttpStatusCode.BadRequest))));
        var error = await Assert.ThrowsAsync<CreditException>(() => http.SendAsync(HttpMethod.Post, new("https://api.trae.cn/trae/api/v3/oauth/ExchangeToken"), new { }, null, default));
        Assert.Equal(400, error.StatusCode); Assert.Contains("10101", error.Message); Assert.Contains("040004", error.Message);
        Assert.Equal("10101", error.BusinessCode);
        Assert.DoesNotContain("fictional", error.Message);
    }
    [Theory]
    [InlineData("fictional-secret")]
    [InlineData("10101\\nfictional-secret")]
    [InlineData("1234567890123")]
    public async Task UnsafeErrorCodesRemainHidden(string code)
    {
        var body = "{\"code\":\"" + code + "\",\"message\":\"fictional-secret\"}";
        using var http = new CreditHttp(CreditProvider.Trae, new Handler((_, _) => Task.FromResult(Reply(body, HttpStatusCode.BadRequest))));
        var error = await Assert.ThrowsAsync<CreditException>(() => http.SendAsync(HttpMethod.Post, CreditOrigins.Origin(CreditProvider.Trae), new { }, null, default));
        Assert.DoesNotContain("fictional", error.Message); Assert.DoesNotContain("1234567890123", error.Message);
    }
    [Fact]
    public async Task ErrorBodyWithoutContentLengthStopsAtItsLimit()
    {
        var stream = new ErrorStream(Encoding.UTF8.GetBytes("{\"message\":\"" + new string('x', 32768) + "\"}"));
        using var http = new CreditHttp(CreditProvider.Trae, new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StreamContent(stream) })));
        var error = await Assert.ThrowsAsync<CreditException>(() => http.SendAsync(HttpMethod.Get, CreditOrigins.Origin(CreditProvider.Trae), null, null, default));
        Assert.Equal(400, error.StatusCode); Assert.InRange(stream.BytesRead, 1, 16385);
    }
    private sealed class ErrorStream(byte[] bytes) : MemoryStream(bytes)
    {
        public int BytesRead;
        public override bool CanSeek => false;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        { var count = await base.ReadAsync(buffer, ct); BytesRead += count; return count; }
    }
    [Fact]
    public async Task RateLimitBlocksFollowingRequests()
    {
        var calls = 0;
        using var http = new CreditHttp(CreditProvider.Doubao, new Handler((_, _) => { calls++; var r = Reply("{}", HttpStatusCode.TooManyRequests); r.Headers.RetryAfter = new(TimeSpan.FromMinutes(1)); return Task.FromResult(r); }));
        for (var i = 0; i < 2; i++) Assert.Equal(429, (await Assert.ThrowsAsync<CreditException>(() => http.SendAsync(HttpMethod.Post, CreditOrigins.Origin(CreditProvider.Doubao), new { }, null, default))).StatusCode);
        Assert.Equal(1, calls);
    }
    [Fact]
    public async Task ResponseLimitAndCancellationAreEnforced()
    {
        using var large = new CreditHttp(CreditProvider.Doubao, new Handler((_, _) => Task.FromResult(Reply(new string('x', 524289)))));
        await Assert.ThrowsAsync<CreditException>(() => large.SendAsync(HttpMethod.Get, CreditOrigins.Origin(CreditProvider.Doubao), null, null, default));
        using var canceled = new CreditHttp(CreditProvider.Doubao, new Handler(async (_, ct) => { await Task.Delay(Timeout.InfiniteTimeSpan, ct); return Reply("{}"); }));
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled.SendAsync(HttpMethod.Get, CreditOrigins.Origin(CreditProvider.Doubao), null, null, cancel.Token));
    }
    [Fact]
    public async Task DeadlineCoversResponseBody()
    {
        using var http = new CreditHttp(CreditProvider.Doubao, new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new SlowStream()) })), TimeSpan.FromMilliseconds(50));
        Assert.Equal(408, (await Assert.ThrowsAsync<CreditException>(() => http.SendAsync(HttpMethod.Get, CreditOrigins.Origin(CreditProvider.Doubao), null, null, default))).StatusCode);
    }
    private sealed class SlowStream : MemoryStream
    { public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default) { await Task.Delay(Timeout.InfiniteTimeSpan, ct); return 0; } }
    [Fact]
    public void TraeDistinguishesUnknownZeroAndIneligiblePacks()
    {
        var data = Json("""{"user_entitlement_pack_list":[          {"group_type":0,"entitlement_base_info":{"available_endpoint":0,"currency":1,"quota":{"credits_limit":100}},"usage":{"credits_amount":100}},          {"group_type":1,"entitlement_base_info":{"available_endpoint":0,"quota":{"credits_limit":50}},"usage":"invalid"},          {"is_hide":true,"entitlement_base_info":{"available_endpoint":0,"quota":{"credits_limit":300}}},          {"expire_time":1000,"entitlement_base_info":{"available_endpoint":0,"quota":{"credits_limit":300}}},          {"entitlement_base_info":{"available_endpoint":1,"quota":{"credits_limit":300}}}] }""");
        var packs = TraeCreditClient.ParseBuckets(data, Now);
        Assert.Equal(2, packs.Count); Assert.Equal(0, packs[0].Remaining); Assert.Null(packs[1].Remaining);
        Assert.Null(new CreditSnapshot("u", "n", null, new(2026, 11, 16), CreditRewardState.Unknown, packs, Now).Remaining);
    }
    [Fact]
    public void TraeDoesNotCountIdenticalExplicitPackIdsTwice()
    {
        var pack = """{"id":"pack-a","entitlement_base_info":{"available_endpoint":0,"quota":{"credits_limit":100}}}""";
        Assert.Single(TraeCreditClient.ParseBuckets(Json("{\"user_entitlement_pack_list\":[" + pack + "," + pack + "]}"), Now));
    }
    [Fact]
    public void WorkBuddyPreciseFieldsAndBeijingDatesRemainAccurate()
    {
        var data = Json("""{"Accounts":[          {"AccountId":"one","CycleCapacityRemainPrecise":"25.75","CycleCapacityRemain":26,"CycleCapacitySizePrecise":"100.5","PackageEndTime":"2026-11-16 08:11:00"},          {"AccountId":"two","CycleTotalCapacity":30,"CycleUsedCapacity":30},          {"AccountId":"three","CapacitySize":50},          {"AccountId":"expired","CycleCapacityRemain":100,"ExpiredTime":"2026-11-16 08:09:00"}]}""");
        var packs = WorkBuddyCreditClient.ParseBuckets(data, Now);
        Assert.Equal(3, packs.Count); Assert.Equal(25.75m, packs[0].Remaining); Assert.Equal(TimeSpan.FromHours(8), packs[0].ExpiresAt!.Value.Offset);
        Assert.Equal(0, packs[1].Remaining); Assert.Null(packs[2].Remaining);
    }
    [Fact]
    public async Task WorkBuddyRejectsTruncatedPagingAndOnlyFallsBackOnRead404()
    {
        var requests = new List<string>();
        using var client = new WorkBuddyCreditClient(new Handler((request, _) =>
        {
            requests.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(Reply(request.RequestUri.AbsolutePath.EndsWith("get-user-resource") ? """{"code":0,"data":{"Accounts":[],"TotalCount":9000}}""" : """{"code":0,"data":{"today_checked_in":false}}"""));
        }));
        client.SetSession(WorkSession());
        await Assert.ThrowsAsync<CreditException>(() => client.FetchAsync(default));
        Assert.DoesNotContain(requests, p => p.Contains("checkin"));
    }
    [Fact]
    public async Task WorkBuddyClaimIsNeverRetriedWithAnotherPath()
    {
        var calls = 0;
        using var client = new WorkBuddyCreditClient(new Handler((_, _) => { calls++; return Task.FromResult(Reply("{}", HttpStatusCode.NotFound)); }));
        client.SetSession(WorkSession());
        await Assert.ThrowsAsync<CreditException>(() => client.ClaimAsync(new("fictional-user", "n", null, new(2026, 11, 16), CreditRewardState.Available, [], Now), default));
        Assert.Equal(1, calls);
    }
    [Fact]
    public void DoubaoDoesNotInferDailyTasksFromDisplayName()
    {
        Assert.Equal(CreditRewardState.Unknown, DoubaoCreditClient.ParseReward(Json("""{"tasks":[{"name":"每日签到","task_status":2,"task_id":"t"}]}""")));
        var tasks = Json("""{"tasks":[{"campaign_code":"daily","task_status":2,"task_id":"t","daily_checkin":{"checked_in_today":false}}]}""");
        Assert.Equal(CreditRewardState.NotCheckedIn, DoubaoCreditClient.ParseReward(tasks));
        var multiple = Json("""{"tasks":[{"campaign_code":"one","task_status":2,"task_id":"t1","daily_checkin":{"checked_in_today":false}},{"campaign_code":"two","task_status":2,"task_id":"t2","daily_checkin":{"checked_in_today":false}}]}""");
        Assert.Equal(CreditRewardState.Unknown, DoubaoCreditClient.ParseReward(multiple));
    }
    [Fact]
    public void DoubaoSelectsUsableEnterpriseWithoutMixingPersonalRewards()
    {
        var overview = Json("""{"member_info":{"hasActiveSubscription":true,"hasEnterpriseSubscription":true},"window_limit_section":{"usage_exhausted":true,"window_limit_groups":[{"window_limits":[{"window_type":1,"total_amount":100,"used_amount":100}]}]},"enterprise_window_limit_section":{"window_limit_groups":[{"window_limits":[{"window_type":1,"total_amount":900,"used_amount":100}]}]},"incentive_quota_section":{"window_limit_groups":[{"window_limits":[{"window_type":3,"total_amount":100,"used_amount":20}]}]}}""");
        var bucket = Assert.Single(DoubaoCreditClient.ParseBuckets(overview)); Assert.Equal(800, bucket.Remaining); Assert.True(bucket.IsWindow);
        Assert.Null(new CreditSnapshot("u", "n", null, new(2026, 11, 16), CreditRewardState.Unknown, [bucket], Now).Remaining);
    }
    [Fact]
    public void DoubaoParsesQuotaSummaryAndNewDailySigninShape()
    {
        var summary = Json("""{"data":{"quota":{"windows":[{"kind":"5h","total_quota":"1000","used_quota":"125","reset_at":1793179688385},{"kind":"7d","remaining":"8000","total_quota":"10000"}],"bonus":{"kind":"bonus","remaining":"240","total":"300"}}}}""");
        var buckets = DoubaoCreditClient.ParseBuckets(summary);
        Assert.Equal(3, buckets.Count); Assert.Equal(875, buckets[0].Remaining); Assert.Equal(8000, buckets[1].Remaining); Assert.Equal(240, buckets[2].Remaining);
        var detail = Json("""{"data":{"tasks":[{"campaign_code":"daily-signin","task_status":2,"task_id":"","reward_mode":2,"scene":"daily_signin","daily_signin":{"checked_in_today":false}}]}}""");
        Assert.Equal(CreditRewardState.NotCheckedIn, DoubaoCreditClient.ParseReward(detail));
    }
    [Fact]
    public async Task TraePkceCallbackRequiresOneCodeAndRecognizesStructuredCode()
    {
        using var identity = System.Security.Cryptography.ECDsa.Create();
        var calls = new List<string>();
        using var auth = new CreditAuthentication(CreditProvider.Trae, new Handler((r, _) =>
        {
            calls.Add(r.RequestUri!.AbsolutePath);
            var body = r.RequestUri.AbsolutePath.EndsWith("GetLoginGuidance") ? """{"Result":{"LoginHost":"https://www.trae.cn"}}"""
                : r.RequestUri.AbsolutePath.EndsWith("ExchangeToken") ? """{"Result":{"Token":"fictional-access","RefreshToken":"fictional-refresh"}}"""
                : """{"Result":{"UserID":"fictional-user","ScreenName":"虚构用户"}}""";
            return Task.FromResult(Reply(body));
        }));
        var uri = await auth.BeginAsync(CreditIdentity.Create(), default); Assert.Contains("code_challenge_method=S256", uri.Query);
        await Assert.ThrowsAsync<CreditException>(() => auth.CompleteTraeAsync(new(auth.Callback!.AbsoluteUri + "?code=a&code=a"), default)); Assert.Single(calls);
        var session = await auth.CompleteTraeAsync(new(auth.Callback!.AbsoluteUri + "?authCodeInfo=" + Uri.EscapeDataString("""{"AuthCode":"fictional-code"}""")), default);
        Assert.Equal("fictional-user", session.AccountId); Assert.Equal(3, calls.Count); Assert.Contains("/cloudide/api/v3/trae/GetLoginGuidance", calls); Assert.DoesNotContain("fictional-access", session.ToString());
    }
    [Fact]
    public async Task TraeCallbackAcceptsDirectUserJwtWithoutExchangingAnAuthCode()
    {
        using var auth = new CreditAuthentication(CreditProvider.Trae, new Handler(async (r, _) =>
        {
            if (r.RequestUri!.AbsolutePath.EndsWith("GetLoginGuidance")) return Reply("{\"Result\":{\"LoginHost\":\"https://www.trae.cn\"}}");
            Assert.Equal("/cloudide/api/v3/trae/GetUserInfo", r.RequestUri.AbsolutePath);
            Assert.Equal("direct-access", Assert.Single(r.Headers.GetValues("x-cloudide-token")));
            Assert.Null(r.Headers.Authorization);
            using var body = JsonDocument.Parse(await r.Content!.ReadAsStringAsync());
            Assert.Equal("IDE", body.RootElement.GetProperty("ReqSource").GetString());
            Assert.True(body.RootElement.GetProperty("GetUIDFusionInfo").GetBoolean());
            return Reply("{\"Result\":{\"UserID\":\"direct-user\",\"ScreenName\":\"直连用户\"}}");
        }));
        await auth.BeginAsync(CreditIdentity.Create(), default);
        var jwt = Uri.EscapeDataString("{\"Token\":\"direct-access\",\"RefreshToken\":\"direct-refresh\"}");
        var session = await auth.CompleteTraeAsync(new(auth.Callback!.AbsoluteUri + "?userJwt=" + jwt), default);
        Assert.Equal("direct-user", session.AccountId); Assert.Equal("direct-refresh", session.RefreshToken);
    }
    [Fact]
    public async Task TraeAuthorizationUsesGuidanceTraceAndCurrentExchangeDeviceShape()
    {
        string? guidanceBody = null; string? exchangeBody = null; string? userInfoBody = null; string? userInfoToken = null; Uri? exchangeUri = null;
        using var auth = new CreditAuthentication(CreditProvider.Trae, new Handler(async (r, _) =>
        {
            if (r.RequestUri!.AbsolutePath.EndsWith("GetLoginGuidance"))
            {
                guidanceBody = await r.Content!.ReadAsStringAsync();
                return Reply("{\"Result\":{\"LoginHost\":\"https://www.trae.cn\"}}");
            }
            if (r.RequestUri.AbsolutePath.EndsWith("ExchangeToken"))
            {
                exchangeUri = r.RequestUri; exchangeBody = await r.Content!.ReadAsStringAsync();
                return Reply("{\"Result\":{\"Token\":\"fictional-access\",\"RefreshToken\":\"fictional-refresh\"}}");
            }
            Assert.Equal("/cloudide/api/v3/trae/GetUserInfo", r.RequestUri.AbsolutePath);
            userInfoToken = Assert.Single(r.Headers.GetValues("x-cloudide-token"));
            Assert.Null(r.Headers.Authorization);
            userInfoBody = await r.Content!.ReadAsStringAsync();
            return Reply("{\"Result\":{\"UserID\":\"fictional-user\",\"ScreenName\":\"虚构用户\"}}");
        }));
        var identity = CreditIdentity.Create();
        var previousPublicKey = identity.PublicKey;
        var login = await auth.BeginAsync(identity, default);
        using (var guidance = JsonDocument.Parse(guidanceBody!))
        {
            Assert.Equal(guidance.RootElement.GetProperty("loginTraceID").GetString(), guidance.RootElement.GetProperty("login_trace_id").GetString());
            Assert.Contains("login_trace_id=" + Uri.EscapeDataString(guidance.RootElement.GetProperty("loginTraceID").GetString()!), login.Query);
        }
        await auth.CompleteTraeAsync(new(auth.Callback!.AbsoluteUri + "?auth_code=fictional-code"), default);
        Assert.Equal("api.trae.cn", exchangeUri!.Host);
        Assert.Equal("fictional-access", userInfoToken);
        using (var userInfo = JsonDocument.Parse(userInfoBody!))
        {
            Assert.Equal("IDE", userInfo.RootElement.GetProperty("ReqSource").GetString());
            Assert.Equal(identity.AppVersion, userInfo.RootElement.GetProperty("IDEVersion").GetString());
            Assert.True(userInfo.RootElement.GetProperty("GetUIDFusionInfo").GetBoolean());
        }
        using var exchange = JsonDocument.Parse(exchangeBody!);
        Assert.Equal(identity.ClientId, exchange.RootElement.GetProperty("ClientID").GetString());
        Assert.Equal("fictional-code", exchange.RootElement.GetProperty("AuthCode").GetString());
        Assert.Equal(identity.AppVersion, exchange.RootElement.GetProperty("IDEVersion").GetString());
        Assert.False(exchange.RootElement.TryGetProperty("clientID", out _));
        var verifier = exchange.RootElement.GetProperty("CodeVerifier").GetString()!;
        var challenge = Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(Encoding.ASCII.GetBytes(verifier))).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.Contains("code_challenge=" + Uri.EscapeDataString(challenge), login.Query);
        var device = exchange.RootElement.GetProperty("DeviceInfo");
        Assert.Equal(identity.DeviceId, device.GetProperty("DeviceID").GetString());
        Assert.Equal(identity.MachineId, device.GetProperty("MachineID").GetString());
        var currentDevice = TraeDeviceInfo.Current();
        Assert.Equal(currentDevice.Manufacturer, device.GetProperty("DeviceBrand").GetString());
        Assert.Equal(currentDevice.Model, device.GetProperty("DeviceModel").GetString());
        Assert.Equal(identity.AppVersion, device.GetProperty("ClientVersion").GetString());
        Assert.Equal(identity.PublicKey, device.GetProperty("DevicePublicKey").GetString());
        Assert.NotEqual(previousPublicKey, identity.PublicKey);
    }
    [Fact]
    public async Task TraeRefreshPreservesExactJsonNamesAndTheSavedIdentity()
    {
        var identity = CreditIdentity.Create(); var key = identity.PublicKey;
        var device = identity.DeviceId; var machine = identity.MachineId; var refreshCalls = 0;
        using var client = new TraeCreditClient(new Handler(async (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("ExchangeToken"))
            {
                refreshCalls++;
                Assert.Equal("api.trae.com.cn", request.RequestUri.Host);
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
                Assert.Equal(identity.ClientId, body.RootElement.GetProperty("ClientID").GetString());
                Assert.Equal("-", body.RootElement.GetProperty("ClientSecret").GetString());
                Assert.Equal("fictional-refresh", body.RootElement.GetProperty("RefreshToken").GetString());
                Assert.Equal(device, body.RootElement.GetProperty("DeviceInfo").GetProperty("DeviceID").GetString());
                Assert.False(string.IsNullOrEmpty(body.RootElement.GetProperty("DeviceProof").GetProperty("Signature").GetString()));
                return Reply("""{"Result":{"Token":"fictional-new","RefreshToken":"fictional-renewed","TokenExpireAt":4102444800}}""");
            }
            Assert.Equal("api.trae.cn", request.RequestUri.Host);
            return Reply(request.RequestUri.AbsolutePath.EndsWith("status")
                ? """{"code":0,"data":{"checked_in":true}}"""
                : """{"code":0,"data":{"user_entitlement_pack_list":[]}}""");
        }));
        client.SetSession(new() { Provider = CreditProvider.Trae, AccountId = "fictional-user", AccessToken = "fictional-old", RefreshToken = "fictional-refresh", ExpiresAt = DateTimeOffset.UnixEpoch, Identity = identity });
        await client.FetchAsync(default);
        Assert.Equal(1, refreshCalls); Assert.Equal("fictional-new", client.Session!.AccessToken);
        Assert.Equal(key, identity.PublicKey); Assert.Equal(device, identity.DeviceId); Assert.Equal(machine, identity.MachineId);
    }
    [Fact]
    public async Task DoubaoNeverPostsACheckInEvenWithAnOldClaimTarget()
    {
        using var client = new DoubaoCreditClient(new Handler((_, _) => throw new InvalidOperationException("Unexpected network request.")));
        client.SetSession(DoubaoSession());
        await Assert.ThrowsAsync<CreditException>(() => client.ClaimAsync(
            new("fictional-user", "示例", null, CreditProviders.Day(Now), CreditRewardState.Available, [], Now, new("fictional-group", "fictional-item")), default));
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DoubaoUsesTheDesktopV3CampaignStatusContract(bool checkedIn)
    {
        var sawStatus = false;
        using var client = new DoubaoCreditClient(new Handler(async (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/biz/get_campaign/v3/status/")
            {
                sawStatus = true;
                Assert.Contains("aid=497858", request.RequestUri.Query);
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
                Assert.Equal(582478, body.RootElement.GetProperty("app_id").GetInt32());
                Assert.Equal(34202, body.RootElement.GetProperty("pc_version_num").GetInt32());
                return Reply("{\"code\":0,\"data\":{\"hit_v3\":true}}");
            }
            if (path == "/alice/commerce/sale/subscription/overview/")
                return Reply("{\"code\":0,\"data\":{\"incentive_quota_section\":{\"window_limit_groups\":[{\"window_limits\":[{\"window_type\":3,\"total_amount\":100,\"used_amount\":20}]}]}}}");
            Assert.DoesNotContain("/landing/", path);
            Assert.NotEqual("/alice/user/launch", path);
            if (path == "/alice/ug/campaign/v3/detail/")
                return Reply("{\"code\":0,\"data\":{\"campaign_code\":\"pc_incentive_task_mvp_v3\",\"tasks\":[{\"campaign_code\":\"daily_signin\",\"task_status\":2,\"daily_checkin\":{\"checked_in_today\":" + (checkedIn ? "true" : "false") + "}}]}}");
            return Reply("{\"code\":0,\"data\":{}}");
        }));
        client.SetSession(DoubaoSession());
        var snapshot = await client.FetchAsync(default);
        Assert.True(sawStatus);
        Assert.Equal(checkedIn ? CreditRewardState.Claimed : CreditRewardState.NotCheckedIn, snapshot.Reward);
        Assert.Null(snapshot.Target);
    }
    [Fact]
    public async Task TraeAuthorizationUsesThePublicPagesAcceptedLoopbackShape()
    {
        static HttpMessageHandler Guidance() => new Handler((r, _) => Task.FromResult(Reply(r.RequestUri!.AbsolutePath.EndsWith("GetLoginGuidance") ? "{\"Result\":{\"LoginHost\":\"https://www.trae.cn\"}}" : "{}")));
        using var first = new CreditAuthentication(CreditProvider.Trae, Guidance());
        using var second = new CreditAuthentication(CreditProvider.Trae, Guidance());
        var url = await first.BeginAsync(CreditIdentity.Create(), default);
        await second.BeginAsync(CreditIdentity.Create(), default);
        var callback = first.Callback!;
        Assert.Matches(@"^http://127\.0\.0\.1:\d+/authorize$", callback.AbsoluteUri);
        Assert.Contains("auth_callback_url=" + Uri.EscapeDataString(callback.AbsoluteUri), url.Query);
        Assert.True(first.IsCallback(new(callback.AbsoluteUri + "?code=fictional")));
        Assert.False(first.IsCallback(second.Callback!));
        Assert.False(first.IsCallback(new(callback.AbsoluteUri + "/extra?code=fictional")));
        Assert.Contains("code_challenge_method=S256", url.Query);
    }
    [Fact]
    public void TraeIdentityUsesTheCurrentPublicClientVersionWithoutChangingDeviceFields()
    {
        var identity = CreditIdentity.Create();
        Assert.Equal("3.4.20", CreditIdentity.CurrentTraeAppVersion); Assert.Equal(CreditIdentity.CurrentTraeAppVersion, identity.AppVersion);
        var device = identity.DeviceId; var machine = identity.MachineId; var publicKey = identity.PublicKey;
        identity.Validate();
        Assert.Equal(device, identity.DeviceId); Assert.Equal(machine, identity.MachineId); Assert.Equal(publicKey, identity.PublicKey);
    }
    [Fact]
    public void TraeApiHeadersUseCloudIdeJwtAndCurrentDeviceFields()
    {
        var identity = CreditIdentity.Create();
        var headers = TraeCreditClient.TraeHeaders("fictional-access", identity);
        var currentDevice = TraeDeviceInfo.Current();
        Assert.Equal("Cloud-IDE-JWT fictional-access", headers["Authorization"]);
        Assert.Equal(currentDevice.Model, headers["x-device-brand"]); Assert.Equal(currentDevice.OsName, headers["x-device-type"]);
        Assert.Equal(currentDevice.OsVersion, headers["x-os-version"]);
        Assert.Equal(identity.AppVersion, headers["x-app-version"]); Assert.DoesNotContain("x-cloudide-token", headers.Keys, StringComparer.OrdinalIgnoreCase);
    }
    [Fact]
    public void TraeInstalledStorageUsesOnlyTheDeviceIdKey()
    {
        var json = "{\"iCubeAuthInfo://icube-dc:9876543210123456\":\"fictional-value\",\"iCubeAuthInfo://icube.cloudide\":\"fictional-other-value\"}";
        Assert.Equal("9876543210123456", TraeDeviceIdentity.ExtractDeviceId(json));
        Assert.Null(TraeDeviceIdentity.ExtractDeviceId("{\"iCubeAuthInfo://icube-dc:0000\":\"fictional-value\"}"));
    }
    [Theory]
    [InlineData("ok")]
    [InlineData("")]
    public async Task DoubaoAliceUsesBusinessCodeAndAllows200OnlyForCampaigns(string message)
    {
        using var client = new DoubaoCreditClient(new Handler((r, _) => Task.FromResult(Reply(r.RequestUri!.AbsolutePath switch
        {
            "/alice/commerce/sale/subscription/overview/" => """{"code":0,"message":"MESSAGE","data":{"incentive_quota_section":{"window_limit_groups":[{"window_limits":[{"window_type":3,"total_amount":100,"used_amount":20}]}]}}}""".Replace("MESSAGE", message),
            "/alice/user/launch" => """{"code":0,"data":{"ug_campaign_info":{"campaign_group_code":"fictional-group"}}}""",
            _ => """{"code":200,"message":"ok","data":{"tasks":[{"campaign_code":"fictional-daily","task_status":2,"task_id":"fictional-task","daily_checkin":{"checked_in_today":false}}]}}"""
        }))));
        client.SetSession(DoubaoSession());
        var snapshot = await client.FetchAsync(default);
        Assert.Equal(80, Assert.Single(snapshot.Buckets).Remaining);
        Assert.Equal(CreditRewardState.NotCheckedIn, snapshot.Reward);
        Assert.Null(snapshot.Target);
    }
    [Fact]
    public void DoubaoParsesThousandsSeparatedAndCamelCaseQuotaFields()
    {
        var data = Json("""{"data":{"quota":{"windowType":"5h","totalAmount":"2,100","usedAmount":"500","resetAt":1793179688385},"bonus":{"kind":"reward","remainingQuota":"1,600","totalQuota":"2,000"}}}""");
        var buckets = DoubaoCreditClient.ParseBuckets(data);
        Assert.Equal(2, buckets.Count); Assert.Equal(1600, buckets[0].Remaining); Assert.Equal(1600, buckets[1].Remaining);
    }

    [Theory]
    [InlineData("{\"code\":200,\"data\":{}}")]
    [InlineData("{\"code\":500,\"message\":\"sensitive-response\",\"data\":{}}")]
    [InlineData("{\"data\":{}}")]
    [InlineData("{\"code\":\"unknown\",\"data\":{}}")]
    public async Task DoubaoRejectsUnconfirmedOverviewAndReportsOnlyTheFixedStep(string body)
    {
        using var client = new DoubaoCreditClient(new Handler((_, _) => Task.FromResult(Reply(body))));
        client.SetSession(DoubaoSession());
        var error = await Assert.ThrowsAsync<CreditException>(() => client.FetchAsync(default));
        Assert.Contains("额度总览", error.Message);
        Assert.DoesNotContain("sensitive-response", error.Message);
    }
    [Theory]
    [InlineData(401)]
    [InlineData(429)]
    public async Task DoubaoKeepsHttpStatusAndBackoffInStepErrors(int status)
    {
        using var client = new DoubaoCreditClient(new Handler((_, _) => Task.FromResult(Reply("{}", (HttpStatusCode)status))));
        client.SetSession(DoubaoSession());
        var error = await Assert.ThrowsAsync<CreditException>(() => client.FetchAsync(default));
        Assert.Equal(status, error.StatusCode);
        Assert.Contains("额度总览", error.Message);
        if (status == 429) Assert.NotNull(error.RetryAfter);
    }
    [Theory]
    [InlineData("error")]
    [InlineData("")]
    [InlineData(null)]
    public async Task DoubaoPassportStillRequiresItsOwnSuccessMarker(string? message)
    {
        var response = message is null ? """{"data":{"user_id_str":"fictional-user"}}""" : """{"message":"MESSAGE","data":{"user_id_str":"fictional-user"}}""".Replace("MESSAGE", message);
        using var auth = new CreditAuthentication(CreditProvider.Doubao, new Handler((_, _) => Task.FromResult(Reply(response))));
        await auth.BeginAsync(null, default);
        var error = await Assert.ThrowsAsync<CreditException>(() => auth.CompleteDoubaoAsync("sessionid=fictional", "", "", default));
        Assert.Equal(401, error.StatusCode);
    }
    private static CreditSession DoubaoSession() => new() { Provider = CreditProvider.Doubao, AccountId = "fictional-user", Name = "虚构用户", Cookie = "sessionid=fictional" };
    [Fact]
    public void CreditFramesKeepStableOrderedRotationAndRemoveDisabledProviders()
    {
        CreditProvider[] providers = [CreditProvider.MiniMax, CreditProvider.Doubao, CreditProvider.Trae, CreditProvider.WorkBuddy];
        var frame = new TaskbarFrame(7);
        foreach (var expected in Enum.GetValues<CreditProvider>())
        { frame = TaskbarRotation.Next(frame, [7], providers); Assert.Equal(expected, frame.Credit); }
        Assert.Equal(7, TaskbarRotation.Next(frame, [7], providers).AccountId);
        Assert.Equal(frame, TaskbarRotation.Reconcile(frame, [7], providers));
        Assert.Equal(7, TaskbarRotation.Reconcile(frame, [7], [CreditProvider.Trae]).AccountId);
    }
}
