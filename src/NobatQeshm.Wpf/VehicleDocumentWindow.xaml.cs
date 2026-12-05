using Microsoft.Web.WebView2.Core;
using System.Windows;
using System.Windows.Threading;

namespace NobatQeshm.Wpf;

public partial class VehicleDocumentWindow : Window
{
    private readonly Uri _page;
    private readonly IReadOnlyList<CookieInfo> _cookies;
    private bool _closed;

    internal VehicleDocumentWindow(string title, Uri page, IReadOnlyList<CookieInfo> cookies)
    {
        InitializeComponent();
        Title = title;
        _page = page;
        _cookies = cookies;
    }

    internal bool NeedsLogin { get; private set; }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        Loaded -= Window_Loaded;
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(
                userDataFolder: Path.Combine(AppPaths.DataDirectory, "VehicleDocumentWebView"));
            if (_closed) return;

            var options = environment.CreateCoreWebView2ControllerOptions();
            options.ProfileName = "VehicleDocuments";
            options.IsInPrivateModeEnabled = true;
            await SiteBrowser.EnsureCoreWebView2Async(environment, options);
            if (_closed) return;

            var browser = SiteBrowser.CoreWebView2;
            browser.Settings.AreHostObjectsAllowed = false;
            browser.Settings.IsWebMessageEnabled = false;
            browser.Settings.AreDevToolsEnabled = false;
            browser.NavigationStarting += NavigationStarting;
            browser.NavigationCompleted += NavigationCompleted;
            browser.WebResourceResponseReceived += WebResourceResponseReceived;
            browser.NewWindowRequested += NewWindowRequested;
            browser.CookieManager.DeleteAllCookies();
            ImportCookies(browser.CookieManager);
            browser.Navigate(_page.AbsoluteUri);
        }
        catch (WebView2RuntimeNotFoundException) when (!_closed)
        {
            PageStatusText.Text = "برای باز کردن و چاپ برگه، Microsoft Edge WebView2 Runtime باید در ویندوز نصب باشد.";
        }
        catch (Exception error)
        {
            if (!_closed) PageStatusText.Text = $"باز کردن صفحهٔ سامانه انجام نشد. {error.Message}";
        }
    }

    private void ImportCookies(CoreWebView2CookieManager manager)
    {
        foreach (var saved in _cookies)
        {
            var domain = string.IsNullOrWhiteSpace(saved.Domain) ? _page.IdnHost : saved.Domain;
            var host = domain.TrimStart('.');
            if (!string.Equals(_page.IdnHost, host, StringComparison.OrdinalIgnoreCase) &&
                !_page.IdnHost.EndsWith("." + host, StringComparison.OrdinalIgnoreCase)) continue;

            var cookie = manager.CreateCookie(saved.Name, saved.Value, domain, saved.Path);
            cookie.IsSecure = saved.Secure;
            cookie.IsHttpOnly = saved.HttpOnly || saved.Name.Contains("auth.session-token", StringComparison.OrdinalIgnoreCase);
            if (saved.Expires is long expires) cookie.Expires = DateTimeOffset.FromUnixTimeSeconds(expires).UtcDateTime;
            manager.AddOrUpdateCookie(cookie);
        }
    }

    private bool IsSite(string url, out Uri uri) =>
        Uri.TryCreate(url, UriKind.Absolute, out uri!) && uri.Scheme == Uri.UriSchemeHttps &&
        string.Equals(uri.IdnHost, _page.IdnHost, StringComparison.OrdinalIgnoreCase) && uri.Port == _page.Port;

    private void NavigationStarting(object? sender, CoreWebView2NavigationStartingEventArgs e)
    {
        if (!IsSite(e.Uri, out var uri))
        {
            e.Cancel = true;
            return;
        }
        if (!(uri.AbsolutePath.TrimEnd('/') is "/signin" or "/api/auth/signin")) return;

        e.Cancel = true;
        RequestLogin();
    }

    private void WebResourceResponseReceived(object? sender, CoreWebView2WebResourceResponseReceivedEventArgs e)
    {
        if (e.Response.StatusCode == 401 && IsSite(e.Request.Uri, out var uri) &&
            uri.AbsolutePath is "/api/private/pelak/taradod" or "/api/private/pelak/taahod")
            RequestLogin();
    }

    private void NewWindowRequested(object? sender, CoreWebView2NewWindowRequestedEventArgs e)
    {
        // The site's print workflow can create a blank child document and then write the print markup into it.
        if (!string.IsNullOrEmpty(e.Uri) && e.Uri != "about:blank" && !IsSite(e.Uri, out _))
            e.Handled = true;
    }

    private void NavigationCompleted(object? sender, CoreWebView2NavigationCompletedEventArgs e)
    {
        if (NeedsLogin || e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled) return;
        PageStatusText.Visibility = e.IsSuccess ? Visibility.Collapsed : Visibility.Visible;
        if (!e.IsSuccess) PageStatusText.Text = "صفحهٔ سامانه بارگذاری نشد. اتصال را بررسی کنید و دوباره برگه را باز کنید.";
    }

    private void RequestLogin()
    {
        if (NeedsLogin || _closed) return;
        NeedsLogin = true;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            if (!_closed) Close();
        }));
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        SiteBrowser.Dispose();
        base.OnClosed(e);
    }
}
