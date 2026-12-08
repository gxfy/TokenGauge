using Microsoft.Web.WebView2.Core;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using TokenGauge.Core;

namespace TokenGauge;


public partial class LoginWindow : Window
{
    private readonly Uri _origin;
    private readonly DispatcherTimer _probe = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly string _profile = Path.Combine(Path.GetTempPath(), "TokenGauge-login-" + Guid.NewGuid().ToString("N"));
    private bool _probing, _closed, _finishing;
    public SessionTokens? Session { get; private set; }
    internal bool NavigationReady { get; private set; }
    internal bool BrowserReady => Browser.CoreWebView2 is not null;

    public LoginWindow(Uri verifiedOrigin, string? siteTitle = null)
    {
        if (!Sub2Discovery.TryNormalizeOrigin(verifiedOrigin.ToString(), out var normalized, out var reason) || normalized is null)
            throw new ArgumentException(reason ?? "无效站点来源。", nameof(verifiedOrigin));
        _origin = normalized;
        InitializeComponent(); Loaded += Initialize;
        Title = "登录 " + _origin.Host;
        SiteTitle.Text = string.IsNullOrWhiteSpace(siteTitle) ? $"登录 {_origin.Host}" : siteTitle.Trim();
        SiteHint.Text = _origin.GetLeftPart(UriPartial.Authority) + " · 仅获取本站登录状态，账号密码由网站处理";
        _probe.Tick += async (_, _) => await ProbeAsync(false);
        Closing += async (_, e) => { if (!_closed) { e.Cancel = true; await FinishAsync(false); } };
    }
    private async void Initialize(object sender, RoutedEventArgs e)
    {
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(null, _profile);
            if (_closed || _finishing) return;
            await Browser.EnsureCoreWebView2Async(environment);
            if (_closed || _finishing) return;
            Browser.CoreWebView2.Settings.AreDevToolsEnabled = false;
            Browser.CoreWebView2.Settings.IsPasswordAutosaveEnabled = false;
            Browser.CoreWebView2.Settings.IsGeneralAutofillEnabled = false;
            Browser.CoreWebView2.NavigationStarting += (_, args) =>
            {
                if (!IsTrusted(args.Uri)) { args.Cancel = true; LoginStatus.Text = "已阻止离开本站的跳转。请在此站点完成登录。"; }
            };
            Browser.CoreWebView2.NewWindowRequested += (_, args) => args.Handled = true;
            Browser.CoreWebView2.NavigationCompleted += (_, args) =>
            {
                NavigationReady = args.IsSuccess && IsTrusted(Browser.CoreWebView2.Source);
                LoginStatus.Text = args.IsSuccess ? "请在网页内登录，成功后会自动连接。" : "网页加载失败，请检查网络后重新打开登录窗口。";
            };
            Browser.Source = new Uri(_origin, "login"); _probe.Start();
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or System.Runtime.InteropServices.COMException or IOException or InvalidOperationException)
        { if (!_closed && !_finishing) LoginStatus.Text = "无法启动登录窗口。请安装 Microsoft Edge WebView2 Runtime 后重试。"; }
    }
    private bool IsTrusted(string? value) => Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        Sub2Discovery.IsSameOrigin(_origin, uri);
    private async void Connect_Click(object sender, RoutedEventArgs e) => await ProbeAsync(true);
    private async Task ProbeAsync(bool explicitAction)
    {
        if (_probing || _closed || _finishing || Browser.CoreWebView2 is null || !IsTrusted(Browser.CoreWebView2.Source)) return;
        _probing = true;
        try
        {
            var json = await Browser.ExecuteScriptAsync("JSON.stringify({a:localStorage.getItem('auth_token'),r:localStorage.getItem('refresh_token'),e:localStorage.getItem('token_expires_at')})");
            if (_closed || _finishing) return;
            var inner = JsonSerializer.Deserialize<string>(json);
            if (inner is null) return;
            using var document = JsonDocument.Parse(inner);
            var data = document.RootElement;
            var access = data.Text("a");
            if (string.IsNullOrWhiteSpace(access))
            { if (explicitAction) LoginStatus.Text = "还没有检测到本站登录状态，请先在网页内完成登录。"; return; }
            var expires = long.TryParse(data.Text("e"), out var timestamp) && timestamp > 0 && timestamp < 253402300799999
                ? DateTimeOffset.FromUnixTimeMilliseconds(timestamp) : DateTimeOffset.UtcNow.AddMinutes(30);
            Session = new(access, data.Text("r"), expires);
            await FinishAsync(true);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        { if (!_closed && explicitAction) LoginStatus.Text = "读取登录状态失败，请稍后再试。"; }
        finally { _probing = false; }
    }

    private async Task FinishAsync(bool success)
    {
        if (_finishing) return;
        _finishing = true; _probe.Stop();
        try
        {
            if (Browser.CoreWebView2 is { } core)
                await core.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.AllProfile);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        Browser.Dispose(); _closed = true;
        DialogResult = success;
        // 登录临时目录由此实例创建，释放 WebView2 后有界重试清理。
        for (var attempt = 0; attempt < 4; attempt++)
        {
            await Task.Delay(500);
            try { if (Directory.Exists(_profile)) Directory.Delete(_profile, true); break; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
