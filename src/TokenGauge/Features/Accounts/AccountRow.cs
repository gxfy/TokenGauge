using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using TokenGauge.Core;

namespace TokenGauge;

public sealed class AccountRow(AccountInfo info) : INotifyPropertyChanged
{
    public AccountInfo Info { get; private set; } = info;
    public bool Available { get; private set; } = true;
    public bool CapacityFresh { get; private set; }
    public bool Eligible => IsScopedQuota ? Selected && Usage?.HasData == true && !IsStale :
        RotationPolicy.IsEligible(Selected, Info, Available, CapacityFresh);
    public string CapacityText => IsScopedQuota ? "" : $"{Info.CurrentConcurrency?.ToString() ?? "—"} / {Info.Concurrency?.ToString() ?? "—"}";
    public string SiteId { get; init; } = "";
    public string SiteName { get; set; } = "";
    public bool IsScopedQuota { get; init; }
    public bool ShowAccountMetadata => !IsScopedQuota;
    internal int AccountListSourceOrder { get; init; } = int.MaxValue;
    internal bool PinnedInAccountList { get; set; }
    public bool SupportsQuotaWindows => string.Equals(Info.Type, "oauth", StringComparison.OrdinalIgnoreCase) || Usage?.HasData == true;
    public string PlatformText => Sub2Formatting.PlatformLabel(Info.Platform);
    public string TypeText => string.IsNullOrWhiteSpace(Info.Plan)
        ? $"{PlatformText} · {(string.IsNullOrWhiteSpace(Info.Type) ? "Account" : Info.Type)}"
        : $"{PlatformText} · {Info.Plan}";
    public string PlanText => IsScopedQuota ? "" : string.IsNullOrWhiteSpace(Info.Plan) ? "套餐未知" : Info.Plan;
    private bool StatusProblem => IsScopedQuota ? IsStale : !Available || Info.Status is "error" or "disabled";
    private bool StatusGood => IsScopedQuota ? Usage?.HasData == true : Info.Status == "active";
    public Brush StatusBackground => ThemeManager.Brush(StatusProblem ? "DangerBadgeBackground" :
        StatusGood ? "GreenBadgeBackground" : "NeutralBadgeBackground");
    public Brush StatusForeground => ThemeManager.Brush(StatusProblem ? "DangerBrush" : StatusGood ? "SuccessBrush" : "MutedBrush");
    public string Groups => IsScopedQuota ? "" : string.IsNullOrWhiteSpace(Info.Groups) ? "未分组" : Info.Groups;
    public string StatusText => IsScopedQuota ? (StatusProblem ? "需核对" : StatusGood ? "已读取" : Usage is null ? "待刷新" : "暂无额度") :
        !Available ? "账号不可用" : Info.Status switch
    {
        "active" => "正常", "inactive" => "已停用", "error" => "异常", "disabled" => "已禁用",
        "rate_limited" => "限流中", "overloaded" => "过载", "" => "未知", _ => Info.Status
    };
    public string RotationText => !Selected ? "未选中" : !Available ? "账号不可用" : !CapacityFresh ? "容量待更新" :
        Info.CurrentConcurrency is null ? "容量未知" : Eligible ? "正在轮播" : "容量为 0，已跳过";
    public long Id => Info.Id;
    public string Name => string.IsNullOrEmpty(Info.Name) ? $"账号 #{Id}" : Info.Name;
    public string AccountLabel => IsScopedQuota ? SiteName : $"#{Id}  ·  {PlatformText} {Info.Type}";
    private bool _selected;
    public bool Selected
    {
        get => _selected;
        set
        {
            if (_selected == value) return;
            _selected = value;
            Changed(); Changed(nameof(Eligible)); Changed(nameof(RotationText)); Changed(nameof(StateText));
            Changed(nameof(ShowFiveHourArc)); Changed(nameof(ShowSevenDayArc));
        }
    }
    private string _alias = "";
    public string Alias { get => _alias; set { if (_alias == value) return; _alias = value; Changed(); Changed(nameof(DisplayName)); Changed(nameof(AccessibleSummary)); Changed(nameof(SelectLabel)); } }
    public string DisplayName => string.IsNullOrWhiteSpace(Alias) ? Name : Alias.Trim();
    /// <summary>读屏与工具提示共用的一句汇总，避免只能读到孤立的百分比。</summary>
    public string AccessibleSummary => $"{Name}，5 小时剩余 {FiveHourText}，7 天剩余 {SevenDayText}，{(IsScopedQuota ? StateText : StatusText)}";
    public string SelectLabel => $"监控 {Name}";
    public string FiveHourAccessible => $"5 小时剩余 {FiveHourText}";
    public string SevenDayAccessible => $"7 天剩余 {SevenDayText}";
    public AccountUsage? Usage { get; private set; }
    public string? Failure { get; private set; }
    public string FiveHourText => Usage?.FiveHour?.RemainingText ?? "—";
    public string SevenDayText => Usage?.SevenDay?.RemainingText ?? "—";
    public string FiveHourUsed => Usage?.FiveHour is { } w ? $"已用 {w.UsedPercent:0.#}%" : "已用未知";
    public string SevenDayUsed => Usage?.SevenDay is { } w ? $"已用 {w.UsedPercent:0.#}%" : "已用未知";
    public double FiveHourValue => Usage?.FiveHour?.RemainingPercent ?? 0;
    public double SevenDayValue => Usage?.SevenDay?.RemainingPercent ?? 0;
    public Brush FiveHourBrush => RemainingBrush(Usage?.FiveHour);
    public Brush SevenDayBrush => RemainingBrush(Usage?.SevenDay);

    /// <summary>环形仪表：直径 44、描边 4，StrokeDashArray 的单位是描边厚度的倍数，不是像素。</summary>
    private const double RingDiameter = 44, RingThickness = 4;
    private static readonly double RingRadius = (RingDiameter - RingThickness) / 2;
    private static readonly double RingCircumference = 2 * Math.PI * RingRadius / RingThickness;
    public static double RingFullLength => RingCircumference;
    public bool FiveHourKnown => Usage?.FiveHour is not null;
    public bool SevenDayKnown => Usage?.SevenDay is not null;
    /// <summary>未勾选的账号不画圆弧，只留环轨，避免看起来仍在监控。</summary>
    public bool ShowFiveHourArc => Selected && Usage?.FiveHour?.RemainingPercent > 0;
    public bool ShowSevenDayArc => Selected && Usage?.SevenDay?.RemainingPercent > 0;
    public DoubleCollection FiveHourDash => ArcDash(Usage?.FiveHour);
    public DoubleCollection SevenDayDash => ArcDash(Usage?.SevenDay);
    public Brush FiveHourRingBrush => RingBrush(Usage?.FiveHour);
    public Brush SevenDayRingBrush => RingBrush(Usage?.SevenDay);
    public bool IsLowQuota => Usage?.FiveHour?.RemainingPercent <= 25 || Usage?.SevenDay?.RemainingPercent <= 25;
    private static DoubleCollection ArcDash(QuotaWindow? window)
    {
        if (window is null || window.RemainingPercent <= 0) return Frozen(0, RingCircumference + 2);
        var shown = Math.Max(window.RemainingPercent, 2) / 100 * RingCircumference;
        // 留白大于完整周长，使 StrokeDashOffset 扫动动画可平滑从 0% 增长至目标弧度而不回绕
        return Frozen(shown, RingCircumference + 2);
    }
    private static DoubleCollection Frozen(double dash, double gap)
    {
        var collection = new DoubleCollection { Math.Round(dash, 3), Math.Round(gap, 3) };
        collection.Freeze();
        return collection;
    }
    private static Brush RingBrush(QuotaWindow? window) => ThemeManager.Brush(
        window is null ? "RingTrackBrush" : window.RemainingPercent <= 10 ? "RingDangerBrush" : window.RemainingPercent <= 25 ? "RingWarnBrush" : "RingOkBrush");
    public string FiveHourReset => ResetText(Usage?.FiveHour);
    public string SevenDayReset => ResetText(Usage?.SevenDay);
    public string FiveHourCountdown => ResetCountdown.Format(Usage?.FiveHour?.ResetsAt, DateTimeOffset.UtcNow);
    public string SevenDayCountdown => ResetCountdown.Format(Usage?.SevenDay?.ResetsAt, DateTimeOffset.UtcNow);
    public string FiveHourResetLabel => CountdownLabel(Usage?.FiveHour);
    public string SevenDayResetLabel => CountdownLabel(Usage?.SevenDay);
    public string StateText => Failure is not null ? (Usage is null ? "查询失败" : "旧数据") :
        Usage?.Error is not null ? "额度不完整" : Usage is null ? (Selected ? "等待刷新" : "未监控") : !Usage.HasData ? "暂无额度数据" : "已更新";
    public string UpdatedText => Usage is not null ? $"更新于 {Usage.FetchedAt.ToLocalTime():HH:mm:ss}" : "尚无成功查询";
    public string StateDetail => (Failure ?? Usage?.Error) is { } error
        ? $"{error} · {UpdatedText}" : Usage is not null ? UpdatedText : IsScopedQuota ? "尚无额度数据" : "勾选后开始查询额度";
    public bool IsStale => Failure is not null || Usage?.Error is not null;
    public void SetUsage(AccountUsage usage) { Usage = usage; Failure = null; NotifyUsage(); }
    public void SetFailure(string message) { Failure = message; NotifyUsage(); }
    public void ClearUsage() { Usage = null; Failure = null; NotifyUsage(); }
    public void RefreshPresentation() { NotifyUsage(); Changed(nameof(StatusBackground)); Changed(nameof(StatusForeground)); }
    public void RefreshCountdown() { Changed(nameof(FiveHourCountdown)); Changed(nameof(SevenDayCountdown)); Changed(nameof(FiveHourResetLabel)); Changed(nameof(SevenDayResetLabel)); }
    public void UpdateInfo(AccountInfo info, bool available, bool fresh)
    {
        Info = info; Available = available; CapacityFresh = fresh;
        foreach (var p in new[] { nameof(Name), nameof(DisplayName), nameof(AccessibleSummary), nameof(SelectLabel), nameof(TypeText), nameof(PlanText), nameof(CapacityText), nameof(StatusText), nameof(StatusBackground), nameof(StatusForeground), nameof(Groups), nameof(RotationText), nameof(Eligible) }) Changed(p);
    }
    private void NotifyUsage()
    {
        foreach (var property in new[] { nameof(FiveHourText), nameof(SevenDayText), nameof(FiveHourValue), nameof(SevenDayValue),
            nameof(FiveHourBrush), nameof(SevenDayBrush), nameof(FiveHourUsed), nameof(SevenDayUsed), nameof(FiveHourReset), nameof(SevenDayReset), nameof(FiveHourCountdown), nameof(SevenDayCountdown), nameof(FiveHourResetLabel), nameof(SevenDayResetLabel), nameof(StateText), nameof(StateDetail), nameof(IsStale),
            nameof(FiveHourKnown), nameof(SevenDayKnown), nameof(ShowFiveHourArc), nameof(ShowSevenDayArc), nameof(AccessibleSummary), nameof(SelectLabel), nameof(FiveHourAccessible), nameof(SevenDayAccessible), nameof(FiveHourDash), nameof(SevenDayDash), nameof(FiveHourRingBrush), nameof(SevenDayRingBrush), nameof(IsLowQuota), nameof(UpdatedText) }) Changed(property);
        if (IsScopedQuota)
        {
            Changed(nameof(Eligible)); Changed(nameof(StatusText)); Changed(nameof(StatusBackground)); Changed(nameof(StatusForeground));
        }
    }
    private static Brush RemainingBrush(QuotaWindow? window) => ThemeManager.Brush(
        window is null ? "MutedBrush" : window.RemainingPercent <= 10 ? "DangerBrush" : window.RemainingPercent <= 25 ? "WarningBrush" : "SuccessBrush");
    private static string ResetText(QuotaWindow? window) => window?.ResetsAt is { } date ? $"{date.ToLocalTime():MM-dd HH:mm} 重置" : "重置时间未知";
    private static string CountdownLabel(QuotaWindow? window) => window?.ResetsAt is not { } date ? "重置时间未知" :
        date <= DateTimeOffset.UtcNow ? "重置时间已到，待更新" : $"{ResetCountdown.Format(date, DateTimeOffset.UtcNow)} 后重置";
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}
