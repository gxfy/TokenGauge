using System.Security.Cryptography;
using System.Text.Json;
using TokenGauge.Core;

namespace TokenGauge;

public sealed class CreditStorage(CreditProvider provider, bool demo = false, string? directory = null) : ICreditStorage
{
    private readonly string _directory = directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TokenGauge", demo ? "Demo" : "Profile");
    private bool _readable = true;
    public async Task<CreditSettings> LoadSettingsAsync(CancellationToken ct)
    {
        try { var settings = await ReadAsync<CreditSettings>("settings.json", false, ct) ?? new(); settings.Validate(); return settings; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        { _readable = false; throw new IOException("积分配置无法读取，原文件已保留，请检查本机数据。"); }
    }
    public Task SaveSettingsAsync(CreditSettings settings, CancellationToken ct)
    { settings.Validate(); return WriteAsync("settings.json", settings, false, ct); }
    public async Task<CreditSession?> LoadSessionAsync(CancellationToken ct)
    {
        var session = await ReadAsync<CreditSession>("session.bin", true, ct);
        if (session is null) return null;
        session.Validate(provider);
        if (provider == CreditProvider.Trae && session.Identity is { } sessionIdentity && TraeDeviceIdentity.TryReadInstalledDeviceId() is { } installedDeviceId && sessionIdentity.DeviceId != installedDeviceId)
        {
            await GetIdentityAsync(ct);
            sessionIdentity.DeviceId = installedDeviceId;
            session.DeviceId = installedDeviceId;
            session.Validate(provider);
            await WriteAsync("session.bin", session, true, ct);
        }
        if (provider == CreditProvider.Trae && session.Identity is { } identity && identity.AppVersion != CreditIdentity.CurrentTraeAppVersion)
        {
            identity.AppVersion = CreditIdentity.CurrentTraeAppVersion;
            session.Validate(provider);
            await WriteAsync("session.bin", session, true, ct);
        }
        return session;
    }
    public Task SaveSessionAsync(CreditSession? session, CancellationToken ct)
    { session?.Validate(provider); return WriteAsync("session.bin", session, true, ct); }
    public async Task<CreditJournal> LoadJournalAsync(CancellationToken ct)
    {
        try
        {
            var value = await ReadAsync<CreditJournal>("journal.bin", true, ct) ?? new();
            if (value.SchemaVersion != 1 || value.Attempts is null || value.LatestDays is null ||
                value.Attempts.Any(p => p.Key.Length > 512 || p.Value is null || !ValidAttempt(p.Value.State, p.Value.Message, p.Value.Error) ||
                    p.Value.PreviousAttempts is null || p.Value.PreviousAttempts.Any(a => a is null || !ValidAttempt(a.State, a.Message, a.Error)))) throw new JsonException();
            value.RecordsClearedBefore ??= [];
            if (value.RecordsClearedBefore.Keys.Any(k => k.Length > 256)) throw new JsonException();
            return value;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        { _readable = false; throw new IOException("积分领取记录无法读取，原文件已保留；领取已暂停。"); }
    }
    public Task SaveJournalAsync(CreditJournal journal, CancellationToken ct) => WriteAsync("journal.bin", journal, true, ct);
    private static bool ValidAttempt(CreditAttemptState state, string? message, CreditAttemptError? error) =>
        Enum.IsDefined(state) && message is { Length: <= 1024 } && error is not { IsValid: false };
    public async Task<CreditIdentity> GetIdentityAsync(CancellationToken ct)
    {
        // 安装身份与登录会话分开保存，退出或换账号不生成新设备。
        var value = await ReadAsync<CreditIdentity>("identity.bin", true, ct);
        if (value is not null)
        {
            // 旧候选可能写入占位设备值或旧客户端版本；有效设备身份和密钥继续保留。
            var changed = false;
            var installedDeviceId = TraeDeviceIdentity.TryReadInstalledDeviceId();
            if (installedDeviceId is { } officialDeviceId && value.DeviceId != officialDeviceId)
            { value.DeviceId = officialDeviceId; changed = true; }
            else if (value.DeviceId == "0" || value.DeviceId.Length > 24 || value.DeviceId.Any(c => c is < '0' or > '9'))
            { value.DeviceId = CreditIdentity.CreateDeviceId(); changed = true; }
            if (value.AppVersion != CreditIdentity.CurrentTraeAppVersion)
            {
                value.AppVersion = CreditIdentity.CurrentTraeAppVersion;
                changed = true;
            }
            value.Validate();
            if (changed) await WriteAsync("identity.bin", value, true, ct);
            return value;
        }
        value = CreditIdentity.Create(); await WriteAsync("identity.bin", value, true, ct); return value;
    }
    private string FilePath(string suffix) => Path.Combine(_directory, "credits-" + provider.FileId() + "-" + suffix);
    private Task<T?> ReadAsync<T>(string suffix, bool protect, CancellationToken ct) where T : class => Task.Run(() =>
    {
        if (demo) return null;
        ct.ThrowIfCancellationRequested(); var path = FilePath(suffix);
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > 4 * 1024 * 1024) throw new IOException("积分数据文件过大。");
        var bytes = File.ReadAllBytes(path);
        if (protect) bytes = ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);
        try { ct.ThrowIfCancellationRequested(); return JsonSerializer.Deserialize<T>(bytes) ?? throw new JsonException(); }
        finally { if (protect) CryptographicOperations.ZeroMemory(bytes); }
    }, ct);
    private Task WriteAsync<T>(string suffix, T? value, bool protect, CancellationToken ct) => Task.Run(() =>
    {
        if (demo) return;
        if (!_readable) throw new IOException("原积分配置或记录无法读取，未覆盖原文件。");
        ct.ThrowIfCancellationRequested(); var target = FilePath(suffix);
        if (value is null) { if (File.Exists(target)) File.Delete(target); return; }
        var plain = JsonSerializer.SerializeToUtf8Bytes(value); byte[] bytes;
        try { bytes = protect ? ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser) : plain; }
        finally { if (protect) CryptographicOperations.ZeroMemory(plain); }
        if (bytes.Length > 4 * 1024 * 1024) throw new IOException("积分记录过大，未覆盖原文件。");
        Directory.CreateDirectory(_directory); var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
            { stream.Write(bytes); stream.Flush(true); }
            ct.ThrowIfCancellationRequested(); File.Move(temp, target, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }, ct);
}
