using System.Globalization;

namespace TokenGauge.Core;

public enum NewApiRole
{
    Unknown = 0,
    User = 1,
    Admin = 10,
    Root = 100
}

public enum NewApiAuthMode
{
    DashboardToken,
    SessionCookie,
    AccessToken
}

public enum NewApiSubTab
{
    Channels,
    Users,
    DataAndGroups,
    AdminLogs,
    ApiTokens,
    MySubscriptions,
    UsageLogs
}

public sealed record NewApiCurrencyConfig(
    double QuotaPerUnit = 500_000,
    bool DisplayInCurrency = true,
    string QuotaDisplayType = "USD",
    double UsdExchangeRate = 7.3,
    string CustomCurrencySymbol = "",
    double CustomCurrencyExchangeRate = 1.0)
{
    public static readonly NewApiCurrencyConfig Default = new();

    public double EffectiveQuotaPerUnit => QuotaPerUnit > 0 && double.IsFinite(QuotaPerUnit) ? QuotaPerUnit : 500_000;

    public double QuotaToUsd(long quota) => quota / EffectiveQuotaPerUnit;

    public string FormatQuota(long quota) => FormatQuotaInternal(quota, compact: false);

    public string FormatQuotaCompact(long quota) => FormatQuotaInternal(quota, compact: true);

    private string FormatQuotaInternal(long quota, bool compact)
    {
        var type = (QuotaDisplayType ?? "").Trim().ToUpperInvariant();
        if (!DisplayInCurrency || type == "TOKENS")
            return NewApiFormatting.FormatTokens(quota) + " 额度";

        var usd = QuotaToUsd(quota);
        var (symbol, value) = type switch
        {
            "CNY" => ("¥", usd * (UsdExchangeRate > 0 && double.IsFinite(UsdExchangeRate) ? UsdExchangeRate : 7.3)),
            "CUSTOM" => (string.IsNullOrWhiteSpace(CustomCurrencySymbol) ? "$" : CustomCurrencySymbol.Trim(),
                usd * (CustomCurrencyExchangeRate > 0 && double.IsFinite(CustomCurrencyExchangeRate) ? CustomCurrencyExchangeRate : 1.0)),
            _ => ("$", usd)
        };

        var abs = Math.Abs(value);
        var sign = value < 0 ? "-" : "";
        if (!compact)
            return $"{sign}{symbol}{abs.ToString("0.00", CultureInfo.InvariantCulture)}";

        return abs switch
        {
            >= 1000d => $"{sign}{symbol}{abs.ToString("0.0", CultureInfo.InvariantCulture)}",
            >= 1d or 0d => $"{sign}{symbol}{abs.ToString("0.00", CultureInfo.InvariantCulture)}",
            _ => $"{sign}{symbol}{abs.ToString("0.00##", CultureInfo.InvariantCulture)}"
        };
    }

    public string UnitBadgeText
    {
        get
        {
            var type = (QuotaDisplayType ?? "").Trim().ToUpperInvariant();
            if (!DisplayInCurrency || type == "TOKENS") return "按额度显示";
            return type switch
            {
                "CNY" => $"CNY (1 USD = {UsdExchangeRate:0.##} ¥)",
                "CUSTOM" => $"{(string.IsNullOrWhiteSpace(CustomCurrencySymbol) ? "自定义" : CustomCurrencySymbol)} ({CustomCurrencyExchangeRate:0.##}x)",
                _ => $"USD ({EffectiveQuotaPerUnit / 1000d:0.#}K/$)"
            };
        }
    }
}

public sealed record NewApiApiEndpoint(
    string Label,
    string Url,
    bool IsDefault,
    string Description = "");

public sealed record NewApiPublicSiteInfo(
    Uri Origin,
    string SystemName,
    string Version,
    long StartTime,
    NewApiCurrencyConfig Currency,
    string ServerAddress,
    IReadOnlyList<NewApiApiEndpoint> ApiEndpoints,
    bool PasswordLoginEnabled,
    bool PasswordLoginEncryptionEnabled,
    bool TurnstileCheck,
    bool CheckinEnabled,
    bool PasskeyLogin,
    bool HasOAuthProviders)
{
    public string DisplayTitle => string.IsNullOrWhiteSpace(SystemName) ? Origin.Host : SystemName.Trim();
    public string EffectiveApiBaseUrl => !string.IsNullOrWhiteSpace(ServerAddress) ? ServerAddress.Trim() : Origin.ToString();
    public bool RecommendsWebLogin => TurnstileCheck || PasswordLoginEncryptionEnabled || !PasswordLoginEnabled;
}

public sealed record NewApiSiteSession(
    string SiteId,
    string Origin,
    string SiteName,
    string SiteVersion,
    NewApiAuthMode AuthMode,
    string AccessToken = "",
    DateTimeOffset? AccessExpiresAt = null,
    string RefreshCookie = "",
    string SessionCookie = "",
    int UserId = 0,
    string Username = "",
    string DisplayName = "",
    string Email = "",
    NewApiRole Role = NewApiRole.Unknown)
{
    public bool HasCredentials => AuthMode switch
    {
        NewApiAuthMode.DashboardToken => !string.IsNullOrWhiteSpace(AccessToken) || !string.IsNullOrWhiteSpace(RefreshCookie),
        NewApiAuthMode.SessionCookie => !string.IsNullOrWhiteSpace(SessionCookie),
        NewApiAuthMode.AccessToken => !string.IsNullOrWhiteSpace(AccessToken),
        _ => false
    };

    public string AuthModeLabel => AuthMode switch
    {
        NewApiAuthMode.DashboardToken => "会话令牌",
        NewApiAuthMode.SessionCookie => "会话 Cookie",
        NewApiAuthMode.AccessToken => "访问令牌",
        _ => "未知"
    };
}

public sealed record NewApiLoginResult(
    bool RequiresVerification,
    string FlowToken,
    bool SupportsTwoFactor,
    IReadOnlyList<string> Methods,
    NewApiSiteSession? Session,
    NewApiUserProfile? User);

public sealed record NewApiUserProfile(
    int Id,
    string Username,
    string DisplayName,
    string Email,
    NewApiRole Role,
    int Status,
    string Group,
    long Quota,
    long UsedQuota,
    int RequestCount,
    long AffQuota,
    DateTimeOffset FetchedAt)
{
    public bool IsAdmin => NewApiFormatting.IsAdminRole(Role);
    public string DisplayIdentity =>
        !string.IsNullOrWhiteSpace(DisplayName) ? DisplayName :
        !string.IsNullOrWhiteSpace(Username) ? Username :
        !string.IsNullOrWhiteSpace(Email) ? Email : $"用户 #{Id}";
    public string RoleBadgeText => NewApiFormatting.RoleLabel(Role);
    public string GroupLabel => string.IsNullOrWhiteSpace(Group) ? "default" : Group;
}

public sealed record NewApiChannelItem(
    int Id,
    int Type,
    string Name,
    int Status,
    string Group,
    int ResponseTimeMs,
    long TestTime,
    double Balance,
    long BalanceUpdatedTime,
    long UsedQuota,
    long Priority,
    int Weight,
    string Tag,
    string Models,
    string Remark,
    bool IsMultiKey,
    int MultiKeySize,
    NewApiCurrencyConfig Currency)
{
    public bool IsEnabled => Status == 1;
    public bool IsAutoDisabled => Status == 3;
    public bool IsDisabled => Status != 1;
    public string TypeLabel => NewApiFormatting.ChannelTypeLabel(Type);
    public string StatusText => Status switch
    {
        1 => "正常启用",
        2 => "手动禁用",
        3 => "自动禁用",
        _ => $"状态 {Status}"
    };
    public string GroupLabel => string.IsNullOrWhiteSpace(Group) ? "default" : Group;
    public string ResponseTimeText => ResponseTimeMs > 0
        ? (ResponseTimeMs >= 1000 ? $"{ResponseTimeMs / 1000d:0.1}s" : $"{ResponseTimeMs}ms")
        : "未测速";
    public string BalanceText => Balance > 0
        ? "$" + Balance.ToString("0.00", CultureInfo.InvariantCulture)
        : "—";
    public string UsedQuotaText => UsedQuota > 0 ? Currency.FormatQuotaCompact(UsedQuota) : "—";
    public string PriorityWeightText => $"优先级 {Priority} · 权重 {Weight}";
    public string ModelsPreview
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Models)) return "未配置模型";
            var list = Models.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (list.Length <= 4) return string.Join(" · ", list);
            return $"{string.Join(" · ", list.Take(4))} 等 {list.Length} 个模型";
        }
    }
    public string MetaLine
    {
        get
        {
            var parts = new List<string> { $"#{Id}", TypeLabel, $"分组 {GroupLabel}" };
            if (!string.IsNullOrWhiteSpace(Tag)) parts.Add($"标签 {Tag}");
            if (IsMultiKey && MultiKeySize > 1) parts.Add($"多 Key ({MultiKeySize})");
            return string.Join(" · ", parts);
        }
    }
}

public sealed record NewApiUserItem(
    int Id,
    string Username,
    string DisplayName,
    string Email,
    NewApiRole Role,
    int Status,
    string Group,
    long Quota,
    long UsedQuota,
    int RequestCount,
    NewApiCurrencyConfig Currency)
{
    public string TitleText => !string.IsNullOrWhiteSpace(DisplayName) && !string.Equals(DisplayName, Username, StringComparison.Ordinal)
        ? $"{DisplayName} (@{Username})"
        : (!string.IsNullOrWhiteSpace(Username) ? Username : $"用户 #{Id}");
    public string RoleText => NewApiFormatting.RoleLabel(Role);
    public string StatusText => Status == 1 ? "正常" : Status == 2 ? "已禁用" : $"状态 {Status}";
    public bool IsEnabled => Status == 1;
    public string GroupLabel => string.IsNullOrWhiteSpace(Group) ? "default" : Group;
    public string RemainQuotaText => Currency.FormatQuota(Quota);
    public string UsedQuotaText => Currency.FormatQuotaCompact(UsedQuota);
    public string RequestCountText => $"{RequestCount:N0} 次请求";
    public string SubText => !string.IsNullOrWhiteSpace(Email) ? $"{Email} · 分组 {GroupLabel}" : $"#{Id} · 分组 {GroupLabel}";
}

public sealed record NewApiTokenItem(
    int Id,
    string Name,
    string RawKey,
    string MaskedKey,
    int Status,
    long RemainQuota,
    long UsedQuota,
    bool UnlimitedQuota,
    long ExpiredTime,
    long AccessedTime,
    string Group,
    bool ModelLimitsEnabled,
    string ModelLimits,
    NewApiCurrencyConfig Currency)
{
    public bool IsEnabled => Status == 1;
    public bool IsExpiredByTime => ExpiredTime > 0 && DateTimeOffset.FromUnixTimeSeconds(ExpiredTime) <= DateTimeOffset.UtcNow;
    public bool IsExpiringSoon => ExpiredTime > 0 &&
        DateTimeOffset.FromUnixTimeSeconds(ExpiredTime) is var exp &&
        exp > DateTimeOffset.UtcNow && exp <= DateTimeOffset.UtcNow.AddDays(7);
    public bool IsAttentionNeeded => Status is 3 or 4 || IsExpiredByTime || IsExpiringSoon;
    public string StatusText => Status switch
    {
        1 => IsExpiredByTime ? "已过期" : "启用中",
        2 => "已禁用",
        3 => "已过期",
        4 => "额度耗尽",
        _ => $"状态 {Status}"
    };
    public string GroupLabel => string.IsNullOrWhiteSpace(Group) ? "跟随用户分组" : Group;
    public string RemainText => UnlimitedQuota ? "无限额" : Currency.FormatQuota(RemainQuota);
    public string UsedText => "已用 " + Currency.FormatQuotaCompact(UsedQuota);
    public string ExpiresText => ExpiredTime <= 0 ? "永不过期" : "到期 " + NewApiFormatting.FormatUnixDate(ExpiredTime);
    public string AccessedText => AccessedTime <= 0 ? "尚未使用" : "最近使用 " + NewApiFormatting.FormatUnixShort(AccessedTime);
    public string ModelLimitsText => !ModelLimitsEnabled || string.IsNullOrWhiteSpace(ModelLimits)
        ? "不限模型"
        : $"限模型：{ModelLimits}";
    public bool CanCopyKey => Id > 0;
}

public sealed record NewApiSubscriptionItem(
    int Id,
    int PlanId,
    string PlanTitle,
    long AmountTotal,
    long AmountUsed,
    long StartTime,
    long EndTime,
    long NextResetTime,
    string Status,
    string UpgradeGroup,
    bool AllowWalletOverflow,
    NewApiCurrencyConfig Currency)
{
    public bool IsActive => string.Equals(Status, "active", StringComparison.OrdinalIgnoreCase);
    public bool IsUnlimited => AmountTotal <= 0;
    public long RemainingAmount => IsUnlimited ? 0 : Math.Max(0, AmountTotal - AmountUsed);
    public double UsedPercent => IsUnlimited ? 0 : Math.Clamp((double)AmountUsed / AmountTotal * 100d, 0, 100);
    public double RemainingPercent => IsUnlimited ? 100 : Math.Clamp(100d - UsedPercent, 0, 100);
    public int? DaysRemaining => EndTime > 0
        ? (int)Math.Max(0, Math.Ceiling((DateTimeOffset.FromUnixTimeSeconds(EndTime) - DateTimeOffset.UtcNow).TotalDays))
        : null;
    public bool IsAttentionNeeded => IsActive && (
        (DaysRemaining is >= 0 and <= 3) ||
        (!IsUnlimited && UsedPercent >= 85));
    public string DisplayTitle => !string.IsNullOrWhiteSpace(PlanTitle) ? PlanTitle : $"订阅套餐 #{PlanId}";
    public string StatusText => (Status ?? "").ToLowerInvariant() switch
    {
        "active" => "生效中",
        "expired" => "已过期",
        "cancelled" or "canceled" => "已取消",
        "" => "未知",
        var other => other
    };
    public string UsageText => IsUnlimited
        ? $"已用 {Currency.FormatQuotaCompact(AmountUsed)} / 无限额"
        : $"已用 {Currency.FormatQuotaCompact(AmountUsed)} / {Currency.FormatQuotaCompact(AmountTotal)}";
    public string RemainingText => IsUnlimited ? "无限额" : $"剩 {RemainingPercent:0.#}%（{Currency.FormatQuotaCompact(RemainingAmount)}）";
    public string DaysRemainingText => DaysRemaining is { } d
        ? (d <= 0 ? "今日到期" : $"剩余 {d} 天")
        : (EndTime > 0 ? "到期 " + NewApiFormatting.FormatUnixDate(EndTime) : "长期有效");
    public string ResetText => NextResetTime > 0 ? "下次重置 " + NewApiFormatting.FormatUnixShort(NextResetTime) : "";
    public string GroupText => string.IsNullOrWhiteSpace(UpgradeGroup) ? "默认分组" : $"分组 {UpgradeGroup}";
}

public sealed record NewApiQuotaPoint(
    string ModelName,
    long Quota,
    long TokenUsed,
    int Count,
    long CreatedAt);

public sealed record NewApiModelAggregate(
    string ModelName,
    long Quota,
    long TokenUsed,
    long Requests,
    NewApiCurrencyConfig Currency)
{
    public string QuotaText => Currency.FormatQuotaCompact(Quota);
    public string TokensText => NewApiFormatting.FormatTokens(TokenUsed);
    public string RequestsText => $"{Requests:N0} 次";
}

public sealed record NewApiQuotaSummary(
    long TotalQuota,
    long TotalTokens,
    long TotalRequests,
    IReadOnlyList<NewApiModelAggregate> TopModels,
    DateTimeOffset FetchedAt,
    NewApiCurrencyConfig Currency)
{
    public string TotalQuotaText => Currency.FormatQuotaCompact(TotalQuota);
    public string TotalTokensText => NewApiFormatting.FormatTokens(TotalTokens);
    public string TotalRequestsText => $"{TotalRequests:N0}";
}

public sealed record NewApiGroupItem(
    string Name,
    double Ratio,
    string Description)
{
    public string RatioText => Ratio > 0 ? $"{Ratio:0.##}x" : "默认倍率";
    public string DescriptionText => string.IsNullOrWhiteSpace(Description) ? "无说明" : Description;
}

public sealed record NewApiLogItem(
    long Id,
    long CreatedAt,
    int Type,
    string Content,
    string Username,
    string TokenName,
    string ModelName,
    long Quota,
    int PromptTokens,
    int CompletionTokens,
    int UseTime,
    bool IsStream,
    int ChannelId,
    string ChannelName,
    string Group,
    NewApiCurrencyConfig Currency)
{
    public string TimeText => CreatedAt > 0 ? NewApiFormatting.FormatUnixDateTime(CreatedAt) : "—";
    public string TypeText => Type switch
    {
        1 => "充值",
        2 => "消费",
        3 => "管理",
        4 => "系统",
        5 => "错误",
        _ => $"类型 {Type}"
    };
    public string PrimaryTitle => !string.IsNullOrWhiteSpace(ModelName) ? ModelName : TypeText;
    public string CostText => Quota > 0 ? Currency.FormatQuotaCompact(Quota) : "—";
    public string TokensText => PromptTokens > 0 || CompletionTokens > 0
        ? $"入 {NewApiFormatting.FormatTokens(PromptTokens)} · 出 {NewApiFormatting.FormatTokens(CompletionTokens)}"
        : (!string.IsNullOrWhiteSpace(Content) ? Content : "—");
    public string DurationText => UseTime > 0 ? $"{UseTime}s" : "—";
    public string StreamText => IsStream ? "流式" : "非流式";
    public string MetaLine
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(Username)) parts.Add(Username);
            if (!string.IsNullOrWhiteSpace(TokenName)) parts.Add($"令牌 {TokenName}");
            if (!string.IsNullOrWhiteSpace(ChannelName)) parts.Add($"渠道 {ChannelName}");
            else if (ChannelId > 0) parts.Add($"渠道 #{ChannelId}");
            if (!string.IsNullOrWhiteSpace(Group)) parts.Add($"分组 {Group}");
            return parts.Count > 0 ? string.Join(" · ", parts) : TypeText;
        }
    }
}

public sealed record NewApiCheckinRecord(string CheckinDate, long QuotaAwarded);

public sealed record NewApiCheckinStatus(
    bool Enabled,
    long MinQuota,
    long MaxQuota,
    bool CheckedInToday,
    int MonthCheckinCount,
    int TotalCheckins,
    long TotalQuota,
    IReadOnlyList<NewApiCheckinRecord> Records,
    DateTimeOffset FetchedAt,
    NewApiCurrencyConfig Currency)
{
    public string RangeText => MinQuota > 0 || MaxQuota > 0
        ? (MinQuota == MaxQuota
            ? Currency.FormatQuotaCompact(MinQuota)
            : $"{Currency.FormatQuotaCompact(MinQuota)} ~ {Currency.FormatQuotaCompact(MaxQuota)}")
        : "随机额度";
    public string TotalQuotaText => Currency.FormatQuotaCompact(TotalQuota);
    public bool IsForBusinessDay(DateTimeOffset now) =>
        NewApiFormatting.BeijingTodayDate(FetchedAt) == NewApiFormatting.BeijingTodayDate(now);

    public long? TodayAwardedQuota => CheckedInToday && IsForBusinessDay(DateTimeOffset.UtcNow)
        ? Records.OrderByDescending(r => r.CheckinDate, StringComparer.Ordinal).FirstOrDefault()?.QuotaAwarded
        : null;
}

public sealed record NewApiCheckinResult(string CheckinDate, long QuotaAwarded);

public enum NewApiCheckinAttemptState
{
    Sending,
    Confirmed,
    Uncertain,
    Failed
}

public sealed record NewApiCheckinAttempt(
    string SiteId,
    int UserId,
    string Date,
    NewApiCheckinAttemptState State,
    long? QuotaAwarded,
    DateTimeOffset UpdatedAt,
    string Source = "manual",
    string? ErrorReason = null);

public sealed class NewApiCheckinJournal
{
    private readonly HashSet<string> _running = new(StringComparer.Ordinal);

    public bool TryBegin(string origin, int userId) => _running.Add(KeyOf(origin, userId));
    public void End(string origin, int userId) => _running.Remove(KeyOf(origin, userId));

    public bool HasAttemptAfter(string origin, int userId, string date) =>
        Attempts.Any(a => a.SiteId == origin && a.UserId == userId && string.CompareOrdinal(a.Date, date) > 0);

    // 旧账按监控 ID 记录，切换到来源键后，移除或重新添加监控仍能识别同一站点。
    public bool MigrateAttempts(string siteId, string origin)
    {
        var migrated = false;
        for (var i = 0; i < Attempts.Count; i++)
        {
            var attempt = Attempts[i];
            if (!string.Equals(attempt.SiteId, siteId, StringComparison.Ordinal)) continue;
            Attempts[i] = attempt with { SiteId = origin, Date = NewApiFormatting.BeijingTodayDate(attempt.UpdatedAt) };
            migrated = true;
        }
        return migrated;
    }
    public int SchemaVersion { get; set; } = 1;
    public List<NewApiCheckinAttempt> Attempts { get; set; } = [];
    public Dictionary<string, string> LatestServerDates { get; set; } = new(StringComparer.Ordinal);

    public static string KeyOf(string siteId, int userId) => $"{siteId.Trim()}:{userId}";

    public NewApiCheckinAttempt? GetLatestAttempt(string siteId, int userId, string date) =>
        Attempts.LastOrDefault(a =>
            string.Equals(a.SiteId, siteId, StringComparison.Ordinal) &&
            a.UserId == userId &&
            string.Equals(a.Date, date, StringComparison.Ordinal));

    public bool HasDateRollback(string siteId, int userId, string candidateDate)
    {
        if (string.IsNullOrWhiteSpace(candidateDate)) return false;
        if (!LatestServerDates.TryGetValue(KeyOf(siteId, userId), out var latest) || string.IsNullOrWhiteSpace(latest))
            return false;
        return string.CompareOrdinal(candidateDate, latest) < 0;
    }

    public void RecordServerDate(string siteId, int userId, string date)
    {
        if (!NewApiFormatting.IsBusinessDate(date)) return;
        var key = KeyOf(siteId, userId);
        if (!LatestServerDates.TryGetValue(key, out var latest) || string.CompareOrdinal(date, latest) > 0)
            LatestServerDates[key] = date;
    }

    public void AppendAttempt(NewApiCheckinAttempt attempt)
    {
        Attempts.Add(attempt);
        if (Attempts.Count > 240)
            Attempts.RemoveRange(0, Attempts.Count - 240);
    }

    public void PruneSite(string siteId)
    {
        Attempts.RemoveAll(a => string.Equals(a.SiteId, siteId, StringComparison.Ordinal));
        var prefix = siteId.Trim() + ":";
        foreach (var key in LatestServerDates.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).ToArray())
            LatestServerDates.Remove(key);
    }
}

public sealed record NewApiPagedResult<T>(IReadOnlyList<T> Items, int Total, int Page, int PageSize)
{
    public int TotalPages => PageSize <= 0 ? 1 : Math.Max(1, (int)Math.Ceiling((double)Total / PageSize));
}

public static class NewApiFormatting
{
    public static NewApiRole ParseRole(int role) => role switch
    {
        >= 100 => NewApiRole.Root,
        >= 10 => NewApiRole.Admin,
        >= 1 => NewApiRole.User,
        _ => NewApiRole.Unknown
    };

    public static bool IsAdminRole(NewApiRole role) => role is NewApiRole.Admin or NewApiRole.Root;

    public static string RoleLabel(NewApiRole role) => role switch
    {
        NewApiRole.Root => "超级管理员",
        NewApiRole.Admin => "管理员",
        NewApiRole.User => "普通用户",
        _ => "未识别"
    };

    public static string EnsureSkPrefix(string? key)
    {
        var trimmed = (key ?? "").Trim();
        if (trimmed.Length == 0) return "";
        return trimmed.StartsWith("sk-", StringComparison.OrdinalIgnoreCase) ? trimmed : "sk-" + trimmed;
    }

    public static string MaskTokenKey(string? key)
    {
        var trimmed = (key ?? "").Trim();
        if (trimmed.Length == 0) return "sk-••••••••";
        if (trimmed.Contains("...", StringComparison.Ordinal) || trimmed.Contains("***", StringComparison.Ordinal) || trimmed.Contains('•'))
            return trimmed.StartsWith("sk-", StringComparison.OrdinalIgnoreCase) ? trimmed : "sk-" + trimmed;
        var full = EnsureSkPrefix(trimmed);
        if (full.Length <= 10) return "sk-••••••••";
        return full[..7] + "••••" + full[^4..];
    }

    public static string FormatTokens(long tokens) => tokens switch
    {
        >= 1_000_000_000 => (tokens / 1_000_000_000d).ToString("0.##", CultureInfo.InvariantCulture) + "B",
        >= 1_000_000 => (tokens / 1_000_000d).ToString("0.##", CultureInfo.InvariantCulture) + "M",
        >= 1_000 => (tokens / 1_000d).ToString("0.#", CultureInfo.InvariantCulture) + "K",
        _ => tokens.ToString(CultureInfo.InvariantCulture)
    };

    public static string FormatUnixDate(long unixSec) =>
        unixSec > 0 ? DateTimeOffset.FromUnixTimeSeconds(unixSec).ToLocalTime().ToString("yyyy-MM-dd") : "—";

    public static string FormatUnixShort(long unixSec) =>
        unixSec > 0 ? DateTimeOffset.FromUnixTimeSeconds(unixSec).ToLocalTime().ToString("MM-dd HH:mm") : "—";

    public static string FormatUnixDateTime(long unixSec) =>
        unixSec > 0 ? DateTimeOffset.FromUnixTimeSeconds(unixSec).ToLocalTime().ToString("MM-dd HH:mm:ss") : "—";

    public static bool IsBusinessDate(string value) =>
        DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    public static string BeijingTodayDate(DateTimeOffset? now = null)
    {
        var utc = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
        return utc.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    public static string ChannelTypeLabel(int type) => type switch
    {
        1 => "OpenAI",
        2 => "Midjourney",
        3 => "Azure OpenAI",
        4 => "Ollama",
        5 => "Midjourney Plus",
        8 => "自定义",
        14 => "Anthropic",
        15 => "百度文心",
        16 => "智谱 AI",
        17 => "阿里百炼",
        18 => "讯飞星火",
        19 => "360 智脑",
        20 => "OpenRouter",
        23 => "腾讯混元",
        24 => "Google Gemini",
        25 => "Moonshot",
        26 => "百川",
        27 => "MiniMax",
        28 => "Mistral",
        29 => "Groq",
        30 => "Ollama",
        31 => "零一万物",
        32 => "阶跃星辰",
        33 => "AWS Bedrock",
        34 => "Coze",
        35 => "Cohere",
        36 => "DeepSeek",
        37 => "Cloudflare",
        39 => "Together",
        40 => "火山引擎/豆包",
        41 => "Vertex AI",
        42 => "Mistral",
        43 => "DeepSeek",
        45 => "硅基流动",
        46 => "xAI",
        48 => "Submodel",
        50 => "OpenAI Responses",
        _ => $"类型 #{type}"
    };
}
