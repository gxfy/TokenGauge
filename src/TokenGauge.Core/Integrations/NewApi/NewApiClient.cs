using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace TokenGauge.Core;

public sealed class NewApiClient : IDisposable
{
    private const int MaxResponseBytes = 4 * 1024 * 1024;
    private readonly HttpClient _http;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    public Uri SiteOrigin { get; }
    public string OriginHeaderValue { get; }
    public NewApiSiteSession? Session { get; private set; }
    public NewApiCurrencyConfig Currency { get; private set; } = NewApiCurrencyConfig.Default;

    public event Action<NewApiSiteSession>? SessionChanged;

    public NewApiClient(Uri siteOrigin, HttpClient? http = null)
    {
        if (!NewApiDiscovery.TryNormalizeOrigin(siteOrigin.ToString(), out var normalized, out var error) || normalized is null)
            throw new ArgumentException(error, nameof(siteOrigin));
        SiteOrigin = normalized;
        OriginHeaderValue = normalized.GetLeftPart(UriPartial.Authority);
        _http = http ?? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        _http.BaseAddress = SiteOrigin;
        _http.Timeout = TimeSpan.FromSeconds(25);
        _http.MaxResponseContentBufferSize = MaxResponseBytes;
        if (_http.DefaultRequestHeaders.UserAgent.Count == 0)
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("TokenGauge/1.0");
    }

    public void SetSession(NewApiSiteSession? session)
    {
        if (session is not null && (!NewApiDiscovery.TryNormalizeOrigin(session.Origin, out var origin, out _) ||
            !NewApiDiscovery.IsSameOrigin(SiteOrigin, origin)))
            throw new ArgumentException("登录会话与当前站点不一致。", nameof(session));
        Session = session;
    }

    public void SetCurrency(NewApiCurrencyConfig? currency) => Currency = currency ?? NewApiCurrencyConfig.Default;

    public async Task<NewApiLoginResult> LoginAsync(
        string siteId,
        string siteName,
        string siteVersion,
        string username,
        string password,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password))
            throw new ApiException("请输入用户名和密码。");
        using var response = await PostJsonAnonymousAsync("api/user/login",
            new { username = username.Trim(), password }, includeOrigin: true, ct);
        var data = await ReadAuthAsync(response, ct);
        var refreshCookie = ExtractSetCookieValue(response, "new_api_refresh");
        var sessionCookie = ExtractSetCookieValue(response, "session");
        var result = NewApiJson.ParseLoginResult(data, siteId, SiteOrigin, siteName, siteVersion, refreshCookie, sessionCookie, DateTimeOffset.UtcNow);
        if (!result.RequiresVerification && result.Session is not null)
        {
            Session = result.Session;
            SessionChanged?.Invoke(result.Session);
        }
        return result;
    }

    public async Task<NewApiLoginResult> VerifyLogin2FAAsync(
        string siteId,
        string siteName,
        string siteVersion,
        string flowToken,
        string code,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(code))
            throw new ApiException("请输入 6 位动态验证码或备用码。");
        object body = string.IsNullOrWhiteSpace(flowToken)
            ? new { code = code.Trim() }
            : new { flow_token = flowToken.Trim(), method = "twofa", code = code.Trim() };
        using var response = await PostJsonAnonymousAsync("api/user/login/2fa", body, includeOrigin: true, ct);
        var data = await ReadAuthAsync(response, ct);
        var refreshCookie = ExtractSetCookieValue(response, "new_api_refresh");
        var sessionCookie = ExtractSetCookieValue(response, "session");
        var result = NewApiJson.ParseLoginResult(data, siteId, SiteOrigin, siteName, siteVersion, refreshCookie, sessionCookie, DateTimeOffset.UtcNow);
        if (result.Session is not null)
        {
            Session = result.Session;
            SessionChanged?.Invoke(result.Session);
        }
        return result;
    }

    /// <summary>
    /// 用于同源 WebView2 捕获 HttpOnly new_api_refresh 后直接换取新版 Bearer access_token 与轮换后的 refresh cookie。
    /// </summary>
    public async Task<NewApiSiteSession> ExchangeRefreshCookieAsync(
        string siteId,
        string siteName,
        string siteVersion,
        string refreshCookie,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(refreshCookie))
            throw new ApiException("未获取到有效刷新 Cookie。", 401);
        using var response = await SendRefreshRequestAsync(refreshCookie.Trim(), ct);
        var data = await ReadAsync(response, ct);
        var rotatedCookie = ExtractSetCookieValue(response, "new_api_refresh");
        var effectiveCookie = string.IsNullOrWhiteSpace(rotatedCookie) ? refreshCookie.Trim() : rotatedCookie;
        var parsed = NewApiJson.ParseLoginResult(data, siteId, SiteOrigin, siteName, siteVersion, effectiveCookie, "", DateTimeOffset.UtcNow);
        if (parsed.Session is null)
            throw new ApiException("登录会话换取失败，请重试。", 401);
        Session = parsed.Session;
        SessionChanged?.Invoke(parsed.Session);
        return parsed.Session;
    }

    public async Task LogoutAsync(CancellationToken ct = default)
    {
        var current = Session;
        if (current is null) return;
        try
        {
            if (current.AuthMode == NewApiAuthMode.DashboardToken && !string.IsNullOrWhiteSpace(current.RefreshCookie))
            {
                var target = BuildSameOriginUri("api/user/auth/logout");
                var req = new HttpRequestMessage(HttpMethod.Post, target);
                req.Headers.TryAddWithoutValidation("Origin", OriginHeaderValue);
                req.Headers.TryAddWithoutValidation("Cookie", $"new_api_refresh={current.RefreshCookie}");
                using var _ = await SendAndDisposeAsync(req, ct);
            }
            else if (current.AuthMode == NewApiAuthMode.SessionCookie && !string.IsNullOrWhiteSpace(current.SessionCookie))
            {
                var target = BuildSameOriginUri("api/user/logout");
                var req = new HttpRequestMessage(HttpMethod.Get, target);
                req.Headers.TryAddWithoutValidation("Cookie", $"session={current.SessionCookie}");
                if (current.UserId > 0) req.Headers.TryAddWithoutValidation("New-Api-User", current.UserId.ToString());
                using var _ = await SendAndDisposeAsync(req, ct);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or ApiException) { }
    }

    public async Task<NewApiUserProfile> GetSelfAsync(CancellationToken ct = default)
    {
        var data = await SendAuthenticatedJsonAsync(HttpMethod.Get, "api/user/self", null, ct);
        ct.ThrowIfCancellationRequested();
        var profile = NewApiJson.ParseUserProfile(data, DateTimeOffset.UtcNow);
        if (Session is { } current && (current.UserId != profile.Id || current.Role != profile.Role || current.Username != profile.Username))
        {
            var updated = current with
            {
                UserId = profile.Id > 0 ? profile.Id : current.UserId,
                Username = string.IsNullOrWhiteSpace(profile.Username) ? current.Username : profile.Username,
                DisplayName = string.IsNullOrWhiteSpace(profile.DisplayName) ? current.DisplayName : profile.DisplayName,
                Email = string.IsNullOrWhiteSpace(profile.Email) ? current.Email : profile.Email,
                Role = profile.Role != NewApiRole.Unknown ? profile.Role : current.Role
            };
            Session = updated;
            SessionChanged?.Invoke(updated);
        }
        return profile;
    }

    public async Task<NewApiPagedResult<NewApiTokenItem>> ListTokensAsync(int page = 1, int pageSize = 20, string? keyword = null, CancellationToken ct = default)
    {
        var hasKeyword = !string.IsNullOrWhiteSpace(keyword);
        var path = hasKeyword
            ? BuildQuery("api/token/search",
                ("keyword", keyword),
                ("p", Math.Max(1, page).ToString()),
                ("page_size", Math.Clamp(pageSize, 1, 100).ToString()))
            : BuildQuery("api/token/",
                ("p", Math.Max(1, page).ToString()),
                ("page_size", Math.Clamp(pageSize, 1, 100).ToString()));
        var data = await SendAuthenticatedJsonAsync(HttpMethod.Get, path, null, ct);
        return NewApiJson.ParsePaged(data, item => NewApiJson.ParseToken(item, Currency), page, pageSize);
    }

    /// <summary>
    /// 仅在用户点击「复制 Key」时按需向本站读取该令牌完整密钥；不落盘也不写日志。
    /// </summary>
    public async Task<string> RevealTokenKeyAsync(int tokenId, CancellationToken ct = default)
    {
        if (tokenId <= 0) throw new ArgumentOutOfRangeException(nameof(tokenId));
        var data = await SendAuthenticatedJsonAsync(HttpMethod.Post, $"api/token/{tokenId}/key", null, ct);
        var key = data.ValueKind == JsonValueKind.Object ? data.Text("key") : (data.ValueKind == JsonValueKind.String ? data.GetString() ?? "" : "");
        if (string.IsNullOrWhiteSpace(key))
            throw new ApiException("站点未返回完整密钥，请在网页端查看。");
        return NewApiFormatting.EnsureSkPrefix(key);
    }

    public async Task<IReadOnlyList<NewApiSubscriptionItem>> ListMySubscriptionsAsync(CancellationToken ct = default)
    {
        var data = await SendAuthenticatedJsonAsync(HttpMethod.Get, "api/subscription/self", null, ct);
        Dictionary<int, string>? planTitles = null;
        try
        {
            var plansData = await SendAuthenticatedJsonAsync(HttpMethod.Get, "api/subscription/plans", null, ct);
            planTitles = NewApiJson.ParseSubscriptionPlanTitles(plansData);
        }
        catch (ApiException ex) when (ex.StatusCode is 404 or 403 or 400) { }
        return NewApiJson.ParseSelfSubscriptions(data, planTitles, Currency);
    }

    public async Task<NewApiQuotaSummary> GetMyQuotaDataAsync(long startTimestamp, long endTimestamp, CancellationToken ct = default)
    {
        var path = BuildQuery("api/data/self",
            ("start_timestamp", startTimestamp.ToString()),
            ("end_timestamp", endTimestamp.ToString()));
        var data = await SendAuthenticatedJsonAsync(HttpMethod.Get, path, null, ct);
        return NewApiJson.ParseQuotaDataSummary(data, DateTimeOffset.UtcNow, Currency);
    }

    public async Task<NewApiPagedResult<NewApiLogItem>> ListMyLogsAsync(int page = 1, int pageSize = 20, string? modelName = null, string? tokenName = null, CancellationToken ct = default)
    {
        var path = BuildQuery("api/log/self",
            ("p", Math.Max(1, page).ToString()),
            ("page_size", Math.Clamp(pageSize, 1, 100).ToString()),
            ("model_name", modelName),
            ("token_name", tokenName));
        var data = await SendAuthenticatedJsonAsync(HttpMethod.Get, path, null, ct);
        return NewApiJson.ParsePaged(data, item => NewApiJson.ParseLog(item, Currency), page, pageSize);
    }

    public async Task<NewApiCheckinStatus> GetCheckinStatusAsync(string? month = null, CancellationToken ct = default)
    {
        var targetMonth = string.IsNullOrWhiteSpace(month)
            ? DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM")
            : month.Trim();
        var path = BuildQuery("api/user/checkin", ("month", targetMonth));
        var data = await SendAuthenticatedJsonAsync(HttpMethod.Get, path, null, ct);
        return NewApiJson.ParseCheckinStatus(data, DateTimeOffset.UtcNow, Currency);
    }

    public async Task<NewApiCheckinResult> DoCheckinAsync(CancellationToken ct = default)
    {
        var data = await SendAuthenticatedJsonAsync(HttpMethod.Post, "api/user/checkin", null, ct, retryUnauthorized: false);
        return NewApiJson.ParseCheckinResult(data);
    }

    public async Task<NewApiPagedResult<NewApiChannelItem>> ListChannelsAsync(int page = 1, int pageSize = 20, string? keyword = null, string? status = null, CancellationToken ct = default)
    {
        var hasSearch = !string.IsNullOrWhiteSpace(keyword);
        var path = hasSearch
            ? BuildQuery("api/channel/search",
                ("keyword", keyword),
                ("status", status),
                ("p", Math.Max(1, page).ToString()),
                ("page_size", Math.Clamp(pageSize, 1, 100).ToString()))
            : BuildQuery("api/channel/",
                ("status", status),
                ("p", Math.Max(1, page).ToString()),
                ("page_size", Math.Clamp(pageSize, 1, 100).ToString()));
        var data = await SendAuthenticatedJsonAsync(HttpMethod.Get, path, null, ct);
        return NewApiJson.ParsePaged(data, item => NewApiJson.ParseChannel(item, Currency), page, pageSize);
    }

    public async Task<NewApiPagedResult<NewApiUserItem>> ListUsersAsync(int page = 1, int pageSize = 20, string? keyword = null, CancellationToken ct = default)
    {
        var hasSearch = !string.IsNullOrWhiteSpace(keyword);
        var path = hasSearch
            ? BuildQuery("api/user/search",
                ("keyword", keyword),
                ("p", Math.Max(1, page).ToString()),
                ("page_size", Math.Clamp(pageSize, 1, 100).ToString()))
            : BuildQuery("api/user/",
                ("p", Math.Max(1, page).ToString()),
                ("page_size", Math.Clamp(pageSize, 1, 100).ToString()));
        var data = await SendAuthenticatedJsonAsync(HttpMethod.Get, path, null, ct);
        return NewApiJson.ParsePaged(data, item => NewApiJson.ParseAdminUser(item, Currency), page, pageSize);
    }

    public async Task<IReadOnlyList<NewApiGroupItem>> ListGroupsAsync(CancellationToken ct = default)
    {
        try
        {
            var detailed = await SendAuthenticatedJsonAsync(HttpMethod.Get, "api/user/self/groups", null, ct);
            var parsed = NewApiJson.ParseGroups(detailed);
            if (parsed.Count > 0) return parsed;
        }
        catch (ApiException ex) when (ex.StatusCode is 404 or 403 or 400) { }

        var basic = await SendAuthenticatedJsonAsync(HttpMethod.Get, "api/group/", null, ct);
        return NewApiJson.ParseGroups(basic);
    }

    public async Task<NewApiQuotaSummary> GetSiteQuotaDataAsync(long startTimestamp, long endTimestamp, CancellationToken ct = default)
    {
        var path = BuildQuery("api/data/",
            ("start_timestamp", startTimestamp.ToString()),
            ("end_timestamp", endTimestamp.ToString()));
        var data = await SendAuthenticatedJsonAsync(HttpMethod.Get, path, null, ct);
        return NewApiJson.ParseQuotaDataSummary(data, DateTimeOffset.UtcNow, Currency);
    }

    public async Task<NewApiPagedResult<NewApiLogItem>> ListAdminLogsAsync(int page = 1, int pageSize = 20, string? modelName = null, string? username = null, CancellationToken ct = default)
    {
        var path = BuildQuery("api/log/",
            ("p", Math.Max(1, page).ToString()),
            ("page_size", Math.Clamp(pageSize, 1, 100).ToString()),
            ("model_name", modelName),
            ("username", username));
        var data = await SendAuthenticatedJsonAsync(HttpMethod.Get, path, null, ct);
        return NewApiJson.ParsePaged(data, item => NewApiJson.ParseLog(item, Currency), page, pageSize);
    }

    private async Task<JsonElement> SendAuthenticatedJsonAsync(HttpMethod method, string path, object? body, CancellationToken ct, bool retryUnauthorized = true)
    {
        var session = Session ?? throw new ApiException("请先登录站点。", 401);
        if (!session.HasCredentials) throw new ApiException("登录状态缺失，请重新登录。", 401);

        if (session.AuthMode == NewApiAuthMode.DashboardToken &&
            !string.IsNullOrWhiteSpace(session.RefreshCookie) &&
            (string.IsNullOrWhiteSpace(session.AccessToken) ||
             (session.AccessExpiresAt is { } exp && exp <= DateTimeOffset.UtcNow.AddSeconds(45))))
        {
            await RefreshDashboardSessionAsync(session.AccessToken, ct);
        }

        var current = Session!;
        using var first = await SendWithSessionAsync(method, path, body, current, ct);
        if (first.StatusCode != HttpStatusCode.Unauthorized)
            return await ReadAsync(first, ct);

        if (retryUnauthorized && current.AuthMode == NewApiAuthMode.DashboardToken && !string.IsNullOrWhiteSpace(current.RefreshCookie))
        {
            await RefreshDashboardSessionAsync(current.AccessToken, ct);
            using var retry = await SendWithSessionAsync(method, path, body, Session!, ct);
            return await ReadAsync(retry, ct);
        }

        return await ReadAsync(first, ct);
    }

    private Task<HttpResponseMessage> SendWithSessionAsync(HttpMethod method, string path, object? body, NewApiSiteSession session, CancellationToken ct)
    {
        var target = BuildSameOriginUri(path);
        var request = new HttpRequestMessage(method, target);
        if (body is not null)
            request.Content = JsonContent.Create(body);

        switch (session.AuthMode)
        {
            case NewApiAuthMode.DashboardToken:
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
                break;
            case NewApiAuthMode.AccessToken:
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
                break;
            case NewApiAuthMode.SessionCookie:
                request.Headers.TryAddWithoutValidation("Cookie", $"session={session.SessionCookie}");
                break;
        }
        if (session.UserId > 0)
            request.Headers.TryAddWithoutValidation("New-Api-User", session.UserId.ToString());

        return SendAndDisposeAsync(request, ct);
    }

    private async Task RefreshDashboardSessionAsync(string failedAccessToken, CancellationToken ct)
    {
        await _refreshLock.WaitAsync(ct);
        try
        {
            var current = Session ?? throw new ApiException("登录已过期，请重新登录。", 401);
            if (current.AuthMode != NewApiAuthMode.DashboardToken)
                throw new ApiException("登录已过期，请重新登录。", 401);
            if (!string.IsNullOrWhiteSpace(failedAccessToken) &&
                !string.IsNullOrWhiteSpace(current.AccessToken) &&
                current.AccessToken != failedAccessToken)
                return;
            if (string.IsNullOrWhiteSpace(current.RefreshCookie))
                throw new ApiException("登录已过期，请重新登录。", 401);

            using var response = await SendRefreshRequestAsync(current.RefreshCookie, ct);
            var data = await ReadAsync(response, ct);
            var newAccess = data.Text("access_token");
            if (string.IsNullOrWhiteSpace(newAccess))
                throw new ApiException("登录已过期，请重新登录。", 401);

            ct.ThrowIfCancellationRequested();
            if (!ReferenceEquals(Session, current))
                throw new OperationCanceledException("Session changed.", ct);

            var rotatedCookie = ExtractSetCookieValue(response, "new_api_refresh");
            var expiresAtUnix = data.Int64("access_expires_at");
            var expiresIn = data.Int64("expires_in");
            var expiresAt = expiresAtUnix is > 0
                ? DateTimeOffset.FromUnixTimeSeconds(expiresAtUnix.Value)
                : DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(expiresIn ?? 900, 60, 86400 * 30));

            var userEl = data.Field("user");
            var user = userEl.ValueKind == JsonValueKind.Object ? NewApiJson.ParseUserProfile(userEl, DateTimeOffset.UtcNow) : null;

            Session = current with
            {
                AccessToken = newAccess,
                AccessExpiresAt = expiresAt,
                RefreshCookie = string.IsNullOrWhiteSpace(rotatedCookie) ? current.RefreshCookie : rotatedCookie,
                UserId = user?.Id > 0 ? user.Id : current.UserId,
                Username = !string.IsNullOrWhiteSpace(user?.Username) ? user.Username : current.Username,
                DisplayName = !string.IsNullOrWhiteSpace(user?.DisplayName) ? user.DisplayName : current.DisplayName,
                Email = !string.IsNullOrWhiteSpace(user?.Email) ? user.Email : current.Email,
                Role = user is not null && user.Role != NewApiRole.Unknown ? user.Role : current.Role
            };
            SessionChanged?.Invoke(Session);
        }
        finally { _refreshLock.Release(); }
    }

    private Task<HttpResponseMessage> SendRefreshRequestAsync(string refreshCookie, CancellationToken ct)
    {
        var target = BuildSameOriginUri("api/user/auth/refresh");
        var request = new HttpRequestMessage(HttpMethod.Post, target);
        // New-API 的 SessionCookieOriginGuard 要求携带同源 Origin 头
        request.Headers.TryAddWithoutValidation("Origin", OriginHeaderValue);
        request.Headers.TryAddWithoutValidation("Cookie", $"new_api_refresh={refreshCookie}");
        return SendAndDisposeAsync(request, ct);
    }

    private Task<HttpResponseMessage> PostJsonAnonymousAsync(string path, object body, bool includeOrigin, CancellationToken ct)
    {
        var target = BuildSameOriginUri(path);
        var request = new HttpRequestMessage(HttpMethod.Post, target) { Content = JsonContent.Create(body) };
        if (includeOrigin)
            request.Headers.TryAddWithoutValidation("Origin", OriginHeaderValue);
        return SendAndDisposeAsync(request, ct);
    }

    private Uri BuildSameOriginUri(string path)
    {
        var target = new Uri(SiteOrigin, path);
        if (!NewApiDiscovery.IsSameOrigin(SiteOrigin, target))
            throw new ApiException("请求目标与当前站点不一致，已阻止发送凭据。");
        return target;
    }

    private async Task<HttpResponseMessage> SendAndDisposeAsync(HttpRequestMessage request, CancellationToken ct)
    {
        using (request)
        {
            ct.ThrowIfCancellationRequested();
            return await _http.SendAsync(request, ct);
        }
    }

    internal static string ExtractSetCookieValue(HttpResponseMessage response, string cookieName)
    {
        if (!response.Headers.TryGetValues("Set-Cookie", out var headers)) return "";
        var prefix = cookieName + "=";
        foreach (var header in headers)
        {
            if (string.IsNullOrWhiteSpace(header)) continue;
            var semi = header.IndexOf(';');
            var pair = semi >= 0 ? header[..semi].Trim() : header.Trim();
            if (!pair.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var value = pair[prefix.Length..].Trim();
            if (value.Length > 0 && !string.Equals(value, "deleted", StringComparison.OrdinalIgnoreCase))
                return value;
        }
        return "";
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
                400 => "用户名、密码或验证码格式有误，请核对后重试。",
                401 => "用户名或密码不正确，请检查后重试。",
                403 => "当前站点拒绝直接密码登录（可能开启了 Turnstile 人机验证或密码加密），请改用安全网页登录。",
                429 => "登录尝试过于频繁，请稍后再试。",
                >= 500 => "站点暂时无法响应，请稍后重试。",
                _ => $"登录失败（HTTP {status}），请稍后重试。"
            }, status);
        }
        return await ParseJsonEnvelopeAsync(response, "登录失败，请检查用户名与密码。", ct);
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
                401 => "登录已过期或凭据无效，请重新登录（若使用访问令牌直连，请核对可选用户 ID）。",
                403 => "当前账号没有查看该资源的权限。",
                404 => "当前站点版本不支持此接口或未启用该模块。",
                429 => "查询过于频繁，已延后重试。",
                >= 500 => "网站暂时无法响应，稍后会自动重试。",
                _ => $"查询失败（HTTP {status}），请稍后重试。"
            }, status, retry);
        }
        return await ParseJsonEnvelopeAsync(response, null, ct);
    }

    private static async Task<JsonElement> ParseJsonEnvelopeAsync(HttpResponseMessage response, string? fallbackError, CancellationToken ct)
    {
        try
        {
            var body = await Sub2Discovery.ReadBoundedTextAsync(response, MaxResponseBytes, ct);
            using var doc = JsonDocument.Parse(body);
            return NewApiJson.Unwrap(doc.RootElement, fallbackError).Clone();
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

    public void Dispose()
    {
        _http.Dispose();
        _refreshLock.Dispose();
    }
}
