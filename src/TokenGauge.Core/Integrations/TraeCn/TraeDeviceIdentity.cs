using System.Text.Json;

namespace TokenGauge.Core;

public static class TraeDeviceIdentity
{
    private const string StorageKeyPrefix = "iCubeAuthInfo://icube-dc:";

    public static string? TryReadInstalledDeviceId()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(appData)) return null;
        foreach (var product in new[] { "Trae CN", "TRAE SOLO CN" })
        {
            var path = Path.Combine(appData, product, "User", "globalStorage", "storage.json");
            try
            {
                if (!File.Exists(path)) continue;
                var json = File.ReadAllText(path);
                if (ExtractDeviceId(json) is { } deviceId) return deviceId;
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (JsonException) { }
        }
        return null;
    }

    internal static string? ExtractDeviceId(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (!property.Name.StartsWith(StorageKeyPrefix, StringComparison.Ordinal)) continue;
            var deviceId = property.Name[StorageKeyPrefix.Length..];
            if (deviceId.Length is >= 1 and <= 24 && deviceId.Any(c => c is < '0' or > '9') is false && deviceId.Any(c => c != '0'))
                return deviceId;
        }
        return null;
    }
}
