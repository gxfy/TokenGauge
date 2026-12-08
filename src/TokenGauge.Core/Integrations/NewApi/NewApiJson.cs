using System.Text.Json;

namespace TokenGauge.Core;

public static class NewApiJson
{
    public static JsonElement Unwrap(JsonElement root, string? fallbackError = null)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new ApiException("站点返回了无法识别的数据。");
        var success = root.Field("success");
        if (success.ValueKind == JsonValueKind.False)
        {
            var rawMsg = root.Text("message");
            throw new ApiException(MapFriendlyBusinessError(rawMsg, fallbackError ?? "站点返回了错误，请稍后重试。"));
        }
        if (success.ValueKind == JsonValueKind.True)
            return root.Field("data");
        return root;
    }

    public static NewApiLoginResult ParseLoginResult(
        JsonElement data,
        string siteId,
        Uri origin,
        string siteName,
        string siteVersion,
        string refreshCookie,
        string sessionCookie,
        DateTimeOffset now)
    {
        if (data.ValueKind != JsonValueKind.Object)
            throw new ApiException("登录响应格式无效。");

        // 新版登录验证挑战（2FA / Passkey）
        if (data.Bool("require_verification") || data.Bool("require_2fa") || data.Bool("requires_2fa"))
        {
            var flowToken = data.Text("flow_token");
            if (string.IsNullOrWhiteSpace(flowToken)) flowToken = data.Text("temp_token");
            var methods = new List<string>();
            var supports2fa = false;
            var methodsEl = data.Field("methods");
            if (methodsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var m in methodsEl.EnumerateArray())
                {
                    if (m.ValueKind == JsonValueKind.Object)
                    {
                        var method = m.Text("method");
                        var available = m.Field("available").ValueKind != JsonValueKind.False;
                        if (!string.IsNullOrWhiteSpace(method))
                        {
                            methods.Add(method);
                            if (available && string.Equals(method, "twofa", StringComparison.OrdinalIgnoreCase))
                                supports2fa = true;
                        }
                    }
                    else if (m.ValueKind == JsonValueKind.String && m.GetString() is { Length: > 0 } str)
                    {
                        methods.Add(str);
                        if (string.Equals(str, "twofa", StringComparison.OrdinalIgnoreCase)) supports2fa = true;
                    }
                }
            }
            if (methods.Count == 0 && (data.Bool("require_2fa") || data.Bool("requires_2fa")))
            {
                methods.Add("twofa");
                supports2fa = true;
            }
            return new NewApiLoginResult(true, flowToken, supports2fa, methods, null, null);
        }

        // 新版 Dashboard Token 会话（Bearer access_token + HttpOnly new_api_refresh）
        var accessToken = data.Text("access_token");
        if (!string.IsNullOrWhiteSpace(accessToken))
        {
            var expiresAtUnix = data.Int64("access_expires_at");
            var expiresIn = data.Int64("expires_in");
            var expiresAt = expiresAtUnix is > 0
                ? DateTimeOffset.FromUnixTimeSeconds(expiresAtUnix.Value)
                : now.AddSeconds(Math.Clamp(expiresIn ?? 900, 60, 86400 * 30));
            var userEl = data.Field("user");
            var user = userEl.ValueKind == JsonValueKind.Object ? ParseUserProfile(userEl, now) : null;
            var session = new NewApiSiteSession(
                siteId,
                origin.ToString(),
                siteName,
                siteVersion,
                NewApiAuthMode.DashboardToken,
                accessToken,
                expiresAt,
                refreshCookie,
                "",
                user?.Id ?? 0,
                user?.Username ?? "",
                user?.DisplayName ?? "",
                user?.Email ?? "",
                user?.Role ?? NewApiRole.Unknown);
            return new NewApiLoginResult(false, "", false, [], session, user);
        }

        // 经典 New-API（Cookie session + data 直接为用户对象）
        if (!string.IsNullOrWhiteSpace(sessionCookie))
        {
            var user = data.Int32("id") is > 0 ? ParseUserProfile(data, now) : null;
            var session = new NewApiSiteSession(
                siteId,
                origin.ToString(),
                siteName,
                siteVersion,
                NewApiAuthMode.SessionCookie,
                "",
                null,
                "",
                sessionCookie,
                user?.Id ?? 0,
                user?.Username ?? "",
                user?.DisplayName ?? "",
                user?.Email ?? "",
                user?.Role ?? NewApiRole.Unknown);
            return new NewApiLoginResult(false, "", false, [], session, user);
        }

        throw new ApiException("登录失败，站点未返回有效令牌或会话 Cookie。");
    }

    public static NewApiUserProfile ParseUserProfile(JsonElement data, DateTimeOffset now)
    {
        if (data.ValueKind != JsonValueKind.Object)
            throw new ApiException("用户信息格式无效。");
        return new NewApiUserProfile(
            data.Int32("id") ?? 0,
            data.Text("username"),
            data.Text("display_name"),
            data.Text("email"),
            NewApiFormatting.ParseRole(data.Int32("role") ?? 0),
            data.Int32("status") ?? 0,
            data.Text("group"),
            data.Int64("quota") ?? 0,
            data.Int64("used_quota") ?? 0,
            data.Int32("request_count") ?? 0,
            data.Int64("aff_quota") ?? 0,
            now);
    }

    public static NewApiChannelItem ParseChannel(JsonElement item, NewApiCurrencyConfig currency)
    {
        // 只读提取展示字段，严禁读取上游渠道 key
        var info = item.Field("channel_info");
        var isMultiKey = info.ValueKind == JsonValueKind.Object && info.Bool("is_multi_key");
        var multiKeySize = info.ValueKind == JsonValueKind.Object ? (info.Int32("multi_key_size") ?? 0) : 0;
        return new NewApiChannelItem(
            item.Int32("id") ?? 0,
            item.Int32("type") ?? 0,
            item.Text("name"),
            item.Int32("status") ?? 0,
            item.Text("group"),
            item.Int32("response_time") ?? 0,
            item.Int64("test_time") ?? 0,
            item.Number("balance") ?? 0d,
            item.Int64("balance_updated_time") ?? 0,
            item.Int64("used_quota") ?? 0,
            item.Int64("priority") ?? 0,
            item.Int32("weight") ?? 0,
            item.Text("tag"),
            item.Text("models"),
            item.Text("remark"),
            isMultiKey,
            multiKeySize,
            currency);
    }

    public static NewApiUserItem ParseAdminUser(JsonElement item, NewApiCurrencyConfig currency)
    {
        return new NewApiUserItem(
            item.Int32("id") ?? 0,
            item.Text("username"),
            item.Text("display_name"),
            item.Text("email"),
            NewApiFormatting.ParseRole(item.Int32("role") ?? 0),
            item.Int32("status") ?? 0,
            item.Text("group"),
            item.Int64("quota") ?? 0,
            item.Int64("used_quota") ?? 0,
            item.Int32("request_count") ?? 0,
            currency);
    }

    public static NewApiTokenItem ParseToken(JsonElement item, NewApiCurrencyConfig currency)
    {
        var rawKey = item.Text("key");
        return new NewApiTokenItem(
            item.Int32("id") ?? 0,
            item.Text("name"),
            rawKey,
            NewApiFormatting.MaskTokenKey(rawKey),
            item.Int32("status") ?? 0,
            item.Int64("remain_quota") ?? 0,
            item.Int64("used_quota") ?? 0,
            item.Bool("unlimited_quota"),
            item.Int64("expired_time") ?? -1,
            item.Int64("accessed_time") ?? 0,
            item.Text("group"),
            item.Bool("model_limits_enabled"),
            item.Text("model_limits"),
            currency);
    }

    public static IReadOnlyList<NewApiSubscriptionItem> ParseSelfSubscriptions(
        JsonElement data,
        IReadOnlyDictionary<int, string>? planTitles,
        NewApiCurrencyConfig currency)
    {
        if (data.ValueKind != JsonValueKind.Object) return [];
        var array = data.Field("all_subscriptions");
        if (array.ValueKind != JsonValueKind.Array || array.GetArrayLength() == 0)
            array = data.Field("subscriptions");
        if (array.ValueKind != JsonValueKind.Array) return [];

        var list = new List<NewApiSubscriptionItem>();
        foreach (var entry in array.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object) continue;
            var sub = entry.Field("subscription");
            if (sub.ValueKind != JsonValueKind.Object) sub = entry;
            var planEl = entry.Field("plan");
            var planId = sub.Int32("plan_id") ?? planEl.Int32("id") ?? 0;
            var title = planEl.Text("title");
            if (string.IsNullOrWhiteSpace(title) && planTitles is not null && planTitles.TryGetValue(planId, out var mapped))
                title = mapped;

            list.Add(new NewApiSubscriptionItem(
                sub.Int32("id") ?? 0,
                planId,
                title,
                sub.Int64("amount_total") ?? 0,
                sub.Int64("amount_used") ?? 0,
                sub.Int64("start_time") ?? 0,
                sub.Int64("end_time") ?? 0,
                sub.Int64("next_reset_time") ?? 0,
                sub.Text("status"),
                sub.Text("upgrade_group"),
                sub.Bool("allow_wallet_overflow"),
                currency));
        }
        return list;
    }

    public static Dictionary<int, string> ParseSubscriptionPlanTitles(JsonElement data)
    {
        var map = new Dictionary<int, string>();
        if (data.ValueKind != JsonValueKind.Array) return map;
        foreach (var entry in data.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object) continue;
            var plan = entry.Field("plan");
            if (plan.ValueKind != JsonValueKind.Object) plan = entry;
            var id = plan.Int32("id") ?? 0;
            var title = plan.Text("title");
            if (id > 0 && !string.IsNullOrWhiteSpace(title))
                map[id] = title;
        }
        return map;
    }

    public static NewApiQuotaSummary ParseQuotaDataSummary(JsonElement data, DateTimeOffset now, NewApiCurrencyConfig currency)
    {
        if (data.ValueKind != JsonValueKind.Array)
            return new NewApiQuotaSummary(0, 0, 0, [], now, currency);

        long totalQuota = 0;
        long totalTokens = 0;
        long totalRequests = 0;
        var byModel = new Dictionary<string, (long Quota, long Tokens, long Count)>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in data.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object) continue;
            var model = entry.Text("model_name");
            if (string.IsNullOrWhiteSpace(model)) model = "未知模型";
            var quota = entry.Int64("quota") ?? 0;
            var tokens = entry.Int64("token_used") ?? 0;
            var count = entry.Int64("count") ?? 0;
            totalQuota += quota;
            totalTokens += tokens;
            totalRequests += count;
            if (byModel.TryGetValue(model, out var prev))
                byModel[model] = (prev.Quota + quota, prev.Tokens + tokens, prev.Count + count);
            else
                byModel[model] = (quota, tokens, count);
        }

        var top = byModel
            .OrderByDescending(kv => kv.Value.Quota)
            .ThenByDescending(kv => kv.Value.Count)
            .Take(8)
            .Select(kv => new NewApiModelAggregate(kv.Key, kv.Value.Quota, kv.Value.Tokens, kv.Value.Count, currency))
            .ToArray();

        return new NewApiQuotaSummary(totalQuota, totalTokens, totalRequests, top, now, currency);
    }

    public static IReadOnlyList<NewApiGroupItem> ParseGroups(JsonElement data)
    {
        var list = new List<NewApiGroupItem>();
        if (data.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in data.EnumerateArray())
            {
                if (entry.ValueKind == JsonValueKind.String && entry.GetString() is { Length: > 0 } name)
                    list.Add(new NewApiGroupItem(name, 0, ""));
            }
            return list;
        }

        if (data.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in data.EnumerateObject())
            {
                if (prop.Value.ValueKind == JsonValueKind.Object)
                {
                    var ratio = prop.Value.Number("ratio") ?? 0d;
                    var desc = prop.Value.Text("desc");
                    if (string.IsNullOrWhiteSpace(desc)) desc = prop.Value.Text("description");
                    list.Add(new NewApiGroupItem(prop.Name, ratio, desc));
                }
                else if (prop.Value.ValueKind == JsonValueKind.Number && prop.Value.TryGetDouble(out var ratioNum))
                {
                    list.Add(new NewApiGroupItem(prop.Name, ratioNum, ""));
                }
            }
        }
        return list.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    public static NewApiLogItem ParseLog(JsonElement item, NewApiCurrencyConfig currency)
    {
        return new NewApiLogItem(
            item.Int64("id") ?? 0,
            item.Int64("created_at") ?? 0,
            item.Int32("type") ?? 0,
            item.Text("content"),
            item.Text("username"),
            item.Text("token_name"),
            item.Text("model_name"),
            item.Int64("quota") ?? 0,
            item.Int32("prompt_tokens") ?? 0,
            item.Int32("completion_tokens") ?? 0,
            item.Int32("use_time") ?? 0,
            item.Bool("is_stream"),
            item.Int32("channel") ?? 0,
            item.Text("channel_name"),
            item.Text("group"),
            currency);
    }

    public static NewApiCheckinStatus ParseCheckinStatus(JsonElement data, DateTimeOffset now, NewApiCurrencyConfig currency)
    {
        if (data.ValueKind != JsonValueKind.Object)
            throw new ApiException("签到状态数据格式无效。");
        var stats = data.Field("stats");
        var enabled = data.Field("enabled").ValueKind;
        var checkedIn = stats.Field("checked_in_today");
        if (enabled is not (JsonValueKind.True or JsonValueKind.False) ||
            (enabled == JsonValueKind.True && checkedIn.ValueKind is not (JsonValueKind.True or JsonValueKind.False)))
            throw new ApiException("站点没有返回明确的签到状态，请稍后重试。");
        var records = new List<NewApiCheckinRecord>();
        var recordsEl = stats.Field("records");
        if (recordsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var rec in recordsEl.EnumerateArray())
            {
                if (rec.ValueKind != JsonValueKind.Object) continue;
                var date = rec.Text("checkin_date");
                if (!NewApiFormatting.IsBusinessDate(date)) continue;
                records.Add(new NewApiCheckinRecord(date, rec.Int64("quota_awarded") ?? 0));
            }
        }
        return new NewApiCheckinStatus(
            enabled == JsonValueKind.True,
            data.Int64("min_quota") ?? 0,
            data.Int64("max_quota") ?? 0,
            stats.Bool("checked_in_today"),
            stats.Int32("checkin_count") ?? records.Count,
            stats.Int32("total_checkins") ?? stats.Int32("checkin_count") ?? records.Count,
            stats.Int64("total_quota") ?? 0,
            records,
            now,
            currency);
    }

    public static NewApiCheckinResult ParseCheckinResult(JsonElement data)
    {
        var date = data.Text("checkin_date");
        var awarded = data.Int64("quota_awarded");
        if (!NewApiFormatting.IsBusinessDate(date) || awarded is null or < 0)
            throw new ApiException("站点没有返回完整的签到结果，请刷新核对。");
        return new NewApiCheckinResult(date, awarded.Value);
    }

    public static NewApiPagedResult<T> ParsePaged<T>(JsonElement data, Func<JsonElement, T> parser, int fallbackPage, int fallbackPageSize)
    {
        if (data.ValueKind == JsonValueKind.Array)
        {
            var direct = data.EnumerateArray().Select(parser).ToArray();
            return new NewApiPagedResult<T>(direct, direct.Length, fallbackPage, Math.Max(fallbackPageSize, direct.Length));
        }
        var itemsEl = data.Field("items");
        if (itemsEl.ValueKind != JsonValueKind.Array)
            return new NewApiPagedResult<T>([], 0, fallbackPage, fallbackPageSize);
        var items = itemsEl.EnumerateArray().Select(parser).ToArray();
        var total = data.Int32("total") ?? items.Length;
        var page = data.Int32("page") ?? fallbackPage;
        var pageSize = data.Int32("page_size") ?? fallbackPageSize;
        return new NewApiPagedResult<T>(items, Math.Max(total, items.Length), Math.Max(1, page), Math.Max(1, pageSize));
    }

    private static string MapFriendlyBusinessError(string rawMessage, string fallback)
    {
        if (string.IsNullOrWhiteSpace(rawMessage)) return fallback;
        var lower = rawMessage.Trim().ToLowerInvariant();
        if (lower.Contains("already checked in") || lower.Contains("已签到")) return "今日已签到。";
        if (lower.Contains("check-in feature is not enabled") || lower.Contains("未启用签到")) return "当前站点未开启每日签到。";
        if (lower.Contains("turnstile")) return "当前站点开启了 Turnstile 人机验证，请改用安全网页登录或在网页端操作。";
        if (lower.Contains("password login has been disabled")) return "站点管理员已关闭密码登录，请改用安全网页登录或访问令牌。";
        if (lower.Contains("incorrect") || lower.Contains("banned") || lower.Contains("用户名或密码")) return "用户名或密码不正确，或账号已被禁用。";
        if (lower.Contains("permission") || lower.Contains("无权") || lower.Contains("unauthorized")) return "当前账号没有执行该操作的权限。";
        if (lower.Contains("two-factor") || lower.Contains("2fa") || lower.Contains("验证码")) return "两步验证码无效或已过期，请核对后重试。";
        return fallback;
    }
}
