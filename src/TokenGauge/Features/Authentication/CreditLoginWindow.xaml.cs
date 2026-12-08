using Microsoft.Web.WebView2.Core;
using System.Windows;
using System.Windows.Threading;
using TokenGauge.Core;

namespace TokenGauge;

public partial class CreditLoginWindow : Window
{
    private readonly CreditMonitor _monitor;
    private readonly CreditAuthentication _auth;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DispatcherTimer _probe = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly string _profile = Path.Combine(Path.GetTempPath(), "TokenGauge-credit-login-" + Guid.NewGuid().ToString("N"));
    private bool _closed, _probing, _allowClose;
    private Task? _finish, _initialization;
    private Task<bool>? _activeAttempt;
    private CreditSession? _pending;
    private readonly DoubaoLoginMetadata _doubaoMetadata = new();
    public CreditLoginWindow(CreditMonitor monitor)
    {
        _monitor = monitor; _auth = new(monitor.Provider); InitializeComponent();
        Title = LoginTitle.Text = "连接 " + monitor.ProviderName + " 账号";
        LoginSource.Text = "登录网站：" + (monitor.Provider switch
        {
            CreditProvider.Trae => "www.trae.cn",
            CreditProvider.MiniMax => "account.minimax.cn",
            _ => CreditOrigins.Origin(monitor.Provider).Host
        });
        Loaded += async (_, _) => await (_initialization ??= InitializeAsync());
        _probe.Tick += async (_, _) => await ProbeAsync(false);
        Closing += async (_, e) => { if (!_allowClose) { e.Cancel = true; await FinishAsync(false); } };
    }
    private async Task InitializeAsync()
    {
        if (_monitor.IsDemo)
        { Browser.Visibility = Visibility.Collapsed; LoginPreview.Visibility = Visibility.Visible; LoginFeedback.Text = "示例预览 · 未连接网站"; return; }
        try
        {
            var identity = _monitor.Provider == CreditProvider.Trae ? await _monitor.GetIdentityAsync(_lifetime.Token) : null;
            if (_closed) return;
            var url = await _auth.BeginAsync(identity, _lifetime.Token);
            var environment = await CoreWebView2Environment.CreateAsync(null, _profile);
            if (_closed) return;
            await Browser.EnsureCoreWebView2Async(environment);
            if (_closed) return;
            var core = Browser.CoreWebView2;
            core.Settings.AreDevToolsEnabled = false; core.Settings.IsPasswordAutosaveEnabled = false; core.Settings.IsGeneralAutofillEnabled = false;
            if (_monitor.Provider == CreditProvider.Doubao)
            {
                core.AddWebResourceRequestedFilter("https://www.doubao.com/*", CoreWebView2WebResourceContext.All);
                core.WebResourceRequested += (_, args) =>
                {
                    if (!_closed && Uri.TryCreate(args.Request.Uri, UriKind.Absolute, out var requestUri)) _doubaoMetadata.Observe(requestUri);
                };
            }
            core.NewWindowRequested += (_, args) =>
            {
                args.Handled = true;
                if (!_closed && Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri) && (_auth.IsCallback(uri) || AllowedNavigation(_monitor.Provider, uri))) core.Navigate(uri.AbsoluteUri);
            };
            core.NavigationStarting += async (_, args) =>
            {
                if (!Uri.TryCreate(args.Uri, UriKind.Absolute, out var target)) { args.Cancel = true; return; }
                if (_auth.IsCallback(target))
                {
                    args.Cancel = true;
                    await RunAttemptAsync(async () =>
                    {
                        _pending = await _auth.CompleteTraeAsync(target, _lifetime.Token);
                        return await ConnectPendingAsync();
                    }, true);
                    return;
                }
                if (!AllowedNavigation(_monitor.Provider, target)) { args.Cancel = true; LoginFeedback.Text = "已阻止离开登录站点的跳转，请在此窗口内完成登录。"; }
                else LoginSource.Text = "登录网站：" + target.Host;
            };
            core.NavigationCompleted += (_, args) =>
            {
                if (_closed || _probing || _pending is not null) return;
                if (!args.IsSuccess) { LoginFeedback.Text = "网页加载失败，请检查网络后重新连接。"; return; }
                LoginFeedback.Text = _monitor.Provider == CreditProvider.MiniMax && _auth.UserCode is { Length: > 0 } code
                    ? $"请在网页中登录并确认授权码 {code}，授权完成后会自动连接。"
                    : "请在网页中登录，完成后会自动连接。";
            };
            if (_monitor.Provider == CreditProvider.MiniMax && _auth.UserCode is { Length: > 0 } initialCode)
                LoginFeedback.Text = $"正在打开 MiniMax 授权页（授权码：{initialCode}）…";
            Browser.Source = url; _probe.Start();
        }
        catch (Exception ex) when (IsExpected(ex) || ex is WebView2RuntimeNotFoundException)
        { if (!_closed) LoginFeedback.Text = ex is WebView2RuntimeNotFoundException ? "请先安装 Microsoft Edge WebView2 Runtime，再重新连接。" : LoginError(ex); }
    }
    internal static bool AllowedNavigation(CreditProvider provider, Uri uri)
    {
        if (uri.Scheme != "https" || uri.Port != 443 || uri.UserInfo.Length > 0) return false;
        var common = new[] { "accounts.feishu.cn", "passport.feishu.cn", "passport.feishu.net", "open.feishu.cn" };
        if (provider is CreditProvider.Trae or CreditProvider.Doubao && common.Contains(uri.Host)) return true;
        return provider switch
        {
            CreditProvider.Trae => new[] { "www.trae.cn", "trae.cn", "api.trae.com.cn", "api.trae.cn", "accounts.doubao.com", "passport.doubao.com" }.Contains(uri.Host),
            CreditProvider.WorkBuddy => CreditOrigins.WorkBuddyHosts.Contains(uri.Host) || new[] { "open.weixin.qq.com", "xui.ptlogin2.qq.com", "ssl.ptlogin2.qq.com", "graph.qq.com" }.Contains(uri.Host),
            CreditProvider.MiniMax => CreditOrigins.MiniMaxHosts.Contains(uri.Host) || new[] { "minimaxi.com", "minimax.cn", "www.minimax.cn", "login.minimaxi.com", "passport.minimaxi.com", "open.weixin.qq.com" }.Contains(uri.Host),
            _ => new[] { "www.doubao.com", "doubao.com", "m.doubao.com", "sso.doubao.com", "passport.doubao.com" }.Contains(uri.Host)
        };
    }
    private async void Connect_Click(object sender, RoutedEventArgs e) => await ProbeAsync(true);
    private async Task ProbeAsync(bool explicitAction)
    {
        if (_closed || _probing || Browser.CoreWebView2 is null) return;
        await RunAttemptAsync(async () =>
        {
            if (_pending is null && _monitor.Provider is CreditProvider.WorkBuddy or CreditProvider.MiniMax) _pending = await _auth.PollAsync(_lifetime.Token);
            else if (_monitor.Provider == CreditProvider.Doubao)
            {
                var cookies = await Browser.CoreWebView2.CookieManager.GetCookiesAsync("https://www.doubao.com/");
                if (_closed) return false;
                var names = new[] { "sessionid", "sessionid_ss", "sid_tt", "sid_guard", "ttwid", "web_id", "device_id", "passport_csrf_token", "passport_csrf_token_default", "odin_tt" };
                var selected = cookies.Where(c => names.Contains(c.Name) && (c.Domain.TrimStart('.') == "doubao.com" || c.Domain == "www.doubao.com")).ToArray();
                if (selected.Any(c => c.Name is "sessionid" or "sessionid_ss"))
                {
                    var header = string.Join("; ", selected.DistinctBy(c => c.Name).Select(c => c.Name + "=" + c.Value));
                    _pending = await _auth.CompleteDoubaoAsync(header,
                        _doubaoMetadata.DeviceId.Length > 0 ? _doubaoMetadata.DeviceId : selected.FirstOrDefault(c => c.Name == "device_id")?.Value ?? "",
                        _doubaoMetadata.WebId.Length > 0 ? _doubaoMetadata.WebId : selected.FirstOrDefault(c => c.Name == "web_id")?.Value ?? "", _lifetime.Token);
                }
            }
            if (_closed) return false;
            if (_pending is not null) return await ConnectPendingAsync();
            if (explicitAction) LoginFeedback.Text = "还没有检测到完成的授权，请先在网页中登录。";
            return false;
        }, explicitAction);
    }
    private async Task<bool> ConnectPendingAsync()
    {
        if (_closed || _pending is null) return false;
        _probe.Stop();
        ConnectButton.Content = "重试连接";
        if (!_monitor.Ready) { LoginFeedback.Text = "本机积分数据尚未准备好，请关闭窗口后重试。"; return false; }
        if (_monitor.IsBusy) { LoginFeedback.Text = "此平台正在处理其他请求，请稍后点击重试连接。"; return false; }
        LoginFeedback.Text = "登录已确认，正在读取积分并保存连接…";
        var connected = await _monitor.ConnectAsync(_pending, _lifetime.Token);
        if (!_closed && !connected) LoginFeedback.Text = "网站登录已完成，连接尚未保存。" + _monitor.Feedback + " 可点击重试连接。";
        return connected;
    }
    private async Task RunAttemptAsync(Func<Task<bool>> attempt, bool showError)
    {
        if (_closed || _probing) return;
        _probing = true; ConnectButton.IsEnabled = false;
        try
        {
            _activeAttempt = attempt();
            if (await _activeAttempt && !_closed) await FinishAsync(true);
        }
        catch (Exception ex) when (IsExpected(ex)) { if (!_closed && showError) LoginFeedback.Text = LoginError(ex); }
        finally { _probing = false; if (!_closed) ConnectButton.IsEnabled = true; }
    }
    private static bool IsExpected(Exception ex) => ex is CreditException or OperationCanceledException or HttpRequestException or IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or System.Runtime.InteropServices.COMException or InvalidOperationException or ArgumentException or FormatException;
    private static string LoginError(Exception ex) => ex is CreditException known ? known.Message : ex is OperationCanceledException ? "登录已取消。" : "连接未完成，请检查网络后重新打开登录窗口。";
    internal Task CloseAsync() => FinishAsync(false);
    private Task FinishAsync(bool success) => _finish ??= FinishCoreAsync(success);
    private async Task FinishCoreAsync(bool success)
    {
        if (_closed) return; _closed = true; _probe.Stop(); _lifetime.Cancel();
        // 等待读取/保存取消完成，再释放浏览器与认证对象；失败或取消不替换原会话。
        try { if (_initialization is not null) await _initialization; if (_activeAttempt is not null) await _activeAttempt; }
        catch (Exception ex) when (IsExpected(ex)) { }
        _pending = null;
        try { if (Browser.CoreWebView2 is { } core) await core.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.AllProfile); }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        Browser.Dispose(); _auth.Dispose();
        for (var i = 0; i < 4; i++)
        {
            await Task.Delay(250);
            try { await Task.Run(() => { if (Directory.Exists(_profile)) Directory.Delete(_profile, true); }); break; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        _lifetime.Dispose();
        _allowClose = true;
        DialogResult = success;
    }
}

internal sealed class DoubaoLoginMetadata
{
    public string DeviceId { get; private set; } = "";
    public string WebId { get; private set; } = "";
    public void Observe(Uri uri)
    {
        if (uri.Scheme != "https" || uri.Host != "www.doubao.com" || uri.Port != 443 || uri.UserInfo.Length > 0 ||
            !(uri.AbsolutePath.StartsWith("/alice/", StringComparison.Ordinal) || uri.AbsolutePath.StartsWith("/samantha/", StringComparison.Ordinal)) || uri.Query.Length > 8192) return;
        foreach (var part in uri.Query.TrimStart('?').Split('&'))
        {
            var pair = part.Split('=', 2);
            if (pair.Length != 2 || pair[0] is not ("device_id" or "web_id")) continue;
            var value = Uri.UnescapeDataString(pair[1]);
            if (value.Length is < 1 or > 24 || value.All(c => c == '0') || value.Any(c => c is < '0' or > '9')) continue;
            if (pair[0] == "device_id" && DeviceId.Length == 0) DeviceId = value;
            if (pair[0] == "web_id" && WebId.Length == 0) WebId = value;
        }
    }
}
