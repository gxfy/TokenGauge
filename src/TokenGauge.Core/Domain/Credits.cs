using System.Globalization;
using System.Security.Cryptography;

namespace TokenGauge.Core;

public enum CreditProvider { Trae, WorkBuddy, Doubao, MiniMax }
public enum CreditRewardState { Unknown, Available, Claimed, Unavailable, DeviceClaimed, NotCheckedIn }
public enum CreditAttemptState { Sending, Confirmed, Uncertain }
public enum CreditAttemptFailure { Website, Timeout, Cancelled, Network, Storage, Unknown }

public static class CreditProviders
{
    public static string Name(this CreditProvider provider) => provider switch
    { CreditProvider.Trae => "TRAE", CreditProvider.WorkBuddy => "WorkBuddy", CreditProvider.Doubao => "豆包", CreditProvider.MiniMax => "MiniMax", _ => throw new ArgumentOutOfRangeException(nameof(provider)) };
    public static string FileId(this CreditProvider provider) => provider switch
    { CreditProvider.Trae => "trae-cn", CreditProvider.WorkBuddy => "workbuddy-cn", CreditProvider.Doubao => "doubao-desktop", CreditProvider.MiniMax => "minimax-code-cn", _ => throw new ArgumentOutOfRangeException(nameof(provider)) };
    public static DateOnly Day(DateTimeOffset now) => DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(8)).DateTime);
}

public sealed record CreditBucket(string Id, string Name, decimal? Remaining, decimal? Total,
    DateTimeOffset? ExpiresAt = null, bool IsWindow = false, bool Unlimited = false, string? Unit = null);
public sealed record CreditClaimTarget(string Group, string Item, string Task = "", string Mode = "campaign");
public sealed record CreditSnapshot(string AccountId, string Name, string? Plan, DateOnly Date,
    CreditRewardState Reward, IReadOnlyList<CreditBucket> Buckets, DateTimeOffset FetchedAt,
    CreditClaimTarget? Target = null, string? RewardSummary = null)
{
    public decimal? Remaining => Buckets.Count == 0 || Buckets.Any(b => b.IsWindow || b.Unlimited || b.Remaining is null)
        ? null : Buckets.Sum(b => b.Remaining!.Value);
}

// 凭据使用普通类，避免 record 的自动 ToString 将令牌输出到诊断中。
public sealed class CreditSession
{
    public CreditProvider Provider { get; set; }
    public string AccountId { get; set; } = "";
    public string Name { get; set; } = "";
    public string AccessToken { get; set; } = "";
    public string RefreshToken { get; set; } = "";
    public DateTimeOffset? ExpiresAt { get; set; }
    public string Domain { get; set; } = "";
    public string EnterpriseId { get; set; } = "";
    public string GroupId { get; set; } = "";
    public string Cookie { get; set; } = "";
    public string DeviceId { get; set; } = "";
    public string WebId { get; set; } = "";
    public CreditIdentity? Identity { get; set; }
    public CreditSession Copy() => (CreditSession)MemberwiseClone();
    public void Validate(CreditProvider expected)
    {
        if (!Enum.IsDefined(Provider) || Provider != expected || string.IsNullOrWhiteSpace(AccountId) || AccountId.Length > 256 ||
            new[] { AccountId, Name, AccessToken, RefreshToken, Domain, EnterpriseId, GroupId, Cookie, DeviceId, WebId }.Any(s => s is null || s.Length > 32768 || s.Any(char.IsControl)) ||
            (Provider == CreditProvider.Doubao ? Cookie.Length == 0 : AccessToken.Length == 0))
            throw new ArgumentException("登录状态格式无效，请重新连接。");
        if (Provider == CreditProvider.WorkBuddy && !CreditOrigins.WorkBuddyHosts.Contains(Domain))
            throw new ArgumentException("登录来源无法识别，请重新连接。");
        if (Provider == CreditProvider.MiniMax && Domain.Length > 0 && !CreditOrigins.MiniMaxHosts.Contains(Domain))
            throw new ArgumentException("登录来源无法识别，请重新连接。");
        if (Provider == CreditProvider.Trae) { if (Identity is null) throw new ArgumentException("缺少本机登录身份。"); Identity.Validate(); }
    }
    public override string ToString() => $"{Provider.Name()} 登录状态";
}

public sealed class CreditIdentity
{
    // 与本机安装的 TRAE CN 客户端保持一致；更新时保留设备 ID 和密钥。
    public const string CurrentTraeAppVersion = "3.4.20";
    public string DeviceId { get; set; } = "";
    public string MachineId { get; set; } = "";
    public string PrivateKey { get; set; } = "";
    public string PublicKey { get; set; } = "";
    public string ClientId { get; set; } = "ono9krqynydwx5";
    public string AppVersion { get; set; } = CurrentTraeAppVersion;
    public static CreditIdentity Create()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return new() { DeviceId = TraeDeviceIdentity.TryReadInstalledDeviceId() ?? CreateDeviceId(), MachineId = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant(),
            PrivateKey = key.ExportPkcs8PrivateKeyPem(), PublicKey = key.ExportSubjectPublicKeyInfoPem() };
    }
    public void RotateKeyPair()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        PrivateKey = key.ExportPkcs8PrivateKeyPem(); PublicKey = key.ExportSubjectPublicKeyInfoPem();
    }
    public static string CreateDeviceId()
    {
        Span<byte> bytes = stackalloc byte[8];
        RandomNumberGenerator.Fill(bytes);
        var value = BitConverter.ToUInt64(bytes) % 9_000_000_000_000_000UL + 1_000_000_000_000_000UL;
        return value.ToString(CultureInfo.InvariantCulture);
    }
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(DeviceId) || DeviceId.Length > 24 || DeviceId.Any(c => c is < '0' or > '9') ||
            new[] { MachineId, ClientId, AppVersion }.Any(s => string.IsNullOrWhiteSpace(s) || s.Length > 256 || s.Any(char.IsControl)) ||
            PrivateKey is null || PrivateKey.Length > 8192 || PublicKey is null || PublicKey.Length > 8192) throw new ArgumentException("本机登录身份无法识别。");
        using var key = ECDsa.Create(); key.ImportFromPem(PrivateKey);
        if (key.ExportSubjectPublicKeyInfoPem() != PublicKey) throw new ArgumentException("本机登录身份不匹配。");
    }
    public override string ToString() => "本机登录身份";
}

public sealed class CreditSettings
{
    public int SchemaVersion { get; set; } = 1;
    public bool AutoClaim { get; set; }
    public bool AutoDoubaoDesktop { get; set; }
    public bool DoubaoSilentDesktop { get; set; }
    public bool ShowInTaskbar { get; set; }
    public string RunAt { get; set; } = "08:10";
    public int RefreshMinutes { get; set; } = 10;
    public void Validate()
    {
        if (SchemaVersion != 1 || !TimeOnly.TryParseExact(RunAt, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) || RefreshMinutes is < 5 or > 120)
            throw new ArgumentException("执行时间请填写 HH:mm，刷新间隔为 5–120 分钟。");
    }
    public CreditSettings Copy() => (CreditSettings)MemberwiseClone();
}
public sealed class CreditAttempt
{
    public CreditAttemptState State { get; set; }
    public DateTimeOffset At { get; set; }
    public string Message { get; set; } = "";
    public CreditAttemptError? Error { get; set; }
    public List<CreditAttemptRecord> PreviousAttempts { get; set; } = [];
}
public sealed record CreditAttemptRecord(CreditAttemptState State, DateTimeOffset At, string Message, CreditAttemptError? Error);
public sealed class CreditAttemptError
{
    public CreditAttemptFailure Kind { get; set; }
    public bool DuringConfirmation { get; set; }
    public int? HttpStatusCode { get; set; }
    public string? BusinessCode { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsValid => Enum.IsDefined(Kind) && (HttpStatusCode is null or (>= 100 and <= 599)) &&
        (BusinessCode is null || BusinessCode is { Length: > 0 and <= 12 } && BusinessCode.All(c => c is >= '0' and <= '9'));
}
public sealed class CreditJournal
{
    public int SchemaVersion { get; set; } = 1;
    public Dictionary<string, CreditAttempt> Attempts { get; set; } = [];
    public Dictionary<string, DateOnly> LatestDays { get; set; } = [];
    public Dictionary<string, DateTimeOffset> RecordsClearedBefore { get; set; } = [];
    public static string Key(string accountId, DateOnly day) => $"{accountId}:{day:yyyy-MM-dd}";
    public static bool TryGetDay(string key, string accountId, out DateOnly day)
    {
        day = default;
        return key.Length == accountId.Length + 11 && key.StartsWith(accountId, StringComparison.Ordinal) &&
            key[accountId.Length] == ':' && DateOnly.TryParseExact(key.AsSpan(accountId.Length + 1),
                "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day);
    }
}
public sealed class CreditException(string message, int? statusCode = null, TimeSpan? retryAfter = null, string? businessCode = null) : Exception(message)
{
    public int? StatusCode { get; } = statusCode;
    public TimeSpan? RetryAfter { get; } = retryAfter;
    public string? BusinessCode { get; } = businessCode is { Length: > 0 and <= 12 } && businessCode.All(c => c is >= '0' and <= '9') ? businessCode : null;
}
public interface ICreditClient : IDisposable
{
    CreditProvider Provider { get; }
    CreditSession? Session { get; }
    event Func<CreditSession, Task>? SessionChanged;
    void SetSession(CreditSession? session);
    Task<CreditSnapshot> FetchAsync(CancellationToken ct);
    Task ClaimAsync(CreditSnapshot snapshot, CancellationToken ct);
}
public interface ICreditStorage
{
    Task<CreditSettings> LoadSettingsAsync(CancellationToken ct);
    Task SaveSettingsAsync(CreditSettings settings, CancellationToken ct);
    Task<CreditSession?> LoadSessionAsync(CancellationToken ct);
    Task SaveSessionAsync(CreditSession? session, CancellationToken ct);
    Task<CreditJournal> LoadJournalAsync(CancellationToken ct);
    Task SaveJournalAsync(CreditJournal journal, CancellationToken ct);
    Task<CreditIdentity> GetIdentityAsync(CancellationToken ct);
}
