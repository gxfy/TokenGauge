using System.Security.Cryptography;
using System.Text.Json;
using System.Globalization;
using TokenGauge.Core;

namespace TokenGauge;

public sealed class Sub2SiteConfig
{
    public string Id { get; set; } = "";
    public string Origin { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public bool ShowInTaskbar { get; set; } = true;
    public bool ShowOnHover { get; set; } = true;
    public List<SelectedAccount> Accounts { get; set; } = [];
    public long? ScopedAccountId { get; set; }
    public long[]? ScopedAccountIds { get; set; }

    public Sub2SiteConfig Clone() => new()
    {
        Id = Id,
        Origin = Origin,
        DisplayName = DisplayName,
        ShowInTaskbar = ShowInTaskbar,
        ShowOnHover = ShowOnHover,
        ScopedAccountId = ScopedAccountId,
        ScopedAccountIds = ScopedAccountIds is null ? null : [.. ScopedAccountIds],
        Accounts = Accounts.Select(a => new SelectedAccount { Id = a.Id, Alias = a.Alias }).ToList()
    };
}

public sealed class NewApiSiteConfig
{
    public string Id { get; set; } = "";
    public string Origin { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public bool ShowInTaskbar { get; set; } = true;
    public bool ShowOnHover { get; set; } = true;
    public bool AutoCheckin { get; set; }
    public string CheckinRunAt { get; set; } = "08:15";

    public NewApiSiteConfig Clone() => new()
    {
        Id = Id,
        Origin = Origin,
        DisplayName = DisplayName,
        ShowInTaskbar = ShowInTaskbar,
        ShowOnHover = ShowOnHover,
        AutoCheckin = AutoCheckin,
        CheckinRunAt = CheckinRunAt
    };

    public static string NormalizeRunAt(string? raw)
    {
        var text = (raw ?? "").Trim();
        if (TimeSpan.TryParseExact(text, @"hh\:mm", CultureInfo.InvariantCulture, out var ts) &&
            ts >= TimeSpan.Zero && ts < TimeSpan.FromHours(24))
            return ts.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
        if (TimeSpan.TryParseExact(text, @"h\:mm", CultureInfo.InvariantCulture, out var ts2) &&
            ts2 >= TimeSpan.Zero && ts2 < TimeSpan.FromHours(24))
            return ts2.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
        return "08:15";
    }
}

public sealed class MonitorSettings
{

    public int SchemaVersion { get; set; } = 1;
    public int RefreshSeconds { get; set; } = 60;
    public int CapacityRefreshSeconds { get; set; } = 5;
    public int OffsetPixels { get; set; } = 12;
    public int TrayGap { get; set; } = 12;
    public int WidgetWidth { get; set; } = 340;
    public bool ShowWidget { get; set; } = true;
    // 新版显示项配置使用可空值，以便识别旧版配置并按原行为迁移。
    public bool? ShowAccountsInTaskbar { get; set; }
    public bool? ShowAccountsOnHover { get; set; }
    public bool? ShowTraeInTaskbar { get; set; }
    public bool? ShowTraeOnHover { get; set; }
    public bool? ShowWorkBuddyInTaskbar { get; set; }
    public bool? ShowWorkBuddyOnHover { get; set; }
    public bool? ShowDoubaoInTaskbar { get; set; }
    public bool? ShowDoubaoOnHover { get; set; }
    public bool? ShowMiniMaxInTaskbar { get; set; }
    public bool? ShowMiniMaxOnHover { get; set; }
    public bool? AutoCheckUpdates { get; set; }
    public bool? AutoDownloadUpdates { get; set; }
    public bool? MonitorsInitialized { get; set; }
    public List<string>? EnabledMonitors { get; set; }
    public List<Sub2SiteConfig>? Sub2Sites { get; set; }
    public List<NewApiSiteConfig>? NewApiSites { get; set; }
    public bool UseLightWidget { get; set; }
    public string WidgetTheme { get; set; } = "System";
    public string Theme { get; set; } = "System";
    public List<SelectedAccount> Accounts { get; set; } = [];

    internal MonitorSettings CopyForEditing()
    {
        var draft = (MonitorSettings)MemberwiseClone();
        draft.Accounts = Accounts.Select(a => new SelectedAccount { Id = a.Id, Alias = a.Alias }).ToList();
        draft.EnabledMonitors = EnabledMonitors?.ToList();
        draft.Sub2Sites = Sub2Sites?.Select(s => s.Clone()).ToList();
        draft.NewApiSites = NewApiSites?.Select(s => s.Clone()).ToList();
        return draft;
    }

    public static string MonitorKey(MonitorKind kind) => kind switch
    {
        MonitorKind.NewApi => "newapi",
        MonitorKind.Trae => "trae",
        MonitorKind.WorkBuddy => "workbuddy",
        MonitorKind.Doubao => "doubao",
        MonitorKind.MiniMax => "minimax",
        _ => "sub2"
    };

    public static MonitorKind? CreditToMonitorKind(CreditProvider provider) => provider switch
    {
        CreditProvider.Trae => MonitorKind.Trae,
        CreditProvider.WorkBuddy => MonitorKind.WorkBuddy,
        CreditProvider.Doubao => MonitorKind.Doubao,
        CreditProvider.MiniMax => MonitorKind.MiniMax,
        _ => null
    };

    public bool IsMonitorEnabled(MonitorKind kind)
    {
        if (kind == MonitorKind.Sub2) return (Sub2Sites?.Count ?? 0) > 0;
        if (kind == MonitorKind.NewApi) return (NewApiSites?.Count ?? 0) > 0;
        var key = MonitorKey(kind);
        return EnabledMonitors?.Contains(key, StringComparer.OrdinalIgnoreCase) == true;
    }

    public bool EnableMonitor(MonitorKind kind)
    {
        if (kind is MonitorKind.Sub2 or MonitorKind.NewApi) return false;
        EnabledMonitors ??= [];
        var key = MonitorKey(kind);
        if (EnabledMonitors.Contains(key, StringComparer.OrdinalIgnoreCase)) return false;
        EnabledMonitors.Add(key);
        MonitorsInitialized = true;
        return true;
    }

    public bool DisableMonitor(MonitorKind kind)
    {
        if (kind is MonitorKind.Sub2 or MonitorKind.NewApi || EnabledMonitors is null) return false;
        var key = MonitorKey(kind);
        var removed = EnabledMonitors.RemoveAll(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase)) > 0;
        if (removed) MonitorsInitialized = true;
        return removed;
    }

    public Sub2SiteConfig? FindSub2Site(string siteId) =>
        Sub2Sites?.FirstOrDefault(s => string.Equals(s.Id, siteId, StringComparison.Ordinal));

    public NewApiSiteConfig? FindNewApiSite(string siteId) =>
        NewApiSites?.FirstOrDefault(s => string.Equals(s.Id, siteId, StringComparison.Ordinal));

    public bool AccountsInTaskbar => ShowAccountsInTaskbar ?? true;
    public bool AccountsOnHover => ShowAccountsOnHover ?? true;
    public bool AutoCheckUpdatesEnabled => AutoCheckUpdates ?? true;
    public bool AutoDownloadUpdatesEnabled => AutoDownloadUpdates ?? true;

    public bool CreditInTaskbar(CreditProvider provider, bool legacyValue) => provider switch
    {
        CreditProvider.Trae => ShowTraeInTaskbar ?? legacyValue,
        CreditProvider.WorkBuddy => ShowWorkBuddyInTaskbar ?? legacyValue,
        CreditProvider.Doubao => ShowDoubaoInTaskbar ?? legacyValue,
        CreditProvider.MiniMax => ShowMiniMaxInTaskbar ?? legacyValue,
        _ => false
    };

    public bool CreditOnHover(CreditProvider provider) => provider switch
    {
        CreditProvider.Trae => ShowTraeOnHover ?? true,
        CreditProvider.WorkBuddy => ShowWorkBuddyOnHover ?? true,
        CreditProvider.Doubao => ShowDoubaoOnHover ?? true,
        CreditProvider.MiniMax => ShowMiniMaxOnHover ?? true,
        _ => false
    };

    public void InitializeDisplayDefaults(IReadOnlyDictionary<CreditProvider, bool>? legacyCreditRotation = null)
    {
        ShowAccountsInTaskbar ??= true;
        ShowAccountsOnHover ??= true;
        ShowTraeInTaskbar ??= legacyCreditRotation?.GetValueOrDefault(CreditProvider.Trae) ?? false;
        ShowTraeOnHover ??= true;
        ShowWorkBuddyInTaskbar ??= legacyCreditRotation?.GetValueOrDefault(CreditProvider.WorkBuddy) ?? false;
        ShowWorkBuddyOnHover ??= true;
        ShowDoubaoInTaskbar ??= legacyCreditRotation?.GetValueOrDefault(CreditProvider.Doubao) ?? false;
        ShowDoubaoOnHover ??= true;
        ShowMiniMaxInTaskbar ??= legacyCreditRotation?.GetValueOrDefault(CreditProvider.MiniMax) ?? false;
        ShowMiniMaxOnHover ??= true;
    }

    public void Normalize()
    {
        RefreshSeconds = Math.Clamp(RefreshSeconds, 30, 3600);
        CapacityRefreshSeconds = Math.Clamp(CapacityRefreshSeconds, 5, 300);
        OffsetPixels = Math.Clamp(OffsetPixels, 0, 6000);
        TrayGap = Math.Clamp(TrayGap, 4, 100);
        WidgetWidth = Math.Clamp(WidgetWidth, 280, 600);
        if (Theme is not ("System" or "Light" or "Dark")) Theme = "System";
        if (WidgetTheme is not ("System" or "Light" or "Dark")) WidgetTheme = "System";
        Accounts = NormalizeSelectedAccounts(Accounts);
        if (EnabledMonitors is not null)
        {
            var validKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "trae", "workbuddy", "doubao", "minimax" };
            EnabledMonitors = EnabledMonitors
                .Where(k => !string.IsNullOrWhiteSpace(k) && validKeys.Contains(k.Trim()))
                .Select(k => k.Trim().ToLowerInvariant())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        if (Sub2Sites is not null)
        {
            var normalizedSites = new List<Sub2SiteConfig>();
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var site in Sub2Sites)
            {
                if (site is null || string.IsNullOrWhiteSpace(site.Id)) continue;
                var id = site.Id.Trim();
                if (!seenIds.Add(id)) continue;
                if (!Sub2Discovery.TryNormalizeOrigin(site.Origin, out var origin, out _) || origin is null) continue;
                site.Id = id;
                site.Origin = origin.ToString();
                site.DisplayName = string.IsNullOrWhiteSpace(site.DisplayName) ? origin.Host : site.DisplayName.Trim();
                var scoped = site.ScopedAccountId is not null || site.ScopedAccountIds is not null;
                site.Accounts = NormalizeSelectedAccounts(site.Accounts);
                if (scoped)
                {
                    if (!Sub2ScopedTargets.TryRestore(site.ScopedAccountIds, site.ScopedAccountId, out var targets)) continue;
                    site.Accounts = site.ScopedAccountIds is null
                        ? [new SelectedAccount { Id = targets[0] }]
                        : site.Accounts.Where(a => targets.Contains(a.Id)).ToList();
                    site.ScopedAccountId = null;
                    site.ScopedAccountIds = targets;
                }
                normalizedSites.Add(site);
            }
            Sub2Sites = normalizedSites;
        }
        if (NewApiSites is not null)
        {
            var normalizedNewApi = new List<NewApiSiteConfig>();
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var site in NewApiSites)
            {
                if (site is null || string.IsNullOrWhiteSpace(site.Id)) continue;
                var id = site.Id.Trim();
                if (!seenIds.Add(id)) continue;
                if (!NewApiDiscovery.TryNormalizeOrigin(site.Origin, out var origin, out _) || origin is null) continue;
                site.Id = id;
                site.Origin = origin.ToString();
                site.DisplayName = string.IsNullOrWhiteSpace(site.DisplayName) ? origin.Host : site.DisplayName.Trim();
                site.CheckinRunAt = NewApiSiteConfig.NormalizeRunAt(site.CheckinRunAt);
                normalizedNewApi.Add(site);
            }
            NewApiSites = normalizedNewApi;
        }
    }

    private static List<SelectedAccount> NormalizeSelectedAccounts(List<SelectedAccount>? raw)
    {
        var list = (raw ?? []).Where(a => a is not null && a.Id > 0).DistinctBy(a => a.Id).ToList();
        foreach (var account in list)
        {
            var text = account.Alias ?? "";
            var elements = StringInfo.ParseCombiningCharacters(text);
            account.Alias = elements.Length > 40 ? text[..elements[40]] : text;
        }
        return list;
    }
}

public sealed class SelectedAccount
{
    public long Id { get; set; }
    public string Alias { get; set; } = "";
}

public sealed class Storage(bool demo, string? directoryOverride = null)
{
    private bool _settingsReadable = true;
    public string DirectoryPath { get; } = directoryOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TokenGauge", demo ? "Demo" : "Profile");
    public static string DefaultUpdatesDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TokenGauge", "Updates");
    private string SettingsFile => Path.Combine(DirectoryPath, "settings.json");
    private string SessionFile => Path.Combine(DirectoryPath, "session.bin");
    private string MultiSub2SessionsFile => Path.Combine(DirectoryPath, "sub2-sessions.bin");
    private string MultiNewApiSessionsFile => Path.Combine(DirectoryPath, "newapi-sessions.bin");
    private string NewApiCheckinJournalFile => Path.Combine(DirectoryPath, "newapi-checkin-journal.bin");
    public string? Warning { get; private set; }
    public bool NewApiCheckinJournalReadable { get; private set; } = true;


    public MonitorSettings LoadSettings()
    {
        try
        {
            var settings = File.Exists(SettingsFile) ? JsonSerializer.Deserialize<MonitorSettings>(File.ReadAllText(SettingsFile)) ?? new() : new();
            if (settings.SchemaVersion != 1) throw new JsonException("Unknown settings version.");
            settings.Normalize();
            return settings;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            _settingsReadable = false;
            Warning = "本地设置无法读取，已保留原文件。修复前使用临时设置。";
            return new();
        }
    }

    public void SaveSettings(MonitorSettings settings)
    {
        if (!_settingsReadable) throw new IOException("原设置损坏或版本不受支持，未覆盖原文件。");
        settings.Normalize();
        AtomicWrite(SettingsFile, JsonSerializer.SerializeToUtf8Bytes(settings, new JsonSerializerOptions { WriteIndented = true }));
    }

    public SessionTokens? LoadSession()
    {
        if (demo || !File.Exists(SessionFile)) return null;
        try
        {
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(SessionFile), null, DataProtectionScope.CurrentUser);
            try
            {
                var session = JsonSerializer.Deserialize<SessionTokens>(bytes);
                if (session is null || string.IsNullOrWhiteSpace(session.AccessToken) ||
                    session.AccessToken.Length > 32768 || session.AccessToken.Any(char.IsControl))
                    throw new JsonException("Invalid saved session.");
                return session with { RefreshToken = session.RefreshToken ?? "" };
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (Exception ex) when (ex is IOException or CryptographicException or JsonException or UnauthorizedAccessException)
        { Warning = "保存的登录状态无法读取，请重新登录。"; return null; }
    }

    public void SaveSession(SessionTokens session)
    {
        if (demo) return;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(session);
        try { AtomicWrite(SessionFile, ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public void ClearSession() { if (File.Exists(SessionFile)) File.Delete(SessionFile); }

    public IReadOnlyList<Sub2SiteSession> LoadSub2Sessions()
    {
        if (demo) return [];
        if (File.Exists(MultiSub2SessionsFile))
        {
            try
            {
                var bytes = ProtectedData.Unprotect(File.ReadAllBytes(MultiSub2SessionsFile), null, DataProtectionScope.CurrentUser);
                try
                {
                    var list = JsonSerializer.Deserialize<List<Sub2SiteSession>>(bytes) ?? [];
                    var valid = new List<Sub2SiteSession>();
                    foreach (var s in list)
                    {
                        if (s is null || string.IsNullOrWhiteSpace(s.SiteId)) continue;
                        var tokens = s.Tokens;
                        long[]? targets = null;
                        if (s.ScopedAccountId is not null || s.ScopedAccountIds is not null || s.ScopedAccessKey is not null)
                        {
                            if (!Sub2ScopedTargets.TryRestore(s.ScopedAccountIds, s.ScopedAccountId, out targets) || tokens is not null ||
                                !SiteClient.IsScopedAccessKeyFormat(s.ScopedAccessKey)) continue;
                        }
                        else if (tokens is null || string.IsNullOrWhiteSpace(tokens.AccessToken) ||
                            tokens.AccessToken.Length > 32768 || tokens.AccessToken.Any(char.IsControl)) continue;
                        if (!Sub2Discovery.TryNormalizeOrigin(s.Origin, out var origin, out _) || origin is null)
                            continue;
                        valid.Add(s with
                        {
                            SiteId = s.SiteId.Trim(),
                            Origin = origin.ToString(),
                            ScopedAccountId = null,
                            ScopedAccountIds = targets,
                            Tokens = tokens is null ? null : tokens with { RefreshToken = tokens.RefreshToken ?? "" }
                        });
                    }
                    return valid;
                }
                finally { CryptographicOperations.ZeroMemory(bytes); }
            }
            catch (Exception ex) when (ex is IOException or CryptographicException or JsonException or UnauthorizedAccessException)
            {
                Warning = "保存的 sub2 登录状态无法读取，请重新登录。";
                return [];
            }
        }

        return [];
    }

    public void SaveSub2Sessions(IReadOnlyList<Sub2SiteSession> sessions)
    {
        if (demo) return;
        if (sessions.Count == 0)
        {
            if (File.Exists(MultiSub2SessionsFile)) File.Delete(MultiSub2SessionsFile);
            return;
        }
        var bytes = JsonSerializer.SerializeToUtf8Bytes(sessions);
        try { AtomicWrite(MultiSub2SessionsFile, ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public IReadOnlyList<NewApiSiteSession> LoadNewApiSessions()
    {
        if (demo || !File.Exists(MultiNewApiSessionsFile)) return [];
        try
        {
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(MultiNewApiSessionsFile), null, DataProtectionScope.CurrentUser);
            try
            {
                var list = JsonSerializer.Deserialize<List<NewApiSiteSession>>(bytes) ?? [];
                var valid = new List<NewApiSiteSession>();
                foreach (var s in list)
                {
                    if (s is null || string.IsNullOrWhiteSpace(s.SiteId) || !s.HasCredentials) continue;
                    if (HasInvalidSecret(s.AccessToken) || HasInvalidSecret(s.RefreshCookie) || HasInvalidSecret(s.SessionCookie)) continue;
                    if (!NewApiDiscovery.TryNormalizeOrigin(s.Origin, out var origin, out _) || origin is null) continue;
                    valid.Add(s with
                    {
                        SiteId = s.SiteId.Trim(),
                        Origin = origin.ToString(),
                        AccessToken = s.AccessToken ?? "",
                        RefreshCookie = s.RefreshCookie ?? "",
                        SessionCookie = s.SessionCookie ?? ""
                    });
                }
                return valid;
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (Exception ex) when (ex is IOException or CryptographicException or JsonException or UnauthorizedAccessException)
        {
            Warning = "保存的 New-API 登录状态无法读取，请重新登录。";
            return [];
        }
    }

    public void SaveNewApiSessions(IReadOnlyList<NewApiSiteSession> sessions)
    {
        if (demo) return;
        if (sessions.Count == 0)
        {
            if (File.Exists(MultiNewApiSessionsFile)) File.Delete(MultiNewApiSessionsFile);
            return;
        }
        var bytes = JsonSerializer.SerializeToUtf8Bytes(sessions);
        try { AtomicWrite(MultiNewApiSessionsFile, ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    public NewApiCheckinJournal LoadNewApiCheckinJournal()
    {
        NewApiCheckinJournalReadable = true;
        if (demo || !File.Exists(NewApiCheckinJournalFile)) return new NewApiCheckinJournal();
        try
        {
            var bytes = ProtectedData.Unprotect(File.ReadAllBytes(NewApiCheckinJournalFile), null, DataProtectionScope.CurrentUser);
            try
            {
                var journal = JsonSerializer.Deserialize<NewApiCheckinJournal>(bytes) ?? throw new JsonException("Invalid journal.");
                if (journal.SchemaVersion != 1) throw new JsonException("Unknown journal version.");
                journal.Attempts ??= [];
                journal.LatestServerDates ??= new(StringComparer.Ordinal);
                return journal;
            }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (Exception ex) when (ex is IOException or CryptographicException or JsonException or UnauthorizedAccessException)
        {
            NewApiCheckinJournalReadable = false;
            Warning = "本地 New-API 签到记录无法读取，已暂停自动签到以防重复。";
            return new NewApiCheckinJournal();
        }
    }

    public void SaveNewApiCheckinJournal(NewApiCheckinJournal journal)
    {
        if (demo) return;
        if (!NewApiCheckinJournalReadable) throw new IOException("原 New-API 签到记录损坏，未覆盖原文件。");
        var bytes = JsonSerializer.SerializeToUtf8Bytes(journal);
        try { AtomicWrite(NewApiCheckinJournalFile, ProtectedData.Protect(bytes, null, DataProtectionScope.CurrentUser)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private static bool HasInvalidSecret(string? value) =>
        !string.IsNullOrEmpty(value) && (value.Length > 32768 || value.Any(char.IsControl));

    private void AtomicWrite(string target, byte[] bytes)
    {
        Directory.CreateDirectory(DirectoryPath);
        var temp = target + ".tmp";
        File.WriteAllBytes(temp, bytes);
        File.Move(temp, target, true);
    }

}
