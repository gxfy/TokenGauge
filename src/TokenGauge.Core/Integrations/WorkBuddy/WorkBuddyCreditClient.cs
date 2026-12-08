using System.Text.Json;
using static TokenGauge.Core.CreditJson;

namespace TokenGauge.Core;

public sealed class WorkBuddyCreditClient(HttpMessageHandler? handler = null) : CreditClient(CreditProvider.WorkBuddy, handler)
{
    private async Task<JsonElement> PostAsync(string path, object body, CancellationToken ct)
    {
        var s = RequireSession(); var origin = new Uri("https://" + s.Domain);
        return await Http.SendAsync(HttpMethod.Post, new(origin, path), body, CreditAuthentication.WorkBuddyHeaders(s), ct);
    }
    protected override async Task<CreditSnapshot> FetchCoreAsync(CancellationToken ct)
    {
        var buckets = new List<CreditBucket>(); var seenPages = new HashSet<string>(); var seenIds = new HashSet<string>(); var complete = false;
        for (var page = 1; page <= 20; page++)
        {
            var resources = Unwrap(Envelope(await PostAsync("/v2/billing/meter/get-user-resource", new { PageNumber = page, PageSize = 200, ProductCode = "p_tcaca", Status = new[] { 0, 3 } }, ct)));
            var accounts = Accounts(resources);
            if (!seenPages.Add(accounts.GetRawText()) && accounts.GetArrayLength() > 0) throw new CreditException("网站分页未前进，未显示不完整的积分总额。");
            var parsed = ParseBuckets(resources, Http.ServerTime ?? DateTimeOffset.UtcNow);
            foreach (var bucket in parsed)
            {
                if (bucket.Id.StartsWith("item-", StringComparison.Ordinal)) buckets.Add(bucket with { Id = $"page-{page}-{bucket.Id}" });
                else if (seenIds.Add(bucket.Id)) buckets.Add(bucket);
                else throw new CreditException("分页返回重复积分包，未显示不完整的积分总额。");
            }
            var count = accounts.GetArrayLength(); var total = Number(resources, "TotalCount") ?? Number(resources, "totalCount") ?? Number(resources, "Total");
            if (count < 200 && total > page * 200 - 200 + count) throw new CreditException("积分包分页与总数不一致，未显示部分余额。");
            if (count < 200 && (total is null || page * 200 - 200 + count >= total)) { complete = true; break; }
        }
        if (!complete) throw new CreditException("积分包分页未读取完整，请稍后刷新。");
        JsonElement status;
        try { status = Envelope(await PostAsync("/v2/billing/meter/checkin-activity-status", new { }, ct)); }
        catch (CreditException ex) when (ex.StatusCode == 404)
        { status = Envelope(await PostAsync("/v2/billing/meter/checkin-status", new { }, ct)); }
        var checkedIn = Bool(status, "today_checked_in") ?? Bool(status, "todayCheckedIn");
        var s = RequireSession(); var now = Http.ServerTime ?? DateTimeOffset.UtcNow;
        return new(s.AccountId, s.Name, null, CreditProviders.Day(now), checkedIn switch
        { true => CreditRewardState.Claimed, false => CreditRewardState.Available, _ => CreditRewardState.Unknown }, buckets, DateTimeOffset.UtcNow);
    }
    public override async Task ClaimAsync(CreditSnapshot snapshot, CancellationToken ct)
    {
        if (snapshot.AccountId != RequireSession().AccountId || snapshot.Reward != CreditRewardState.Available) throw new CreditException("当前没有明确可领取的每日积分。");
        var response = await PostAsync("/v2/billing/meter/daily-checkin", new { }, ct);
        var body = Envelope(response);
        if (Bool(body, "success") == false) throw new CreditException("网站没有确认领取结果，请刷新状态。");
    }
    public static IReadOnlyList<CreditBucket> ParseBuckets(JsonElement data, DateTimeOffset now)
    {
        // 账单接口存在 Response/Data 外壳；只解析已经核对过的结构。
        data = Unwrap(data); var accounts = Accounts(data);
        var result = new List<CreditBucket>(); var seen = new HashSet<string>(); var index = 0;
        foreach (var item in Array(accounts))
        {
            var end = new[] { "PackageEndTime", "packageEndTime", "DeductionEndTime", "deductionEndTime", "ExpiredTime", "expiredTime", "CycleEndTime", "cycleEndTime" }
                .Select(k => Time(Get(item, k))).Where(t => t is not null).Order().FirstOrDefault();
            var start = Time(Get(item, "PackageStartTime")) ?? Time(Get(item, "CycleStartTime"));
            if (end <= now || start > now || Number(item, "Status") is { } state && state is not (0 or 3)) continue;
            var id = Text(item, "AccountId") ?? Text(item, "ResourceId");
            if (id is not null && !seen.Add(id)) throw new CreditException("网站返回重复积分包，请稍后刷新。");
            var amountSource = item;
            if (Amount(item, "Remain") is null && Get(item, "SlicePeriodUsageDetails").ValueKind == JsonValueKind.Array)
                amountSource = Array(Get(item, "SlicePeriodUsageDetails")).FirstOrDefault();
            var remain = Amount(amountSource, "Remain"); var total = Amount(amountSource, "Size"); var used = Amount(amountSource, "Used");
            remain ??= total is { } t && used is { } u ? Math.Max(0, t - u) : null;
            var name = Text(item, "PackageName") ?? "积分包";
            var code = Text(item, "PackageCode")?.Split('_').ElementAtOrDefault(2);
            var kind = code is "009" or "036" or "038" || name.Contains("加油") || name.Contains("加量") ? "加油包" :
                code is "007" or "028" or "029" or "030" or "037" || name.Contains("签到") || name.Contains("奖励") || name.Contains("赠") ? "奖励积分" : name;
            result.Add(new(id ?? "item-" + index++, kind, remain, total, end));
        }
        return result;
    }
    private static decimal? Amount(JsonElement item, string suffix)
    {
        foreach (var prefix in new[] { "CycleCapacity", "Capacity", "SlicePeriodCapacity" })
            foreach (var ending in new[] { suffix + "Precise", suffix })
                if (Number(item, prefix + ending) is { } n && n >= 0) return n;
        var alias = suffix switch { "Size" => "CycleTotalCapacity", "Remain" => "CycleRemainCapacity", _ => "CycleUsedCapacity" };
        if (Number(item, alias) is { } value && value >= 0) return value;
        return null;
    }
    private static JsonElement Unwrap(JsonElement data)
    {
        if (Get(data, "data").ValueKind == JsonValueKind.Object) data = Get(data, "data");
        if (Get(data, "Response").ValueKind == JsonValueKind.Object) data = Get(Get(data, "Response"), "Data");
        return data;
    }
    private static JsonElement Accounts(JsonElement data)
    {
        var accounts = Get(data, "Accounts");
        if (accounts.ValueKind != JsonValueKind.Array) accounts = Get(data, "accounts");
        if (accounts.ValueKind != JsonValueKind.Array) throw new CreditException("未识别到 WorkBuddy 积分明细，请稍后刷新。");
        return accounts;
    }
}
