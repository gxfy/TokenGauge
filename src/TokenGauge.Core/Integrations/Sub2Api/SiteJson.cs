using System.Globalization;
using System.Text.Json;

namespace TokenGauge.Core;

public sealed class ApiException(string message, int? statusCode = null, TimeSpan? retryAfter = null) : Exception(message)
{
    public int? StatusCode { get; } = statusCode;
    public TimeSpan? RetryAfter { get; } = retryAfter;
    public bool RequiresLogin => StatusCode is 401;
}

public static class SiteJson
{
    public static JsonElement Field(this JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var value) ? value : default;
    public static string Text(this JsonElement e, string name) => e.Field(name) is var v && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    public static double? Number(this JsonElement e, string name)
    {
        var value = e.Field(name);
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var n) && double.IsFinite(n)) return n;
        return null;
    }
    public static decimal? Decimal(this JsonElement e, string name)
    {
        var value = e.Field(name);
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDecimal(out var d)) return d;
        if (value.ValueKind == JsonValueKind.String && decimal.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)) return parsed;
        return null;
    }
    public static long? Int64(this JsonElement e, string name)
    {
        var value = e.Field(name);
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var n)) return n;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var d) && double.IsFinite(d) && Math.Truncate(d) == d && d is >= long.MinValue and <= long.MaxValue) return (long)d;
        return null;
    }
    public static int? Int32(this JsonElement e, string name) =>
        e.Int64(name) is { } n and >= int.MinValue and <= int.MaxValue ? (int)n : null;
    public static bool Bool(this JsonElement e, string name) => e.Field(name).ValueKind == JsonValueKind.True;
    public static DateTimeOffset? Timestamp(this JsonElement e, string name)
    {
        var raw = e.Text(name);
        return !string.IsNullOrWhiteSpace(raw) && DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : null;
    }

    public static JsonElement Unwrap(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) throw new ApiException("网站返回了无法识别的数据。");
        var code = root.Field("code");
        if (code.ValueKind != JsonValueKind.Undefined)
        {
            if (code.ValueKind != JsonValueKind.Number || !code.TryGetInt32(out var n) || n != 0) throw new ApiException("网站返回了错误，请稍后重试。");
            return root.Field("data");
        }
        return root;
    }

    public static AccountUsage ParseUsage(JsonElement data, DateTimeOffset now)
    {
        if (data.ValueKind != JsonValueKind.Object) throw new ApiException("额度数据格式已变化，请检查网站接口。");
        var error = data.Text("error");
        return new(ParseWindow(data.Field("five_hour")), ParseWindow(data.Field("seven_day")),
            string.IsNullOrWhiteSpace(error) ? null : "网站未能取得该账号的完整额度。", now);
    }

    public static AccountInfo ParseAccount(JsonElement item)
    {
        var idValue = item.Field("id");
        if (idValue.ValueKind != JsonValueKind.Number || !idValue.TryGetInt64(out var id) || id <= 0) throw new ApiException("账号 ID 无效。");
        int? Integer(string name) => item.Number(name) is { } n && n >= 0 && n <= int.MaxValue && Math.Truncate(n) == n ? (int)n : null;
        var groups = item.Field("groups");
        return new(id, item.Text("name"), item.Text("platform"), item.Text("type"), item.Text("status"),
            Integer("current_concurrency"), Integer("concurrency"), item.Field("credentials").Text("plan_type"),
            groups.ValueKind == JsonValueKind.Array ? string.Join(" / ", groups.EnumerateArray().Select(g => g.Text("name")).Where(s => !string.IsNullOrWhiteSpace(s))) : "");
    }

    public static Sub2LoginResult ParseLoginResult(JsonElement data, DateTimeOffset now)
    {
        if (data.ValueKind != JsonValueKind.Object) throw new ApiException("登录响应格式无效。");
        if (data.Bool("requires_2fa"))
        {
            var temp = data.Text("temp_token");
            if (string.IsNullOrWhiteSpace(temp)) throw new ApiException("站点要求两步验证，但未返回临时验证令牌。");
            return new Sub2LoginResult(true, temp, data.Text("user_email_masked"), null, null);
        }
        var access = data.Text("access_token");
        if (string.IsNullOrWhiteSpace(access)) throw new ApiException("登录失败，站点未返回有效访问令牌。");
        var refresh = data.Text("refresh_token");
        var expiresIn = data.Number("expires_in") ?? 3600;
        var tokens = new SessionTokens(access, refresh, now.AddSeconds(Math.Clamp(expiresIn, 60, 86400 * 30)));
        var userElement = data.Field("user");
        var user = userElement.ValueKind == JsonValueKind.Object ? ParseUserProfile(userElement, now) : null;
        return new Sub2LoginResult(false, "", "", tokens, user);
    }

    public static Sub2UserProfile ParseUserProfile(JsonElement data, DateTimeOffset now)
    {
        if (data.ValueKind != JsonValueKind.Object) throw new ApiException("用户信息格式无效。");
        return new Sub2UserProfile(
            data.Int64("id") ?? 0,
            data.Text("username"),
            data.Text("email"),
            Sub2Formatting.ParseRole(data.Text("role")),
            data.Decimal("balance"),
            data.Decimal("frozen_balance"),
            data.Int32("concurrency"),
            data.Int32("rpm_limit"),
            data.Text("status"),
            data.Text("run_mode"),
            now);
    }

    public static Sub2UserDashboardStats ParseUserDashboardStats(JsonElement data, DateTimeOffset now)
    {
        if (data.ValueKind != JsonValueKind.Object) throw new ApiException("个人统计数据格式无效。");
        return new Sub2UserDashboardStats(
            data.Int32("total_api_keys") ?? 0,
            data.Int32("active_api_keys") ?? 0,
            data.Int64("today_requests") ?? 0,
            data.Int64("today_tokens") ?? 0,
            data.Decimal("today_actual_cost") ?? 0m,
            data.Int64("total_requests") ?? 0,
            data.Int64("total_tokens") ?? 0,
            data.Decimal("total_actual_cost") ?? 0m,
            data.Number("rpm") ?? 0,
            data.Number("tpm") ?? 0,
            data.Number("average_duration_ms") ?? 0,
            now);
    }

    public static Sub2ApiKeyItem ParseApiKey(JsonElement item)
    {
        var fullKey = item.Text("key");
        var groupName = item.Field("group").Text("name");
        return new Sub2ApiKeyItem(
            item.Int64("id") ?? 0,
            item.Text("name"),
            fullKey,
            Sub2Formatting.MaskApiKey(fullKey),
            groupName,
            item.Text("status"),
            item.Decimal("quota") ?? 0m,
            item.Decimal("quota_used") ?? 0m,
            item.Int32("current_concurrency") ?? 0,
            item.Decimal("rate_limit_5h") ?? 0m,
            item.Decimal("usage_5h") ?? 0m,
            item.Timestamp("reset_5h_at"),
            item.Decimal("rate_limit_1d") ?? 0m,
            item.Decimal("usage_1d") ?? 0m,
            item.Timestamp("reset_1d_at"),
            item.Decimal("rate_limit_7d") ?? 0m,
            item.Decimal("usage_7d") ?? 0m,
            item.Timestamp("reset_7d_at"),
            item.Timestamp("last_used_at"),
            item.Timestamp("expires_at"));
    }

    public static Sub2SubscriptionItem ParseSubscription(JsonElement item, IReadOnlyDictionary<long, Sub2SubscriptionProgressData>? progressMap = null)
    {
        var id = item.Int64("id") ?? 0;
        var user = item.Field("user");
        var group = item.Field("group");
        var expires = item.Timestamp("expires_at");
        Sub2SubscriptionProgressData? progress = null;
        if (progressMap is not null && id > 0) progressMap.TryGetValue(id, out progress);

        var daysRemaining = progress?.DaysRemaining;
        if (daysRemaining is null && expires is { } exp)
            daysRemaining = (int)Math.Max(0, Math.Ceiling((exp - DateTimeOffset.UtcNow).TotalDays));

        return new Sub2SubscriptionItem(
            id,
            item.Int64("user_id") ?? user.Int64("id") ?? 0,
            user.Text("username"),
            user.Text("email"),
            item.Int64("group_id") ?? group.Int64("id") ?? 0,
            group.Text("name") is { Length: > 0 } gn ? gn : item.Text("group_name"),
            group.Text("platform"),
            item.Text("status"),
            item.Timestamp("starts_at"),
            expires ?? progress?.ExpiresAt,
            daysRemaining,
            item.Decimal("daily_usage_usd") ?? 0m,
            item.Decimal("weekly_usage_usd") ?? 0m,
            item.Decimal("monthly_usage_usd") ?? 0m,
            progress?.Daily ?? BuildWindowFromLimit(item.Decimal("daily_usage_usd") ?? 0m, group.Decimal("daily_limit_usd")),
            progress?.Weekly ?? BuildWindowFromLimit(item.Decimal("weekly_usage_usd") ?? 0m, group.Decimal("weekly_limit_usd")),
            progress?.Monthly ?? BuildWindowFromLimit(item.Decimal("monthly_usage_usd") ?? 0m, group.Decimal("monthly_limit_usd")));
    }

    public static Sub2SubscriptionProgressData ParseSubscriptionProgress(JsonElement item)
    {
        return new Sub2SubscriptionProgressData(
            item.Int64("subscription_id") ?? 0,
            ParseSubscriptionWindow(item.Field("daily")),
            ParseSubscriptionWindow(item.Field("weekly")),
            ParseSubscriptionWindow(item.Field("monthly")),
            item.Timestamp("expires_at"),
            item.Int32("days_remaining"));
    }

    public static Sub2UsageLogItem ParseUsageLog(JsonElement item)
    {
        return new Sub2UsageLogItem(
            item.Int64("id") ?? 0,
            item.Text("model"),
            item.Text("response_model"),
            item.Int64("input_tokens") ?? 0,
            item.Int64("output_tokens") ?? 0,
            item.Int64("cache_creation_tokens") ?? 0,
            item.Int64("cache_read_tokens") ?? 0,
            item.Decimal("actual_cost") ?? 0m,
            item.Decimal("total_cost") ?? 0m,
            item.Number("rate_multiplier") ?? 1.0,
            item.Int32("duration_ms"),
            item.Int32("first_token_ms"),
            item.Bool("stream"),
            item.Timestamp("created_at"));
    }

    public static Sub2AdminDashboardStats ParseAdminDashboardStats(JsonElement data, DateTimeOffset now)
    {
        if (data.ValueKind != JsonValueKind.Object) throw new ApiException("管理员统计数据格式无效。");
        return new Sub2AdminDashboardStats(
            data.Int64("total_users") ?? 0,
            data.Int64("today_new_users") ?? 0,
            data.Int64("active_users") ?? 0,
            data.Int64("total_api_keys") ?? 0,
            data.Int64("active_api_keys") ?? 0,
            data.Int64("total_accounts") ?? 0,
            data.Int64("normal_accounts") ?? 0,
            data.Int64("error_accounts") ?? 0,
            data.Int64("ratelimit_accounts") ?? 0,
            data.Int64("overload_accounts") ?? 0,
            data.Int64("today_requests") ?? 0,
            data.Int64("today_tokens") ?? 0,
            data.Decimal("today_actual_cost") ?? 0m,
            data.Decimal("today_account_cost") ?? 0m,
            data.Int64("total_requests") ?? 0,
            data.Decimal("total_actual_cost") ?? 0m,
            data.Number("rpm") ?? 0,
            data.Number("tpm") ?? 0,
            data.Number("average_duration_ms") ?? 0,
            data.Int64("uptime") ?? 0,
            now);
    }

    public static Sub2AdminUserItem ParseAdminUser(JsonElement item)
    {
        return new Sub2AdminUserItem(
            item.Int64("id") ?? 0,
            item.Text("username"),
            item.Text("email"),
            Sub2Formatting.ParseRole(item.Text("role")),
            item.Text("status"),
            item.Decimal("balance") ?? 0m,
            item.Decimal("frozen_balance") ?? 0m,
            item.Int32("current_concurrency"),
            item.Int32("concurrency"),
            item.Int32("rpm_limit"),
            item.Timestamp("last_active_at") ?? item.Timestamp("last_used_at"),
            item.Text("notes"));
    }

    public static Sub2AdminGroupItem ParseAdminGroup(JsonElement item)
    {
        return new Sub2AdminGroupItem(
            item.Int64("id") ?? 0,
            item.Text("name"),
            item.Text("description"),
            item.Text("platform"),
            item.Number("rate_multiplier") ?? 1.0,
            item.Text("subscription_type"),
            item.Bool("is_exclusive"),
            item.Text("status"),
            item.Int32("rpm_limit"),
            item.Decimal("daily_limit_usd"),
            item.Decimal("weekly_limit_usd"),
            item.Decimal("monthly_limit_usd"),
            item.Int32("account_count"));
    }

    public static Sub2PagedResult<T> ParsePaged<T>(JsonElement data, Func<JsonElement, T> parser, int fallbackPage, int fallbackPageSize)
    {
        if (data.ValueKind == JsonValueKind.Array)
        {
            var direct = data.EnumerateArray().Select(parser).ToArray();
            return new Sub2PagedResult<T>(direct, direct.Length, fallbackPage, Math.Max(fallbackPageSize, direct.Length));
        }
        var itemsEl = data.Field("items");
        if (itemsEl.ValueKind != JsonValueKind.Array)
            return new Sub2PagedResult<T>([], 0, fallbackPage, fallbackPageSize);
        var items = itemsEl.EnumerateArray().Select(parser).ToArray();
        var total = data.Int32("total") ?? items.Length;
        var page = data.Int32("page") ?? fallbackPage;
        var pageSize = data.Int32("page_size") ?? fallbackPageSize;
        return new Sub2PagedResult<T>(items, Math.Max(total, items.Length), Math.Max(1, page), Math.Max(1, pageSize));
    }

    private static QuotaWindow? ParseWindow(JsonElement data)
    {
        var used = data.Number("utilization");
        // A missing or invalid window is unknown; it must never become 100% remaining.
        if (used is null || used < 0 || used > 100) return null;
        DateTimeOffset? reset = DateTimeOffset.TryParse(data.Text("resets_at"), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : null;
        return new(used.Value, reset);
    }

    private static Sub2SubscriptionWindow? ParseSubscriptionWindow(JsonElement data)
    {
        if (data.ValueKind != JsonValueKind.Object) return null;
        var used = data.Decimal("used") ?? 0m;
        var limit = data.Decimal("limit");
        var pct = data.Number("percentage") ?? (limit is > 0 ? (double)(used / limit.Value) * 100d : 0d);
        return new Sub2SubscriptionWindow(used, limit, pct, data.Int64("reset_in_seconds"));
    }

    private static Sub2SubscriptionWindow? BuildWindowFromLimit(decimal used, decimal? limit)
    {
        if (limit is null or <= 0) return null;
        return new Sub2SubscriptionWindow(used, limit, Math.Clamp((double)(used / limit.Value) * 100d, 0, 100), null);
    }
}

public sealed record Sub2SubscriptionProgressData(
    long SubscriptionId,
    Sub2SubscriptionWindow? Daily,
    Sub2SubscriptionWindow? Weekly,
    Sub2SubscriptionWindow? Monthly,
    DateTimeOffset? ExpiresAt,
    int? DaysRemaining);
