using Microsoft.Web.WebView2.Core;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using TokenGauge.Core;

namespace TokenGauge;

public partial class NewApiLoginWindow : Window
{
    private readonly Uri _origin;
    private readonly string _siteId;
    private readonly string _siteName;
    private readonly string _siteVersion;
    private readonly DispatcherTimer _probe = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly string _profile = Path.Combine(Path.GetTempPath(), "TokenGauge-newapi-login-" + Guid.NewGuid().ToString("N"));
    private bool _probing, _closed, _finishing;

    public NewApiSiteSession? Session { get; private set; }
    public NewApiUserProfile? Profile { get; private set; }

    public NewApiLoginWindow(Uri verifiedOrigin, string siteId, string siteName, string siteVersion)
    {
        if (!NewApiDiscovery.TryNormalizeOrigin(verifiedOrigin.ToString(), out var normalized, out var reason) || normalized is null)
            throw new ArgumentException(reason ?? "无效站点来源。", nameof(verifiedOrigin));
        _origin = normalized;
        _siteId = siteId;
        _siteName = string.IsNullOrWhiteSpace(siteName) ? _origin.Host : siteName.Trim();
        _siteVersion = siteVersion ?? "";

        InitializeComponent();
        Loaded += Initialize;
        Title = "登录 " + _siteName;
        SiteTitle.Text = "登录 " + _siteName;
        SiteHint.Text = _origin.GetLeftPart(UriPartial.Authority) + " · 仅获取本站登录会话，账号密码由网站自行处理";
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
                if (!IsTrusted(args.Uri))
                {
                    args.Cancel = true;
                    LoginStatus.Text = "已阻止离开本站的跳转。请在本站完成登录，若需第三方 OAuth 可改用访问令牌直连。";
                }
            };
            Browser.CoreWebView2.NewWindowRequested += (_, args) => args.Handled = true;
            Browser.CoreWebView2.NavigationCompleted += (_, args) =>
            {
                LoginStatus.Text = args.IsSuccess
                    ? "请在网页内完成人机验证与登录，成功后会自动连接。"
                    : "网页加载失败，请检查网络后重新打开登录窗口。";
            };
            Browser.Source = new Uri(_origin, "login");
            _probe.Start();
        }
        catch (Exception ex) when (ex is WebView2RuntimeNotFoundException or System.Runtime.InteropServices.COMException or IOException or InvalidOperationException)
        {
            if (!_closed && !_finishing)
                LoginStatus.Text = "无法启动登录窗口。请安装 Microsoft Edge WebView2 Runtime 后重试。";
        }
    }

    private bool IsTrusted(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && NewApiDiscovery.IsSameOrigin(_origin, uri);

    private async void Connect_Click(object sender, RoutedEventArgs e) => await ProbeAsync(true);

    private async Task ProbeAsync(bool explicitAction)
    {
        if (_probing || _closed || _finishing || Browser.CoreWebView2 is null || !IsTrusted(Browser.CoreWebView2.Source))
            return;
        _probing = true;
        try
        {
            var cookieManager = Browser.CoreWebView2.CookieManager;
            // 新版 new_api_refresh Cookie 作用域为 /api/user/auth，需用对应子路径读取
            var authCookies = await cookieManager.GetCookiesAsync(new Uri(_origin, "api/user/auth/refresh").ToString());
            if (_closed || _finishing) return;

            var refreshCookie = authCookies.FirstOrDefault(c =>
                string.Equals(c.Name, "new_api_refresh", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(c.Value))?.Value;

            if (!string.IsNullOrWhiteSpace(refreshCookie))
            {
                LoginStatus.Text = "已检测到新版登录会话，正在安全换取访问令牌…";
                using var client = new NewApiClient(_origin);
                var session = await client.ExchangeRefreshCookieAsync(_siteId, _siteName, _siteVersion, refreshCookie);
                var profile = await client.GetSelfAsync();
                Session = client.Session ?? session;
                Profile = profile;
                await FinishAsync(true);
                return;
            }

            // 经典版 New-API：读取根路径 session Cookie 并结合 localStorage 中的 user.id 验证
            var rootCookies = await cookieManager.GetCookiesAsync(_origin.ToString());
            if (_closed || _finishing) return;
            var sessionCookie = rootCookies.FirstOrDefault(c =>
                string.Equals(c.Name, "session", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(c.Value))?.Value;

            if (!string.IsNullOrWhiteSpace(sessionCookie))
            {
                var userId = await TryReadUserIdFromLocalStorageAsync();
                // 经典 New-API 访客也可能带空 session cookie，只在检测到已登录 userId 或用户主动点击时校验
                if (userId > 0 || explicitAction)
                {
                    using var client = new NewApiClient(_origin);
                    var candidate = new NewApiSiteSession(
                        _siteId, _origin.ToString(), _siteName, _siteVersion,
                        NewApiAuthMode.SessionCookie, SessionCookie: sessionCookie, UserId: userId);
                    client.SetSession(candidate);
                    try
                    {
                        var profile = await client.GetSelfAsync();
                        if (profile.Id > 0)
                        {
                            Session = client.Session ?? candidate with { UserId = profile.Id, Role = profile.Role };
                            Profile = profile;
                            await FinishAsync(true);
                            return;
                        }
                    }
                    catch (ApiException) { }
                }
            }

            if (explicitAction)
                LoginStatus.Text = "还没有检测到本站登录状态，请先在网页内完成登录。";
        }
        catch (Exception ex) when (ex is ApiException or JsonException or InvalidOperationException or System.Runtime.InteropServices.COMException or HttpRequestException or TaskCanceledException)
        {
            if (!_closed && explicitAction)
                LoginStatus.Text = "读取登录状态失败，请确认已在网页内完成登录后重试。";
        }
        finally { _probing = false; }
    }

    private async Task<int> TryReadUserIdFromLocalStorageAsync()
    {
        try
        {
            var raw = await Browser.ExecuteScriptAsync("localStorage.getItem('user')");
            var inner = JsonSerializer.Deserialize<string>(raw);
            if (string.IsNullOrWhiteSpace(inner)) return 0;
            using var doc = JsonDocument.Parse(inner);
            return doc.RootElement.Int32("id") ?? 0;
        }
        catch { return 0; }
    }

    private async Task FinishAsync(bool success)
    {
        if (_finishing) return;
        _finishing = true;
        _probe.Stop();
        try
        {
            if (Browser.CoreWebView2 is { } core)
                await core.Profile.ClearBrowsingDataAsync(CoreWebView2BrowsingDataKinds.AllProfile);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException) { }
        Browser.Dispose();
        _closed = true;
        DialogResult = success;
        for (var attempt = 0; attempt < 4; attempt++)
        {
            await Task.Delay(500);
            try { if (Directory.Exists(_profile)) Directory.Delete(_profile, true); break; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
