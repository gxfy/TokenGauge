using System.Net;
using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace TokenGauge.Core;

public sealed class SiteClient : IDisposable
{
    private const int MaxResponseBytes = 4 * 1024 * 1024;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    public Uri SiteOrigin { get; }
    public SessionTokens? Tokens { get; private set; }
    public event Action<SessionTokens>? TokensChanged;


    public SiteClient(Uri siteOrigin, HttpClient? http = null)
    {
        if (!Sub2Discovery.TryNormalizeOrigin(siteOrigin.ToString(), out var normalized, out var error) || normalized is null)
            throw new ArgumentException(error, nameof(siteOrigin));
        SiteOrigin = normalized;
        _http = http ?? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        _http.BaseAddress = SiteOrigin;
        _http.Timeout = TimeSpan.FromSeconds(25);
        _http.MaxResponseContentBufferSize = MaxResponseBytes;
        if (_http.DefaultRequestHeaders.UserAgent.Count == 0)
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("TokenGauge/1.0");
    }

    public void SetTokens(SessionTokens? tokens) => Tokens = tokens;

    public async Task<Sub2LoginResult> LoginAsync(string email, string password, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrEmpty(password))
            throw new ApiException("请输入账号邮箱和密码。");
        using var response = await PostJsonAnonymousAsync("api/v1/auth/login", new { email = email.Trim(), password }, ct);
        var data = await ReadAuthAsync(response, ct);
        var result = SiteJson.ParseLoginResult(data, DateTimeOffset.UtcNow);
        if (!result.RequiresTwoFactor && result.Tokens is not null)
        {
            Tokens = result.Tokens;
            TokensChanged?.Invoke(result.Tokens);
        }
        return result;
    }

    public async Task<Sub2LoginResult> Login2FAAsync(string tempToken, string totpCode, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(tempToken) || string.IsNullOrWhiteSpace(totpCode))
            throw new ApiException("请输入 6 位动态验证码。");
        using var response = await PostJsonAnonymousAsync("api/v1/auth/login/2fa",
            new { temp_token = tempToken.Trim(), totp_code = totpCode.Trim() }, ct);
        var data = await ReadAuthAsync(response, ct);
        var result = SiteJson.ParseLoginResult(data, DateTimeOffset.UtcNow);
        if (result.Tokens is not null)
        {
            Tokens = result.Tokens;
            TokensChanged?.Invoke(result.Tokens);
        }
        return result;
    }

    public async Task LogoutAsync(CancellationToken ct = default)
    {
        var refresh = Tokens?.RefreshToken;
        if (string.IsNullOrWhiteSpace(refresh)) return;
        try
        {
            using var response = await PostJsonAnonymousAsync("api/v1/auth/logout", new { refresh_token = refresh }, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or ApiException) { }
    }

    public async Task<Sub2UserProfile> GetCurrentUserAsync(CancellationToken ct = default)
    {
        var data = await GetAsync("api/v1/auth/me", ct);
        return SiteJson.ParseUserProfile(data, DateTimeOffset.UtcNow);
    }

    public async Task<Sub2UserDashboardStats> GetUserDashboardStatsAsync(CancellationToken ct = default)
    {
        var data = await GetAsync("api/v1/usage/dashboard/stats", ct);
        return SiteJson.ParseUserDashboardStats(data, DateTimeOffset.UtcNow);
    }

    public async Task<Sub2PagedResult<Sub2ApiKeyItem>> ListApiKeysAsync(int page = 1, int pageSize = 20, string? search = null, string? status = null, CancellationToken ct = default)
    {
        var path = BuildQuery("api/v1/keys",
            ("page", Math.Max(1, page).ToString()),
            ("page_size", Math.Clamp(pageSize, 1, 100).ToString()),
            ("search", search),
            ("status", status));
        var data = await GetAsync(path, ct);
        return SiteJson.ParsePaged(data, SiteJson.ParseApiKey, page, pageSize);
    }

    public async Task<IReadOnlyList<Sub2SubscriptionItem>> ListMySubscriptionsAsync(CancellationToken ct = default)
    {
        var listData = await GetAsync("api/v1/subscriptions", ct);
        Dictionary<long, Sub2SubscriptionProgressData>? progressMap = null;
        try
        {
            var progressData = await GetAsync("api/v1/subscriptions/progress", ct);
            if (progressData.ValueKind == JsonValueKind.Array)
            {
                progressMap = new Dictionary<long, Sub2SubscriptionProgressData>();
                foreach (var entry in progressData.EnumerateArray())
                {
                    var parsed = SiteJson.ParseSubscriptionProgress(entry);
                    if (parsed.SubscriptionId > 0) progressMap[parsed.SubscriptionId] = parsed;
                }
            }
        }
        catch (ApiException ex) when (ex.StatusCode is 404 or 400) { }

        if (listData.ValueKind == JsonValueKind.Array)
            return listData.EnumerateArray().Select(item => SiteJson.ParseSubscription(item, progressMap)).ToArray();
        var paged = SiteJson.ParsePaged(listData, item => SiteJson.ParseSubscription(item, progressMap), 1, 100);
        return paged.Items;
    }

    public async Task<Sub2PagedResult<Sub2UsageLogItem>> ListMyUsageAsync(int page = 1, int pageSize = 20, string? model = null, long? apiKeyId = null, CancellationToken ct = default)
    {
        var path = BuildQuery("api/v1/usage",
            ("page", Math.Max(1, page).ToString()),
            ("page_size", Math.Clamp(pageSize, 1, 100).ToString()),
            ("model", model),
            ("api_key_id", apiKeyId is > 0 ? apiKeyId.Value.ToString() : null));
        var data = await GetAsync(path, ct);
        return SiteJson.ParsePaged(data, SiteJson.ParseUsageLog, page, pageSize);
    }

    public async Task<Sub2AdminDashboardStats> GetAdminDashboardStatsAsync(CancellationToken ct = default)
    {
        var data = await GetAsync("api/v1/admin/dashboard/stats", ct);
        return SiteJson.ParseAdminDashboardStats(data, DateTimeOffset.UtcNow);
    }

    public Task<IReadOnlyList<AccountInfo>> ListAccountsAsync(CancellationToken ct = default) =>
        ListAccountsAsync(openAiOAuthOnly: true, ct);

    public async Task<IReadOnlyList<AccountInfo>> ListAccountsAsync(bool openAiOAuthOnly, CancellationToken ct = default)
    {
        var result = new Dictionary<long, AccountInfo>();
        for (var page = 1; page <= 1000; page++)
        {
            var path = openAiOAuthOnly
                ? $"api/v1/admin/accounts?page={page}&page_size=100&platform=openai"
                : $"api/v1/admin/accounts?page={page}&page_size=100";
            var data = await GetAsync(path, ct);
            var items = data.Field("items");
            if (items.ValueKind != JsonValueKind.Array) throw new ApiException("账号列表格式已变化，请检查网站接口。");
            var previousCount = result.Count;
            foreach (var item in items.EnumerateArray())
            {
                var id = item.Field("id");
                if (id.ValueKind != JsonValueKind.Number || !id.TryGetInt64(out var accountId) || accountId <= 0) continue;
                // Only copy display fields. The response can also contain account credentials.
                result[accountId] = SiteJson.ParseAccount(item);
            }
            var total = data.Number("total");
            var pageSize = data.Number("page_size") ?? 100;
            if (items.GetArrayLength() == 0 || (total is not null && result.Count >= total) ||
                (total is null && items.GetArrayLength() < pageSize))
            {
                var values = openAiOAuthOnly
                    ? result.Values.Where(a => a.Platform == "openai" && a.Type == "oauth")
                    : result.Values;
                return values.OrderBy(a => a.Name).ToArray();
            }
            if (result.Count == previousCount) throw new ApiException("网站重复返回同一页账号，已停止加载。");
        }
        throw new ApiException("账号分页过多，已停止加载。");
    }

    public async Task<AccountUsage> GetUsageAsync(long accountId, CancellationToken ct = default)
    {
        if (accountId <= 0) throw new ArgumentOutOfRangeException(nameof(accountId));
        var data = await GetAsync($"api/v1/admin/accounts/{accountId}/usage", ct);
        return SiteJson.ParseUsage(data, DateTimeOffset.UtcNow);
    }

    public static bool IsScopedAccessKeyFormat(string? value) =>
        value is { Length: > 7 and <= 256 } && value.StartsWith("adm_sc_", StringComparison.Ordinal) &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');

    public async Task<AccountUsage> GetScopedUsageAsync(Sub2PublicSiteInfo verifiedSite, long accountId, string accessKey, CancellationToken ct = default)
    {
        if (accountId <= 0) throw new ArgumentOutOfRangeException(nameof(accountId));
        if (!IsScopedAccessKeyFormat(accessKey))
            throw new ApiException("请输入以 adm_sc_ 开头的管理员访问密钥。");
        if (!Sub2Discovery.IsSameOrigin(SiteOrigin, verifiedSite.Origin))
            throw new ApiException("密钥只能用于已验证的站点。");

        var target = new Uri(SiteOrigin, $"api/v1/admin/accounts/{accountId.ToString(CultureInfo.InvariantCulture)}/usage");
        using var request = new HttpRequestMessage(HttpMethod.Get, target);
        request.Headers.Add("x-api-key", accessKey);
        // 不发送 force，也不降级到账号登录或其他管理接口。
        using var response = await _http.SendAsync(request, ct);
        var status = (int)response.StatusCode;
        if (status is 401 or 403 or 404)
            throw new ApiException(status switch
            {
                401 => "密钥无效、已过期或已撤销，请更换密钥。",
                403 => "站点拒绝了请求，请检查密钥权限和 IP 限制。",
                _ => "该账号不可查。请检查账号 ID、密钥的分组权限和站点版本。"
            }, status);
        var usage = SiteJson.ParseUsage(await ReadAsync(response, ct), DateTimeOffset.UtcNow);
        if (!usage.HasData && usage.Error is not null) throw new ApiException(usage.Error);
        return usage;
    }

    public async Task<Sub2PagedResult<Sub2AdminUserItem>> ListAdminUsersAsync(int page = 1, int pageSize = 20, string? search = null, string? role = null, string? status = null, CancellationToken ct = default)
    {
        var path = BuildQuery("api/v1/admin/users",
            ("page", Math.Max(1, page).ToString()),
            ("page_size", Math.Clamp(pageSize, 1, 100).ToString()),
            ("search", search),
            ("role", role),
            ("status", status));
        var data = await GetAsync(path, ct);
        return SiteJson.ParsePaged(data, SiteJson.ParseAdminUser, page, pageSize);
    }

    public async Task<Sub2PagedResult<Sub2AdminGroupItem>> ListAdminGroupsAsync(int page = 1, int pageSize = 20, string? search = null, string? platform = null, string? status = null, CancellationToken ct = default)
    {
        var path = BuildQuery("api/v1/admin/groups",
            ("page", Math.Max(1, page).ToString()),
            ("page_size", Math.Clamp(pageSize, 1, 100).ToString()),
            ("search", search),
            ("platform", platform),
            ("status", status));
        var data = await GetAsync(path, ct);
        return SiteJson.ParsePaged(data, SiteJson.ParseAdminGroup, page, pageSize);
    }

    public async Task<Sub2PagedResult<Sub2SubscriptionItem>> ListAdminSubscriptionsAsync(int page = 1, int pageSize = 20, string? status = null, long? groupId = null, CancellationToken ct = default)
    {
        var path = BuildQuery("api/v1/admin/subscriptions",
            ("page", Math.Max(1, page).ToString()),
            ("page_size", Math.Clamp(pageSize, 1, 100).ToString()),
            ("status", status),
            ("group_id", groupId is > 0 ? groupId.Value.ToString() : null));
        var data = await GetAsync(path, ct);
        return SiteJson.ParsePaged(data, item => SiteJson.ParseSubscription(item), page, pageSize);
    }

    private async Task<JsonElement> GetAsync(string path, CancellationToken ct)
    {
        var tokens = Tokens ?? throw new ApiException("请先登录网站。", 401);
        if (tokens.ExpiresAt <= DateTimeOffset.UtcNow.AddSeconds(30) && tokens.RefreshToken.Length > 0)
            await RefreshTokensAsync(tokens.AccessToken, ct);
        var accessToken = Tokens!.AccessToken;
        using var first = await SendGetAsync(path, accessToken, ct);
        if (first.StatusCode != HttpStatusCode.Unauthorized) return await ReadAsync(first, ct);
        await RefreshTokensAsync(accessToken, ct);
        using var retry = await SendGetAsync(path, Tokens!.AccessToken, ct);
        return await ReadAsync(retry, ct);
    }

    private Task<HttpResponseMessage> SendGetAsync(string path, string token, CancellationToken ct)
    {
        var target = new Uri(SiteOrigin, path);
        if (!Sub2Discovery.IsSameOrigin(SiteOrigin, target))
            throw new ApiException("请求目标与当前站点不一致，已阻止发送凭据。");
        var request = new HttpRequestMessage(HttpMethod.Get, target);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return SendAndDisposeAsync(request, ct);
    }

    private Task<HttpResponseMessage> PostJsonAnonymousAsync(string path, object body, CancellationToken ct)
    {
        var target = new Uri(SiteOrigin, path);
        if (!Sub2Discovery.IsSameOrigin(SiteOrigin, target))
            throw new ApiException("请求目标与当前站点不一致，已阻止提交凭据。");
        var request = new HttpRequestMessage(HttpMethod.Post, target) { Content = JsonContent.Create(body) };
        return SendAndDisposeAsync(request, ct);
    }

    private async Task<HttpResponseMessage> SendAndDisposeAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using (request)
        {
            ct.ThrowIfCancellationRequested();
            return await _http.SendAsync(request, ct);
        }
    }

    private async Task RefreshTokensAsync(string failedToken, CancellationToken ct)
    {
        await _refreshLock.WaitAsync(ct);
        try
        {
            var current = Tokens ?? throw new ApiException("请重新登录网站。", 401);
            if (current.AccessToken != failedToken) return;
            if (current.RefreshToken.Length == 0) throw new ApiException("登录已过期，请重新登录。", 401);
            using var response = await PostJsonAnonymousAsync("api/v1/auth/refresh", new { refresh_token = current.RefreshToken }, ct);
            var data = await ReadAsync(response, ct);
            var access = data.Text("access_token");
            var refresh = data.Text("refresh_token");
            if (string.IsNullOrWhiteSpace(access) || string.IsNullOrWhiteSpace(refresh)) throw new ApiException("登录已过期，请重新登录。", 401);
            ct.ThrowIfCancellationRequested();
            if (!ReferenceEquals(Tokens, current)) throw new OperationCanceledException("Session changed.", ct);
            Tokens = new(access, refresh, DateTimeOffset.UtcNow.AddSeconds(data.Number("expires_in") ?? 3600));
            TokensChanged?.Invoke(Tokens);
        }
        finally { _refreshLock.Release(); }
    }

    private static async Task<JsonElement> ReadAuthAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var status = (int)response.StatusCode;
        if (status is >= 300 and < 400)
            throw new ApiException("登录请求发生跨源或异常跳转，已拒绝继续。", status);
        if (!response.IsSuccessStatusCode)
        {
            throw new ApiException(status switch
            {
                400 => "账号、密码或验证码格式有误，请核对后重试。",
                401 => "邮箱或密码不正确，请检查后重试。",
                403 => "当前站点拒绝直接密码登录（可能已开启人机验证码），请改用安全网页登录。",
                429 => "登录尝试过于频繁，请稍后再试。",
                >= 500 => "站点暂时无法响应，请稍后重试。",
                _ => $"登录失败（HTTP {status}），请稍后重试。"
            }, status);
        }
        return await ParseJsonEnvelopeAsync(response, ct);
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var status = (int)response.StatusCode;
        if (status is >= 300 and < 400)
            throw new ApiException("网站返回了未允许的跳转响应，已停止读取。", status);
        if (!response.IsSuccessStatusCode)
        {
            TimeSpan? retry = response.Headers.RetryAfter?.Delta;
            if (retry is null && response.Headers.RetryAfter?.Date is { } date) retry = date - DateTimeOffset.UtcNow;
            throw new ApiException(status switch
            {
                401 => "登录已过期，请重新登录。",
                403 => "当前账号没有查看该资源的权限。",
                404 => "当前站点版本不支持此接口或未启用该模块。",
                429 => "查询过于频繁，已延后重试。",
                >= 500 => "网站暂时无法响应，稍后会自动重试。",
                _ => $"查询失败（HTTP {status}），请稍后重试。"
            }, status, retry);
        }
        return await ParseJsonEnvelopeAsync(response, ct);
    }

    private static async Task<JsonElement> ParseJsonEnvelopeAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            var body = await Sub2Discovery.ReadBoundedTextAsync(response, MaxResponseBytes, ct);
            using var doc = JsonDocument.Parse(body);
            return SiteJson.Unwrap(doc.RootElement).Clone();
        }
        catch (JsonException) { throw new ApiException("网站返回的不是有效数据，请重新登录后重试。"); }
    }

    private static string BuildQuery(string basePath, params (string Key, string? Value)[] parameters)
    {
        var pairs = new List<string>();
        foreach (var (key, value) in parameters)
        {
            if (string.IsNullOrWhiteSpace(value)) continue;
            pairs.Add($"{Uri.EscapeDataString(key)}={Uri.EscapeDataString(value.Trim())}");
        }
        return pairs.Count == 0 ? basePath : $"{basePath}?{string.Join("&", pairs)}";
    }

    public void Dispose() { _http.Dispose(); _refreshLock.Dispose(); }
}
