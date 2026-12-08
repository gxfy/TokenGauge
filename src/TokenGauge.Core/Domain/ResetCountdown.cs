namespace TokenGauge.Core;

public static class ResetCountdown
{
    public static string Format(DateTimeOffset? resetsAt, DateTimeOffset now)
    {
        if (resetsAt is not { } reset) return "—";
        if (reset <= now) return "待更新";
        var remaining = TimeSpan.FromSeconds(Math.Ceiling((reset - now).TotalSeconds));
        if (remaining.TotalDays >= 1) return $"{(int)remaining.TotalDays}d {remaining.Hours}h";
        if (remaining.TotalHours >= 1) return $"{(int)remaining.TotalHours}h {remaining.Minutes}m";
        if (remaining.TotalMinutes >= 1) return $"{(int)remaining.TotalMinutes}m {remaining.Seconds}s";
        return $"{remaining.Seconds}s";
    }
}
