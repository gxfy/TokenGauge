using System.Globalization;

namespace TokenGauge.Core;

public sealed record SessionTokens(string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt);
public sealed record AccountInfo(long Id, string Name, string Platform, string Type, string Status,
    int? CurrentConcurrency = null, int? Concurrency = null, string Plan = "", string Groups = "");
public sealed record QuotaWindow(double UsedPercent, DateTimeOffset? ResetsAt)
{
    public double RemainingPercent => Math.Clamp(100 - UsedPercent, 0, 100);
    public string RemainingText => RemainingPercent.ToString("0.#", CultureInfo.InvariantCulture) + "%";
}
public sealed record AccountUsage(QuotaWindow? FiveHour, QuotaWindow? SevenDay, string? Error, DateTimeOffset FetchedAt)
{
    public bool HasData => FiveHour is not null || SevenDay is not null;
}

public static class RotationPolicy
{
    public static bool IsEligible(bool selected, AccountInfo account, bool available, bool capacityFresh) =>
        selected && available && capacityFresh && account.CurrentConcurrency is > 0;

    public static long? Next(IReadOnlyList<long> eligible, long? current)
    {
        if (eligible.Count == 0) return null;
        var index = current.HasValue ? eligible.ToList().IndexOf(current.Value) : -1;
        return eligible[(index + 1) % eligible.Count];
    }
}
