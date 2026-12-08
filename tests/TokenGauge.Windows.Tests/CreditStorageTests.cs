using System.Text;
using System.Security.Cryptography;
using TokenGauge.Core;
using Xunit;

namespace TokenGauge.Tests;

public class CreditStorageTests
{
    [Fact]
    public async Task ProvidersAreIsolatedAndIdentityAndJournalSurviveLogout()
    {
        var path = Path.Combine(Path.GetTempPath(), "TokenGauge-credit-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var trae = new CreditStorage(CreditProvider.Trae, path, static () => null); var work = new CreditStorage(CreditProvider.WorkBuddy, directory: path); var doubao = new CreditStorage(CreditProvider.Doubao, directory: path);
            var identity = await trae.GetIdentityAsync(default);
            await trae.SaveSessionAsync(new() { Provider = CreditProvider.Trae, AccountId = "fictional-trae", AccessToken = "fictional-trae-token", Identity = identity }, default);
            await work.SaveSessionAsync(new() { Provider = CreditProvider.WorkBuddy, AccountId = "fictional-wb", AccessToken = "fictional-wb-token", Domain = "www.codebuddy.cn" }, default);
            await doubao.SaveSessionAsync(new() { Provider = CreditProvider.Doubao, AccountId = "fictional-db", Cookie = "sessionid=fictional-cookie" }, default);
            var journal = new CreditJournal(); journal.Attempts.Add("fictional-trae:2026-11-16", new() { State = CreditAttemptState.Uncertain }); await trae.SaveJournalAsync(journal, default);
            foreach (var file in Directory.GetFiles(path)) { var content = Encoding.UTF8.GetString(await File.ReadAllBytesAsync(file)); Assert.DoesNotContain("fictional", content); Assert.DoesNotContain("PRIVATE KEY", content); }
            Assert.Equal("fictional-wb", (await work.LoadSessionAsync(default))!.AccountId); Assert.Equal("fictional-db", (await doubao.LoadSessionAsync(default))!.AccountId);
            await trae.SaveSessionAsync(null, default); Assert.Null(await trae.LoadSessionAsync(default)); Assert.Single((await trae.LoadJournalAsync(default)).Attempts);
            Assert.Equal(identity.PrivateKey, (await new CreditStorage(CreditProvider.Trae, path, static () => null).GetIdentityAsync(default)).PrivateKey);
            Assert.NotNull(await work.LoadSessionAsync(default));
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }
    [Fact]
    public async Task OldTraeIdentityOnlyMigratesItsPublicVersion()
    {
        var path = Path.Combine(Path.GetTempPath(), "TokenGauge-credit-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new CreditStorage(CreditProvider.Trae, path, static () => null);
            var current = await store.GetIdentityAsync(default);
            var device = current.DeviceId; var key = current.PrivateKey;
            current.AppVersion = "3.5.54";
            var payload = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(current);
            await File.WriteAllBytesAsync(Path.Combine(path, "credits-trae-cn-identity.bin"), ProtectedData.Protect(payload, null, DataProtectionScope.CurrentUser));
            var migrated = await store.GetIdentityAsync(default);
            Assert.Equal(CreditIdentity.CurrentTraeAppVersion, migrated.AppVersion); Assert.Equal(device, migrated.DeviceId); Assert.Equal(key, migrated.PrivateKey);
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }
    [Fact]
    public async Task LegacyTraeGuidDeviceIdMigratesToNumericId()
    {
        var path = Path.Combine(Path.GetTempPath(), "TokenGauge-credit-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new CreditStorage(CreditProvider.Trae, path, static () => null); var current = await store.GetIdentityAsync(default);
            current.DeviceId = "0123456789abcdef0123456789abcdef";
            var payload = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(current);
            await File.WriteAllBytesAsync(Path.Combine(path, "credits-trae-cn-identity.bin"), ProtectedData.Protect(payload, null, DataProtectionScope.CurrentUser));
            var migrated = await store.GetIdentityAsync(default);
            Assert.NotEqual("0", migrated.DeviceId); Assert.Equal(16, migrated.DeviceId.Length); Assert.All(migrated.DeviceId, c => Assert.InRange(c, '0', '9'));
            Assert.Equal(current.MachineId, migrated.MachineId); Assert.Equal(current.PublicKey, migrated.PublicKey);
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }
    [Theory]
    [InlineData(null)]
    [InlineData("12345678")]
    public async Task PlaceholderTraeDeviceIdIsMigratedWhenLoadingSession(string? installedDeviceId)
    {
        var path = Path.Combine(Path.GetTempPath(), "TokenGauge-credit-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var initial = new CreditStorage(CreditProvider.Trae, path, static () => null);
            var identity = await initial.GetIdentityAsync(default);
            var expectedDeviceId = installedDeviceId ?? identity.DeviceId;
            identity.DeviceId = "0";
            await initial.SaveSessionAsync(new() { Provider = CreditProvider.Trae, AccountId = "fictional-trae", AccessToken = "fictional-access", Identity = identity }, default);
            var store = new CreditStorage(CreditProvider.Trae, path, () => installedDeviceId);
            var loaded = await store.LoadSessionAsync(default);
            Assert.NotNull(loaded);
            Assert.Equal(expectedDeviceId, loaded!.Identity!.DeviceId);
            Assert.Equal(expectedDeviceId, loaded.DeviceId);
            Assert.Equal(identity.PublicKey, loaded.Identity.PublicKey);
            Assert.Equal(expectedDeviceId, (await initial.GetIdentityAsync(default)).DeviceId);

            var saved = await File.ReadAllBytesAsync(Path.Combine(path, "credits-trae-cn-session.bin"));
            var persisted = System.Text.Json.JsonSerializer.Deserialize<CreditSession>(ProtectedData.Unprotect(saved, null, DataProtectionScope.CurrentUser));
            Assert.Equal(expectedDeviceId, persisted!.Identity!.DeviceId);
            Assert.Equal(expectedDeviceId, persisted.DeviceId);
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }
    [Theory]
    [InlineData("settings.json", "{\"SchemaVersion\":99}")]
    [InlineData("journal.bin", "fictional-unreadable")]
    public async Task InvalidSettingsOrJournalArePreservedAndBlockWrites(string suffix, string text)
    {
        var path = Path.Combine(Path.GetTempPath(), "TokenGauge-credit-test-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(path);
        try
        {
            var file = Path.Combine(path, "credits-workbuddy-cn-" + suffix); await File.WriteAllTextAsync(file, text); var store = new CreditStorage(CreditProvider.WorkBuddy, directory: path);
            await Assert.ThrowsAsync<IOException>(async () => { if (suffix == "settings.json") await store.LoadSettingsAsync(default); else await store.LoadJournalAsync(default); });
            await Assert.ThrowsAsync<IOException>(() => store.SaveJournalAsync(new(), default)); await Assert.ThrowsAsync<IOException>(() => store.SaveSettingsAsync(new(), default)); Assert.Equal(text, await File.ReadAllTextAsync(file));
        }
        finally { Directory.Delete(path, true); }
    }
    [Fact]
    public async Task DemoDoesNotReadOrChangeProductionLikeDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "TokenGauge-credit-test-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(path);
        try
        {
            var file = Path.Combine(path, "credits-doubao-desktop-settings.json"); await File.WriteAllTextAsync(file, "sentinel"); var store = new CreditStorage(CreditProvider.Doubao, true, path);
            Assert.False((await store.LoadSettingsAsync(default)).AutoClaim); Assert.Null(await store.LoadSessionAsync(default));
            await store.SaveSettingsAsync(new(), default); await store.SaveJournalAsync(new(), default); await store.GetIdentityAsync(default); Assert.Single(Directory.GetFiles(path)); Assert.Equal("sentinel", await File.ReadAllTextAsync(file));
        }
        finally { Directory.Delete(path, true); }
    }
    [Fact]
    public async Task LegacyDailyJournalAndRetryHistoryRoundTripWithoutLosingErrors()
    {
        var path = Path.Combine(Path.GetTempPath(), "TokenGauge-credit-test-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(path);
        try
        {
            var file = Path.Combine(path, "credits-trae-cn-journal.bin");
            var oldPayload = Encoding.UTF8.GetBytes("{\"SchemaVersion\":1,\"Attempts\":{\"fictional-user:2026-11-17\":{\"State\":2,\"At\":\"2026-11-16T16:02:39Z\",\"Message\":\"请求待核对\"}},\"LatestDays\":{\"fictional-user\":\"2026-11-17\"}}");
            await File.WriteAllBytesAsync(file, ProtectedData.Protect(oldPayload, null, DataProtectionScope.CurrentUser));
            var store = new CreditStorage(CreditProvider.Trae, directory: path);
            var journal = await store.LoadJournalAsync(default); var attempt = Assert.Single(journal.Attempts).Value;
            Assert.Null(attempt.Error); Assert.Empty(attempt.PreviousAttempts); var at = attempt.At;
            attempt.Error = new() { Kind = CreditAttemptFailure.Website, BusinessCode = "9074", HttpStatusCode = 200 };
            attempt.PreviousAttempts.Add(new(attempt.State, attempt.At, attempt.Message, attempt.Error));
            attempt.State = CreditAttemptState.Confirmed; attempt.At = at.AddMinutes(5); attempt.Error = null;
            await store.SaveJournalAsync(journal, default);
            var reloaded = await new CreditStorage(CreditProvider.Trae, directory: path).LoadJournalAsync(default);
            var saved = Assert.Single(reloaded.Attempts).Value;
            Assert.Equal(CreditAttemptState.Confirmed, saved.State); Assert.Equal(at.AddMinutes(5), saved.At); Assert.Null(saved.Error);
            var previous = Assert.Single(saved.PreviousAttempts);
            Assert.Equal(CreditAttemptState.Uncertain, previous.State); Assert.Equal(at, previous.At);
            Assert.Equal("9074", previous.Error!.BusinessCode); Assert.Equal(200, previous.Error.HttpStatusCode);
            Assert.Equal(new DateOnly(2026, 11, 17), reloaded.LatestDays["fictional-user"]);
            Assert.DoesNotContain("9074", Encoding.UTF8.GetString(await File.ReadAllBytesAsync(file)));
        }
        finally { Directory.Delete(path, true); }
    }
    [Theory]
    [InlineData("{\"Kind\":0,\"BusinessCode\":\"fictional-secret-message\"}")]
    [InlineData("{\"Kind\":0,\"BusinessCode\":\"1234567890123\"}")]
    [InlineData("{\"Kind\":99}")]
    [InlineData("{\"Kind\":0,\"HttpStatusCode\":999}")]
    public async Task InvalidErrorDiagnosticsPreserveTheJournalAndBlockOverwriting(string diagnostic)
    {
        var path = Path.Combine(Path.GetTempPath(), "TokenGauge-credit-test-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(path);
        try
        {
            var file = Path.Combine(path, "credits-trae-cn-journal.bin");
            var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes("{\"Attempts\":{\"fictional-user:2026-11-17\":{\"Error\":" + diagnostic + "}}}"), null, DataProtectionScope.CurrentUser);
            await File.WriteAllBytesAsync(file, bytes); var store = new CreditStorage(CreditProvider.Trae, directory: path);
            await Assert.ThrowsAsync<IOException>(() => store.LoadJournalAsync(default));
            await Assert.ThrowsAsync<IOException>(() => store.SaveJournalAsync(new(), default));
            Assert.Equal(bytes, await File.ReadAllBytesAsync(file));
        }
        finally { Directory.Delete(path, true); }
    }
    [Theory]
    [InlineData("null")]
    [InlineData("[null]")]
    [InlineData("[{\"State\":99}]")]
    [InlineData("[{\"Message\":null}]")]
    [InlineData("[{\"Error\":{\"BusinessCode\":\"fictional-secret\"}}]")]
    public async Task InvalidRetryHistoryPreservesTheJournalAndBlocksWrites(string history)
    {
        var path = Path.Combine(Path.GetTempPath(), "TokenGauge-credit-test-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(path);
        try
        {
            var file = Path.Combine(path, "credits-workbuddy-cn-journal.bin");
            var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes("{\"Attempts\":{\"fictional-user:2026-11-17\":{\"PreviousAttempts\":" + history + "}}}"), null, DataProtectionScope.CurrentUser);
            await File.WriteAllBytesAsync(file, bytes); var store = new CreditStorage(CreditProvider.WorkBuddy, directory: path);
            await Assert.ThrowsAsync<IOException>(() => store.LoadJournalAsync(default));
            await Assert.ThrowsAsync<IOException>(() => store.SaveJournalAsync(new(), default)); Assert.Equal(bytes, await File.ReadAllBytesAsync(file));
        }
        finally { Directory.Delete(path, true); }
    }
    [Fact]
    public async Task OldTraeSessionOnlyMigratesItsPublicVersion()
    {
        var path = Path.Combine(Path.GetTempPath(), "TokenGauge-credit-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new CreditStorage(CreditProvider.Trae, path, static () => null);
            var identity = await store.GetIdentityAsync(default);
            var device = identity.DeviceId; var key = identity.PrivateKey; identity.AppVersion = "3.5.54";
            await store.SaveSessionAsync(new() { Provider = CreditProvider.Trae, AccountId = "fictional-trae", AccessToken = "fictional-access", Identity = identity }, default);
            var migrated = await store.LoadSessionAsync(default);
            Assert.Equal(CreditIdentity.CurrentTraeAppVersion, migrated!.Identity!.AppVersion);
            Assert.Equal(device, migrated.Identity.DeviceId); Assert.Equal(key, migrated.Identity.PrivateKey);
            var reloaded = await new CreditStorage(CreditProvider.Trae, path, static () => null).LoadSessionAsync(default);
            Assert.Equal(CreditIdentity.CurrentTraeAppVersion, reloaded!.Identity!.AppVersion);
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }
    [Fact]
    public async Task MiniMaxSessionAndDoubaoSilentSettingRoundTripWithDpapiProtection()
    {
        var path = Path.Combine(Path.GetTempPath(), "TokenGauge-credit-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var mm = new CreditStorage(CreditProvider.MiniMax, directory: path);
            await mm.SaveSessionAsync(new()
            {
                Provider = CreditProvider.MiniMax,
                AccountId = "fictional-mm-uid",
                Name = "虚构海螺",
                AccessToken = "fictional-mmoat-secret",
                RefreshToken = "fictional-mmort-secret",
                Domain = "agent.minimaxi.com"
            }, default);
            var rawSession = Encoding.UTF8.GetString(await File.ReadAllBytesAsync(Path.Combine(path, "credits-minimax-code-cn-session.bin")));
            Assert.DoesNotContain("fictional-mmoat-secret", rawSession);
            Assert.DoesNotContain("fictional-mmort-secret", rawSession);
            var loaded = await mm.LoadSessionAsync(default);
            Assert.NotNull(loaded);
            Assert.Equal("fictional-mm-uid", loaded!.AccountId);
            Assert.Equal("fictional-mmort-secret", loaded.RefreshToken);

            var db = new CreditStorage(CreditProvider.Doubao, directory: path);
            await db.SaveSettingsAsync(new() { AutoDoubaoDesktop = true, DoubaoSilentDesktop = true, RunAt = "08:20", RefreshMinutes = 15 }, default);
            var dbSettings = await db.LoadSettingsAsync(default);
            Assert.True(dbSettings.AutoDoubaoDesktop);
            Assert.True(dbSettings.DoubaoSilentDesktop);
            Assert.Equal("08:20", dbSettings.RunAt);
        }
        finally { if (Directory.Exists(path)) Directory.Delete(path, true); }
    }
}
