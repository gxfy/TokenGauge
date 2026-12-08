namespace TokenGauge.Core;

public readonly record struct TaskbarFrame(
    long? AccountId,
    CreditProvider? Credit = null,
    string? Sub2SiteId = null,
    bool Sub2UserSummary = false,
    string? NewApiSiteId = null)
{
    public static TaskbarFrame Empty => new(null);
    public static TaskbarFrame ForNewApiSite(string siteId) => new(null, NewApiSiteId: siteId);
}

public readonly record struct Sub2TaskbarTarget(string SiteId, long? AccountId, bool IsUserSummary)
{
    public TaskbarFrame ToFrame() => new(AccountId, Sub2SiteId: SiteId, Sub2UserSummary: IsUserSummary);
}

public static class TaskbarRotation
{
    public static TaskbarFrame Reconcile(TaskbarFrame current, IReadOnlyList<long> accountIds,
        IReadOnlyList<CreditProvider>? credits = null)
    {
        var frames = Frames(accountIds, credits);
        if (frames.Count == 0) return TaskbarFrame.Empty;
        return frames.Contains(current) ? current : frames[0];
    }

    public static TaskbarFrame Next(TaskbarFrame current, IReadOnlyList<long> accountIds,
        IReadOnlyList<CreditProvider>? credits = null)
    {
        var frames = Frames(accountIds, credits);
        if (frames.Count == 0) return TaskbarFrame.Empty;
        var index = frames.IndexOf(current);
        return frames[(index + 1 + frames.Count) % frames.Count];
    }

    public static TaskbarFrame ReconcileMultiSite(TaskbarFrame current, IReadOnlyList<Sub2TaskbarTarget> sub2Targets,
        IReadOnlyList<CreditProvider>? credits = null,
        IReadOnlyList<string>? newApiSiteIds = null)
    {
        var frames = MultiSiteFrames(sub2Targets, newApiSiteIds, credits);
        if (frames.Count == 0) return TaskbarFrame.Empty;
        return frames.Contains(current) ? current : frames[0];
    }

    public static TaskbarFrame NextMultiSite(TaskbarFrame current, IReadOnlyList<Sub2TaskbarTarget> sub2Targets,
        IReadOnlyList<CreditProvider>? credits = null,
        IReadOnlyList<string>? newApiSiteIds = null)
    {
        var frames = MultiSiteFrames(sub2Targets, newApiSiteIds, credits);
        if (frames.Count == 0) return TaskbarFrame.Empty;
        var index = frames.IndexOf(current);
        return frames[(index + 1 + frames.Count) % frames.Count];
    }

    private static List<TaskbarFrame> Frames(IReadOnlyList<long> accountIds, IReadOnlyList<CreditProvider>? credits)
    {
        var frames = accountIds.Select(id => new TaskbarFrame(id)).ToList();
        foreach (var credit in (credits ?? []).Where(Enum.IsDefined).Distinct().Order()) frames.Add(new(null, credit));
        return frames;
    }

    private static List<TaskbarFrame> MultiSiteFrames(IReadOnlyList<Sub2TaskbarTarget> sub2Targets, IReadOnlyList<string>? newApiSiteIds,
        IReadOnlyList<CreditProvider>? credits)
    {
        var frames = sub2Targets.Select(target => target.ToFrame()).ToList();
        if (newApiSiteIds is not null)
        {
            foreach (var siteId in newApiSiteIds.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.Ordinal))
                frames.Add(TaskbarFrame.ForNewApiSite(siteId));
        }
        foreach (var credit in (credits ?? []).Where(Enum.IsDefined).Distinct().Order()) frames.Add(new(null, credit));
        return frames;
    }
}
