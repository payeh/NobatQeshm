using System.Windows;

namespace NobatQeshm.Wpf;

public partial class MainWindow
{
    private bool _openingVehicleDocument;

    private async void OpenTrafficPermit_Click(object sender, RoutedEventArgs e) =>
        await OpenVehicleDocumentAsync("/panel/pelak/taradod", "دریافت برگهٔ تردد");

    private async void OpenCommitmentLetter_Click(object sender, RoutedEventArgs e) =>
        await OpenVehicleDocumentAsync("/panel/pelak/taahod", "دریافت برگهٔ تعهد");

    private async Task OpenVehicleDocumentAsync(string path, string title)
    {
        if (_openingVehicleDocument) return;
        var tab = _cookieTabs[TrafficTab];
        if (tab.Connection is not { } connection)
        {
            Warn("برای دریافت برگه، ابتدا کوکی حساب موردنظر را در تب تردد انتخاب کنید.");
            return;
        }

        _openingVehicleDocument = true;
        try
        {
            var cookies = await RunCookieAsync(tab, "بررسی کوکی حساب", (client, _) => Task.FromResult(client.ExportCookies()));
            if (cookies is null || !IsCurrentCookie(tab, connection) || MainTabs.SelectedItem != TrafficTab) return;

            var page = new Uri(new Uri(connection.Client.BaseUrl), path);
            var window = new VehicleDocumentWindow(title, page, cookies) { Owner = this };
            window.ShowDialog();
            if (window.NeedsLogin) ExpireCookie(tab, connection);
        }
        finally { _openingVehicleDocument = false; }
    }
}
