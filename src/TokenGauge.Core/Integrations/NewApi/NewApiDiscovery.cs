using System.Net;
using System.Text.Json;

namespace TokenGauge.Core;

/// <summary>
/// 在发送任何账号密码或令牌前，规范化站点地址并通过只读公开接口 /api/status 校验目标确实为 New-API 实例。
/// </summary>
public static class NewApiDiscovery
{
    public const int MaxProbeBytes = 256 * 1024;

    private static readonly string[] SignatureFields =
    [
        "system_name",
        "version",
        "start_time",
        "quota_per_unit",
        "server_address",
        "display_in_currency",
        "quota_display_type",
        "turnstile_check",
        "password_login_enabled",
        "register_enabled",
        "email_verification",
        "checkin_enabled",
        "github_oauth",
        "linuxdo_oauth",
        "passkey_login"
    ];

    public static bool TryNormalizeOrigin(string? rawInput, out Uri? origin, out string error)
    {
        if (Sub2Discovery.TryNormalizeOrigin(rawInput, out origin, out error))
            return true;

        error = error.Replace("sub2api", "New-API", StringComparison.OrdinalIgnoreCase)
                     .Replace("sub2.example.com", "api.example.com", StringComparison.OrdinalIgnoreCase);
        return false;
    }

    public static bool IsSameOrigin(Uri expectedOrigin, Uri? candidate) =>
        Sub2Discovery.IsSameOrigin(expectedOrigin, candidate);

    public static async Task<NewApiPublicSiteInfo> ProbeAsync(Uri origin, HttpClient? http = null, CancellationToken ct = default)
    {
        if (!TryNormalizeOrigin(origin.ToString(), out var normalized, out var error) || normalized is null)
            throw new ApiException(error);

        var ownsClient = http is null;
        var client = http ?? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = TimeSpan.FromSeconds(12)
        };
        if (ownsClient) client.DefaultRequestHeaders.UserAgent.ParseAdd("TokenGauge/1.0");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromSeconds(12));
        var probeToken = deadline.Token;
        try
        {
            var statusUri = new Uri(normalized, "api/status");
            using var response = await client.GetAsync(statusUri, HttpCompletionOption.ResponseHeadersRead, probeToken);
            if ((int)response.StatusCode is >= 300 and < 400)
                throw new ApiException("站点发生跳转，请直接输入最终访问地址（不跟随跨源重定向）。", (int)response.StatusCode);
            if (response.StatusCode != HttpStatusCode.OK)
                throw new ApiException($"无法读取站点公开状态，请确认网址正确且为 New-API 服务。（HTTP {(int)response.StatusCode}）", (int)response.StatusCode);
            var mediaType = response.Content.Headers.ContentType?.MediaType ?? "";
            if (!mediaType.Contains("json", StringComparison.OrdinalIgnoreCase))
                throw new ApiException("该站点未返回 JSON 数据，不是有效的 New-API 接口地址。");

            var body = await Sub2Discovery.ReadBoundedTextAsync(response, MaxProbeBytes, probeToken);
            try
            {
                using var doc = JsonDocument.Parse(body);
                var data = ParseAndValidatePublicStatus(doc.RootElement);
                return BuildPublicSiteInfo(normalized, data);
            }
            catch (JsonException)
            {
                throw new ApiException("该站点未返回有效的 New-API 状态数据，已停止登录。");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (ApiException) { throw; }
        catch (TaskCanceledException) { throw new ApiException("连接站点超时，请检查网址与网络状态。"); }
        catch (HttpRequestException) { throw new ApiException("无法连接到该站点，请检查域名、端口与 HTTPS 证书。"); }
        finally
        {
            if (ownsClient) client.Dispose();
        }
    }

    internal static JsonElement ParseAndValidatePublicStatus(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new ApiException("该站点不是标准 New-API 服务。");
        if (root.Field("success").ValueKind != JsonValueKind.True)
            throw new ApiException("该站点返回了异常状态，未能识别为 New-API 服务。");
        var data = root.Field("data");
        if (data.ValueKind != JsonValueKind.Object)
            throw new ApiException("该站点缺少 New-API 状态配置结构，已停止登录。");

        var matched = 0;
        foreach (var field in SignatureFields)
        {
            if (data.TryGetProperty(field, out _)) matched++;
        }
        var hasIdentityField = (data.TryGetProperty("system_name", out var sn) && sn.ValueKind == JsonValueKind.String)
            || (data.TryGetProperty("version", out var ver) && ver.ValueKind == JsonValueKind.String);
        if (matched < 5 || !hasIdentityField)
            throw new ApiException("未检测到标准 New-API 站点特征（字段不匹配），已阻止继续登录。");
        return data;
    }

    private static NewApiPublicSiteInfo BuildPublicSiteInfo(Uri origin, JsonElement data)
    {
        bool Flag(string name) => data.Field(name).ValueKind == JsonValueKind.True;
        var passwordLoginEnabled = data.Field("password_login_enabled").ValueKind != JsonValueKind.False;
        var hasOAuth = Flag("github_oauth") || Flag("discord_oauth") || Flag("linuxdo_oauth")
            || Flag("wechat_login") || Flag("telegram_oauth") || Flag("oidc_enabled");

        var quotaPerUnit = data.Number("quota_per_unit") is > 0 and var qpu ? qpu : 500_000d;
        var displayInCurrency = data.Field("display_in_currency").ValueKind != JsonValueKind.False;
        var quotaDisplayType = data.Text("quota_display_type");
        if (string.IsNullOrWhiteSpace(quotaDisplayType))
            quotaDisplayType = displayInCurrency ? "USD" : "TOKENS";
        var usdExchangeRate = data.Number("usd_exchange_rate") is > 0 and var fx ? fx : 7.3d;
        var customSymbol = data.Text("custom_currency_symbol");
        var customRate = data.Number("custom_currency_exchange_rate") is > 0 and var cr ? cr : 1.0d;
        var currency = new NewApiCurrencyConfig(quotaPerUnit, displayInCurrency, quotaDisplayType, usdExchangeRate, customSymbol, customRate);

        var serverAddress = SanitizeEndpointUrl(data.Text("server_address"));
        var endpoints = BuildApiEndpoints(origin, serverAddress, data.Field("api_info"));

        return new NewApiPublicSiteInfo(
            origin,
            data.Text("system_name"),
            data.Text("version"),
            data.Int64("start_time") ?? 0,
            currency,
            serverAddress,
            endpoints,
            passwordLoginEnabled,
            Flag("password_login_encryption_enabled"),
            Flag("turnstile_check"),
            Flag("checkin_enabled"),
            Flag("passkey_login"),
            hasOAuth);
    }

    private static List<NewApiApiEndpoint> BuildApiEndpoints(Uri origin, string serverAddress, JsonElement apiInfo)
    {
        var list = new List<NewApiApiEndpoint>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var defaultUrl = string.IsNullOrWhiteSpace(serverAddress) ? origin.ToString().TrimEnd('/') : serverAddress.TrimEnd('/');
        if (seen.Add(defaultUrl))
            list.Add(new NewApiApiEndpoint("默认", defaultUrl, true, "主接口地址"));

        if (apiInfo.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in apiInfo.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var url = SanitizeEndpointUrl(item.Text("url"));
                if (url.Length == 0) continue;
                var normalized = url.TrimEnd('/');
                if (!seen.Add(normalized)) continue;
                var label = item.Text("route").Trim();
                if (label.Length == 0) label = item.Text("name").Trim();
                var desc = item.Text("description").Trim();
                list.Add(new NewApiApiEndpoint(label.Length > 0 ? label : "备用", normalized, false, desc));
            }
        }
        return list;
    }

    internal static string SanitizeEndpointUrl(string? raw)
    {
        var text = (raw ?? "").Trim();
        if (text.Length == 0 || text.Any(char.IsControl) || text.Any(char.IsWhiteSpace)) return "";
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return "";
        if (!uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) &&
            !(uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) && IsLoopbackHost(uri.Host)))
            return "";
        return text;
    }

    private static bool IsLoopbackHost(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || host.Equals("127.0.0.1", StringComparison.Ordinal)
        || host.Equals("::1", StringComparison.Ordinal)
        || host.Equals("[::1]", StringComparison.Ordinal);
}
