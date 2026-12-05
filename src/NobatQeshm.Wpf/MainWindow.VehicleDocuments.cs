using System.Windows.Controls;

namespace NobatQeshm.Wpf;

public partial class MainWindow
{
    private VehicleDocumentPane? SelectedVehicleDocument => (ReservationTabs.SelectedItem as TabItem)?.Content as VehicleDocumentPane;

    private void InitializeVehicleDocuments()
    {
        var booking = _cookieTabs[BookingTab];
        foreach (var pane in new[] { TrafficPermitPane, CommitmentPane })
        {
            pane.Configure(_savedPlates,
                () => RunCookieAsync(booking, "دریافت فهرست برگه‌ها", (client, _) => client.ListVehicleDocumentsAsync(pane.Kind)),
                request => RunCookieAsync(booking, "صدور برگه", (client, _) => client.IssueVehicleDocumentAsync(pane.Kind, request)),
                id => RunCookieAsync(booking, "دریافت برگهٔ صادرشده", (client, _) => client.GetVehicleDocumentAsync(pane.Kind, id)));
        }
    }

    private async void ReservationTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_cookieTabsLoaded || !ReferenceEquals(e.OriginalSource, ReservationTabs) || MainTabs.SelectedItem != BookingTab)
            return;
        await LoadSelectedVehicleDocumentsAsync();
    }

    private Task LoadSelectedVehicleDocumentsAsync() =>
        SelectedVehicleDocument?.LoadHistoryAsync() ?? Task.CompletedTask;
}
