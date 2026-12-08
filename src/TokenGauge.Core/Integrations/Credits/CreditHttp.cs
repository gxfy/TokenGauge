using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace TokenGauge.Core;

public static class CreditOrigins
{
    public static readonly IReadOnlySet<string> TraeHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "api.trae.com.cn", "api.trae.cn" };
    public static readonly IReadOnlySet<string> WorkBuddyHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "www.codebuddy.cn", "codebuddy.cn", "www.workbuddy.cn", "workbuddy.cn" };
    public static readonly IReadOnlySet<string> MiniMaxHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "account.minimax.cn", "agent.minimaxi.com", "agent.minimax.cn", "www.minimaxi.com" };
    public static Uri Origin(CreditProvider provider) => new(provider switch
    {
        CreditProvider.Trae => "https://api.trae.cn",
        CreditProvider.WorkBuddy => "https://www.codebuddy.cn",
        CreditProvider.Doubao => "https://www.doubao.com",
        CreditProvider.MiniMax => "https://agent.minimaxi.com",
        _ => throw new ArgumentOutOfRangeException(nameof(provider))
    });
    public static bool Allowed(CreditProvider provider, Uri uri) => uri.Scheme == "https" && uri.Port == 443 && uri.UserInfo.Length == 0 &&
        (provider == CreditProvider.WorkBuddy ? WorkBuddyHosts.Contains(uri.Host)
        : provider == CreditProvider.Trae ? TraeHosts.Contains(uri.Host)
        : provider == CreditProvider.MiniMax ? MiniMaxHosts.Contains(uri.Host)
        : uri.Host == Origin(provider).Host);
}

public sealed class CreditHttp : IDisposable
{
    private static readonly JsonSerializerOptions TraeJson = new() { PropertyNamingPolicy = null };
    private readonly HttpClient _http;
    private readonly CreditProvider _provider;
    private readonly TimeSpan _timeout;
    private DateTimeOffset _retryAt;
    public DateTimeOffset? ServerTime { get; private set; }
    public CreditHttp(CreditProvider provider, HttpMessageHandler? handler = null, TimeSpan? timeout = null)
    {
        _provider = provider; _timeout = timeout ?? TimeSpan.FromSeconds(45);
        if (_timeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeout));
        _http = new(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All });
        _http.Timeout = Timeout.InfiniteTimeSpan;
    }
    public async Task<JsonElement> SendAsync(HttpMethod method, Uri uri, object? body, IReadOnlyDictionary<string, string>? headers, CancellationToken ct) =>
        await SendCoreAsync(method, uri, body is null ? null : _provider == CreditProvider.Trae ? JsonContent.Create(body, options: TraeJson) : JsonContent.Create(body), headers, ct);

    public Task<JsonElement> SendRawJsonAsync(HttpMethod method, Uri uri, string? rawJson, IReadOnlyDictionary<string, string>? headers, CancellationToken ct) =>
        SendCoreAsync(method, uri, rawJson is null ? null : new StringContent(rawJson, System.Text.Encoding.UTF8, "application/json"), headers, ct);

    public async Task<(int StatusCode, JsonElement Body)> SendOAuthFormAsync(Uri uri, IReadOnlyDictionary<string, string> form, CancellationToken ct)
    {
        if (!CreditOrigins.Allowed(_provider, uri)) throw new CreditException("请求来源无法识别，已停止连接。");
        if (_retryAt > DateTimeOffset.UtcNow) throw new CreditException("请求过于频繁，请稍后刷新。", 429, _retryAt - DateTimeOffset.UtcNow);
        using var request = new HttpRequestMessage(HttpMethod.Post, uri);
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.UserAgent.ParseAdd("MiniMaxCode");
        request.Content = new FormUrlEncodedContent(form);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(_timeout);
        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            ServerTime = response.Headers.Date;
            var code = (int)response.StatusCode;
            if (code is >= 300 and < 400) throw new CreditException("网站要求跳转，请重新登录。", code);
            if (code == 429)
            {
                var now = DateTimeOffset.UtcNow;
                var retry = response.Headers.RetryAfter?.Delta ?? (response.Headers.RetryAfter?.Date - now) ?? TimeSpan.FromMinutes(1);
                if (retry <= TimeSpan.Zero) retry = TimeSpan.FromMinutes(1);
                _retryAt = now + (retry <= DateTimeOffset.MaxValue - now ? retry : DateTimeOffset.MaxValue - now);
                throw new CreditException("请求过于频繁，请稍后刷新。", 429, retry);
            }
            const int limit = 64 * 1024;
            if (response.Content.Headers.ContentLength > limit) throw new CreditException("认证响应过大，已停止读取。", code);
            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
            using var buffer = new MemoryStream(); var bytes = new byte[4096]; int read;
            while ((read = await stream.ReadAsync(bytes.AsMemory(0, (int)Math.Min(bytes.Length, limit + 1 - buffer.Length)), deadline.Token)) > 0)
            { buffer.Write(bytes, 0, read); if (buffer.Length > limit) throw new CreditException("认证响应过大，已停止读取。", code); }
            try
            {
                using var doc = JsonDocument.Parse(buffer.GetBuffer().AsMemory(0, (int)buffer.Length));
                if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new CreditException("认证响应格式无法识别。", code);
                return (code, doc.RootElement.Clone());
            }
            catch (JsonException) { throw new CreditException($"认证请求失败（HTTP {code}），请稍后重试。", code); }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && deadline.IsCancellationRequested)
        { throw new CreditException("认证请求超时，请检查网络后重试。", 408); }
    }

    private async Task<JsonElement> SendCoreAsync(HttpMethod method, Uri uri, HttpContent? content, IReadOnlyDictionary<string, string>? headers, CancellationToken ct)
    {
        if (!CreditOrigins.Allowed(_provider, uri)) throw new CreditException("请求来源无法识别，已停止连接。");
        if (_retryAt > DateTimeOffset.UtcNow) throw new CreditException("请求过于频繁，请稍后刷新。", 429, _retryAt - DateTimeOffset.UtcNow);
        using var request = new HttpRequestMessage(method, uri);
        request.Headers.Accept.ParseAdd("application/json");
        var customUa = headers?.Keys.Any(k => k.Equals("User-Agent", StringComparison.OrdinalIgnoreCase)) == true;
        if (!customUa)
        {
            request.Headers.UserAgent.ParseAdd(_provider switch
            {
                CreditProvider.Doubao => "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/147.0.0.0 Safari/537.36",
                CreditProvider.Trae => "node-fetch/1.0 (+https://github.com/bitinn/node-fetch)",
                CreditProvider.MiniMax => "MiniMaxCode",
                _ => "TokenGauge/1.5"
            });
        }
        if (headers is not null) foreach (var (key, value) in headers)
        {
            if (value.Length > 32768 || value.Any(char.IsControl)) throw new CreditException("登录信息格式无效，请重新连接。");
            request.Headers.TryAddWithoutValidation(key, value);
        }
        if (content is not null) request.Content = content;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(_timeout);
        try
        {
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            ServerTime = response.Headers.Date;
            if (!response.IsSuccessStatusCode)
            {
                var code = (int)response.StatusCode;
                TimeSpan? retry = null;
                if (code == 429)
                {
                    var now = DateTimeOffset.UtcNow;
                    retry = response.Headers.RetryAfter?.Delta ?? (response.Headers.RetryAfter?.Date - now) ?? TimeSpan.FromMinutes(1);
                    if (retry <= TimeSpan.Zero) retry = TimeSpan.FromMinutes(1);
                    _retryAt = now + (retry.Value <= DateTimeOffset.MaxValue - now ? retry.Value : DateTimeOffset.MaxValue - now);
                }
                var remote = await ReadSafeErrorAsync(response, deadline.Token);
                var suffix = remote is { } detail ? "：网站错误码 " + detail.Code + (detail.Standard is null ? "" : "，标准码 " + detail.Standard) : "";
                throw new CreditException(code switch { 401 => "登录已过期，请重新连接。", 403 => "网站拒绝了请求，请核对账号权限或在网站完成验证。", 429 => "请求过于频繁，请稍后刷新。", >= 300 and < 400 => "网站要求跳转，请重新登录。", _ => $"请求失败（HTTP {code}，{uri.Host}{uri.AbsolutePath}）{suffix}，请稍后刷新。" }, code, retry, remote?.Code);
            }
            const int limit = 512 * 1024;
            if (response.Content.Headers.ContentLength > limit) throw new CreditException("网站响应过大，已停止读取。");
            await using var stream = await response.Content.ReadAsStreamAsync(deadline.Token);
            using var buffer = new MemoryStream(); var bytes = new byte[8192]; int read;
            while ((read = await stream.ReadAsync(bytes.AsMemory(0, (int)Math.Min(bytes.Length, limit + 1 - buffer.Length)), deadline.Token)) > 0)
            { buffer.Write(bytes, 0, read); if (buffer.Length > limit) throw new CreditException("网站响应过大，已停止读取。"); }
            try
            {
                using var doc = JsonDocument.Parse(buffer.GetBuffer().AsMemory(0, (int)buffer.Length));
                if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new CreditException("网站返回格式已变化，请更新客户端后再试。");
                return doc.RootElement.Clone();
            }
            catch (JsonException) { throw new CreditException("网站返回格式已变化，请更新客户端后再试。"); }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && deadline.IsCancellationRequested)
        { throw new CreditException("请求超时；已发送的领取结果待核对，请刷新状态。", 408); }
    }
    private static async Task<(string Code, string? Standard)?> ReadSafeErrorAsync(HttpResponseMessage response, CancellationToken ct)
    {
        const int limit = 16384;
        if (response.Content.Headers.ContentLength > limit) return null;
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var buffer = new MemoryStream(); var bytes = new byte[4096]; int read;
            while ((read = await stream.ReadAsync(bytes.AsMemory(0, (int)Math.Min(bytes.Length, limit + 1 - buffer.Length)), ct)) > 0)
            { buffer.Write(bytes, 0, read); if (buffer.Length > limit) return null; }
            using var document = JsonDocument.Parse(buffer.GetBuffer().AsMemory(0, (int)buffer.Length));
            var root = document.RootElement;
            var error = CreditJson.Get(CreditJson.Get(root, "ResponseMetadata"), "Error");
            var baseResp = CreditJson.Get(root, "base_resp");
            var statusInfo = CreditJson.Get(root, "statusInfo");
            var code = CreditJson.NumericCode(error, "Code")
                ?? CreditJson.NumericCode(baseResp, "status_code")
                ?? CreditJson.NumericCode(baseResp, "code")
                ?? CreditJson.NumericCode(statusInfo, "code")
                ?? CreditJson.NumericCode(root, "code")
                ?? CreditJson.NumericCode(root, "error_code");
            if (code is null) return null;
            var standard = CreditJson.NumericCode(error, "StandardCode");
            return (code, standard);
        }
        catch (JsonException) { return null; }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
    }
    public void Dispose() => _http.Dispose();
}

internal static class CreditJson
{
    internal static JsonElement Get(JsonElement value, string key) => value.ValueKind == JsonValueKind.Object && value.TryGetProperty(key, out var result) ? result : default;
    internal static string? Text(JsonElement value, string key) => Get(value, key).ValueKind switch
    { JsonValueKind.String => Get(value, key).GetString(), JsonValueKind.Number => Get(value, key).GetRawText(), _ => null };
    internal static string? NumericCode(JsonElement node, string key)
    {
        var code = Text(node, key);
        return code is { Length: > 0 and <= 12 } && code.All(c => c is >= '0' and <= '9') ? code : null;
    }
    internal static decimal? Number(JsonElement value)
    {
        decimal number;
        var valid = value.ValueKind == JsonValueKind.Number ? value.TryGetDecimal(out number) :
            decimal.TryParse(value.ValueKind == JsonValueKind.String ? value.GetString()?.Replace(",", "", StringComparison.Ordinal).Trim() : null,
                System.Globalization.NumberStyles.Float | System.Globalization.NumberStyles.AllowThousands,
                System.Globalization.CultureInfo.InvariantCulture, out number);
        // 给后续求和保留空间；异常数量保持未知，不能溢出后影响整个窗口。
        return valid && number is >= -1000000000000000000m and <= 1000000000000000000m ? number : null;
    }
    internal static decimal? Number(JsonElement value, string key) => Number(Get(value, key));
    internal static bool? Bool(JsonElement value, string key) => Get(value, key).ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null };
    internal static IEnumerable<JsonElement> Array(JsonElement value) => value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];
    internal static DateTimeOffset? Time(JsonElement value)
    {
        if (Number(value) is { } n && n > 0 && n < 253402300799000)
        { try { return n > 100000000000 ? DateTimeOffset.FromUnixTimeMilliseconds((long)n) : DateTimeOffset.FromUnixTimeSeconds((long)n); } catch (ArgumentOutOfRangeException) { return null; } }
        if (value.ValueKind == JsonValueKind.String)
        {
            var raw = value.GetString()!;
            if (DateTime.TryParseExact(raw, ["yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm:ss.FFFFFFF", "yyyy-MM-dd"], System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var local))
                return new DateTimeOffset(local, TimeSpan.FromHours(8));
            if (DateTimeOffset.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var time) &&
                (raw.EndsWith('Z') || raw.LastIndexOf('+') > 9 || raw.LastIndexOf('-') > 9)) return time;
        }
        return null;
    }
    internal static string Id(JsonElement value, params string[] keys)
    {
        var id = keys.Select(k => Text(value, k)).FirstOrDefault(s => !string.IsNullOrWhiteSpace(s));
        if (id is null || id.Length > 256 || id.Any(char.IsControl)) throw new CreditException("网站未返回可识别的账号或任务标识。");
        return id;
    }
    internal static JsonElement Envelope(JsonElement root)
    {
        var code = Number(root, "code");
        if (code is 401 or 10085) throw new CreditException("登录已过期，请重新连接。", 401);
        if (code is not (0 or 200)) throw new CreditException("网站未确认操作成功，请刷新状态后核对。");
        return Get(root, "data");
    }
}
