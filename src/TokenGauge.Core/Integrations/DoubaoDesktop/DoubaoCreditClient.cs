using System.Text.Json;
using static TokenGauge.Core.CreditJson;

namespace TokenGauge.Core;

public sealed class DoubaoCreditClient(HttpMessageHandler? handler = null) : CreditClient(CreditProvider.Doubao, handler)
{
    private const string V3CampaignGroup = "pc_incentive_task_mvp_v3";
    // 网页入口使用 WEB_DOUBAO_APP_ID；V3 活动资格正文仍使用桌面版 app_id。
    private const int WebDoubaoAppId = 497858;
    private const int DesktopDoubaoAppId = 582478;
    private const string DesktopVersion = "3.42.2";

    private async Task<JsonElement> PostAsync(string path, object body, CancellationToken ct)
    {
        var s = RequireSession();
        var query = $"?aid={WebDoubaoAppId}&real_aid={WebDoubaoAppId}&device_platform=web&version_code=20800&samantha_web=1&web_platform=desktop&doubao_device_platform=desktop&client_platform=pc_client&pkg_type=release_version&runtime=web&runtime_version={DesktopVersion}&use-olympus-account=1&language=zh&region=CN&sys_region=CN";
        if (s.DeviceId.Length > 0) query += "&device_id=" + Uri.EscapeDataString(s.DeviceId) + "&fp=" + Uri.EscapeDataString("verify_" + s.DeviceId);
        if (s.WebId.Length > 0) query += "&web_id=" + Uri.EscapeDataString(s.WebId);
        query += $"&pc_version={DesktopVersion}&doubao_pc_version={DesktopVersion}&chromium_version=147.0.0.0&channel=stable";
        var step = path switch
        {
            "/alice/commerce/sale/subscription/overview/" => "额度总览",
            "/alice/commerce/sale/subscription/quota/summary/" => "额度汇总",
            "/alice/commerce/sale/subscription/entry/config/" => "套餐信息",
            "/alice/commerce/sale/entitlement/usage_detail/" => "用量明细",
            "/alice/user/launch" => "活动入口",
            "/biz/get_campaign/v3/status/" => "活动资格",
            _ => "活动资格"
        };
        try
        {
            var root = await Http.SendAsync(HttpMethod.Post, new(CreditOrigins.Origin(Provider), path + query), body,
                new Dictionary<string, string> { ["Cookie"] = s.Cookie, ["Origin"] = "https://www.doubao.com", ["Referer"] = "https://www.doubao.com/chat/", ["Agw-Js-Conv"] = "str" }, ct);
            // Alice 与 passport 的 message 契约不同；200 只属于 UG 活动接口。
            var code = Number(root, "code");
            if (code != 0 && !(code == 200 && (path.StartsWith("/alice/ug/", StringComparison.Ordinal) || path == "/biz/get_campaign/v3/status/")))
            {
                var description = code is >= int.MinValue and <= int.MaxValue && decimal.Truncate(code.Value) == code
                    ? "（业务码 " + code.Value.ToString("0", System.Globalization.CultureInfo.InvariantCulture) + "）" : "（未返回有效业务码）";
                throw new CreditException("网站未确认成功" + description + "，请核对后重试。", code == 401 ? 401 : null, businessCode: NumericCode(root, "code"));
            }
            var data = Get(root, "data");
            if (data.ValueKind != JsonValueKind.Object) throw new CreditException("返回格式已变化，请更新后再试。");
            return data;
        }
        catch (CreditException ex) { throw new CreditException("豆包" + step + "：" + ex.Message, ex.StatusCode, ex.RetryAfter, ex.BusinessCode); }
        catch (HttpRequestException) { throw new CreditException("豆包" + step + "：网络连接失败，请稍后重试。"); }
    }
    protected override async Task<CreditSnapshot> FetchCoreAsync(CancellationToken ct)
    {
        var overview = await PostAsync("/alice/commerce/sale/subscription/overview/", new { product_line = "membership" }, ct);
        var quota = await OptionalPostAsync("/alice/commerce/sale/subscription/quota/summary/", new { }, ct);
        var usageDetail = await OptionalPostAsync("/alice/commerce/sale/entitlement/usage_detail/", new { }, ct);
        var entry = await OptionalPostAsync("/alice/commerce/sale/subscription/entry/config/", new { }, ct);
        var state = await FetchRewardAsync(ct);
        var s = RequireSession(); var now = Http.ServerTime ?? DateTimeOffset.UtcNow;
        var buckets = ParseBuckets(quota);
        if (buckets.Count == 0) buckets = ParseBuckets(usageDetail);
        if (buckets.Count == 0) buckets = ParseBuckets(overview);
        var plan = Text(entry, "membership_display_name") ?? Text(overview, "membership_display_name") ?? ParsePlan(entry) ?? ParsePlan(overview);
        return new(s.AccountId, s.Name, plan, CreditProviders.Day(now), state, buckets, DateTimeOffset.UtcNow);
    }

    private async Task<JsonElement> OptionalPostAsync(string path, object body, CancellationToken ct)
    {
        try { return await PostAsync(path, body, ct); }
        catch (CreditException ex) when (ex.StatusCode is null or 400 or 404 or 405) { return default; }
    }
    public override Task ClaimAsync(CreditSnapshot snapshot, CancellationToken ct) =>
        Task.FromException(new CreditException("请在豆包客户端的活动页完成签到。"));

    private async Task<CreditRewardState> FetchRewardAsync(CancellationToken ct)
    {
        var version = new Version(DesktopVersion);
        // 活动页将次版本和补丁各补足两位再拼接，例如 3.42.2 对应 34202。
        var versionNumber = version.Major * 10_000 + version.Minor * 100 + version.Build;
        var status = await OptionalPostAsync("/biz/get_campaign/v3/status/", new { app_id = DesktopDoubaoAppId, pc_version_num = versionNumber }, ct);
        string? group;
        if (Bool(status, "hit_v3") == true) group = V3CampaignGroup;
        else
        {
            var launch = await OptionalPostAsync("/alice/user/launch", new { }, ct);
            group = Text(Get(launch, "ug_campaign_info"), "campaign_group_code");
        }
        if (group is not { Length: > 0 and <= 256 } || group.Any(char.IsControl)) return CreditRewardState.Unknown;

        var detail = await OptionalPostAsync(group == V3CampaignGroup ? "/alice/ug/campaign/v3/detail/" : "/alice/ug/campaign/list/",
            new { campaign_group_code = group }, ct);
        if (group == V3CampaignGroup && Text(detail, "campaign_code") is { Length: > 0 } code && code != group)
            return CreditRewardState.Unknown;
        return ParseReward(detail);
    }

    public static CreditRewardState ParseReward(JsonElement detail)
    {
        var matches = new List<CreditRewardState>();
        void Visit(JsonElement node)
        {
            foreach (var key in new[] { "tasks", "campaigns" })
            foreach (var row in Array(Get(node, key)))
            {
                var checkin = Get(row, "daily_checkin");
                if (checkin.ValueKind != JsonValueKind.Object) checkin = Get(row, "daily_signin");
                if (checkin.ValueKind != JsonValueKind.Object && Text(row, "campaign_code") != "daily_signin") continue;
                var checkedIn = Bool(checkin, "checked_in_today") ?? Bool(checkin, "is_checked_in") ?? Bool(checkin, "checked_in") ??
                    Bool(row, "completed_today") ?? Bool(row, "completedToday");
                var status = Number(row, "task_status");
                matches.Add(checkedIn == true || status == 3 ? CreditRewardState.Claimed :
                    checkedIn == false || status is 1 or 2 or 4 ? CreditRewardState.NotCheckedIn : CreditRewardState.Unknown);
            }
            if (Get(node, "campaign_group").ValueKind == JsonValueKind.Object) Visit(Get(node, "campaign_group"));
            foreach (var child in Array(Get(node, "campaign_groups"))) Visit(child);
        }
        Visit(UnwrapData(detail));
        return matches is [var state] ? state : CreditRewardState.Unknown;
    }

    public static IReadOnlyList<CreditBucket> ParseBuckets(JsonElement overview)
    {
        var root = UnwrapData(overview); var result = new List<CreditBucket>(); var index = 0;
        void Section(string key, bool onlyReward)
        {
            foreach (var group in Array(Get(Get(root, key), "window_limit_groups"))) foreach (var limit in Array(Get(group, "window_limits")))
            {
                var kind = Number(limit, "window_type");
                if (onlyReward && kind != 3 || kind is not (1 or 2 or 3 or 4)) continue;
                var total = Number(limit, "total_amount"); var used = Number(limit, "used_amount");
                var remaining = total >= 0 && used >= 0 ? Math.Max(0, total.Value - used.Value) : (decimal?)null;
                var label = kind switch { 1 => "5h 额度", 2 => "7d 额度", 4 => "月额度", _ => key == "incentive_quota_section" ? "奖励额度" : "订阅额度" };
                var exemption = Get(limit, "exemption");
                var unlimited = Bool(limit, "unlimited") == true || kind == 1 && Bool(exemption, "active") == true;
                result.Add(new("window-" + index++, label, remaining, total >= 0 ? total : null,
                    Time(Get(kind == 1 && Bool(exemption, "active") == true ? exemption : limit, "end_time")), kind != 3, unlimited));
            }
        }
        var member = Get(root, "member_info");
        bool Usable(string key) => Bool(Get(root, key), "usage_exhausted") != true &&
            Array(Get(Get(root, key), "window_limit_groups")).Any(g => Array(Get(g, "window_limits")).Any(l => Number(l, "window_type") is 1 or 2 or 4));
        var personal = Bool(member, "hasActiveSubscription") == true;
        var enterprise = Bool(member, "hasEnterpriseSubscription") == true && (Usable("enterprise_window_limit_section") || !personal || !Usable("window_limit_section"));
        if (enterprise) Section("enterprise_window_limit_section", false);
        else
        {
            if (personal) Section("window_limit_section", false);
            Section("quota_package_section", true); Section("incentive_quota_section", true);
        }
        if (result.Count > 0) return result;
        return ParseExplicitSummary(root);
    }

    private static JsonElement UnwrapData(JsonElement value)
    {
        var current = value;
        for (var i = 0; i < 2 && current.ValueKind == JsonValueKind.Object; i++)
        {
            var data = Get(current, "data");
            if (data.ValueKind != JsonValueKind.Object) break;
            current = data;
        }
        return current;
    }

    private static IReadOnlyList<CreditBucket> ParseExplicitSummary(JsonElement root)
    {
        var result = new List<CreditBucket>(); var index = 0;
        void Visit(JsonElement node, string inherited = "")
        {
            if (node.ValueKind != JsonValueKind.Object) return;
            var kind = Text(node, "window_type") ?? Text(node, "windowType") ?? Text(node, "kind") ?? Text(node, "window") ?? Text(node, "quota_type") ?? Text(node, "quotaType") ?? inherited;
            var numeric = Number(node, "window_type") ?? Number(node, "windowType");
            var label = Text(node, "label") ?? Text(node, "feature_group_name") ?? Text(node, "featureGroupName") ?? Text(node, "name") ?? Text(node, "title");
            var total = FirstNumber(node, "total_amount", "totalAmount", "total_quota", "totalQuota", "total", "limit", "limit_amount", "limitAmount");
            var used = FirstNumber(node, "used_amount", "usedAmount", "used_quota", "usedQuota", "used");
            var remaining = FirstNumber(node, "remaining", "remaining_amount", "remainingAmount", "remaining_quota", "remainingQuota", "remain_quota", "remainQuota", "remain");
            if (remaining is null && total is { } t && used is { } u) remaining = Math.Max(0, t - u);
            var mapped = numeric switch { 1 => "5h 额度", 2 => "7d 额度", 3 => "奖励额度", 4 => "1m 额度", _ => kind.ToLowerInvariant() switch
            { "5h" or "5hour" or "five_hour" => "5h 额度", "7d" or "7day" or "seven_day" => "7d 额度", "1m" or "monthly" => "月额度", "bonus" or "reward" or "subscription" => "奖励额度", _ => label ?? "" } };
            if (mapped.Length > 0 && (remaining is not null || total is not null || Bool(node, "unlimited") == true))
            {
                result.Add(new("summary-" + index++, mapped, remaining, total, Time(FirstValue(node, "reset_at", "resetAt", "end_time", "endTime", "expires_at", "expiresAt")), mapped != "奖励额度", Bool(node, "unlimited") == true));
            }
            foreach (var property in node.EnumerateObject())
                if (property.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array) VisitChildren(property.Value, kind);
        }
        void VisitChildren(JsonElement node, string inherited)
        {
            if (node.ValueKind == JsonValueKind.Object) Visit(node, inherited);
            else if (node.ValueKind == JsonValueKind.Array) foreach (var child in node.EnumerateArray()) VisitChildren(child, inherited);
        }
        Visit(root);
        return result.GroupBy(b => (b.Name, b.Total, b.Remaining, b.ExpiresAt)).Select(g => g.First()).ToArray();
    }

    private static decimal? FirstNumber(JsonElement value, params string[] keys) => keys.Select(k => Number(value, k)).FirstOrDefault(n => n is not null);
    private static JsonElement FirstValue(JsonElement value, params string[] keys) => keys.Select(k => Get(value, k)).FirstOrDefault(v => v.ValueKind != JsonValueKind.Undefined);
    private static string? ParsePlan(JsonElement value)
    {
        var root = UnwrapData(value);
        return Text(root, "membership_display_name") ?? Text(Get(Get(root, "current_subscription"), "display"), "short_name") ?? Text(Get(Get(root, "current_subscription"), "display"), "product_name");
    }
}
