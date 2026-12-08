using System.ComponentModel;
using TokenGauge.Core;

namespace TokenGauge;

public sealed class CreditViewModel : ObservableObject, IDisposable
{
    public CreditMonitor Monitor { get; }
    private CreditSettings _draft = new();
    private bool _loaded;
    private string _minutes = "10", _validation = "";
    public CreditViewModel(CreditMonitor monitor) { Monitor = monitor; monitor.PropertyChanged += Updated; Load(); }
    private void Load()
    { if (_loaded || !Monitor.Ready) return; _loaded = true; _draft = Monitor.Settings.Copy(); _minutes = _draft.RefreshMinutes.ToString(); }
    private void Updated(object? sender, PropertyChangedEventArgs e)
    { var wasLoaded = _loaded; Load(); if (!wasLoaded && _loaded) Changed(null); }
    public string Source => Monitor.Provider switch
    {
        CreditProvider.Trae => "每日签到与积分权益 · 国内版",
        CreditProvider.WorkBuddy => "每日签到与积分包 · 国内版",
        CreditProvider.MiniMax => "每日签到、积分与套餐额度 · 中国版",
        _ => "每日奖励与订阅额度 · 电脑版"
    };
    public string ConnectionHint => Monitor.Provider switch
    {
        CreditProvider.Trae => "在独立网页中授权 TRAE 账号；账号体系升级期间，请核对登录身份与积分。",
        CreditProvider.WorkBuddy => "在独立网页中完成网站授权，之后可直接查询和领取。",
        CreditProvider.MiniMax => "通过独立 OAuth 设备码授权 MiniMax Code 账号；令牌单独加密保存，不读取原客户端凭据，也不会与其登录状态冲突。",
        _ => "连接豆包账号后可查看额度和签到状态。签到会在豆包客户端活动页中自动完成。"
    };
    public string SettingsTitle => "账号与每日计划";
    public string SaveLabel => "保存显示与计划";
    public string RecordsHint => Monitor.SupportsAutoClaim ? "结果未确认时先刷新；网站仍可领时可手动重试。" : "签到后会查询豆包的领取结果。";
    public string SettingsHint => Monitor.SupportsAutoClaim
        ? "保存后生效。关闭主窗口仍可执行；程序退出或电脑关机时不执行。"
        : "开启“无感后台签到”需先点「登录独立豆包」登录同一账号并关闭窗口（关窗后自动彻底退出，不留双托盘图标），随后在独立隐藏桌面完成签到，不抢占焦点；关闭时沿用原前台活动页方式。";
    public string DetailHint => Monitor.Provider switch
    {
        CreditProvider.Doubao => "时间窗口与奖励额度分别展示，数值不相加。",
        CreditProvider.MiniMax => "同时展示 M Plan / Token Plan 窗口额度与当前有效签到/购买积分，窗口与积分分开统计。",
        _ => "仅统计当前有效积分包，实际可用量以网站返回为准。"
    };
    public bool AutoClaim { get => _draft.AutoClaim; set { _draft.AutoClaim = value; Changed(); } }
    public bool AutoDoubaoDesktop { get => _draft.AutoDoubaoDesktop; set { _draft.AutoDoubaoDesktop = value; Changed(); } }
    public bool DoubaoSilentDesktop { get => _draft.DoubaoSilentDesktop; set { _draft.DoubaoSilentDesktop = value; Changed(); } }
    public bool ShowInTaskbar { get => _draft.ShowInTaskbar; set { _draft.ShowInTaskbar = value; Changed(); } }
    public string RunAt { get => _draft.RunAt; set { _draft.RunAt = value; Changed(); } }
    public string Minutes { get => _minutes; set => Set(ref _minutes, value); }
    public string Validation { get => _validation; private set => Set(ref _validation, value); }

    public bool HasUnsavedChanges
    {
        get
        {
            if (!_loaded || !Monitor.Ready || Monitor.IsDemo) return false;
            var saved = Monitor.Settings;
            var autoChanged = Monitor.SupportsAutoClaim
                ? _draft.AutoClaim != saved.AutoClaim
                : _draft.AutoDoubaoDesktop != saved.AutoDoubaoDesktop || _draft.DoubaoSilentDesktop != saved.DoubaoSilentDesktop;
            return autoChanged ||
                   !string.Equals(_draft.RunAt ?? "", saved.RunAt ?? "", StringComparison.Ordinal) ||
                   !string.Equals(_minutes ?? "", saved.RefreshMinutes.ToString(), StringComparison.Ordinal);
        }
    }

    public void DiscardChanges()
    {
        if (!Monitor.Ready) return;
        _loaded = true;
        _draft = Monitor.Settings.Copy();
        _minutes = _draft.RefreshMinutes.ToString();
        Validation = "";
        Changed(null);
    }

    public async Task<bool> SaveAsync()
    {
        if (!int.TryParse(Minutes, out var minutes)) { Validation = "刷新间隔请填写 5–120 的整数。"; return false; }
        _draft.RefreshMinutes = minutes;
        try { _draft.Validate(); }
        catch (ArgumentException ex) { Validation = ex.Message; return false; }
        Validation = "";
        var saved = await Monitor.SaveSettingsAsync(_draft);
        if (saved) DiscardChanges();
        return saved;
    }

    public Task ClearRecordsAsync() => Monitor.ClearRecordsAsync();
    public void Dispose() => Monitor.PropertyChanged -= Updated;
}
