using System.Globalization;

namespace TokenGauge.Core;

public enum MonitorKind
{
    Sub2,
    NewApi,
    Trae = 4,
    WorkBuddy,
    Doubao,
    MiniMax
}

public enum Sub2Role
{
    Unknown,
    User,
    Admin
}

public enum Sub2SubTab
{
    Accounts,
    Users,
    Groups,
    Subscriptions,
    ApiKeys,
    MySubscriptions,
    Usage
}

public sealed record Sub2ApiEndpoint(
    string Label,
    string Url,
    bool IsDefault,
    string Description = "");

public sealed record Sub2PublicSiteInfo(
    Uri Origin,
    string SiteName,
    string SiteSubtitle,
    string Version,
    string ServerTimezone,
    bool BackendModeEnabled,
    bool SubscriptionEnabled,
    bool PaymentBalanceDisabled,
    bool TotpEnabled,
    bool PasskeyEnabled,
    bool TurnstileEnabled,
    bool TencentCaptchaEnabled,
    bool AliyunCaptchaEnabled,
    bool HasOAuthProviders,
    string ApiBaseUrl = "",
    IReadOnlyList<Sub2ApiEndpoint>? CustomEndpoints = null)
{
    public bool RequiresCaptcha => TurnstileEnabled || TencentCaptchaEnabled || AliyunCaptchaEnabled;
    public string DisplayTitle => string.IsNullOrWhiteSpace(SiteName) ? Origin.Host : SiteName.Trim();
    public string EffectiveApiBaseUrl => !string.IsNullOrWhiteSpace(ApiBaseUrl) ? ApiBaseUrl.Trim() : Origin.ToString();
}

public sealed record Sub2SiteSession(
    string SiteId,
    string Origin,
    string SiteName,
    string SiteVersion,
    SessionTokens? Tokens,
    long UserId = 0,
    string Email = "",
    string Username = "",
    Sub2Role Role = Sub2Role.Unknown,
    string? ScopedAccessKey = null,
    long? ScopedAccountId = null,
    long[]? ScopedAccountIds = null);

public static class Sub2ScopedTargets
{
    public const int MaxAccounts = 20;

    public static bool TryParse(string? text, out long[] ids)
    {
        ids = [];
        if (string.IsNullOrWhiteSpace(text)) return false;
        var values = new HashSet<long>();
        var ordered = new List<long>();
        foreach (var part in text.Split([';', '；', '，', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!long.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0) return false;
            if (!values.Add(id)) continue;
            if (ordered.Count == MaxAccounts) return false;
            ordered.Add(id);
        }
        ids = ordered.ToArray();
        return ids.Length > 0;
    }

    public static bool TryRestore(long[]? saved, long? legacy, out long[] ids)
    {
        ids = [];
        var targets = saved ?? (legacy is { } id ? [id] : []);
        if (targets.Length is 0 or > MaxAccounts || targets.Any(id => id <= 0) ||
            targets.Distinct().Count() != targets.Length || (legacy is { } old && (targets.Length != 1 || targets[0] != old)))
            return false;
        ids = [.. targets];
        return true;
    }
}

public sealed record Sub2LoginResult(
    bool RequiresTwoFactor,
    string TempToken,
    string MaskedEmail,
    SessionTokens? Tokens,
    Sub2UserProfile? User);

public sealed record Sub2UserProfile(
    long Id,
    string Username,
    string Email,
    Sub2Role Role,
    decimal? Balance,
    decimal? FrozenBalance,
    int? Concurrency,
    int? RpmLimit,
    string Status,
    string RunMode,
    DateTimeOffset FetchedAt)
{
    public string DisplayIdentity => !string.IsNullOrWhiteSpace(Email) ? Email :
        !string.IsNullOrWhiteSpace(Username) ? Username : $"用户 #{Id}";
}

public sealed record Sub2UserDashboardStats(
    int TotalApiKeys,
    int ActiveApiKeys,
    long TodayRequests,
    long TodayTokens,
    decimal TodayActualCost,
    long TotalRequests,
    long TotalTokens,
    decimal TotalActualCost,
    double Rpm,
    double Tpm,
    double AverageDurationMs,
    DateTimeOffset FetchedAt);

public sealed record Sub2ApiKeyItem(
    long Id,
    string Name,
    string FullKey,
    string MaskedKey,
    string GroupName,
    string Status,
    decimal Quota,
    decimal QuotaUsed,
    int CurrentConcurrency,
    decimal RateLimit5h,
    decimal Usage5h,
    DateTimeOffset? Reset5hAt,
    decimal RateLimit1d,
    decimal Usage1d,
    DateTimeOffset? Reset1dAt,
    decimal RateLimit7d,
    decimal Usage7d,
    DateTimeOffset? Reset7dAt,
    DateTimeOffset? LastUsedAt,
    DateTimeOffset? ExpiresAt)
{
    public bool HasQuotaLimit => Quota > 0;
    public double QuotaUsedPercent => Quota > 0 ? Math.Clamp((double)(QuotaUsed / Quota) * 100d, 0, 100) : 0;
    public bool IsExpiringSoon => ExpiresAt is { } exp && exp > DateTimeOffset.UtcNow && exp <= DateTimeOffset.UtcNow.AddDays(7);
    public bool IsAttentionNeeded => Status is "quota_exhausted" or "expired" || IsExpiringSoon;
    public string StatusText => Status switch
    {
        "active" => "正常",
        "inactive" => "已停用",
        "expired" => "已过期",
        "quota_exhausted" => "额度耗尽",
        "" => "未知",
        _ => Status
    };
    public string GroupLabel => string.IsNullOrWhiteSpace(GroupName) ? "未绑分组" : GroupName;
    public string QuotaText => Quota > 0
        ? $"{Sub2Formatting.FormatUsdCompact(QuotaUsed)} / {Sub2Formatting.FormatUsdCompact(Quota)}"
        : "无限额";
    public string RateWindowsText
    {
        get
        {
            var parts = new List<string>();
            if (RateLimit5h > 0) parts.Add($"5h {Sub2Formatting.FormatUsdCompact(Usage5h)}/{Sub2Formatting.FormatUsdCompact(RateLimit5h)}");
            if (RateLimit1d > 0) parts.Add($"1d {Sub2Formatting.FormatUsdCompact(Usage1d)}/{Sub2Formatting.FormatUsdCompact(RateLimit1d)}");
            if (RateLimit7d > 0) parts.Add($"7d {Sub2Formatting.FormatUsdCompact(Usage7d)}/{Sub2Formatting.FormatUsdCompact(RateLimit7d)}");
            return parts.Count > 0 ? string.Join(" · ", parts) : "无周期限流";
        }
    }
    public string LastUsedText => LastUsedAt is { } t ? "最近使用 " + t.ToLocalTime().ToString("MM-dd HH:mm") : "尚未使用";
    public string ExpiresText => ExpiresAt is { } e ? "到期 " + e.ToLocalTime().ToString("yyyy-MM-dd") : "长期有效";
    public bool CanCopyKey => !string.IsNullOrWhiteSpace(FullKey);
}

public sealed record Sub2SubscriptionWindow(
    decimal Used,
    decimal? Limit,
    double Percentage,
    long? ResetInSeconds)
{
    public double ClampedUsedPercent => Math.Clamp(Percentage, 0, 100);
    public double RemainingPercent => Math.Clamp(100 - ClampedUsedPercent, 0, 100);
    public string UsedText => Limit is > 0
        ? $"${Used.ToString("0.##", CultureInfo.InvariantCulture)} / ${Limit.Value.ToString("0.##", CultureInfo.InvariantCulture)}"
        : $"${Used.ToString("0.##", CultureInfo.InvariantCulture)}";
    public string UsedPercentText => Limit is > 0 ? $"已用 {ClampedUsedPercent:0.#}%" : "无上限";
    public string ResetText => ResetInSeconds is > 0 ? Sub2Formatting.FormatDurationSeconds(ResetInSeconds.Value) + "后重置" : "";
}

public sealed record Sub2SubscriptionItem(
    long Id,
    long UserId,
    string UserName,
    string UserEmail,
    long GroupId,
    string GroupName,
    string GroupPlatform,
    string Status,
    DateTimeOffset? StartsAt,
    DateTimeOffset? ExpiresAt,
    int? DaysRemaining,
    decimal DailyUsageUsd,
    decimal WeeklyUsageUsd,
    decimal MonthlyUsageUsd,
    Sub2SubscriptionWindow? Daily,
    Sub2SubscriptionWindow? Weekly,
    Sub2SubscriptionWindow? Monthly)
{
    public double? TightestRemainingPercent
    {
        get
        {
            var candidates = new[] { Daily, Weekly, Monthly }
                .Where(w => w is not null && w.Limit is > 0)
                .Select(w => w!.RemainingPercent)
                .ToArray();
            return candidates.Length > 0 ? candidates.Min() : null;
        }
    }

    public bool IsAttentionNeeded =>
        Status == "active" && (
            (DaysRemaining is >= 0 and <= 3) ||
            (Daily?.Limit is > 0 && Daily.ClampedUsedPercent >= 85) ||
            (Weekly?.Limit is > 0 && Weekly.ClampedUsedPercent >= 85) ||
            (Monthly?.Limit is > 0 && Monthly.ClampedUsedPercent >= 85));
    public string PlatformText => Sub2Formatting.PlatformLabel(GroupPlatform);
    public string StatusText => Status switch
    {
        "active" => "生效中",
        "expired" => "已过期",
        "revoked" => "已撤销",
        "" => "未知",
        _ => Status
    };
    public string UserIdentityText => !string.IsNullOrWhiteSpace(UserEmail) ? UserEmail :
        !string.IsNullOrWhiteSpace(UserName) ? UserName : $"用户 #{UserId}";
    public string DaysRemainingText => DaysRemaining is { } d
        ? (d <= 0 ? "今日到期" : $"剩余 {d} 天")
        : ExpiresAt is { } e ? "到期 " + e.ToLocalTime().ToString("yyyy-MM-dd") : "长期有效";
    public bool HasDailyLimit => Daily?.Limit is > 0;
    public bool HasWeeklyLimit => Weekly?.Limit is > 0;
    public bool HasMonthlyLimit => Monthly?.Limit is > 0;
    public string UsageSummaryText => $"日 {Sub2Formatting.FormatUsdCompact(DailyUsageUsd)} · 周 {Sub2Formatting.FormatUsdCompact(WeeklyUsageUsd)} · 月 {Sub2Formatting.FormatUsdCompact(MonthlyUsageUsd)}";
    public string PrimaryRemainSummary => TightestRemainingPercent is { } pct ? $"最紧窗口剩 {pct:0.#}%" : "无窗口上限";
}

public sealed record Sub2UsageLogItem(
    long Id,
    string Model,
    string ResponseModel,
    long InputTokens,
    long OutputTokens,
    long CacheCreationTokens,
    long CacheReadTokens,
    decimal ActualCost,
    decimal TotalCost,
    double RateMultiplier,
    int? DurationMs,
    int? FirstTokenMs,
    bool Stream,
    DateTimeOffset? CreatedAt)
{
    public long TotalTokens => InputTokens + OutputTokens + CacheCreationTokens + CacheReadTokens;
    public string TimeText => CreatedAt is { } t ? t.ToLocalTime().ToString("MM-dd HH:mm:ss") : "—";
    public string TokensBreakdownText => $"入 {Sub2Formatting.FormatTokens(InputTokens)} · 出 {Sub2Formatting.FormatTokens(OutputTokens)}" +
        (CacheReadTokens > 0 ? $" · 缓存读 {Sub2Formatting.FormatTokens(CacheReadTokens)}" : "");
    public string TotalTokensText => Sub2Formatting.FormatTokens(TotalTokens);
    public string CostText => Sub2Formatting.FormatUsdCompact(ActualCost);
    public string MultiplierText => $"{RateMultiplier:0.##}x";
    public string DurationText => DurationMs is > 0
        ? (DurationMs >= 1000 ? $"{DurationMs.Value / 1000d:0.1}s" : $"{DurationMs.Value}ms")
        : "—";
    public string TtftText => FirstTokenMs is > 0 ? $"TTFT {FirstTokenMs.Value}ms" : "";
    public string StreamText => Stream ? "流式" : "非流式";
}

public sealed record Sub2AdminDashboardStats(
    long TotalUsers,
    long TodayNewUsers,
    long ActiveUsers,
    long TotalApiKeys,
    long ActiveApiKeys,
    long TotalAccounts,
    long NormalAccounts,
    long ErrorAccounts,
    long RateLimitAccounts,
    long OverloadAccounts,
    long TodayRequests,
    long TodayTokens,
    decimal TodayActualCost,
    decimal TodayAccountCost,
    long TotalRequests,
    decimal TotalActualCost,
    double Rpm,
    double Tpm,
    double AverageDurationMs,
    long UptimeSeconds,
    DateTimeOffset FetchedAt)
{
    public long ProblemAccounts => ErrorAccounts + RateLimitAccounts + OverloadAccounts;
}

public sealed record Sub2AdminUserItem(
    long Id,
    string Username,
    string Email,
    Sub2Role Role,
    string Status,
    decimal Balance,
    decimal FrozenBalance,
    int? CurrentConcurrency,
    int? Concurrency,
    int? RpmLimit,
    DateTimeOffset? LastActiveAt,
    string Notes)
{
    public string DisplayNameText => string.IsNullOrWhiteSpace(Username) ? Email : Username;
    public string RoleText => Role == Sub2Role.Admin ? "管理员" : "普通用户";
    public string StatusText => Status switch { "active" => "正常", "disabled" => "已禁用", "" => "未知", _ => Status };
    public string BalanceText => Sub2Formatting.FormatUsd(Balance);
    public string FrozenText => FrozenBalance > 0 ? $"冻结 {Sub2Formatting.FormatUsd(FrozenBalance)}" : "";
    public string ConcurrencyText => $"{CurrentConcurrency?.ToString() ?? "—"} / {Concurrency?.ToString() ?? "—"}";
    public string RpmText => RpmLimit is > 0 ? $"{RpmLimit} RPM" : "不限";
    public string LastActiveText => LastActiveAt is { } t ? t.ToLocalTime().ToString("MM-dd HH:mm") : "—";
}

public sealed record Sub2AdminGroupItem(
    long Id,
    string Name,
    string Description,
    string Platform,
    double RateMultiplier,
    string SubscriptionType,
    bool IsExclusive,
    string Status,
    int? RpmLimit,
    decimal? DailyLimitUsd,
    decimal? WeeklyLimitUsd,
    decimal? MonthlyLimitUsd,
    int? AccountCount)
{
    public string PlatformText => Sub2Formatting.PlatformLabel(Platform);
    public string MultiplierText => $"{RateMultiplier:0.##}x";
    public string BillingTypeText => string.Equals(SubscriptionType, "subscription", StringComparison.OrdinalIgnoreCase) ? "订阅制" : "按量计费";
    public string ExclusiveText => IsExclusive ? "专属" : "公开";
    public string StatusText => Status switch { "active" => "启用", "inactive" => "停用", "" => "未知", _ => Status };
    public string AccountCountText => AccountCount is { } c ? $"{c} 账号" : "—";
    public string RpmText => RpmLimit is > 0 ? $"{RpmLimit} RPM" : "不限";
    public string LimitsSummaryText
    {
        get
        {
            var parts = new List<string>();
            if (DailyLimitUsd is > 0) parts.Add($"日 {Sub2Formatting.FormatUsdCompact(DailyLimitUsd.Value)}");
            if (WeeklyLimitUsd is > 0) parts.Add($"周 {Sub2Formatting.FormatUsdCompact(WeeklyLimitUsd.Value)}");
            if (MonthlyLimitUsd is > 0) parts.Add($"月 {Sub2Formatting.FormatUsdCompact(MonthlyLimitUsd.Value)}");
            return parts.Count > 0 ? string.Join(" · ", parts) : "无周期上限";
        }
    }
}

public sealed record Sub2PagedResult<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize)
{
    public int TotalPages => PageSize <= 0 ? 1 : Math.Max(1, (int)Math.Ceiling((double)Total / PageSize));
}

public static class Sub2Formatting
{
    public static string MaskApiKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return "—";
        var trimmed = key.Trim();
        if (trimmed.Length <= 8) return new string('•', trimmed.Length);
        if (trimmed.Length <= 14) return trimmed[..3] + "••••" + trimmed[^3..];
        return trimmed[..7] + "••••" + trimmed[^4..];
    }

    public static string FormatUsd(decimal? amount) =>
        amount is { } value ? "$" + value.ToString("0.00", CultureInfo.InvariantCulture) : "—";

    public static string FormatUsdCompact(decimal amount) =>
        amount >= 1000m ? "$" + amount.ToString("0.0", CultureInfo.InvariantCulture) :
        amount >= 1m || amount == 0m ? "$" + amount.ToString("0.00", CultureInfo.InvariantCulture) :
        "$" + amount.ToString("0.####", CultureInfo.InvariantCulture);

    public static string FormatTokens(long tokens) => tokens switch
    {
        >= 1_000_000_000 => (tokens / 1_000_000_000d).ToString("0.##", CultureInfo.InvariantCulture) + "B",
        >= 1_000_000 => (tokens / 1_000_000d).ToString("0.##", CultureInfo.InvariantCulture) + "M",
        >= 1_000 => (tokens / 1_000d).ToString("0.#", CultureInfo.InvariantCulture) + "K",
        _ => tokens.ToString(CultureInfo.InvariantCulture)
    };

    public static Sub2Role ParseRole(string? role) => (role ?? "").Trim().ToLowerInvariant() switch
    {
        "admin" => Sub2Role.Admin,
        "user" => Sub2Role.User,
        _ => Sub2Role.Unknown
    };

    public static string FormatDurationSeconds(long seconds)
    {
        if (seconds <= 0) return "即将";
        var ts = TimeSpan.FromSeconds(seconds);
        if (ts.TotalDays >= 1) return ts.Hours > 0 ? $"{(int)ts.TotalDays}天{ts.Hours}小时" : $"{(int)ts.TotalDays}天";
        if (ts.TotalHours >= 1) return ts.Minutes > 0 ? $"{(int)ts.TotalHours}小时{ts.Minutes}分" : $"{(int)ts.TotalHours}小时";
        return $"{Math.Max(1, ts.Minutes)}分钟";
    }

    public static string PlatformLabel(string? platform) => (platform ?? "").Trim().ToLowerInvariant() switch
    {
        "openai" => "OpenAI",
        "anthropic" => "Anthropic",
        "gemini" => "Gemini",
        "antigravity" => "Antigravity",
        "grok" => "Grok",
        "deepseek" => "DeepSeek",
        "kimi" => "Kimi",
        "zhipu" => "智谱",
        "composite" => "聚合分组",
        "" => "未知",
        var other => other
    };
}
