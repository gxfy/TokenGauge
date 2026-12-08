using System.Net;
using System.Text.Json;

namespace TokenGauge.Core;

/// <summary>
/// 在发送任何账号密码或令牌前，规范化站点地址并通过只读公开接口校验目标确实为 sub2api 实例。
/// </summary>
public static class Sub2Discovery
{
    public const int MaxProbeBytes = 256 * 1024;

    private static readonly string[] SignatureFields =
    [
        "site_name",
        "version",
        "api_base_url",
        "registration_enabled",
        "totp_enabled",
        "turnstile_enabled",
        "backend_mode_enabled",
        "subscription_enabled",
        "table_default_page_size",
        "server_timezone"
    ];

    public static bool TryNormalizeOrigin(string? rawInput, out Uri? origin, out string error)
    {
        origin = null;
        error = "";
        var text = (rawInput ?? "").Trim();
        if (string.IsNullOrEmpty(text))
        {
            error = "请输入 sub2api 站点网址。";
            return false;
        }
        if (text.Any(char.IsWhiteSpace) || text.Any(char.IsControl))
        {
            error = "站点网址不能包含空格或控制字符。";
            return false;
        }
        if (!text.Contains("://", StringComparison.Ordinal))
            text = (IsLoopbackInput(text) ? "http://" : "https://") + text;

        if (!Uri.TryCreate(text, UriKind.Absolute, out var parsed) || string.IsNullOrWhiteSpace(parsed.Host))
        {
            error = "站点网址格式无效，例如 https://sub2.example.com。";
            return false;
        }
        if (!string.IsNullOrEmpty(parsed.UserInfo))
        {
            error = "站点网址不能包含用户名或密码。";
            return false;
        }
        var isHttps = parsed.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase);
        var isLoopbackHttp = parsed.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) && IsLoopbackHost(parsed.Host);
        if (!isHttps && !isLoopbackHttp)
        {
            error = "为保护账号安全，远端站点必须使用 HTTPS 协议（仅本机 localhost / 127.0.0.1 允许 HTTP 调试）。";
            return false;
        }

        origin = new Uri(parsed.GetLeftPart(UriPartial.Authority) + "/", UriKind.Absolute);
        return true;
    }

    public static bool IsSameOrigin(Uri expectedOrigin, Uri? candidate)
    {
        if (candidate is null || !candidate.IsAbsoluteUri) return false;
        return string.Equals(expectedOrigin.Scheme, candidate.Scheme, StringComparison.OrdinalIgnoreCase)
            && string.Equals(expectedOrigin.Host, candidate.Host, StringComparison.OrdinalIgnoreCase)
            && expectedOrigin.Port == candidate.Port;
    }

    public static async Task<Sub2PublicSiteInfo> ProbeAsync(Uri origin, HttpClient? http = null, CancellationToken ct = default)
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
            var settingsUri = new Uri(normalized, "api/v1/settings/public");
            var settingsBody = await GetJsonStringAsync(client, settingsUri, "无法读取站点公开配置，请确认网址正确且支持 sub2api。", probeToken);
            Sub2PublicSiteInfo info;
            try
            {
                using var doc = JsonDocument.Parse(settingsBody);
                var data = ParseAndValidatePublicSettings(doc.RootElement);
                info = BuildPublicSiteInfo(normalized, data);
            }
            catch (JsonException)
            {
                throw new ApiException("该站点未返回有效的 sub2api 公开配置，已停止登录。");
            }

            // 辅助交叉校验 /health 或 /setup/status，降低非 sub2api 站点误判概率。
            var confirmed = await ProbeHealthOrSetupAsync(client, normalized, probeToken);
            if (!confirmed)
                throw new ApiException("该站点未通过 sub2api 健康与状态校验，请确认是否为标准 sub2api 部署。");

            return info;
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

    internal static JsonElement ParseAndValidatePublicSettings(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new ApiException("该站点不是标准 sub2api 服务。");
        var code = root.Field("code");
        if (code.ValueKind != JsonValueKind.Number || !code.TryGetInt32(out var codeNum) || codeNum != 0)
            throw new ApiException("该站点返回了异常状态，未能识别为 sub2api 服务。");
        var data = root.Field("data");
        if (data.ValueKind != JsonValueKind.Object)
            throw new ApiException("该站点缺少 sub2api 配置结构，已停止登录。");

        var matched = 0;
        foreach (var field in SignatureFields)
        {
            if (data.TryGetProperty(field, out _)) matched++;
        }
        var hasIdentityField = data.TryGetProperty("site_name", out var sn) && sn.ValueKind == JsonValueKind.String
            || data.TryGetProperty("version", out var ver) && ver.ValueKind == JsonValueKind.String;
        if (matched < 5 || !hasIdentityField)
            throw new ApiException("未检测到标准 sub2api 站点特征（字段不匹配），已阻止继续登录。");
        return data;
    }

    private static Sub2PublicSiteInfo BuildPublicSiteInfo(Uri origin, JsonElement data)
    {
        bool Flag(string name) => data.Field(name) is { ValueKind: JsonValueKind.True };
        var hasOAuth = Flag("linuxdo_oauth_enabled") || Flag("github_oauth_enabled") || Flag("google_oauth_enabled")
            || Flag("wechat_oauth_enabled") || Flag("oidc_oauth_enabled") || Flag("dingtalk_oauth_enabled");
        var apiBaseUrl = SanitizeEndpointUrl(data.Text("api_base_url"));
        var customEndpoints = ParseCustomEndpoints(data.Field("custom_endpoints"));
        return new Sub2PublicSiteInfo(
            origin,
            data.Text("site_name"),
            data.Text("site_subtitle"),
            data.Text("version"),
            data.Text("server_timezone"),
            Flag("backend_mode_enabled"),
            data.Field("subscription_enabled").ValueKind != JsonValueKind.False,
            Flag("payment_balance_disabled"),
            Flag("totp_enabled"),
            Flag("passkey_enabled"),
            Flag("turnstile_enabled"),
            Flag("tencent_captcha_enabled"),
            Flag("aliyun_captcha_enabled"),
            hasOAuth,
            apiBaseUrl,
            customEndpoints);
    }

    private static string SanitizeEndpointUrl(string? raw)
    {
        var text = (raw ?? "").Trim();
        if (text.Length == 0 || text.Any(char.IsControl) || text.Any(char.IsWhiteSpace)) return "";
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return "";
        if (!uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) &&
            !(uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase) && IsLoopbackHost(uri.Host)))
            return "";
        return text;
    }

    private static List<Sub2ApiEndpoint> ParseCustomEndpoints(JsonElement element)
    {
        var list = new List<Sub2ApiEndpoint>();
        if (element.ValueKind != JsonValueKind.Array) return list;
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var url = SanitizeEndpointUrl(item.Text("endpoint"));
            if (url.Length == 0) continue;
            var name = item.Text("name").Trim();
            var desc = item.Text("description").Trim();
            list.Add(new Sub2ApiEndpoint(name.Length > 0 ? name : "备用", url, false, desc));
        }
        return list;
    }

    private static async Task<bool> ProbeHealthOrSetupAsync(HttpClient client, Uri origin, CancellationToken ct)
    {
        try
        {
            using var healthResp = await client.GetAsync(new Uri(origin, "health"), HttpCompletionOption.ResponseHeadersRead, ct);
            if (healthResp.StatusCode == HttpStatusCode.OK)
            {
                var body = await ReadBoundedTextAsync(healthResp, MaxProbeBytes, ct);
                using var doc = JsonDocument.Parse(body);
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    string.Equals(doc.RootElement.Text("status"), "ok", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or ApiException) { }

        try
        {
            using var setupResp = await client.GetAsync(new Uri(origin, "setup/status"), HttpCompletionOption.ResponseHeadersRead, ct);
            if (setupResp.StatusCode == HttpStatusCode.OK)
            {
                var body = await ReadBoundedTextAsync(setupResp, MaxProbeBytes, ct);
                using var doc = JsonDocument.Parse(body);
                var data = doc.RootElement.Field("data");
                if (doc.RootElement.Field("code").ValueKind == JsonValueKind.Number &&
                    doc.RootElement.Field("code").TryGetInt32(out var code) && code == 0 &&
                    data.ValueKind == JsonValueKind.Object &&
                    data.TryGetProperty("needs_setup", out var needsSetup) &&
                    needsSetup.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    return true;
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or ApiException) { }

        return false;
    }

    private static async Task<string> GetJsonStringAsync(HttpClient client, Uri uri, string failureMessage, CancellationToken ct)
    {
        using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
        if ((int)response.StatusCode is >= 300 and < 400)
            throw new ApiException("站点发生跳转，请直接输入最终访问地址（不跟随跨源重定向）。", (int)response.StatusCode);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new ApiException($"{failureMessage}（HTTP {(int)response.StatusCode}）", (int)response.StatusCode);
        var mediaType = response.Content.Headers.ContentType?.MediaType ?? "";
        if (!mediaType.Contains("json", StringComparison.OrdinalIgnoreCase))
            throw new ApiException("该站点未返回 JSON 数据，不是有效的 sub2api 接口地址。");
        return await ReadBoundedTextAsync(response, MaxProbeBytes, ct);
    }

    internal static async Task<string> ReadBoundedTextAsync(HttpResponseMessage response, int maxBytes, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength is > 0 and var declared && declared > maxBytes)
            throw new ApiException("站点响应体积超过安全限制，已停止读取。");
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            if (ms.Length + read > maxBytes)
                throw new ApiException("站点响应体积超过安全限制，已停止读取。");
            ms.Write(buffer, 0, read);
        }
        return System.Text.Encoding.UTF8.GetString(ms.ToArray());
    }

    private static bool IsLoopbackInput(string value)
    {
        var hostPart = value.Split('/', 2)[0];
        if (hostPart.StartsWith("[::1]", StringComparison.OrdinalIgnoreCase)) return true;
        var colon = hostPart.IndexOf(':');
        var host = colon >= 0 ? hostPart[..colon] : hostPart;
        return IsLoopbackHost(host);
    }

    private static bool IsLoopbackHost(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || host.Equals("127.0.0.1", StringComparison.Ordinal)
        || host.Equals("::1", StringComparison.Ordinal)
        || host.Equals("[::1]", StringComparison.Ordinal);
}
