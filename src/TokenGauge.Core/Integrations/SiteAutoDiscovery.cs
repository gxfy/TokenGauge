using System.Net;

namespace TokenGauge.Core;

public enum DetectedSiteKind
{
    Sub2Api,
    NewApi
}

public sealed record SiteDetectionResult(
    DetectedSiteKind Kind,
    Sub2PublicSiteInfo? Sub2Site = null,
    NewApiPublicSiteInfo? NewApiSite = null);

/// <summary>
/// 在发送任何凭据前，仅通过公开只读接口并发探测目标站点，自动识别 sub2api 或 New-API 部署。
/// </summary>
public static class SiteAutoDiscovery
{
    public static bool TryNormalizeOrigin(string? rawInput, out Uri? origin, out string error)
    {
        if (Sub2Discovery.TryNormalizeOrigin(rawInput, out origin, out error))
            return true;

        error = error
            .Replace("sub2api 站点网址", "站点网址", StringComparison.OrdinalIgnoreCase)
            .Replace("sub2.example.com", "api.example.com", StringComparison.OrdinalIgnoreCase);
        return false;
    }

    public static async Task<SiteDetectionResult> DetectAsync(Uri origin, HttpClient? http = null, CancellationToken ct = default)
    {
        if (!TryNormalizeOrigin(origin.ToString(), out var normalized, out var error) || normalized is null)
            throw new ApiException(error);

        var ownsClient = http is null;
        var client = http ?? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = TimeSpan.FromSeconds(12)
        };
        if (ownsClient) client.DefaultRequestHeaders.UserAgent.ParseAdd("TokenGauge/1.0");

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            var sub2Task = TryProbeSub2Async(normalized, client, linked.Token);
            var newApiTask = TryProbeNewApiAsync(normalized, client, linked.Token);

            var firstDone = await Task.WhenAny(sub2Task, newApiTask);
            var first = await firstDone;
            if (first.Result is not null)
            {
                linked.Cancel();
                return first.Result;
            }

            var otherTask = ReferenceEquals(firstDone, sub2Task) ? newApiTask : sub2Task;
            var second = await otherTask;
            if (second.Result is not null)
                return second.Result;

            ct.ThrowIfCancellationRequested();
            throw BuildFailureException(first.Error, second.Error);
        }
        finally
        {
            if (ownsClient) client.Dispose();
        }
    }

    private static async Task<(SiteDetectionResult? Result, ApiException? Error)> TryProbeSub2Async(Uri origin, HttpClient client, CancellationToken ct)
    {
        try
        {
            var info = await Sub2Discovery.ProbeAsync(origin, client, ct);
            return (new SiteDetectionResult(DetectedSiteKind.Sub2Api, Sub2Site: info), null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return (null, null);
        }
        catch (ApiException ex)
        {
            return (null, ex);
        }
    }

    private static async Task<(SiteDetectionResult? Result, ApiException? Error)> TryProbeNewApiAsync(Uri origin, HttpClient client, CancellationToken ct)
    {
        try
        {
            var info = await NewApiDiscovery.ProbeAsync(origin, client, ct);
            return (new SiteDetectionResult(DetectedSiteKind.NewApi, NewApiSite: info), null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return (null, null);
        }
        catch (ApiException ex)
        {
            return (null, ex);
        }
    }

    private static ApiException BuildFailureException(ApiException? first, ApiException? second)
    {
        var errors = new[] { first, second }.Where(e => e is not null).Select(e => e!).ToArray();
        if (errors.Length > 0 && errors.All(e => e.StatusCode is >= 300 and < 400))
            return new ApiException("站点发生跳转，请直接输入最终访问地址（不跟随跨源重定向）。", errors[0].StatusCode);

        if (errors.Length > 0 && errors.All(e =>
                e.Message.Contains("无法连接", StringComparison.Ordinal) ||
                e.Message.Contains("超时", StringComparison.Ordinal)))
            return new ApiException("无法连接到该站点，请检查网址、端口、网络与 HTTPS 证书。");

        return new ApiException("未识别为受支持的站点（目前支持 sub2api 与 New-API 部署），已阻止继续登录。");
    }
}
