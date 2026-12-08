using System.Net;
using System.Text;
using System.Text.Json;
using TokenGauge.Core;
using Xunit;

namespace TokenGauge.Tests;

public class QuotaTests
{
    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();
    [Theory]
    [InlineData(0, 100)] [InlineData(4, 96)] [InlineData(100, 0)] [InlineData(45.5, 54.5)]
    public void RemainingIsPercentNotFraction(double used, double remaining) => Assert.Equal(remaining, new QuotaWindow(used, null).RemainingPercent);

    [Theory]
    [InlineData("{}")] [InlineData("{\"five_hour\":null}")] [InlineData("{\"five_hour\":{\"utilization\":-1}}")]
    [InlineData("{\"five_hour\":{\"utilization\":101}}")] [InlineData("{\"five_hour\":{\"utilization\":\"0\"}}")]
    public void MissingAndInvalidWindowsAreUnknown(string payload) => Assert.Null(SiteJson.ParseUsage(Json(payload), DateTimeOffset.UtcNow).FiveHour);

    [Fact]
    public void MalformedEnvelopeIsReportedAsAnApiError() => Assert.Throws<ApiException>(() => SiteJson.Unwrap(Json("{\"code\":\"oops\"}")));

    [Fact]
    public void WindowsAreIndependent()
    {
        var usage = SiteJson.ParseUsage(Json("""{"five_hour":{"utilization":0,"resets_at":"2026-10-28T12:00:00Z"}}"""), DateTimeOffset.UtcNow);
        Assert.Equal(100, usage.FiveHour!.RemainingPercent); Assert.Null(usage.SevenDay); Assert.NotNull(usage.FiveHour.ResetsAt);
    }

    [Theory]
    [InlineData(true, 1, true, true, true)] [InlineData(true, 0, true, true, false)]
    [InlineData(false, 3, true, true, false)] [InlineData(true, null, true, true, false)]
    [InlineData(true, 3, false, true, false)] [InlineData(true, 3, true, false, false)]
    public void OnlySelectedNonzeroKnownFreshCapacityRotates(bool selected, int? current, bool available, bool fresh, bool expected)
    {
        var account = new AccountInfo(1, "虚构", "openai", "oauth", "active", current, 10);
        Assert.Equal(expected, RotationPolicy.IsEligible(selected, account, available, fresh));
    }
    [Fact]
    public void RotationSurvivesRemovalAndWraps()
    {
        Assert.Equal(2L, RotationPolicy.Next([1, 2], 1)); Assert.Equal(1L, RotationPolicy.Next([1, 2], 2));
        Assert.Equal(1L, RotationPolicy.Next([1, 2], 9)); Assert.Null(RotationPolicy.Next([], 1));
    }
    [Fact]
    public void TaskbarRotationWrapsAndReconcilesAccountSelection()
    {
        long[] ids = [1, 2];
        var first = TaskbarRotation.Next(TaskbarFrame.Empty, ids);
        var second = TaskbarRotation.Next(first, ids);
        Assert.Equal(new TaskbarFrame(1), first);
        Assert.Equal(new TaskbarFrame(2), second);
        Assert.Equal(first, TaskbarRotation.Next(second, ids));
        Assert.Equal(second, TaskbarRotation.Reconcile(second, ids));
        Assert.Equal(first, TaskbarRotation.Reconcile(second, [1]));
        Assert.Equal(TaskbarFrame.Empty, TaskbarRotation.Reconcile(second, []));
    }

    [Fact]
    public void CapacityAndPlanMapFromObservedFields()
    {
        var account = SiteJson.ParseAccount(Json("""{"id":1,"name":"开发","current_concurrency":2,"concurrency":10,"credentials":{"plan_type":"business","access_token":"never-copy"},"groups":[{"name":"开发组"}]}"""));
        Assert.Equal(2, account.CurrentConcurrency); Assert.Equal(10, account.Concurrency); Assert.Equal("business", account.Plan);
        Assert.DoesNotContain("never-copy", JsonSerializer.Serialize(account));
    }

    [Fact]
    public async Task PaginatesAndFiltersWithoutLosingZeroCapacity()
    {
        using var handler = new FakeHandler((request, index) => Reply(index == 0 ?
            """{"code":0,"data":{"total":2,"page_size":1,"items":[{"id":1,"name":"A","platform":"openai","type":"oauth","current_concurrency":0,"concurrency":10}]}}""" :
            """{"code":0,"data":{"total":2,"page_size":1,"items":[{"id":2,"name":"B","platform":"openai","type":"oauth","current_concurrency":1,"concurrency":10}]}}"""));
        using var client = Client(handler);
        var list = await client.ListAccountsAsync(); Assert.Equal(2, list.Count); Assert.Equal(0, list[0].CurrentConcurrency); Assert.Equal(2, handler.Calls);
    }
    [Fact]
    public async Task UnauthorizedRefreshesOnceAndRetriesWithNewToken()
    {
        using var handler = new FakeHandler((request, index) => index switch
        {
            0 => new(HttpStatusCode.Unauthorized),
            1 => Reply("""{"code":0,"data":{"access_token":"new","refresh_token":"rotated","expires_in":3600}}"""),
            _ => request.Headers.Authorization?.Parameter == "new" ? Reply("""{"code":0,"data":{"five_hour":{"utilization":4}}}""") : new(HttpStatusCode.Unauthorized)
        });
        using var client = Client(handler); var usage = await client.GetUsageAsync(1);
        Assert.Equal(96, usage.FiveHour!.RemainingPercent); Assert.Equal("rotated", client.Tokens!.RefreshToken); Assert.Equal(3, handler.Calls);
    }
    [Fact]
    public async Task RateLimitPreservesRetryAfterAndDoesNotRefreshSession()
    {
        using var handler = new FakeHandler((_, _) => { var r = new HttpResponseMessage(HttpStatusCode.TooManyRequests); r.Headers.RetryAfter = new(TimeSpan.FromSeconds(42)); return r; });
        using var client = Client(handler); var error = await Assert.ThrowsAsync<ApiException>(() => client.GetUsageAsync(1));
        Assert.Equal(429, error.StatusCode); Assert.Equal(TimeSpan.FromSeconds(42), error.RetryAfter); Assert.Equal(1, handler.Calls);
    }
    [Fact]
    public async Task CancellationDoesNotBecomeAQuotaValue()
    {
        using var handler = new FakeHandler((_, _) => Reply("{}")); using var client = Client(handler);
        using var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.GetUsageAsync(1, cancel.Token));
    }
    private static SiteClient Client(FakeHandler handler)
    {
        var client = new SiteClient(new Uri("https://sub2.example.invalid/"), new HttpClient(handler)); client.SetTokens(new("test", "refresh", DateTimeOffset.UtcNow.AddHours(1))); return client;
    }
    private static HttpResponseMessage Reply(string text) => new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
    private sealed class FakeHandler(Func<HttpRequestMessage, int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        { cancellationToken.ThrowIfCancellationRequested(); return Task.FromResult(respond(request, Calls++)); }
    }
}
