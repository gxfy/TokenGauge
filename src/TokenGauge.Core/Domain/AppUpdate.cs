using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TokenGauge.Core;

public sealed record AppVersion(int Major, int Minor, int Patch, int Revision = 0, string PreRelease = "")
    : IComparable<AppVersion>
{
    public string NormalizedString
    {
        get
        {
            var core = Revision > 0 ? $"{Major}.{Minor}.{Patch}.{Revision}" : $"{Major}.{Minor}.{Patch}";
            return string.IsNullOrEmpty(PreRelease) ? core : $"{core}-{PreRelease}";
        }
    }

    public override string ToString() => NormalizedString;

    public static bool TryParse(string? raw, out AppVersion version)
    {
        version = default!;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var text = raw.Trim();
        if (text.StartsWith('v') || text.StartsWith('V')) text = text[1..];
        if (text.Length == 0 || text.Length > 64) return false;

        var plusIndex = text.IndexOf('+');
        if (plusIndex >= 0) text = text[..plusIndex];

        var preRelease = "";
        var dashIndex = text.IndexOf('-');
        if (dashIndex >= 0)
        {
            preRelease = text[(dashIndex + 1)..];
            text = text[..dashIndex];
            if (string.IsNullOrWhiteSpace(preRelease) || !IsValidPreRelease(preRelease)) return false;
        }

        var parts = text.Split('.');
        if (parts.Length is < 2 or > 4) return false;
        var numbers = new int[4];
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (part.Length == 0 || part.Length > 9 || !part.All(char.IsAsciiDigit)) return false;
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value < 0)
                return false;
            numbers[i] = value;
        }

        version = new AppVersion(numbers[0], numbers[1], numbers[2], numbers[3], preRelease);
        return true;
    }

    public static AppVersion Parse(string raw) =>
        TryParse(raw, out var parsed)
            ? parsed
            : throw new FormatException($"无法识别的版本号：{raw}");

    public int CompareTo(AppVersion? other)
    {
        if (other is null) return 1;
        var cmp = Major.CompareTo(other.Major);
        if (cmp != 0) return cmp;
        cmp = Minor.CompareTo(other.Minor);
        if (cmp != 0) return cmp;
        cmp = Patch.CompareTo(other.Patch);
        if (cmp != 0) return cmp;
        cmp = Revision.CompareTo(other.Revision);
        if (cmp != 0) return cmp;

        var thisPre = !string.IsNullOrEmpty(PreRelease);
        var otherPre = !string.IsNullOrEmpty(other.PreRelease);
        if (!thisPre && !otherPre) return 0;
        if (!thisPre) return 1;
        if (!otherPre) return -1;

        var leftIds = PreRelease.Split('.');
        var rightIds = other.PreRelease.Split('.');
        var count = Math.Min(leftIds.Length, rightIds.Length);
        for (var i = 0; i < count; i++)
        {
            var leftNumeric = int.TryParse(leftIds[i], NumberStyles.None, CultureInfo.InvariantCulture, out var leftNum);
            var rightNumeric = int.TryParse(rightIds[i], NumberStyles.None, CultureInfo.InvariantCulture, out var rightNum);
            if (leftNumeric && rightNumeric) cmp = leftNum.CompareTo(rightNum);
            else if (leftNumeric) cmp = -1;
            else if (rightNumeric) cmp = 1;
            else cmp = string.CompareOrdinal(leftIds[i], rightIds[i]);
            if (cmp != 0) return cmp;
        }
        return leftIds.Length.CompareTo(rightIds.Length);
    }

    public static bool operator >(AppVersion left, AppVersion right) => left.CompareTo(right) > 0;
    public static bool operator <(AppVersion left, AppVersion right) => left.CompareTo(right) < 0;
    public static bool operator >=(AppVersion left, AppVersion right) => left.CompareTo(right) >= 0;
    public static bool operator <=(AppVersion left, AppVersion right) => left.CompareTo(right) <= 0;

    private static bool IsValidPreRelease(string text)
    {
        var ids = text.Split('.');
        foreach (var id in ids)
        {
            if (id.Length == 0) return false;
            foreach (var ch in id)
            {
                if (!(char.IsAsciiLetterOrDigit(ch) || ch == '-')) return false;
            }
        }
        return true;
    }
}

public sealed record AppUpdateOriginRule(string Host, int Port, string? RequiredPathPrefix = null)
{
    public bool Matches(Uri uri, bool allowLoopbackHttp = false)
    {
        if (!uri.IsAbsoluteUri) return false;
        if (!string.IsNullOrEmpty(uri.UserInfo)) return false;

        var isHttps = string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        var isTestHttp = allowLoopbackHttp && uri.IsLoopback &&
            string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase);
        if (!isHttps && !isTestHttp) return false;

        if (!string.Equals(uri.Host, Host, StringComparison.OrdinalIgnoreCase)) return false;
        if (uri.Port != Port) return false;

        if (ContainsPathTraversal(uri)) return false;

        if (!string.IsNullOrEmpty(RequiredPathPrefix))
        {
            var normalizedPrefix = RequiredPathPrefix.EndsWith('/') ? RequiredPathPrefix : RequiredPathPrefix + "/";
            if (!uri.AbsolutePath.StartsWith(normalizedPrefix, StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    internal static bool ContainsPathTraversal(Uri uri)
    {
        var raw = uri.OriginalString;
        if (raw.Contains("..", StringComparison.Ordinal) ||
            raw.Contains('\\') ||
            raw.Contains("%2e", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("%2f", StringComparison.OrdinalIgnoreCase) ||
            raw.Contains("%5c", StringComparison.OrdinalIgnoreCase))
            return true;

        var decoded = Uri.UnescapeDataString(uri.AbsolutePath);
        if (decoded.Contains("..", StringComparison.Ordinal) || decoded.Contains('\\'))
            return true;
        return false;
    }
}

public sealed record AppUpdateSource(
    string Name,
    Uri ManifestUri,
    Uri BaseUri,
    IReadOnlyList<AppUpdateOriginRule> AllowedDownloadOrigins)
{
    internal bool IsRegistry => Name == "github-packages";

    public bool IsTrustedManifestUri(Uri uri, bool allowLoopbackHttp = false) =>
        IsRegistry ? uri.IsAbsoluteUri && uri.OriginalString == ManifestUri.OriginalString : IsTrustedDownloadUri(uri, allowLoopbackHttp);

    public bool IsTrustedDownloadUri(Uri uri, bool allowLoopbackHttp = false) =>
        AllowedDownloadOrigins.Any(rule => rule.Matches(uri, allowLoopbackHttp)) &&
        (!IsRegistry || (string.IsNullOrEmpty(uri.Query) && string.IsNullOrEmpty(uri.Fragment) &&
            uri.AbsolutePath.StartsWith(AppUpdateOrigins.BlobPath, StringComparison.Ordinal) &&
            AppUpdateOrigins.IsDigest(uri.AbsolutePath[AppUpdateOrigins.BlobPath.Length..])));
}

public static class AppUpdateOrigins
{
    public const string PrimaryHost = "ghcr.io";
    public const string Package = "gxfy/tokengauge";
    public const string BlobPath = "/v2/" + Package + "/blobs/";
    public const string DefaultBaseUrl = "https://" + PrimaryHost + BlobPath;
    public const string DefaultManifestUrl = "https://" + PrimaryHost + "/v2/" + Package + "/manifests/latest";
    internal const string TokenUrl = "https://" + PrimaryHost + "/token?service=ghcr.io&scope=repository:" + Package + ":pull";
    internal const string OciManifestType = "application/vnd.oci.image.manifest.v1+json";
    internal const string UpdateConfigType = "application/vnd.tokengauge.update.v1+json";
    internal const string RegistryCdnHost = "pkg-containers.githubusercontent.com";

    internal static bool IsRegistryCdnBlobPath(string path, string digest)
    {
        const string shardPrefix = "/ghcrblobs";
        var blobSuffix = "/blobs/" + digest;
        return path == "/ghcr1" + blobSuffix ||
            (path.Length == shardPrefix.Length + 2 + blobSuffix.Length &&
             path.StartsWith(shardPrefix, StringComparison.Ordinal) &&
             char.IsAsciiDigit(path[shardPrefix.Length]) &&
             char.IsAsciiDigit(path[shardPrefix.Length + 1]) &&
             path.EndsWith(blobSuffix, StringComparison.Ordinal));
    }

    internal static bool IsDigest(string value) => value.StartsWith("sha256:", StringComparison.Ordinal) &&
        AppUpdateManifestParser.IsValidSha256(value[7..]) && value.Length == 71;

    public static readonly IReadOnlyList<AppUpdateSource> DefaultSources =
    [
        new("github-packages", new Uri(DefaultManifestUrl), new Uri(DefaultBaseUrl),
            [new AppUpdateOriginRule(PrimaryHost, 443, BlobPath)])
    ];
}

public sealed record AppUpdateAsset(
    string Name,
    string Platform,
    string Kind,
    Uri DownloadUri,
    long Size,
    string Sha256);

public sealed record AppUpdateManifest(
    AppVersion Version,
    DateTimeOffset? PublishedAt,
    string Notes,
    AppVersion? MinUpgradeFrom,
    IReadOnlyList<AppUpdateAsset> Assets,
    AppUpdateAsset InstallerAsset,
    string SourceName);

public enum AppUpdateAvailability
{
    UpToDate,
    UpdateAvailable,
    UpgradeUnsupported
}

public sealed record AppUpdateCheckResult(
    AppUpdateAvailability Availability,
    AppVersion CurrentVersion,
    AppUpdateManifest? Manifest,
    DateTimeOffset CheckedAt,
    string Message);

public enum AppUpdateStage
{
    Idle,
    Checking,
    UpToDate,
    Available,
    Downloading,
    Verifying,
    ReadyToInstall,
    Launching,
    Failed
}

public sealed record AppUpdateProgress(AppUpdateStage Stage, long BytesReceived, long? TotalBytes)
{
    public double Percent => TotalBytes is > 0
        ? Math.Clamp((double)BytesReceived * 100.0 / TotalBytes.Value, 0.0, 100.0)
        : 0.0;
}

public enum AppUpdateErrorKind
{
    Network,
    Timeout,
    ServerError,
    NotFound,
    InvalidManifest,
    UntrustedSource,
    HashMismatch,
    SizeExceeded,
    IoError,
    Cancelled
}

public sealed class AppUpdateException(
    string message,
    AppUpdateErrorKind kind,
    int? statusCode = null,
    Exception? inner = null)
    : Exception(message, inner)
{
    public AppUpdateErrorKind Kind { get; } = kind;
    public int? StatusCode { get; } = statusCode;
}

public interface IAppUpdateClient
{
    Task<AppUpdateManifest> FetchManifestAsync(CancellationToken ct = default);
    Task<string> DownloadInstallerAsync(
        AppUpdateManifest manifest,
        string destinationPartPath,
        IProgress<AppUpdateProgress>? progress = null,
        CancellationToken ct = default);
}

public static partial class AppUpdateManifestParser
{
    public const int MaxManifestBytes = 256 * 1024;
    public const long MaxInstallerBytes = 512L * 1024 * 1024;
    public const int MaxNotesLength = 16 * 1024;

    [GeneratedRegex("^[0-9a-fA-F]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256Regex();

    [GeneratedRegex("^[A-Za-z0-9._-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeFileNameRegex();

    public static bool IsValidSha256(string? value) =>
        !string.IsNullOrWhiteSpace(value) && Sha256Regex().IsMatch(value.Trim());

    public static bool IsSafeAssetFileName(string? value)
    {
        if (string.IsNullOrEmpty(value)) return false;
        if (value.Length > 128) return false;
        if (value is "." or ".." || value.Contains("..", StringComparison.Ordinal)) return false;
        if (value.Contains('/') || value.Contains('\\') || value.Contains(':')) return false;
        if (value != value.Trim()) return false;
        if (!SafeFileNameRegex().IsMatch(value)) return false;
        return string.Equals(Path.GetFileName(value), value, StringComparison.Ordinal);
    }

    public static AppUpdateManifest Parse(
        JsonElement root,
        AppUpdateSource source,
        bool allowLoopbackHttp = false)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new AppUpdateException("更新清单格式无效。", AppUpdateErrorKind.InvalidManifest);

        var versionText = ReadString(root, "version");
        if (!AppVersion.TryParse(versionText, out var version))
            throw new AppUpdateException("更新清单中的版本号无效。", AppUpdateErrorKind.InvalidManifest);

        DateTimeOffset? publishedAt = null;
        var publishedText = ReadString(root, "publishedAt");
        if (string.IsNullOrEmpty(publishedText)) publishedText = ReadString(root, "published_at");
        if (!string.IsNullOrEmpty(publishedText) &&
            DateTimeOffset.TryParse(publishedText, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsedDate))
        {
            publishedAt = parsedDate;
        }

        var notes = ReadString(root, "notes");
        if (string.IsNullOrEmpty(notes)) notes = ReadString(root, "body");
        if (notes.Length > MaxNotesLength) notes = notes[..MaxNotesLength];

        AppVersion? minUpgradeFrom = null;
        var minText = ReadString(root, "minUpgradeFrom");
        if (string.IsNullOrEmpty(minText)) minText = ReadString(root, "min_upgrade_from");
        if (!string.IsNullOrWhiteSpace(minText))
        {
            if (!AppVersion.TryParse(minText, out var parsedMin))
                throw new AppUpdateException("更新清单中的最低兼容版本号无效。", AppUpdateErrorKind.InvalidManifest);
            minUpgradeFrom = parsedMin;
        }

        if (!root.TryGetProperty("assets", out var assetsEl) || assetsEl.ValueKind != JsonValueKind.Array)
            throw new AppUpdateException("更新清单缺少安装文件列表。", AppUpdateErrorKind.InvalidManifest);

        var assets = new List<AppUpdateAsset>();
        foreach (var item in assetsEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var name = ReadString(item, "name").Trim();
            if (!IsSafeAssetFileName(name))
                throw new AppUpdateException("更新清单包含不安全的文件名。", AppUpdateErrorKind.InvalidManifest);

            var platform = ReadString(item, "platform").Trim();
            var kind = ReadString(item, "kind").Trim();
            var rawUrl = ReadString(item, "url").Trim();
            var sha256Raw = ReadString(item, "sha256").Trim();
            var size = ReadInt64(item, "size");

            if (!IsValidSha256(sha256Raw))
                throw new AppUpdateException($"更新文件 {name} 缺少有效的 SHA-256 校验值。", AppUpdateErrorKind.InvalidManifest);
            if (size is null or <= 0 or > MaxInstallerBytes)
                throw new AppUpdateException($"更新文件 {name} 的体积无效或超出限制。", AppUpdateErrorKind.InvalidManifest);

            var downloadUri = ResolveAssetUri(rawUrl, name, source, allowLoopbackHttp);
            if (source.IsRegistry && !downloadUri.AbsolutePath.EndsWith("sha256:" + sha256Raw, StringComparison.OrdinalIgnoreCase))
                throw new AppUpdateException("安装文件地址与清单校验值不一致。", AppUpdateErrorKind.InvalidManifest);
            assets.Add(new AppUpdateAsset(name, platform, kind, downloadUri, size.Value, sha256Raw.ToLowerInvariant()));
        }

        var installer = SelectWindowsX64Installer(assets);
        if (installer is null)
            throw new AppUpdateException("更新清单中未找到 Windows x64 安装包。", AppUpdateErrorKind.InvalidManifest);

        return new AppUpdateManifest(version, publishedAt, notes.Trim(), minUpgradeFrom, assets, installer, source.Name);
    }

    public static AppUpdateCheckResult Evaluate(
        AppVersion currentVersion,
        AppUpdateManifest manifest,
        DateTimeOffset checkedAt)
    {
        if (manifest.Version <= currentVersion)
        {
            return new AppUpdateCheckResult(
                AppUpdateAvailability.UpToDate,
                currentVersion,
                manifest,
                checkedAt,
                $"当前已是最新版本（v{currentVersion.NormalizedString}）。");
        }

        if (manifest.MinUpgradeFrom is { } min && currentVersion < min)
        {
            return new AppUpdateCheckResult(
                AppUpdateAvailability.UpgradeUnsupported,
                currentVersion,
                manifest,
                checkedAt,
                $"当前版本 v{currentVersion.NormalizedString} 低于在线升级要求（需 v{min.NormalizedString} 及以上），请手动下载新安装包覆盖安装。");
        }

        return new AppUpdateCheckResult(
            AppUpdateAvailability.UpdateAvailable,
            currentVersion,
            manifest,
            checkedAt,
            $"发现新版本 v{manifest.Version.NormalizedString}。");
    }

    public static AppUpdateAsset? SelectWindowsX64Installer(IReadOnlyList<AppUpdateAsset> assets)
    {
        foreach (var asset in assets)
        {
            if (string.Equals(asset.Platform, "windows-x64", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(asset.Kind, "installer", StringComparison.OrdinalIgnoreCase) &&
                asset.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                return asset;
            }
        }
        foreach (var asset in assets)
        {
            if (asset.Name.EndsWith("-windows-x64-setup.exe", StringComparison.OrdinalIgnoreCase))
                return asset;
        }
        return null;
    }

    private static Uri ResolveAssetUri(
        string rawUrl,
        string safeFileName,
        AppUpdateSource source,
        bool allowLoopbackHttp)
    {
        Uri resolved;
        if (string.IsNullOrEmpty(rawUrl))
        {
            resolved = new Uri(source.BaseUri, safeFileName);
        }
        else if (!rawUrl.Contains("://", StringComparison.Ordinal))
        {
            if (!IsSafeAssetFileName(rawUrl))
                throw new AppUpdateException("更新清单包含非法的相对下载地址。", AppUpdateErrorKind.UntrustedSource);
            resolved = new Uri(source.BaseUri, rawUrl);
        }
        else if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var parsed))
        {
            throw new AppUpdateException("更新清单中的下载地址无效。", AppUpdateErrorKind.InvalidManifest);
        }
        else
        {
            resolved = parsed;
        }

        if (!source.IsTrustedDownloadUri(resolved, allowLoopbackHttp))
            throw new AppUpdateException("更新下载地址不在受信任的 HTTPS 来源白名单内。", AppUpdateErrorKind.UntrustedSource);

        return resolved;
    }

    private static string ReadString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.String
            ? field.GetString() ?? ""
            : "";

    private static long? ReadInt64(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.Number && field.TryGetInt64(out var value)
            ? value
            : null;
}
