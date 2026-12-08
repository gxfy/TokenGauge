using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using TokenGauge.Core;

namespace TokenGauge;

public partial class NewApiView : UserControl
{
    private readonly DispatcherTimer _copyToastTimer = new() { Interval = TimeSpan.FromSeconds(2.5) };
    private bool _copyingKey;

    public NewApiSiteMonitor Site { get; }

    public event Func<NewApiSiteMonitor, Task>? ReloginRequested;
    public event Func<NewApiSiteMonitor, Task>? RemoveRequested;
    public event Action<NewApiSiteMonitor, bool, string>? CheckinSettingsChanged;

    public NewApiView(NewApiSiteMonitor site)
    {
        Site = site;
        InitializeComponent();
        DataContext = site;
        SyncCheckinScheduleInputs();
        _copyToastTimer.Tick += (_, _) => { _copyToastTimer.Stop(); CopyToast.Visibility = Visibility.Collapsed; };
    }

    private void SyncCheckinScheduleInputs()
    {
        AutoCheckinToggle.IsChecked = Site.Config.AutoCheckin;
        CheckinTimeBox.Text = Site.Config.CheckinRunAt;
    }

    public void FocusSearch()
    {
        if (Site.IsChannelsTab)
        {
            ChannelSearchBox.Focus();
            ChannelSearchBox.SelectAll();
        }
        else if (Site.IsUsersTab)
        {
            UserSearchBox.Focus();
            UserSearchBox.SelectAll();
        }
        else if (Site.IsApiTokensTab)
        {
            TokenSearchBox.Focus();
            TokenSearchBox.SelectAll();
        }
    }

    private void SwitchTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string tag } && Enum.TryParse<NewApiSubTab>(tag, out var tab))
            Site.ActiveTab = tab;
    }

    private void OpenPortal_Click(object sender, RoutedEventArgs e) => OpenWebPortal();

    private void OpenWebPortal()
    {
        if (!Uri.TryCreate(Site.WebPortalUrl, UriKind.Absolute, out var uri)) return;
        if (!uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) &&
            !uri.Scheme.Equals("http", StringComparison.OrdinalIgnoreCase))
            return;
        try { Process.Start(new ProcessStartInfo(uri.ToString()) { UseShellExecute = true }); }
        catch { }
    }

    private async void RefreshAll_Click(object sender, RoutedEventArgs e)
    {
        await Site.RefreshCoreAsync(forcePublicInfo: true);
        await Site.RefreshActiveSubTabAsync();
    }

    private async void SubTabRefresh_Click(object sender, RoutedEventArgs e) =>
        await Site.RefreshActiveSubTabAsync(resetPage: true);

    private async void SubTabSearch_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await Site.RefreshActiveSubTabAsync(resetPage: true);
    }

    private async void PrevPage_Click(object sender, RoutedEventArgs e) => await Site.NavigateSubTabPageAsync(-1);
    private async void NextPage_Click(object sender, RoutedEventArgs e) => await Site.NavigateSubTabPageAsync(1);

    private async void Relogin_Click(object sender, RoutedEventArgs e)
    {
        if (ReloginRequested is { } handler) await handler(Site);
    }

    private async void Logout_Click(object sender, RoutedEventArgs e)
    {
        var owner = Window.GetWindow(this);
        if (owner is not null && !GlassDialog.ShowConfirm(owner, $"退出「{Site.DisplayTitle}」",
            $"确定退出「{Site.DisplayTitle}」的本机登录吗？站点与签到计划会保留，重新登录即可继续监控。",
            "退出登录", danger: true))
            return;
        await Site.LogoutAsync();
    }

    private async void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (RemoveRequested is { } handler) await handler(Site);
    }

    private async void Checkin_Click(object sender, RoutedEventArgs e)
    {
        if (Site.TurnstileCheck)
        {
            OpenWebPortal();
            return;
        }
        await Site.PerformCheckinAsync(isAuto: false);
    }

    private void CheckinSchedule_Changed(object sender, RoutedEventArgs e) => CommitCheckinSchedule();

    private void CheckinTime_LostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (ReferenceEquals(e.OldFocus, sender)) CommitCheckinSchedule();
    }

    private void CheckinTime_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        CommitCheckinSchedule();
    }

    private void CommitCheckinSchedule()
    {
        var normalized = NewApiSiteConfig.NormalizeRunAt(CheckinTimeBox.Text);
        CheckinTimeBox.Text = normalized;
        CheckinSettingsChanged?.Invoke(Site, AutoCheckinToggle.IsChecked == true, normalized);
    }

    private void CopyEndpoint_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: NewApiApiEndpoint endpoint } || string.IsNullOrWhiteSpace(endpoint.Url)) return;
        CopyWithToast(endpoint.Url, $"已复制 API 端点（{endpoint.Label}）");
    }

    private async void CopyTokenKey_Click(object sender, RoutedEventArgs e)
    {
        if (_copyingKey || !Site.IsLoggedIn || sender is not Button { Tag: NewApiTokenItem item } ||
            !Site.ApiTokens.Any(row => ReferenceEquals(row, item))) return;
        _copyingKey = true;
        try
        {
            string fullKey;
            if (!string.IsNullOrWhiteSpace(item.RawKey) &&
                !item.RawKey.Contains("...", StringComparison.Ordinal) &&
                !item.RawKey.Contains("***", StringComparison.Ordinal) &&
                !item.RawKey.Contains('•'))
            {
                fullKey = NewApiFormatting.EnsureSkPrefix(item.RawKey);
            }
            else
            {
                ShowToast("正在安全读取完整 Key…");
                fullKey = await Site.RevealTokenKeyAsync(item.Id);
            }
            if (!IsLoaded || !IsVisible || !Site.IsLoggedIn || !Site.IsApiTokensTab ||
                !Site.ApiTokens.Any(row => ReferenceEquals(row, item))) return;
            CopyWithToast(fullKey, $"已复制「{item.Name}」");
        }
        catch (OperationCanceledException) { }
        catch (ApiException ex)
        {
            ShowToast(ex.Message);
        }
        catch
        {
            ShowToast("读取完整 Key 失败，请前往网页端复制。");
        }
        finally { _copyingKey = false; }
    }

    private void CopyWithToast(string text, string toast)
    {
        try
        {
            Clipboard.SetText(text);
            ShowToast(toast);
        }
        catch { }
    }

    private void ShowToast(string toast)
    {
        CopyToast.Text = toast;
        CopyToast.Visibility = Visibility.Visible;
        _copyToastTimer.Stop();
        _copyToastTimer.Start();
    }
}
