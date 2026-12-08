using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static TokenGauge.Core.CreditJson;

namespace TokenGauge.Core;

public sealed class CreditAuthentication(CreditProvider provider, HttpMessageHandler? handler = null) : IDisposable
{
    private readonly CreditHttp _http = new(provider, handler);
    private readonly string _attempt = Guid.NewGuid().ToString("N");
    private readonly string _verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
    private TcpListener? _listener;
    private CreditIdentity? _identity;
    private string? _state;
    private string? _deviceCode;
    private bool _pollByUserCode;
    private TimeSpan _pollInterval = TimeSpan.FromSeconds(3);
    private DateTimeOffset _nextPollAt = DateTimeOffset.MinValue;
    private DateTimeOffset _expires;
    public CreditProvider Provider { get; } = provider;
    public Uri? Callback { get; private set; }
    public string? UserCode { get; private set; }
    public async Task<Uri> BeginAsync(CreditIdentity? identity, CancellationToken ct)
    {
        _expires = DateTimeOffset.UtcNow.AddMinutes(5);
        if (Provider == CreditProvider.Doubao) return new("https://www.doubao.com/chat/");
        if (Provider == CreditProvider.MiniMax)
        {
            var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(_verifier)));
            var (status, body) = await _http.SendOAuthFormAsync(
                new(MiniMaxCreditClient.AccountOrigin + "/oauth2/device/code"),
                new Dictionary<string, string>
                {
                    ["client_id"] = MiniMaxCreditClient.OAuthClientId,
                    ["scope"] = MiniMaxCreditClient.OAuthScope,
                    ["audience"] = MiniMaxCreditClient.OAuthAudience,
                    ["code_challenge"] = challenge,
                    ["code_challenge_method"] = "S256"
                }, ct);
            if (status is < 200 or >= 300 || !string.IsNullOrWhiteSpace(Text(body, "error")))
                throw new CreditException("MiniMax Code 设备授权初始化失败，请稍后重试。", status);
            var userCode = Text(body, "user_code")?.Trim();
            var deviceCode = Text(body, "device_code")?.Trim();
            var expiredIn = Number(body, "expired_in");
            var byUser = string.IsNullOrWhiteSpace(deviceCode) && !string.IsNullOrWhiteSpace(userCode) && expiredIn is > 0;
            var rawUri = Text(body, "verification_uri_complete")?.Trim() ?? Text(body, "verification_uri")?.Trim() ?? Text(body, "verification_url")?.Trim();
            if (string.IsNullOrWhiteSpace(userCode) || (!byUser && string.IsNullOrWhiteSpace(deviceCode)) ||
                !Uri.TryCreate(rawUri, UriKind.Absolute, out var verifyUri) || !CreditOrigins.Allowed(Provider, verifyUri))
                throw new CreditException("MiniMax Code 授权地址无法识别，请稍后重试。");
            var expiresSeconds = Number(body, "expires_in") is { } sec and > 0 ? (double)sec
                : expiredIn is { } exp and > 0 ? (exp < 1_000_000_000_000m ? (double)exp : Math.Max(30, ((double)exp - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) / 1000.0))
                : 300.0;
            var rawInterval = Number(body, "interval");
            var intervalSeconds = rawInterval is { } iv and > 0 ? (byUser ? (double)iv / 1000.0 : (double)iv) : 3.0;
            UserCode = userCode;
            _deviceCode = byUser ? userCode : deviceCode;
            _pollByUserCode = byUser;
            _pollInterval = TimeSpan.FromSeconds(Math.Clamp(intervalSeconds, 2, 30));
            _nextPollAt = DateTimeOffset.UtcNow.Add(_pollInterval);
            _expires = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(expiresSeconds, 30, 900));
            return verifyUri;
        }
        if (Provider == CreditProvider.WorkBuddy)
        {
            var data = Envelope(await _http.SendAsync(HttpMethod.Post, new("https://www.codebuddy.cn/v2/plugin/auth/state?platform=workbuddy"), new { }, null, ct));
            _state = Id(data, "state");
            _expires = DateTimeOffset.UtcNow.AddSeconds(60);
            var uri = new Uri(Text(data, "authUrl") ?? Text(data, "auth_url") ?? Text(data, "url") ?? "https://www.codebuddy.cn/login?state=" + Uri.EscapeDataString(_state));
            if (!CreditOrigins.Allowed(Provider, uri)) throw new CreditException("登录地址无法识别，请稍后再试。");
            return uri;
        }
        _identity = identity ?? throw new CreditException("本机登录身份尚未准备好。"); _identity.Validate();
        _listener = new(IPAddress.Loopback, 0); _listener.Start();
        // 授权页仅接受 /authorize；随机预留端口和 PKCE 共同绑定本次授权。
        Callback = new($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/authorize");
        var loginHost = await GetTraeLoginHostAsync(ct);
        var device = TraeDeviceInfo.Current();
        var values = new Dictionary<string, string>
        {
            ["login_version"] = "1", ["auth_from"] = "trae", ["login_channel"] = "native_ide", ["plugin_version"] = "local", ["auth_type"] = "local",
            ["client_id"] = identity.ClientId, ["redirect"] = "0", ["login_trace_id"] = _attempt, ["auth_callback_url"] = Callback.AbsoluteUri,
            ["machine_id"] = identity.MachineId, ["device_id"] = identity.DeviceId, ["x_device_id"] = identity.DeviceId, ["x_machine_id"] = identity.MachineId,
            ["x_device_brand"] = device.Model, ["x_device_type"] = device.OsName, ["x_os_version"] = device.OsVersion,
            ["x_app_version"] = identity.AppVersion, ["x_app_type"] = "stable", ["x_env"] = "production",
            ["code_challenge"] = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(_verifier))), ["code_challenge_method"] = "S256"
        };
        return new(loginHost.TrimEnd('/') + "/authorization?" + string.Join("&", values.Select(v => Uri.EscapeDataString(v.Key) + "=" + Uri.EscapeDataString(v.Value))));
    }
    public bool IsCallback(Uri uri) => Callback is { } c && uri.Scheme == c.Scheme && uri.Host == c.Host && uri.Port == c.Port && uri.AbsolutePath == c.AbsolutePath && uri.UserInfo.Length == 0;
    public async Task<CreditSession?> PollAsync(CancellationToken ct)
    {
        EnsureActive();
        if (Provider == CreditProvider.MiniMax)
        {
            if (_deviceCode is null || DateTimeOffset.UtcNow < _nextPollAt) return null;
            var form = new Dictionary<string, string>
            {
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
                [_pollByUserCode ? "user_code" : "device_code"] = _deviceCode,
                ["client_id"] = MiniMaxCreditClient.OAuthClientId,
                ["code_verifier"] = _verifier
            };
            var (status, body) = await _http.SendOAuthFormAsync(new(MiniMaxCreditClient.AccountOrigin + "/oauth2/token"), form, ct);
            var signal = (Text(body, "error") ?? Text(body, "status") ?? "").Trim().ToLowerInvariant();
            if (signal is "authorization_pending" or "pending")
            {
                _nextPollAt = DateTimeOffset.UtcNow.Add(_pollInterval);
                return null;
            }
            if (signal == "slow_down")
            {
                _pollInterval = TimeSpan.FromSeconds(Math.Min(30, _pollInterval.TotalSeconds + 5));
                _nextPollAt = DateTimeOffset.UtcNow.Add(_pollInterval);
                return null;
            }
            if (signal is "access_denied" or "denied") throw new CreditException("MiniMax Code 授权已被拒绝，请重新连接。");
            if (signal is "expired_token" or "expired") throw new CreditException("设备授权码已过期，请关闭窗口后重新连接。");
            if (status is < 200 or >= 300) throw new CreditException($"MiniMax Code 授权失败（HTTP {status}），请重试。", status);
            var access = Text(body, "access_token")?.Trim() ?? "";
            var refresh = Text(body, "refresh_token")?.Trim() ?? "";
            var expiresIn = Number(body, "expires_in");
            if (access.Length == 0 || expiresIn is not (> 0 and < 31536000))
                throw new CreditException("MiniMax Code 未返回有效访问令牌，请重新连接。");
            var now = DateTimeOffset.UtcNow;
            var (accountId, displayName) = await MiniMaxCreditClient.FetchIdentityAsync(_http, access, now, ct);
            var session = new CreditSession
            {
                Provider = CreditProvider.MiniMax,
                AccountId = accountId,
                Name = displayName,
                AccessToken = access,
                RefreshToken = refresh,
                ExpiresAt = now.AddSeconds((double)expiresIn.Value),
                Domain = "agent.minimaxi.com"
            };
            session.Validate(Provider);
            EnsureActive();
            return session;
        }
        if (Provider != CreditProvider.WorkBuddy || _state is null) return null;
        var q = "?state=" + Uri.EscapeDataString(_state);
        var root = await _http.SendAsync(HttpMethod.Get, new("https://www.codebuddy.cn/v2/plugin/auth/token" + q), null, null, ct);
        var data = Get(root, "data");
        if (Number(root, "code") is not (0 or 200) || string.IsNullOrWhiteSpace(Text(data, "accessToken") ?? Text(data, "access_token"))) return null;
        var s = WorkBuddySession(data);
        var profile = Envelope(await _http.SendAsync(HttpMethod.Get, new("https://www.codebuddy.cn/v2/plugin/login/account" + q), null, WorkBuddyHeaders(s), ct));
        if (Text(profile, "domain") is { Length: > 0 } domain && !CreditOrigins.WorkBuddyHosts.Contains(domain)) throw new CreditException("登录账号来源无法识别，请使用国内版账号。");
        s.AccountId = Id(profile, "uid", "id", "userId"); s.Name = Text(profile, "nickname") ?? Text(profile, "name") ?? "WorkBuddy 用户";
        s.EnterpriseId = Text(profile, "enterpriseId") ?? "";
        s.Validate(Provider); EnsureActive(); return s;
    }
    public async Task<CreditSession> CompleteTraeAsync(Uri callback, CancellationToken ct)
    {
        EnsureActive();
        if (!IsCallback(callback) || Provider != CreditProvider.Trae || _identity is null) throw new CreditException("登录回调不匹配，请重新连接。");
        var pairs = callback.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Split('=', 2))
            .GroupBy(p => Uri.UnescapeDataString(p[0])).ToDictionary(g => g.Key, g => g.Select(p => p.Length == 2 ? Uri.UnescapeDataString(p[1].Replace('+', ' ')) : "").ToArray());
        var directToken = FirstQueryValue(pairs, "accessToken", "access_token", "token", "cloudide_token", "cloudideToken");
        var directRefresh = FirstQueryValue(pairs, "refreshToken", "refresh_token");
        if (pairs.TryGetValue("userJwt", out var jwtValues) || pairs.TryGetValue("user_jwt", out jwtValues))
        {
            foreach (var value in jwtValues)
            {
                if (!TryParseJson(value, out var jwt)) { directToken ??= value; continue; }
                directToken ??= FirstJsonText(jwt, "Token", "token", "AccessToken", "access_token", "CloudideToken", "cloudide_token");
                directRefresh ??= FirstJsonText(jwt, "RefreshToken", "refreshToken", "refresh_token");
            }
        }
        var codes = new List<string>();
        foreach (var key in new[] { "code", "authCode", "auth_code" }) if (pairs.TryGetValue(key, out var values)) codes.AddRange(values);
        if (pairs.TryGetValue("isRedirect", out var redirects) && redirects.Any(v => v == "false")) throw new CreditException("网站未完成本次授权，请重新连接。");
        if (pairs.TryGetValue("authCodeInfo", out var encoded) || pairs.TryGetValue("auth_code_info", out encoded)) foreach (var value in encoded)
        { try { using var doc = JsonDocument.Parse(value); codes.Add(Text(doc.RootElement, "AuthCode") ?? ""); } catch (JsonException) { throw new CreditException("登录回调格式无法识别，请重新登录。"); } }
        JsonElement token = default;
        if (directToken is null)
        {
            if (codes.ToArray() is not [var authorizationCode] || string.IsNullOrWhiteSpace(authorizationCode) || authorizationCode.Length > 4096 || authorizationCode.Any(char.IsControl))
                throw new CreditException("登录未返回有效授权码或令牌，请重新连接。");
            try
            {
                // 公开客户端为每次授权码换码生成新的设备密钥；成功后的会话会保存这对密钥供续期使用。
                _identity.RotateKeyPair();
                token = await TraeExchangeAsync(_http, new { ClientID = _identity.ClientId, AuthCode = authorizationCode, CodeVerifier = _verifier,
                    DeviceInfo = DeviceInfo(_identity), IDEVersion = _identity.AppVersion }, "", ct);
            }
            catch (CreditException ex)
            {
                throw new CreditException("TRAE 授权码兑换：" + ex.Message, ex.StatusCode, ex.RetryAfter);
            }
        }
        var access = directToken ?? FirstJsonText(token, "Token", "token", "AccessToken", "access_token") ?? throw new CreditException("登录未返回有效令牌。");
        JsonElement profile;
        try
        {
            // v3 GetUserInfo 属于 CloudIDE 认证接口，须使用 x-cloudide-token，不共用 v2 积分/签到的 Cloud-IDE-JWT 请求头。
            profile = await _http.SendAsync(HttpMethod.Post, new(CreditOrigins.Origin(Provider), "/cloudide/api/v3/trae/GetUserInfo"),
                new { ReqSource = "IDE", IDEVersion = _identity.AppVersion, GetUIDFusionInfo = true },
                new Dictionary<string, string> { ["x-cloudide-token"] = access }, ct);
        }
        catch (CreditException ex)
        {
            throw new CreditException("TRAE 用户信息读取：" + ex.Message, ex.StatusCode, ex.RetryAfter);
        }
        var result = Get(profile, "Result");
        var s = new CreditSession { Provider = Provider, AccountId = Id(result, "UserID"), Name = Text(result, "ScreenName") ?? "TRAE 用户",
            AccessToken = access, RefreshToken = directRefresh ?? FirstJsonText(token, "RefreshToken", "refreshToken", "refresh_token") ?? "",
            ExpiresAt = Time(Get(token, "TokenExpireAt")), Identity = _identity, DeviceId = _identity.DeviceId };
        s.Validate(Provider); EnsureActive(); return s;
    }
    public async Task<CreditSession> CompleteDoubaoAsync(string cookie, string deviceId, string webId, CancellationToken ct)
    {
        EnsureActive();
        if (Provider != CreditProvider.Doubao || cookie.Length == 0 || cookie.Length > 32768 || cookie.Any(char.IsControl)) throw new CreditException("尚未检测到本站登录状态。");
        var root = await _http.SendAsync(HttpMethod.Get, new("https://www.doubao.com/passport/account/info/v2/?account_sdk_source=web&sdk_version=2.2.5&aid=582478&real_aid=582478&device_platform=web&samantha_web=1&use-olympus-account=1"), null,
            new Dictionary<string, string> { ["Cookie"] = cookie, ["Agw-Js-Conv"] = "str", ["Referer"] = "https://www.doubao.com/" }, ct);
        if (Text(root, "message") != "success") throw new CreditException("请先在网页内完成豆包登录。", 401);
        var data = Get(root, "data");
        var s = new CreditSession { Provider = Provider, AccountId = Id(data, "user_id_str"), Name = Text(data, "name") ?? "豆包用户", Cookie = cookie, DeviceId = deviceId, WebId = webId };
        s.Validate(Provider); EnsureActive(); return s;
    }
    private void EnsureActive()
    { if (DateTimeOffset.UtcNow >= _expires) throw new CreditException("本次登录已超时，请关闭窗口后重新连接。"); }
    internal static Dictionary<string, string> WorkBuddyHeaders(CreditSession s)
    {
        var headers = new Dictionary<string, string> { ["Authorization"] = "Bearer " + s.AccessToken, ["X-Domain"] = s.Domain };
        if (s.AccountId.Length > 0) headers["X-User-Id"] = s.AccountId;
        if (s.EnterpriseId.Length > 0) { headers["X-Enterprise-Id"] = s.EnterpriseId; headers["X-Tenant-Id"] = s.EnterpriseId; }
        return headers;
    }
    private static CreditSession WorkBuddySession(JsonElement auth, CreditSession? original = null)
    {
        var s = original?.Copy() ?? new CreditSession { Provider = CreditProvider.WorkBuddy };
        s.AccessToken = Text(auth, "accessToken") ?? Text(auth, "access_token") ?? "";
        s.RefreshToken = Text(auth, "refreshToken") ?? Text(auth, "refresh_token") ?? s.RefreshToken;
        s.Domain = Text(auth, "domain") ?? (s.Domain.Length > 0 ? s.Domain : "www.codebuddy.cn");
        if (s.Domain.Length == 0) s.Domain = "www.codebuddy.cn";
        if (!CreditOrigins.WorkBuddyHosts.Contains(s.Domain)) throw new CreditException("登录来源无法识别。");
        s.ExpiresAt = Time(Get(auth, "expiresAt")) ?? Time(Get(auth, "expires_at")) ??
            ((Number(auth, "expiresIn") ?? Number(auth, "expires_in")) is { } seconds && seconds is > 0 and < 31536000 ? DateTimeOffset.UtcNow.AddSeconds((double)seconds) : null);
        return s;
    }
    internal static async Task<CreditSession> RefreshAsync(CreditHttp http, CreditSession session, CancellationToken ct)
    {
        if (session.RefreshToken.Length == 0) throw new CreditException("登录已过期，请重新连接。", 401);
        if (session.Provider == CreditProvider.MiniMax)
        {
            var (status, body) = await http.SendOAuthFormAsync(
                new(MiniMaxCreditClient.AccountOrigin + "/oauth2/token"),
                new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token",
                    ["refresh_token"] = session.RefreshToken,
                    ["client_id"] = MiniMaxCreditClient.OAuthClientId,
                    ["scope"] = MiniMaxCreditClient.OAuthScope,
                    ["audience"] = MiniMaxCreditClient.OAuthAudience
                }, ct);
            var err = Text(body, "error")?.Trim().ToLowerInvariant();
            if (status == 400 && err == "invalid_grant")
                throw new CreditException("MiniMax Code 登录已失效，请重新连接。", 401);
            if (status is < 200 or >= 300 || !string.IsNullOrEmpty(err))
                throw new CreditException($"MiniMax Code 令牌续期失败（HTTP {status}），请稍后刷新。");
            var access = Text(body, "access_token")?.Trim() ?? "";
            var expiresIn = Number(body, "expires_in");
            if (access.Length == 0 || expiresIn is not (> 0 and < 31536000))
                throw new CreditException("MiniMax Code 令牌续期未返回有效令牌。");
            var renewed = session.Copy();
            renewed.AccessToken = access;
            renewed.RefreshToken = Text(body, "refresh_token")?.Trim() is { Length: > 0 } nextRefresh ? nextRefresh : session.RefreshToken;
            renewed.ExpiresAt = DateTimeOffset.UtcNow.AddSeconds((double)expiresIn.Value);
            renewed.Validate(session.Provider);
            return renewed;
        }
        if (session.Provider == CreditProvider.WorkBuddy)
        {
            var headers = WorkBuddyHeaders(session); headers["X-Refresh-Token"] = session.RefreshToken; headers["X-Auth-Refresh-Source"] = "plugin";
            var data = Envelope(await http.SendAsync(HttpMethod.Post, new("https://www.codebuddy.cn/v2/plugin/auth/token/refresh"), new { }, headers, ct));
            var renewed = WorkBuddySession(data, session); renewed.Validate(session.Provider); return renewed;
        }
        if (session.Provider != CreditProvider.Trae || session.Identity is not { } identity) throw new CreditException("请重新登录。", 401);
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds(); var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        using var key = ECDsa.Create(); key.ImportFromPem(identity.PrivateKey);
        var text = $"POST\n/trae/api/v3/oauth/ExchangeToken\n{identity.ClientId}\n{session.RefreshToken}\n{now}\n{nonce}";
        var signature = Convert.ToBase64String(key.SignData(Encoding.UTF8.GetBytes(text), HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence));
        var token = await TraeRefreshAsync(http, new { ClientID = identity.ClientId, ClientSecret = "-", RefreshToken = session.RefreshToken,
            DeviceInfo = DeviceInfo(identity), DeviceProof = new { Signature = signature, Timestamp = now, Nonce = nonce }, IDEVersion = identity.AppVersion }, session.AccessToken, ct);
        var result = session.Copy(); result.AccessToken = Text(token, "Token") ?? throw new CreditException("登录续期未返回有效令牌。"); result.RefreshToken = Text(token, "RefreshToken") ?? session.RefreshToken;
        result.ExpiresAt = Time(Get(token, "TokenExpireAt")); result.Validate(session.Provider); return result;
    }
    private static object DeviceInfo(CreditIdentity identity)
    {
        var device = TraeDeviceInfo.Current();
        return new { DeviceID = identity.DeviceId, MachineID = identity.MachineId,
            PlatformCode = "IDE_PC", DeviceType = "PC", DeviceName = Environment.MachineName, DeviceModel = device.Model,
            DeviceBrand = device.Manufacturer, DeviceCPU = device.CpuBrand,
            ClientVersion = identity.AppVersion, DevicePublicKey = identity.PublicKey, OSInfo = device.OsName,
            OSVersion = device.OsVersion };
    }
    private async Task<string> GetTraeLoginHostAsync(CancellationToken ct)
    {
        var root = await _http.SendAsync(HttpMethod.Post, new("https://api.trae.cn/cloudide/api/v3/trae/GetLoginGuidance"),
            new { loginTraceID = _attempt, login_trace_id = _attempt }, null, ct);
        var host = FirstJsonText(Get(root, "Result"), "LoginHost", "loginHost", "LoginURL", "loginUrl")
            ?? FirstJsonText(Get(root, "result"), "LoginHost", "loginHost", "LoginURL", "loginUrl")
            ?? FirstJsonText(Get(root, "data"), "LoginHost", "loginHost", "LoginURL", "loginUrl")
            ?? FirstJsonText(root, "LoginHost", "loginHost", "LoginURL", "loginUrl");
        if (string.IsNullOrWhiteSpace(host)) return "https://www.trae.cn";
        if (!Uri.TryCreate(host, UriKind.Absolute, out var uri)) uri = new("https://" + host.TrimStart('/'));
        if (uri.Scheme != "https" || uri.UserInfo.Length > 0 || uri.Port != 443 ||
            (!CreditOrigins.TraeHosts.Contains(uri.Host) && !string.Equals(uri.Host, "www.trae.cn", StringComparison.OrdinalIgnoreCase)))
            return "https://www.trae.cn";
        return uri.GetLeftPart(UriPartial.Authority);
    }
    private static async Task<JsonElement> TraeExchangeAsync(CreditHttp http, object body, string token, CancellationToken ct)
    {
        var root = await http.SendAsync(HttpMethod.Post, new(CreditOrigins.Origin(CreditProvider.Trae), "/trae/api/v3/oauth/ExchangeToken"), body,
            new Dictionary<string, string> { ["x-cloudide-token"] = token }, ct);
        var result = Get(root, "Result");
        if (Text(result, "Token") is null) throw new CreditException("授权未完成或账号体系已变化，请重新登录。", 401);
        return result;
    }
    private static async Task<JsonElement> TraeRefreshAsync(CreditHttp http, object body, string token, CancellationToken ct)
    {
        var root = await http.SendAsync(HttpMethod.Post, new("https://api.trae.com.cn/cloudide/api/v3/trae/oauth/ExchangeToken"), body,
            new Dictionary<string, string> { ["x-cloudide-token"] = "", ["Authorization"] = "Cloud-IDE-JWT " + token }, ct);
        var result = Get(root, "Result");
        if (Text(result, "Token") is null) throw new CreditException("登录续期未返回有效令牌。", 401);
        return result;
    }
    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    private static string? FirstQueryValue(Dictionary<string, string[]> pairs, params string[] keys) =>
        keys.SelectMany(key => pairs.TryGetValue(key, out var values) ? values : []).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
    private static string? FirstJsonText(JsonElement value, params string[] keys) => keys.Select(key => Text(value, key)).FirstOrDefault(text => !string.IsNullOrWhiteSpace(text));
    private static bool TryParseJson(string value, out JsonElement result)
    {
        try { using var document = JsonDocument.Parse(value); result = document.RootElement.Clone(); return true; }
        catch (JsonException) { result = default; return false; }
    }
    public void Dispose() { _listener?.Stop(); _http.Dispose(); }
}
