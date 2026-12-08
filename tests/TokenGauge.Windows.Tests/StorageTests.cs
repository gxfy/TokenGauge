using System.Text.Json;
using TokenGauge.Core;
using Xunit;

namespace TokenGauge.Tests;

public class StorageTests
{
    [Fact]
    public void AliasTruncationKeepsUnicodeGraphemes()
    {
        var settings = new MonitorSettings { Accounts = [new() { Id = 1, Alias = string.Concat(Enumerable.Repeat("👨‍👩‍👧‍👦", 41)) }] };
        settings.Normalize();
        Assert.Equal(string.Concat(Enumerable.Repeat("👨‍👩‍👧‍👦", 40)), settings.Accounts[0].Alias);
    }
    [Fact]
    public void SettingsNormalizeBoundsWithoutChangingSelectionOrder()
    {
        var settings = new MonitorSettings { CapacityRefreshSeconds = 0, RefreshSeconds = 1, Accounts = [new() { Id = 3 }, new() { Id = 1 }, new() { Id = 3 }] };
        settings.Normalize(); Assert.Equal(5, settings.CapacityRefreshSeconds); Assert.Equal(30, settings.RefreshSeconds);
        Assert.Equal(new long[] { 3, 1 }, settings.Accounts.Select(a => a.Id));
    }
    [Fact]
    public void ProtectedSessionIsNotPlaintextAndRoundTrips()
    {
        var directory = Path.Combine(Path.GetTempPath(), "TokenGauge-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new Storage(false, directory);
            var session = new SessionTokens("fictional-access", "fictional-refresh", DateTimeOffset.UtcNow.AddHours(1));
            store.SaveSession(session);
            Assert.DoesNotContain("fictional-access", System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(directory, "session.bin"))));
            Assert.Equal(session, store.LoadSession()); store.ClearSession(); Assert.Null(store.LoadSession());
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, true); }
    }
    [Fact]
    public void UnknownSchemaCannotOverwriteOriginal()
    {
        var directory = Path.Combine(Path.GetTempPath(), "TokenGauge-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "settings.json"); const string original = "{\"SchemaVersion\":999}";
            File.WriteAllText(path, original); var store = new Storage(false, directory); store.LoadSettings();
            Assert.Throws<IOException>(() => store.SaveSettings(new())); Assert.Equal(original, File.ReadAllText(path));
        }
        finally { Directory.Delete(directory, true); }
    }
    [Fact]
    public void WidgetThemeDefaultsToSystemForLegacySettingsAndRoundTrips()
    {
        var legacy = JsonSerializer.Deserialize<MonitorSettings>("{\"SchemaVersion\":1,\"UseLightWidget\":false}")!;
        legacy.Normalize();
        Assert.Equal("System", legacy.WidgetTheme);
        legacy.WidgetTheme = "Dark";
        var restored = JsonSerializer.Deserialize<MonitorSettings>(JsonSerializer.Serialize(legacy))!;
        Assert.Equal("Dark", restored.WidgetTheme);
        restored.WidgetTheme = "invalid"; restored.Normalize(); Assert.Equal("System", restored.WidgetTheme);
    }

    [Fact]
    public void LegacyDisplaySwitchesMigrateWithoutChangingTheirBehavior()
    {
        var legacy = JsonSerializer.Deserialize<MonitorSettings>("{\"SchemaVersion\":1,\"ShowTraeOnHover\":false}")!;
        legacy.InitializeDisplayDefaults(new Dictionary<CreditProvider, bool>
        {
            [CreditProvider.Trae] = true,
            [CreditProvider.WorkBuddy] = false,
            [CreditProvider.Doubao] = true
        });

        Assert.True(legacy.ShowTraeInTaskbar);
        Assert.False(legacy.ShowWorkBuddyInTaskbar);
        Assert.True(legacy.ShowDoubaoInTaskbar);
        Assert.False(legacy.ShowTraeOnHover);
    }
}
