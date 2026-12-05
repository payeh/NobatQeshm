using Microsoft.Web.WebView2.Core;
using System.Windows;

namespace NobatQeshm.Wpf;

public partial class VehicleDocumentWindow : Window
{
    private readonly string _html;
    private bool _closed;

    internal VehicleDocumentWindow(string title, string html)
    {
        InitializeComponent();
        Title = title;
        _html = html;
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        Loaded -= Window_Loaded;
        try
        {
            var environment = await CoreWebView2Environment.CreateAsync(
                userDataFolder: Path.Combine(AppPaths.DataDirectory, "ReceiptWebView"));
            if (_closed) return;
            await DocumentBrowser.EnsureCoreWebView2Async(environment);
            if (_closed) return;

            var browser = DocumentBrowser.CoreWebView2;
            browser.Settings.IsScriptEnabled = false;
            browser.Settings.AreHostObjectsAllowed = false;
            browser.Settings.IsWebMessageEnabled = false;
            browser.NavigationCompleted += (_, args) =>
            {
                PrintButton.IsEnabled = args.IsSuccess;
                PageStatusText.Visibility = args.IsSuccess ? Visibility.Collapsed : Visibility.Visible;
                if (!args.IsSuccess) PageStatusText.Text = "پیش‌نمایش برگه بارگذاری نشد.";
            };
            browser.NavigateToString(_html);
        }
        catch (WebView2RuntimeNotFoundException) when (!_closed)
        {
            PageStatusText.Text = "برای پیش‌نمایش و چاپ در برنامه، Microsoft Edge WebView2 Runtime را نصب کنید.";
        }
        catch (Exception error)
        {
            if (!_closed) PageStatusText.Text = $"نمایش برگه انجام نشد. {error.Message}";
        }
    }

    private void Print_Click(object sender, RoutedEventArgs e)
    {
        try { DocumentBrowser.CoreWebView2?.ShowPrintUI(CoreWebView2PrintDialogKind.Browser); }
        catch (Exception error) { MessageBox.Show(this, error.Message, "چاپ برگه", MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        DocumentBrowser.Dispose();
        base.OnClosed(e);
    }
}
