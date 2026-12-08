using System.Windows;
using System.Windows.Controls;
using TokenGauge.Core;

namespace TokenGauge;

public partial class CreditView : UserControl
{
    public CreditViewModel ViewModel { get; }
    public event Func<CreditProvider, Task>? LoginRequested;
    public event Func<CreditProvider, Task>? RemoveRequested;
    public CreditView(CreditMonitor monitor)
    {
        InitializeComponent();
        ViewModel = new(monitor);
        DataContext = ViewModel;
        IsVisibleChanged += (_, _) => { if (IsVisible && ViewModel.Monitor.UsesDoubaoDesktop) ViewModel.Monitor.RefreshDoubaoSilentState(); };
    }
    private async void Connect_Click(object sender, RoutedEventArgs e) { if (LoginRequested is { } login) await login(ViewModel.Monitor.Provider); }
    private async void Remove_Click(object sender, RoutedEventArgs e) { if (RemoveRequested is { } remove) await remove(ViewModel.Monitor.Provider); }
    private async void Disconnect_Click(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.Monitor.CanDisconnect) return;
        var owner = Window.GetWindow(this);
        if (owner is null || !GlassDialog.ShowConfirm(
            owner,
            $"退出 {ViewModel.Monitor.ProviderName} 登录",
            $"确认退出当前 {ViewModel.Monitor.ProviderName} 本机登录吗？退出后将停止刷新，本机领取记录会继续保留。",
            "确认退出"))
            return;
        await ViewModel.Monitor.DisconnectAsync();
    }
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await ViewModel.Monitor.RefreshAsync();
    private async void Claim_Click(object sender, RoutedEventArgs e) => await ViewModel.Monitor.ClaimAsync();
    private void Cancel_Click(object sender, RoutedEventArgs e) => ViewModel.Monitor.Cancel();
    private async void Save_Click(object sender, RoutedEventArgs e) => await ViewModel.SaveAsync();
    private void DoubaoSilentLogin_Click(object sender, RoutedEventArgs e) => ViewModel.Monitor.OpenDoubaoSilentLogin();
    private void DoubaoSilentReset_Click(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.Monitor.CanSave) return;
        var owner = Window.GetWindow(this);
        if (owner is null || !GlassDialog.ShowConfirm(
            owner,
            "退出独立豆包登录",
            "确认清除独立豆包的登录配置吗？清除后需要重新登录独立豆包才能使用无感后台签到，不会影响日常使用的豆包客户端。",
            "确认退出"))
            return;
        ViewModel.Monitor.ResetDoubaoSilentLogin();
    }
    private async void ClearRecords_Click(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.Monitor.CanClearRecords) return;
        var owner = Window.GetWindow(this);
        if (owner is null || !GlassDialog.ShowConfirm(
            owner,
            "清空领取记录",
            $"确认清空当前 {ViewModel.Monitor.ProviderName} 账号的本地领取记录吗？历史记录将从本机删除；当天的防重复状态会继续保留，不会导致今天重复自动领取。",
            "确认清空"))
            return;
        await ViewModel.ClearRecordsAsync();
    }

    internal bool HasUnsavedChanges => ViewModel.HasUnsavedChanges;
    internal Task<bool> SavePendingChangesAsync() => ViewModel.SaveAsync();
    internal void DiscardPendingChanges() => ViewModel.DiscardChanges();
}
