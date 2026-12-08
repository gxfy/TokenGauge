using System.Text.Json;
using static TokenGauge.Core.CreditJson;

namespace TokenGauge.Core;

public sealed class TraeCreditClient(HttpMessageHandler? handler = null) : CreditClient(CreditProvider.Trae, handler)
{
    private async Task<JsonElement> PostAsync(string path, object body, string stage, CancellationToken ct)
    {
        try
        {
            var s = RequireSession();
            var headers = TraeHeaders(s.AccessToken, s.Identity!);
            var result = await Http.SendAsync(HttpMethod.Post, new(CreditOrigins.Origin(Provider), path), body, headers, ct);
            var error = Get(Get(result, "ResponseMetadata"), "Error");
            var code = NumericCode(result, "code"); var hasCode = Get(result, "code").ValueKind != JsonValueKind.Undefined;
            var claiming = path.EndsWith("/claim", StringComparison.Ordinal);
            if (error.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null)) throw BusinessError(NumericCode(error, "Code"), claiming);
            if (hasCode && code is not ("0" or "200")) throw BusinessError(code, claiming);
            // 积分和签到接口直接返回字段；只对明确成功的旧 code/data 响应拆包。
            var payload = hasCode && Get(result, "data").ValueKind == JsonValueKind.Object ? Get(result, "data") : result;
            var recognized = claiming ? hasCode || Number(payload, "received_credits") >= 0 : path.EndsWith("/status", StringComparison.Ordinal)
                ? new[] { "enable", "checked_in", "did_checked_in" }.Any(key => Get(payload, key).ValueKind != JsonValueKind.Undefined)
                : Get(payload, "user_entitlement_pack_list").ValueKind == JsonValueKind.Array;
            if (!recognized) throw new CreditException("网站返回格式无法识别，请更新客户端后再试。");
            return payload;
        }
        catch (CreditException ex) { throw new CreditException(stage + "：" + ex.Message, ex.StatusCode, ex.RetryAfter, ex.BusinessCode); }
    }
    private static CreditException BusinessError(string? code, bool claiming)
    {
        if (claiming && code == "9095") return new("这台设备今天已领取，请明天再试。", businessCode: code);
        if (code is "401" or "1001" or "10001" or "10002" or "10003" or "10006" or "10007" or "10010" or "10085" or "10101" or "10104")
            return new("登录已过期，请重新连接。", 401, businessCode: code);
        if (code == "403") return new("网站拒绝了请求，请核对账号权限或在网站完成验证。", 403, businessCode: code);
        if (code == "429") return new("请求过于频繁，请稍后刷新。", 429, TimeSpan.FromMinutes(1), code);
        if (code == "9074") return new("网站拒绝了签到请求（网站错误码 9074），请在 TRAE 中核对账号状态。", businessCode: code);
        return new("网站未确认操作成功" + (code is null ? "" : "（网站错误码 " + code + "）") + "，请刷新状态后核对。", businessCode: code);
    }
    public static Dictionary<string, string> TraeHeaders(string accessToken, CreditIdentity identity)
    {
        var device = TraeDeviceInfo.Current();
        return new()
        {
            ["Authorization"] = "Cloud-IDE-JWT " + accessToken,
            ["x-device-id"] = identity.DeviceId,
            ["x-device-brand"] = device.Model,
            ["x-device-type"] = device.OsName,
            ["x-os-version"] = device.OsVersion,
            ["x-app-version"] = identity.AppVersion
        };
    }
    protected override async Task<CreditSnapshot> FetchCoreAsync(CancellationToken ct)
    {
        var usage = await PostAsync("/trae/api/v2/pay/ide_user_ent_usage", new { require_usage = true, req_source = 1 }, "TRAE 积分读取", ct);
        var status = await PostAsync("/trae/api/v2/ug/checkin_credits/status", new { req_source = 1 }, "TRAE 签到状态读取", ct);
        var s = RequireSession(); var now = Http.ServerTime ?? DateTimeOffset.UtcNow;
        var state = Bool(status, "checked_in") switch
        {
            true => CreditRewardState.Claimed,
            false when Bool(status, "did_checked_in") == true => CreditRewardState.DeviceClaimed,
            false when Bool(status, "enable") == true && Bool(status, "did_checked_in") == false => CreditRewardState.Available,
            false when Bool(status, "enable") == false => CreditRewardState.Unavailable,
            _ => CreditRewardState.Unknown
        };
        return new(s.AccountId, s.Name, null, CreditProviders.Day(now), state, ParseBuckets(usage, now), DateTimeOffset.UtcNow);
    }
    public override async Task ClaimAsync(CreditSnapshot snapshot, CancellationToken ct)
    {
        if (snapshot.AccountId != RequireSession().AccountId || snapshot.Reward != CreditRewardState.Available) throw new CreditException("当前没有明确可领取的每日积分。");
        await PostAsync("/trae/api/v2/ug/checkin_credits/claim", new { req_source = 1 }, "TRAE 每日积分领取", ct);
    }
    public static IReadOnlyList<CreditBucket> ParseBuckets(JsonElement usage, DateTimeOffset now)
    {
        var packs = Get(usage, "user_entitlement_pack_list");
        if (packs.ValueKind != JsonValueKind.Array) throw new CreditException("未识别到 TRAE 积分包，请核对账号升级后的数据。");
        var result = new List<CreditBucket>(); var seen = new Dictionary<string, string>(); var index = 0;
        foreach (var pack in Array(packs))
        {
            var b = Get(pack, "entitlement_base_info");
            if ((Text(pack, "entitlement_id") ?? Text(pack, "id")) is { } id)
            { if (seen.TryGetValue(id, out var previous)) { if (previous != pack.GetRawText()) throw new CreditException("积分包重复且数值不一致，请稍后刷新。"); continue; } seen.Add(id, pack.GetRawText()); }
            var end = Time(Get(pack, "expire_time")) ?? Time(Get(b, "end_time"));
            if (Bool(pack, "is_hide") == true || end <= now || Time(Get(b, "start_time")) > now ||
                Number(b, "available_endpoint") != 0 || Number(b, "currency") is { } currency && currency is not (0 or 1)) continue;
            var extra = Get(b, "product_extra");
            var quota = Get(Get(extra, Number(b, "product_type") == 2 ? "package_extra" : "subscription_extra"), "quota");
            if (quota.ValueKind != JsonValueKind.Object) quota = Get(b, "quota");
            if (quota.ValueKind != JsonValueKind.Object) quota = Get(Get(extra, "package_extra"), "quota");
            var limit = Number(quota, "credits_limit");
            if (limit is null && Number(b, "product_type") == 0) continue;
            var usedJson = Get(pack, "usage");
            var used = usedJson.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? 0 : usedJson.ValueKind != JsonValueKind.Object ? null :
                Get(usedJson, "credits_amount").ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? 0 : Number(usedJson, "credits_amount");
            var remaining = limit >= 0 && used >= 0 ? Math.Max(0, limit.Value - used.Value) : (decimal?)null;
            var group = Number(pack, "group_type");
            var label = group == 0 ? "基础积分" : group is >= 1 and <= 5 ? "奖励积分" : "其他积分";
            result.Add(new("pack-" + index++, label, remaining, limit >= 0 ? limit : null, end));
        }
        return result;
    }
}
