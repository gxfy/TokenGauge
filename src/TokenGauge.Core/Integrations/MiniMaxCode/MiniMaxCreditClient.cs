using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using static TokenGauge.Core.CreditJson;

namespace TokenGauge.Core;

/// <summary>
/// MiniMax Code（中国版）积分、M Plan 套餐窗口与每日签到客户端。
/// 仅访问固定的 account.minimax.cn、agent.minimaxi.com（连接故障回退 agent.minimax.cn）及 www.minimaxi.com，
/// 不读取本机已安装客户端的凭据，不调用模型生成或付费接口。
/// </summary>
public sealed class MiniMaxCreditClient : ICreditClient
{
    internal const string AccountOrigin = "https://account.minimax.cn";
    internal const string PrimaryAgentOrigin = "https://agent.minimaxi.com";
    internal const string FallbackAgentOrigin = "https://agent.minimax.cn";
    internal const string PlatformOrigin = "https://www.minimaxi.com";
    internal const string OAuthClientId = "mcode-public";
    internal const string OAuthScope = "agent.default";
    internal const string OAuthAudience = "agent-backend";
    private const string SignSecret = "I*7Cf%WZ#S&%1RlZJ&C2";
    private const string DesktopVersion = "0.6.12";
    private const int LedgerPageSize = 20;
    private const int LedgerMaxPages = 10;

    private readonly CreditHttp _http;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private bool _pendingSessionSave;
    private CreditSession? _session;

    public CreditProvider Provider => CreditProvider.MiniMax;
    public CreditSession? Session => _session;
    public event Func<CreditSession, Task>? SessionChanged;

    public MiniMaxCreditClient(HttpMessageHandler? handler = null, TimeProvider? clock = null, TimeSpan? timeout = null)
    {
        _http = new(CreditProvider.MiniMax, handler, timeout);
        _clock = clock ?? TimeProvider.System;
    }

    public void SetSession(CreditSession? session)
    {
        _session = session?.Copy();
        _pendingSessionSave = false;
    }

    public async Task<CreditSnapshot> FetchAsync(CancellationToken ct)
    {
        var session = await EnsureFreshSessionAsync(forceRefresh: false, rejectedAccess: null, ct);
        return await WithAuthRetryAsync(session, async current =>
        {
            var (accountId, displayName) = await FetchIdentityCoreAsync(_http, current.AccessToken, _clock.GetUtcNow(), ct);
            if (!string.IsNullOrEmpty(current.AccountId) && accountId != current.AccountId)
                throw new CreditException("账号身份发生变化，请重新连接。", 401);

            var membership = await FetchMembershipAsync(current.AccessToken, accountId, ct);
            var buckets = new List<CreditBucket>();
            string? planName = null;

            if (membership.HasTokenPlan == true)
            {
                if (!string.IsNullOrWhiteSpace(membership.OpGroupId))
                {
                    var windows = await FetchPlanWindowsAsync(current.AccessToken, membership.OpGroupId, ct);
                    var title = await TryFetchPlanTitleAsync(current.AccessToken, membership.OpGroupId, ct);
                    buckets.AddRange(windows);
                    planName = title;
                }
                if (string.IsNullOrWhiteSpace(planName))
                {
                    var tier = membership.Tier;
                    var prefix = tier is not null && (tier.Equals("plus", StringComparison.OrdinalIgnoreCase) ||
                        tier.Equals("max", StringComparison.OrdinalIgnoreCase) ||
                        tier.Equals("ultra", StringComparison.OrdinalIgnoreCase)) ? "Token Plan " : "M Plan ";
                    planName = string.IsNullOrWhiteSpace(tier) ? "M Plan" : prefix + tier;
                }
            }
            else if (membership.HasTokenPlan == false)
            {
                planName = "Free";
            }

            var ledgerBuckets = await TryFetchCreditLedgerBucketsAsync(current.AccessToken, accountId, ct);
            if (ledgerBuckets.Count > 0)
            {
                buckets.AddRange(ledgerBuckets);
            }
            else if (membership.CreditBalance is { } fallbackBalance)
            {
                buckets.Add(new("credits-balance", "可用积分", fallbackBalance, null));
            }

            var (reward, rewardSummary) = await FetchCheckinStatusAsync(current.AccessToken, accountId, ct);
            var now = _clock.GetUtcNow();
            var day = CreditProviders.Day(_http.ServerTime ?? now);
            return new CreditSnapshot(accountId, displayName, planName, day, reward, buckets, now, null, rewardSummary);
        }, ct);
    }

    public async Task ClaimAsync(CreditSnapshot snapshot, CancellationToken ct)
    {
        // 领取前先按到期时间预续期；实际 POST /signin/claim 发出后绝不自动重发，防止重复领取。
        var session = await EnsureFreshSessionAsync(forceRefresh: false, rejectedAccess: null, ct);
        var uid = string.IsNullOrWhiteSpace(snapshot.AccountId) ? session.AccountId : snapshot.AccountId;
        if (!string.Equals(uid, session.AccountId, StringComparison.Ordinal))
            throw new CreditException("签到账号与当前登录不一致，请重新连接。");
        var response = await SendSignedAccountAsync(_http, HttpMethod.Post, "/minimax-cloud/api/v1/signin/claim",
            session.AccessToken, uid, rawJsonBody: "{}", isCloudEndpoint: true, extraQuery: null, _clock.GetUtcNow(), ct);
        var data = Get(response, "data");
        var claimResult = Number(data, "claim_result");
        if (claimResult is 1 or 2) return;
        var code = NumericCode(data, "claim_result");
        throw new CreditException("MiniMax Code 每日签到未获网站确认，请刷新状态核对。", businessCode: code);
    }

    internal static async Task<(string AccountId, string DisplayName)> FetchIdentityAsync(CreditHttp http, string accessToken, DateTimeOffset now, CancellationToken ct) =>
        await FetchIdentityCoreAsync(http, accessToken, now, ct);

    private static async Task<(string AccountId, string DisplayName)> FetchIdentityCoreAsync(CreditHttp http, string accessToken, DateTimeOffset now, CancellationToken ct)
    {
        var env = await SendSignedAccountAsync(http, HttpMethod.Get, "/v1/api/user/info",
            accessToken, userId: "", rawJsonBody: null, isCloudEndpoint: false, extraQuery: null, now, ct);
        var data = Get(env, "data");
        var user = FirstObject(Get(data, "userInfo"), Get(data, "user_info"), Get(env, "userInfo"), Get(env, "user_info"));
        var id = Text(user, "realUserID") ?? Text(user, "real_user_id");
        if (string.IsNullOrWhiteSpace(id) || id.Length > 256 || id.Any(char.IsControl))
            throw new CreditException("MiniMax Code 未返回可识别的账号标识。", 401);
        var name = FirstNonEmpty(user, "name", "userName", "user_name", "userEmail", "email", "userMail", "user_email") ?? "MiniMax 用户";
        return (id.Trim(), name);
    }

    private readonly record struct MembershipInfo(bool? HasTokenPlan, string? OpGroupId, string? Tier, DateTimeOffset? ExpiresAt, decimal? CreditBalance);

    private async Task<MembershipInfo> FetchMembershipAsync(string accessToken, string userId, CancellationToken ct)
    {
        MembershipInfo? workspaceInfo = null;
        string? workspaceId = null;
        try
        {
            var extra = await SendSignedAccountAsync(_http, HttpMethod.Post, "/matrix/api/v1/user/get_user_extra_info",
                accessToken, userId, rawJsonBody: "{}", isCloudEndpoint: false, extraQuery: null, _clock.GetUtcNow(), ct);
            var workspaces = Get(extra, "workspaces").ValueKind == JsonValueKind.Array
                ? Get(extra, "workspaces")
                : Get(Get(extra, "data"), "workspaces");
            foreach (var ws in Array(workspaces))
            {
                if (Number(ws, "workspace_type") != 0) continue;
                var id = Text(ws, "workspace_id");
                if (string.IsNullOrWhiteSpace(id)) continue;
                workspaceId = id;
                workspaceInfo = ParseMembership(ws);
                break;
            }
        }
        catch (CreditException ex) when (ex.StatusCode is 401 or 429) { throw; }
        catch (CreditException) { }
        catch (HttpRequestException) { }

        try
        {
            var body = workspaceId is null
                ? "{}"
                : long.TryParse(workspaceId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var numericWs)
                    ? $"{{\"workspace_id\":{numericWs}}}"
                    : $"{{\"workspace_id\":{JsonSerializer.Serialize(workspaceId)}}}";
            var memberResp = await SendSignedAccountAsync(_http, HttpMethod.Post, "/matrix/api/v1/commerce/get_membership_info",
                accessToken, userId, rawJsonBody: body, isCloudEndpoint: false, extraQuery: null, _clock.GetUtcNow(), ct);
            var member = ParseMembership(memberResp);
            if (workspaceInfo is not { } ws) return member;
            var hasPlan = ws.HasTokenPlan == true || member.HasTokenPlan == true ? true
                : ws.HasTokenPlan == false || member.HasTokenPlan == false ? false : (bool?)null;
            return new(hasPlan, member.OpGroupId ?? ws.OpGroupId, member.Tier ?? ws.Tier,
                member.ExpiresAt ?? ws.ExpiresAt, member.CreditBalance ?? ws.CreditBalance);
        }
        catch (CreditException ex) when (ex.StatusCode is 401 or 429) { throw; }
        catch (CreditException) { return workspaceInfo ?? default; }
        catch (HttpRequestException) { return workspaceInfo ?? default; }
    }

    private static MembershipInfo ParseMembership(JsonElement root)
    {
        var data = Get(root, "data");
        JsonElement Pick(string key)
        {
            var top = Get(root, key);
            return top.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null) ? top : Get(data, key);
        }
        var has = Bool(root, "has_token_plan") ?? Bool(data, "has_token_plan");
        var groupId = FirstNonEmpty(root, "op_group_id") ?? FirstNonEmpty(data, "op_group_id");
        var tier = FirstNonEmpty(root, "token_plan_tier") ?? FirstNonEmpty(data, "token_plan_tier");
        var expiresAt = Time(Pick("token_plan_expires_at"));
        var summary = FirstObject(Get(root, "op_credit_summary"), Get(data, "op_credit_summary"));
        var balance = Number(summary, "total_remaining_amount") ?? Number(Pick("opcredit_balance"));
        return new(has, groupId, tier, expiresAt, balance);
    }

    private async Task<List<CreditBucket>> FetchPlanWindowsAsync(string accessToken, string groupId, CancellationToken ct)
    {
        var headers = new Dictionary<string, string>
        {
            ["Authorization"] = "Bearer " + accessToken,
            ["X-Group-Id"] = groupId
        };
        try
        {
            var primary = await _http.SendAsync(HttpMethod.Get, new(PlatformOrigin + "/backend/account/token_plan/remains_percent"), null, headers, ct);
            if (Get(primary, "model_remains").ValueKind == JsonValueKind.Array && CheckBaseRespOptional(primary))
            {
                var parsed = ParsePlanWindows(primary);
                if (parsed.Count > 0) return parsed;
            }
        }
        catch (CreditException ex) when (ex.StatusCode is 401 or 429) { throw; }
        catch (CreditException) { }
        catch (HttpRequestException) { }

        try
        {
            var fallback = await _http.SendAsync(HttpMethod.Get, new(PlatformOrigin + "/v1/api/openplatform/coding_plan/remains"), null, headers, ct);
            CheckBaseResp(fallback, "套餐额度");
            return ParsePlanWindows(fallback);
        }
        catch (CreditException ex) when (ex.StatusCode is 401 or 429) { throw; }
        catch (CreditException) { return []; }
        catch (HttpRequestException) { return []; }
    }

    private async Task<string?> TryFetchPlanTitleAsync(string accessToken, string groupId, CancellationToken ct)
    {
        try
        {
            var headers = new Dictionary<string, string>
            {
                ["Authorization"] = "Bearer " + accessToken,
                ["X-Group-Id"] = groupId
            };
            var resp = await _http.SendAsync(HttpMethod.Get,
                new(PlatformOrigin + "/v1/api/openplatform/charge/combo/cycle_audio_resource_package?biz_line=2&cycle_type=1&resource_package_type=7"),
                null, headers, ct);
            return FirstNonEmpty(Get(resp, "current_subscribe"), "current_subscribe_title");
        }
        catch (CreditException ex) when (ex.StatusCode is not (401 or 429)) { return null; }
        catch (HttpRequestException) { return null; }
    }

    internal static List<CreditBucket> ParsePlanWindows(JsonElement body)
    {
        var buckets = new List<CreditBucket>();
        foreach (var item in Array(Get(body, "model_remains")))
        {
            var name = Text(item, "model_name")?.Trim();
            if (string.IsNullOrWhiteSpace(name)) continue;
            var intervalStatus = Number(item, "current_interval_status") ?? 0;
            var weeklyStatus = Number(item, "current_weekly_status") ?? 0;
            var intervalTotalCount = Number(item, "current_interval_total_count") ?? 0;
            var weeklyTotalCount = Number(item, "current_weekly_total_count") ?? 0;
            if (intervalStatus == 3 && weeklyStatus == 3 && intervalTotalCount == 0 && weeklyTotalCount == 0) continue;

            var isGeneral = name.Equals("general", StringComparison.OrdinalIgnoreCase);
            var weeklyBoost = Number(item, "weekly_boost_permille");
            var windows = new[]
            {
                (
                    IdSuffix: "interval",
                    IsWeek: false,
                    Status: intervalStatus,
                    RemainingPercent: Number(item, "current_interval_remaining_percent"),
                    UsedPercent: Number(item, "current_interval_used_percent"),
                    TotalPercent: Number(item, "current_interval_total_percent"),
                    UsedCount: Number(item, "current_interval_used_count"),
                    TotalCount: intervalTotalCount,
                    Start: Time(Get(item, "start_time")),
                    End: Time(Get(item, "end_time"))
                ),
                (
                    IdSuffix: "weekly",
                    IsWeek: true,
                    Status: weeklyStatus,
                    RemainingPercent: Number(item, "current_weekly_remaining_percent"),
                    UsedPercent: Number(item, "current_weekly_used_percent"),
                    TotalPercent: Number(item, "current_weekly_total_percent") ?? (weeklyBoost > 1000 ? weeklyBoost / 10m : null),
                    UsedCount: Number(item, "current_weekly_used_count"),
                    TotalCount: weeklyTotalCount,
                    Start: Time(Get(item, "weekly_start_time")),
                    End: Time(Get(item, "weekly_end_time"))
                )
            };

            foreach (var w in windows)
            {
                var hasCount = w.UsedCount is >= 0 && w.TotalCount > 0 && w.UsedCount <= w.TotalCount;
                if (w.Status is not (2 or 3) && !hasCount &&
                    w.RemainingPercent is null && w.UsedPercent is null) continue;
                var span = w.Start is { } s && w.End is { } e && e > s ? e - s : (w.IsWeek ? TimeSpan.FromDays(7) : TimeSpan.Zero);
                var spanLabel = w.IsWeek ? "7d 额度"
                    : span.TotalDays > 1 && Math.Abs(span.TotalDays - Math.Round(span.TotalDays)) < 0.01 ? $"{Math.Round(span.TotalDays):0}d 额度"
                    : span.TotalHours >= 1 && Math.Abs(span.TotalHours - Math.Round(span.TotalHours)) < 0.01 ? $"{Math.Round(span.TotalHours):0}h 额度"
                    : span > TimeSpan.Zero ? $"{Math.Floor(span.TotalMinutes):0}m 额度"
                    : "周期额度";
                var label = isGeneral ? spanLabel : $"{char.ToUpperInvariant(name[0])}{name[1..]} · {spanLabel}";
                var id = $"plan-{name.ToLowerInvariant()}-{w.IdSuffix}";

                if (w.Status == 3)
                {
                    if (isGeneral) buckets.Add(new(id, label, null, null, w.End, IsWindow: true, Unlimited: true));
                    continue;
                }

                if (hasCount)
                {
                    var remaining = w.Status == 2 ? 0m : Math.Max(0m, w.TotalCount - w.UsedCount.GetValueOrDefault());
                    buckets.Add(new(id, label, remaining, w.TotalCount, w.End, IsWindow: true, Unlimited: false, Unit: "次"));
                    continue;
                }

                var totalPct = w.TotalPercent is > 0 ? w.TotalPercent.Value : 100m;
                decimal remainingPct;
                if (w.Status == 2) remainingPct = 0m;
                else if (w.UsedPercent is { } used) remainingPct = Math.Round(Math.Clamp(totalPct - used, 0m, totalPct), 1);
                else remainingPct = Math.Round(Math.Clamp((w.RemainingPercent ?? 0m) * totalPct / 100m, 0m, totalPct), 1);

                buckets.Add(new(id, label, remainingPct, Math.Round(totalPct, 1), w.End, IsWindow: true, Unlimited: false, Unit: "%"));
            }
        }
        return buckets;
    }

    private async Task<List<CreditBucket>> TryFetchCreditLedgerBucketsAsync(string accessToken, string userId, CancellationToken ct)
    {
        try
        {
            var batches = new List<JsonElement>();
            var seenPages = new HashSet<string>(StringComparer.Ordinal);
            decimal? expectedCount = null;
            for (var page = 1; page <= LedgerMaxPages; page++)
            {
                var query = new Dictionary<string, string>
                {
                    ["page_number"] = page.ToString(CultureInfo.InvariantCulture),
                    ["page_size"] = LedgerPageSize.ToString(CultureInfo.InvariantCulture),
                    ["include_expired"] = "true"
                };
                var env = await SendSignedAccountAsync(_http, HttpMethod.Get, "/minimax-cloud/api/v1/credit/details",
                    accessToken, userId, rawJsonBody: null, isCloudEndpoint: true, extraQuery: query, _clock.GetUtcNow(), ct);
                var container = Get(env, "details").ValueKind == JsonValueKind.Array ? env : Get(env, "data");
                var details = Get(container, "details");
                var totalCount = Number(container, "total_count");
                if (details.ValueKind != JsonValueKind.Array || totalCount is not { } count ||
                    count < 0 || count > LedgerPageSize * LedgerMaxPages || count != decimal.Truncate(count) ||
                    (expectedCount is { } previous && previous != count))
                    return [];
                expectedCount = count;
                var pageItems = Array(details).ToList();
                if (pageItems.Count == 0 || pageItems.Count > LedgerPageSize ||
                    !seenPages.Add(JsonSerializer.Serialize(details))) return [];
                batches.AddRange(pageItems);
                if (batches.Count > count) return [];
                if (batches.Count == count) return AggregateLedgerBatches(batches, _clock.GetUtcNow());
            }
            return [];
        }
        catch (CreditException ex) when (ex.StatusCode is 401 or 429) { throw; }
        catch (CreditException) { return []; }
        catch (HttpRequestException) { return []; }
        catch (OverflowException) { return []; }
    }

    internal static List<CreditBucket> AggregateLedgerBatches(IEnumerable<JsonElement> batches, DateTimeOffset now)
    {
        decimal signinRem = 0, signinTotal = 0, boughtRem = 0, boughtTotal = 0;
        DateTimeOffset? signinExp = null, boughtExp = null;
        var hasSignin = false;
        var hasBought = false;
        foreach (var batch in batches)
        {
            var kind = Number(batch, "credit_type");
            if (kind is not (1 or 2)) continue;
            var granted = Number(batch, "granted_amount");
            var rem = Number(batch, "remaining_amount");
            var exp = Time(Get(batch, "expire_at_ms"));
            if (granted is null or < 0 || rem is null or < 0 || exp is null) return [];
            if (exp <= now) continue;
            var safeRem = Math.Clamp(rem.Value, 0m, granted.Value);
            if (kind == 2)
            {
                hasSignin = true;
                signinTotal += granted.Value;
                signinRem += safeRem;
                if (safeRem > 0 && (signinExp is null || exp < signinExp)) signinExp = exp;
            }
            else
            {
                hasBought = true;
                boughtTotal += granted.Value;
                boughtRem += safeRem;
                if (safeRem > 0 && (boughtExp is null || exp < boughtExp)) boughtExp = exp;
            }
        }
        var result = new List<CreditBucket>();
        if (hasSignin) result.Add(new("credits-signin", "签到积分", Math.Round(signinRem, 2), Math.Round(signinTotal, 2), signinExp));
        if (hasBought) result.Add(new("credits-purchased", "购买积分", Math.Round(boughtRem, 2), Math.Round(boughtTotal, 2), boughtExp));
        return result;
    }

    private async Task<(CreditRewardState State, string? Summary)> FetchCheckinStatusAsync(string accessToken, string userId, CancellationToken ct)
    {
        var env = await SendSignedAccountAsync(_http, HttpMethod.Get, "/minimax-cloud/api/v1/signin/status",
            accessToken, userId, rawJsonBody: null, isCloudEndpoint: true, extraQuery: null, _clock.GetUtcNow(), ct);
        return ParseCheckinPanel(env);
    }

    internal static (CreditRewardState State, string? Summary) ParseCheckinPanel(JsonElement env)
    {
        var days = Array(Get(Get(env, "data"), "days")).ToList();
        if (days.Count == 0) return (CreditRewardState.Unknown, null);
        var sorted = days.OrderBy(d => Number(d, "day_no") ?? 0).ToList();
        var todays = sorted.Where(d => Bool(d, "is_today") == true).ToList();
        if (todays.Count != 1) return (CreditRewardState.Unavailable, null);
        var today = todays[0];
        var todayIndex = sorted.FindIndex(d => Bool(d, "is_today") == true);
        var status = Number(today, "status");
        var dayNo = (int?)(Number(today, "day_no"));
        var points = Number(today, "points");
        var bonus = Number(today, "bonus_points");
        var totalPts = (points ?? 0m) + (bonus ?? 0m);

        var streak = 0;
        for (var i = todayIndex; i >= 0 && Number(sorted[i], "status") == 3; i--) streak++;

        return status switch
        {
            2 => (CreditRewardState.Available, BuildSummary(dayNo, totalPts, claimed: false, streak)),
            3 => (CreditRewardState.Claimed, BuildSummary(dayNo, totalPts, claimed: true, streak)),
            4 or 1 => (CreditRewardState.Unavailable, null),
            _ => (CreditRewardState.Unknown, null)
        };
    }

    private static string? BuildSummary(int? dayNo, decimal points, bool claimed, int streak)
    {
        var parts = new List<string>();
        if (claimed && streak > 0) parts.Add($"连续签到 {streak} 天");
        else if (dayNo is > 0) parts.Add($"本周第 {dayNo} 天");
        if (points > 0) parts.Add(claimed ? $"今日已领 +{points:0.##} 积分" : $"今日可领 +{points:0.##} 积分");
        return parts.Count > 0 ? string.Join(" · ", parts) : null;
    }

    private async Task<T> WithAuthRetryAsync<T>(CreditSession session, Func<CreditSession, Task<T>> action, CancellationToken ct)
    {
        try { return await action(session); }
        catch (CreditException ex) when (ex.StatusCode == 401 && session.RefreshToken.Length > 0)
        {
            var renewed = await EnsureFreshSessionAsync(forceRefresh: true, rejectedAccess: session.AccessToken, ct);
            return await action(renewed);
        }
    }

    private async Task<CreditSession> EnsureFreshSessionAsync(bool forceRefresh, string? rejectedAccess, CancellationToken ct)
    {
        var current = _session ?? throw new CreditException("请先连接 MiniMax Code 账号。", 401);
        var now = _clock.GetUtcNow();
        var expiring = current.ExpiresAt is { } exp && now >= exp - TimeSpan.FromMinutes(2);
        if (!forceRefresh && !expiring && !_pendingSessionSave) return current;

        await _refreshGate.WaitAsync(ct);
        try
        {
            current = _session ?? throw new CreditException("请先连接 MiniMax Code 账号。", 401);
            if (_pendingSessionSave) await SaveRotatedSessionAsync(current);
            if (rejectedAccess is not null && current.AccessToken != rejectedAccess) return current;
            if (!forceRefresh && (current.ExpiresAt is not { } latestExp || _clock.GetUtcNow() < latestExp - TimeSpan.FromMinutes(2))) return current;
            if (current.RefreshToken.Length == 0)
            {
                if (!forceRefresh && current.ExpiresAt is { } remExp && _clock.GetUtcNow() < remExp) return current;
                throw new CreditException("MiniMax Code 登录已过期，请重新连接。", 401);
            }
            var renewed = await CreditAuthentication.RefreshAsync(_http, current, ct);
            _session = renewed.Copy();
            _pendingSessionSave = true;
            await SaveRotatedSessionAsync(renewed);
            return _session;
        }
        finally { _refreshGate.Release(); }
    }

    private async Task SaveRotatedSessionAsync(CreditSession session)
    {
        if (SessionChanged is { } changed) await changed(session.Copy());
        _pendingSessionSave = false;
    }

    internal static async Task<JsonElement> SendSignedAccountAsync(CreditHttp http, HttpMethod method, string path,
        string accessToken, string userId, string? rawJsonBody, bool isCloudEndpoint,
        IReadOnlyDictionary<string, string>? extraQuery, DateTimeOffset now, CancellationToken ct)
    {
        JsonElement response;
        try
        {
            var (uri, headers) = BuildSignedRequest(PrimaryAgentOrigin, path, accessToken, userId, rawJsonBody, isCloudEndpoint, extraQuery, now);
            response = await http.SendRawJsonAsync(method, uri, rawJsonBody, headers, ct);
        }
        catch (HttpRequestException) when (method == HttpMethod.Get ||
            path is "/matrix/api/v1/user/get_user_extra_info" or "/matrix/api/v1/commerce/get_membership_info")
        {
            // 只读查询可回退一次。写入请求断线时可能已被网站处理。
            var (fallbackUri, fallbackHeaders) = BuildSignedRequest(FallbackAgentOrigin, path, accessToken, userId, rawJsonBody, isCloudEndpoint, extraQuery, now);
            response = await http.SendRawJsonAsync(method, fallbackUri, rawJsonBody, fallbackHeaders, ct);
        }
        CheckAccountEnvelope(response);
        return response;
    }

    internal static (Uri Uri, Dictionary<string, string> Headers) BuildSignedRequest(string origin, string path,
        string accessToken, string userId, string? rawJsonBody, bool isCloudEndpoint,
        IReadOnlyDictionary<string, string>? extraQuery, DateTimeOffset now)
    {
        var nowMs = now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
        var nowSec = now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var tzOffset = ((int)TimeZoneInfo.Local.GetUtcOffset(now).TotalSeconds).ToString(CultureInfo.InvariantCulture);

        var queryPairs = new List<KeyValuePair<string, string>>
        {
            new("device_platform", isCloudEndpoint ? "web" : "mcode"),
            new("biz_id", "3"),
            new("app_id", "3001"),
            new("version_code", "22201")
        };
        if (isCloudEndpoint)
        {
            queryPairs.Add(new("is_desktop", "1"));
            queryPairs.Add(new("desktop_version", DesktopVersion));
            queryPairs.Add(new("timezone_id", "Asia/Shanghai"));
        }
        if (extraQuery is not null)
        {
            foreach (var pair in extraQuery) queryPairs.Add(pair);
        }
        queryPairs.Add(new("unix", nowMs));
        queryPairs.Add(new("timezone_offset", tzOffset));
        queryPairs.Add(new("sys_language", "zh"));
        queryPairs.Add(new("lang", "zh"));
        queryPairs.Add(new("device_id", "0"));
        queryPairs.Add(new("os_name", "win32"));
        queryPairs.Add(new("browser_name", "mcode"));
        queryPairs.Add(new("user_id", string.IsNullOrWhiteSpace(userId) ? "0" : userId.Trim()));
        queryPairs.Add(new("client", "mcode"));

        var queryString = string.Join("&", queryPairs.Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value)));
        var pathAndQuery = path + "?" + queryString;
        var uri = new Uri(origin + pathAndQuery);

        var yyBody = rawJsonBody ?? "{}";
        var yy = Md5Hex($"{Uri.EscapeDataString(pathAndQuery)}_{yyBody}{Md5Hex(nowMs)}ooui");
        var xSignature = Md5Hex(rawJsonBody is null ? $"{nowSec}{SignSecret}" : $"{nowSec}{SignSecret}{rawJsonBody}");

        var headers = new Dictionary<string, string>
        {
            ["User-Agent"] = "MiniMaxCode",
            ["Authorization"] = "Bearer " + accessToken,
            ["yy"] = yy,
            ["x-timestamp"] = nowSec,
            ["x-signature"] = xSignature
        };
        return (uri, headers);
    }

    private static void CheckAccountEnvelope(JsonElement env)
    {
        var statusInfo = Get(env, "statusInfo");
        if (Number(statusInfo, "code") is { } siCode && siCode != 0)
        {
            var codeStr = NumericCode(statusInfo, "code");
            if (siCode == 1000048) throw new CreditException("MiniMax Code 登录已过期，请重新连接。", 401, businessCode: codeStr);
            throw new CreditException($"MiniMax Code 接口返回错误（网站错误码 {codeStr ?? "未知"}）。", businessCode: codeStr);
        }
        CheckBaseResp(env, "MiniMax Code");
    }

    private static bool CheckBaseRespOptional(JsonElement env)
    {
        var br = Get(env, "base_resp");
        var code = Number(br, "status_code") ?? Number(br, "code");
        return code is null or 0;
    }

    private static void CheckBaseResp(JsonElement env, string label)
    {
        var br = Get(env, "base_resp");
        var code = Number(br, "status_code") ?? Number(br, "code");
        if (code is null or 0) return;
        var codeStr = NumericCode(br, "status_code") ?? NumericCode(br, "code");
        if (code == 1004) throw new CreditException($"{label} 登录已过期，请重新连接。", 401, businessCode: codeStr);
        throw new CreditException($"{label} 请求未获网站确认（网站错误码 {codeStr ?? "未知"}）。", businessCode: codeStr);
    }

    private static string Md5Hex(string input) =>
        Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(input))).ToLowerInvariant();

    private static JsonElement FirstObject(params JsonElement[] candidates) =>
        candidates.FirstOrDefault(e => e.ValueKind == JsonValueKind.Object);

    private static string? FirstNonEmpty(JsonElement obj, params string[] keys)
    {
        foreach (var key in keys)
        {
            var text = Text(obj, key)?.Trim();
            if (!string.IsNullOrEmpty(text)) return text;
        }
        return null;
    }

    public void Dispose()
    {
        _refreshGate.Dispose();
        _http.Dispose();
    }
}
