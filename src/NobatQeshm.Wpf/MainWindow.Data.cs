using System.Net;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace NobatQeshm.Wpf;

public partial class MainWindow
{
    private bool _confirmingReservation;
    private CookieConnection? _bookingConnection;
    private string _availabilitySummary = "";
    private readonly Dictionary<string, JsonObject> _receiptsByCookie = [];

    private async void LoadServices_Click(object sender, RoutedEventArgs e) => await LoadServicesAsync();
    private async Task LoadServicesAsync()
    {
        var tab = _cookieTabs[BookingTab];
        if (tab.Connection is not { } connection) return;
        ServicesStatusText.Text = "در حال دریافت نوع خدمت‌ها از سایت ...";
        var rows = await RunCookieAsync(tab, "دریافت نوع خدمت‌ها", (client, _) => client.GetReservationServiceTypesAsync());
        if (!IsCurrentCookie(tab, connection)) return;
        if (rows is null) { ServicesStatusText.Text = "دریافت خدمات ناموفق بود"; return; }
        ServiceCombo.ItemsSource = rows; if (rows.Count > 0) ServiceCombo.SelectedIndex = 0; ServicesStatusText.Text = $"{rows.Count} نوع خدمت فعال دریافت شد";
    }
    private void SavedPlateBookingCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SavedPlateBookingCombo.SelectedItem is not SavedPlate p) return; TransferCodeText.Text = p.TransferCode; ReservationPlateText.Text = p.Number; ReservationSeriesText.Text = p.Series;
    }

    private void ClearBookingVehicle_Click(object sender, RoutedEventArgs e)
    {
        SavedPlateBookingCombo.SelectedIndex = -1;
        TransferCodeText.Clear();
        ReservationPlateText.Clear();
        ReservationSeriesText.Clear();
        TransferCodeText.Focus();
    }

    private void BookingInput_Changed(object sender, EventArgs e)
    {
        if (_bookingSearch is not null)
            ResetBookingSearch("برای اطلاعات جدید، نوبت‌های آزاد را بررسی کنید.");
    }

    private void ResetBookingSearch(string message)
    {
        _bookingSearch = null;
        _bookingConnection = null;
        _availabilitySummary = "";
        _available.Clear();
        VehicleInfoText.Text = "";
        AvailabilityStatusText.Text = message;
        AvailabilityStatusText.Foreground = (Brush)FindResource("MutedBrush");
        AvailabilityStatusBorder.Background = Brushes.WhiteSmoke;
        UpdateConfirmReservationButton();
    }

    private void UpdateBookingAccountMessage()
    {
        if (_bookingConnection is not { } connection || !IsCurrentCookie(_cookieTabs[BookingTab], connection)) return;
        if (_availabilitySummary.Length == 0) return;

        var user = QeshmClient.SessionUser(connection.Validation is { IsCompletedSuccessfully: true } validated ? validated.Result : null);
        var name = FirstPersonName(_sessionStore.Get(connection.Profile.NationalCode)?.Name, user.Text("name", "fullName"));
        var account = name.Length > 0 ? $"«{name}»" : "واردشده";
        AvailabilityStatusText.Text = _available.Count == 0
            ? _availabilitySummary
            : $"{_availabilitySummary} این نوبت با حساب کاربری {account} گرفته می‌شود.";
    }

    private async void CheckAvailability_Click(object sender, RoutedEventArgs e)
    {
        var tab = _cookieTabs[BookingTab];
        if (tab.Connection is not { } connection) { Warn("برای بررسی نوبت‌های آزاد یک کوکی انتخاب کنید."); return; }
        if (ServiceCombo.SelectedItem is not ServiceOption service) { Warn("ابتدا نوع خدمت‌ها را به‌روزرسانی کنید."); return; }
        var transfer = JsonHelpers.NormalizeDigits(TransferCodeText.Text); var plate = JsonHelpers.NormalizeDigits(ReservationPlateText.Text); var series = JsonHelpers.NormalizeDigits(ReservationSeriesText.Text);
        if (transfer.Length == 0 || plate.Length == 0) { Warn("کد شماره‌گذاری و شماره پلاک الزامی است."); return; }
        var search = new JsonObject { ["sessionTypeId"] = service.Id, ["transferCode"] = transfer, ["plkNumber"] = plate, ["plkSeriesNumber"] = series };
        ResetBookingSearch("در حال بررسی نوبت‌های آزاد…");
        _bookingSearch = search;
        _bookingConnection = connection;
        var data = await RunCookieAsync(tab, "بررسی اطلاعات خودرو و نوبت‌های آزاد",
            (client, _) => client.ReservationAvailabilityAsync(service.Id, transfer, plate, series));
        if (!ReferenceEquals(_bookingSearch, search) || !IsCurrentCookie(tab, connection)) return;
        if (data is null)
        {
            ResetBookingSearch("بررسی نوبت‌های آزاد انجام نشد. وضعیت ورود و ارتباط را بررسی کنید.");
            return;
        }
        var vehicle = data.Object("vehicleInfo"); VehicleInfoText.Text = vehicle is null ? "" : $"خودرو: {vehicle.Text("type")} | کد: {vehicle.Text("transferCode")} | پلاک: {vehicle.Text("plkNumber")} / سری {vehicle.Text("plkSeriesNumber")}";
        var sessions = data.Array("sessions") ?? []; var i = 0; foreach (var row in sessions.OfType<JsonObject>()) _available.Add(new() { Index = ++i, Source = row.CloneObject() });
        _availabilitySummary = _available.Count == 0
            ? $"برای «{service.Name}» نوبتی جهت نمایش یافت نشد."
            : $"{_available.Count} نوبت {service.Name} جهت نمایش یافت شد.";
        UpdateBookingAccountMessage();
        AvailabilityStatusText.Foreground = _available.Count == 0 ? Brushes.DarkGoldenrod : Brushes.SeaGreen; AvailabilityStatusBorder.Background = new SolidColorBrush(_available.Count == 0 ? Color.FromRgb(255, 251, 235) : Color.FromRgb(236, 253, 245));
    }
    private void AvailableSessionsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateConfirmReservationButton();

    private void UpdateConfirmReservationButton() =>
        ConfirmReservationButton.IsEnabled = !_confirmingReservation && _bookingSearch is not null
            && _bookingConnection is { } connection && IsCurrentCookie(_cookieTabs[BookingTab], connection)
            && AvailableSessionsGrid.SelectedItem is AvailableSessionRow;

    private void ResetBookingCookie()
    {
        var hasAccount = _cookieTabs[BookingTab].Connection is not null;
        TrafficPermitPane.ResetAccount(hasAccount);
        CommitmentPane.ResetAccount(hasAccount);
        ResetBookingSearch("برای کوکی انتخاب‌شده نوبت‌های آزاد را بررسی کنید.");
        ServiceCombo.ItemsSource = null;
        ServicesStatusText.Text = "";
        _reservations.Clear();
        ReservationCountText.Text = "۰ نوبت";
        var code = _cookieTabs[BookingTab].Connection?.Profile.NationalCode;
        _lastReceipt = code is null ? [] : _receiptsByCookie.GetValueOrDefault(code) ?? [];
        RenderReceipt();
    }

    private async void ConfirmReservation_Click(object sender, RoutedEventArgs e)
    {
        if (_confirmingReservation) return;
        var tab = _cookieTabs[BookingTab];
        if (AvailableSessionsGrid.SelectedItem is not AvailableSessionRow selected || _bookingSearch is not { } search
            || _bookingConnection is not { } connection || !IsCurrentCookie(tab, connection))
        {
            Warn("یک نوبت آزاد را انتخاب کنید.");
            return;
        }
        var serviceName = (ServiceCombo.SelectedItem as ServiceOption)?.Name ?? "";
        _confirmingReservation = true;
        BookingCookieCombo.IsEnabled = false;
        UpdateConfirmReservationButton();
        try
        {
            using var bookingClient = _createClient();
            var booking = await RunAsync("ثبت نهایی نوبت", async () =>
            {
                var identity = await RequestWithCookieAsync(tab, connection, (client, session) =>
                {
                    bookingClient.ImportCookies(client.ExportCookies());
                    return ResolveBookingIdentityAsync(bookingClient, QeshmClient.SessionUser(session).Text("userId"),
                        connection.Profile.NationalCode);
                });
                try
                {
                    var response = await bookingClient.ConfirmReservationAsync(search, selected.Source);
                    return new { Response = response, identity.Name, identity.NationalCode };
                }
                catch (QeshmApiException error) when (CookieUnauthorized(error))
                {
                    ExpireCookie(tab, connection);
                    throw new OperationCanceledException("کوکی منقضی شده است.", error);
                }
            });
            if (booking is null) return;
            var data = booking.Response;
            if (data.Int("status") != 200)
            {
                MessageBox.Show(this, data.ToJsonString(JsonHelpers.Options), "پاسخ ثبت نوبت");
                return;
            }

            if (data.Text("sessionTypeFa").Length == 0) data["sessionTypeFa"] = serviceName;
            if (ReferenceEquals(_bookingSearch, search)) _available.Remove(selected);
            _receiptsByCookie[connection.Profile.NationalCode] = data;
            string message;
            MessageBoxImage severity;
            try
            {
                var path = ReceiptService.SaveToDesktop(data, booking.Name, booking.NationalCode, _advertising);
                message = $"رسید روی دسکتاپ ذخیره شد.\n{Path.GetFileName(path)}";
                severity = MessageBoxImage.Information;
            }
            catch (Exception ex)
            {
                Log("ذخیرهٔ خودکار رسید: " + ex.Message);
                message = "ذخیرهٔ خودکار روی دسکتاپ انجام نشد. رسید از تب «آخرین رسید» قابل ذخیره است.";
                severity = MessageBoxImage.Warning;
            }

            if (IsCurrentCookie(tab, connection))
            {
                _lastReceipt = data;
                ReservationTabs.SelectedItem = ReceiptTab;
                RenderReceipt();
            }
            MessageBox.Show(this, $"نوبت ثبت شد. کد نهایی رزرو {data.Text("code", "reservationCode")}\n{message}",
                "ثبت نوبت", MessageBoxButton.OK, severity);
            if (IsCurrentCookie(tab, connection)) await LoadReservationsAsync();
        }
        finally
        {
            _confirmingReservation = false;
            BookingCookieCombo.IsEnabled = true;
            UpdateConfirmReservationButton();
        }
    }

    private async Task<(string Name, string NationalCode)> ResolveBookingIdentityAsync(
        QeshmClient bookingClient, string expectedUserId, string expectedCode)
    {
        var user = QeshmClient.SessionUser(await bookingClient.GetSessionAsync());
        if (user.Text("userId") != expectedUserId)
            throw new QeshmApiException("کوکی حساب معتبر نیست. دوباره وارد حساب موردنظر شوید.", HttpStatusCode.Unauthorized);

        var sessionCode = JsonHelpers.NormalizeDigits(user.Text("codeMelli", "MelliCode"));
        expectedCode = JsonHelpers.NormalizeDigits(expectedCode);
        if (sessionCode.Length > 0 && expectedCode.Length > 0 && sessionCode != expectedCode)
            throw new QeshmApiException("کد ملی کوکی با حساب انتخاب‌شده مطابقت ندارد.");

        var code = sessionCode.Length > 0 ? sessionCode : expectedCode;
        var name = FirstPersonName(_sessionStore.Get(code)?.Name, user.Text("name", "fullName"));
        if (code.Length == 0 || name.Length == 0)
        {
            var person = QeshmClient.ExtractPerson(await bookingClient.GetProfileAsync());
            var personCode = JsonHelpers.NormalizeDigits(person.Text("MelliCode", "codeMelli"));
            if (personCode.Length > 0 && code.Length > 0 && personCode != code)
                throw new QeshmApiException("کد ملی مشخصات کاربر با کوکی ورود مطابقت ندارد.");
            if (code.Length == 0) code = personCode;
            name = FirstPersonName($"{person.Text("FirstName")} {person.Text("LastName")}", person.Text("name", "fullName"), name);
        }

        if (name.Length == 0 || code.Length == 0 || !code.All(char.IsAsciiDigit))
            throw new QeshmApiException("برای ثبت نوبت و نام‌گذاری رسید، نام و کد ملی حساب باید در سامانه کامل باشد.");
        return (name, code);
    }

    internal static string FirstPersonName(params string?[] candidates) =>
        candidates.Select(value => value?.Trim() ?? "")
            .FirstOrDefault(value => value is not ("کاربر" or "نام نامشخص") && value.Any(char.IsLetter)) ?? "";

    private async void LoadReservations_Click(object sender, RoutedEventArgs e) => await LoadReservationsAsync();
    private async Task LoadReservationsAsync()
    {
        var tab = _cookieTabs[BookingTab];
        var connection = tab.Connection;
        var data = await RunCookieAsync(tab, "دریافت لیست نوبت‌ها", (client, _) => client.ListReservationsAsync(), false);
        if (data is null || connection is null || !IsCurrentCookie(tab, connection)) return;
        _reservations.Clear(); foreach (var row in (data.Array("list") ?? []).OfType<JsonObject>()) _reservations.Add(new() { Source = row.CloneObject() }); ReservationCountText.Text = $"{_reservations.Count} نوبت";
    }
    private void ReservationCards_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        var columns = e.NewSize.Width >= 640 ? 2 : 1;
        if (!Equals(ReservationCards.Tag, columns)) ReservationCards.Tag = columns;
    }

    private void CopyReservationCode_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not ReservationRow { HasCode: true } row) return;
        Clipboard.SetText(row.Code);
        SetStatus("کد رزرو کپی شد.");
    }

    private async void LoadPlates_Click(object sender, RoutedEventArgs e) => await LoadPlatesAsync();
    private async Task LoadPlatesAsync()
    {
        var tab = _cookieTabs[PlatesTab];
        var connection = tab.Connection;
        var page = _platePage;
        var data = await RunCookieAsync(tab, $"دریافت پلاک‌ها - صفحه {page}", (client, _) => client.ListPlatesAsync(page), false);
        if (data is null || connection is null || !IsCurrentCookie(tab, connection) || page != _platePage) return;
        var body = data.Object("data") ?? data;
        _platePages = Math.Max(1, body.Int("totalPages", 1)); _plateCanAdd = body.Bool("canAdd"); PlatePageText.Text = $"صفحه {_platePage} از {_platePages}"; PlateAddInfoText.Text = _plateCanAdd ? "امکان افزودن پلاک فعال است" : "افزودن پلاک غیرفعال است. " + body.Text("canAddMsg"); AddPlateButton.IsEnabled = _plateCanAdd;
        _plates.Clear(); foreach (var row in (body.Array("list") ?? []).OfType<JsonObject>()) _plates.Add(new() { Source = row.CloneObject() });
    }
    private async void PreviousPlatePage_Click(object sender, RoutedEventArgs e) { if (_platePage > 1) { _platePage--; await LoadPlatesAsync(); } }
    private async void NextPlatePage_Click(object sender, RoutedEventArgs e) { if (_platePage < _platePages) { _platePage++; await LoadPlatesAsync(); } }
    private async void AddPlate_Click(object sender, RoutedEventArgs e)
    {
        var tab = _cookieTabs[PlatesTab];
        if (!_plateCanAdd || tab.Connection is not { } connection) return;
        var dialog = new PlateEditorWindow { Owner = this };
        if (dialog.ShowDialog() != true || !IsCurrentCookie(tab, connection)) return;
        var result = await RunCookieAsync(tab, "ثبت پلاک",
            (client, _) => client.CreatePlateAsync(dialog.Part1, dialog.Part2, dialog.Part3, dialog.Part4, dialog.FrontImage, dialog.BackImage));
        if (result is null || !IsCurrentCookie(tab, connection)) return;
        MessageBox.Show(this, result.TextOr("عملیات با موفقیت انجام شد.", "msg", "message"));
        await LoadPlatesAsync();
    }
    private async void EditPlate_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not PlateRow row || row.StatusId is not (2 or 3))
        {
            Warn("این پلاک در وضعیت فعلی قابل ویرایش نیست.");
            return;
        }
        var tab = _cookieTabs[PlatesTab];
        if (tab.Connection is not { } connection) return;
        var dialog = new PlateEditorWindow(new JsonObjectAdapter(row.Source)) { Owner = this };
        if (dialog.ShowDialog() != true || !IsCurrentCookie(tab, connection)) return;
        var result = await RunCookieAsync(tab, "ویرایش پلاک",
            (client, _) => client.UpdatePlateAsync(row.Source, dialog.Part1, dialog.Part2, dialog.Part3, dialog.Part4, dialog.FrontImage, dialog.BackImage));
        if (result is not null && IsCurrentCookie(tab, connection)) await LoadPlatesAsync();
    }
    private async void DeletePlate_Click(object sender, RoutedEventArgs e)
    {
        var tab = _cookieTabs[PlatesTab];
        if (tab.Connection is not { } connection || (sender as FrameworkElement)?.DataContext is not PlateRow row) return;
        if (MessageBox.Show(this, $"پلاک {row.Plate} حذف شود؟", "حذف پلاک", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes ||
            !IsCurrentCookie(tab, connection)) return;
        var result = await RunCookieAsync(tab, "حذف پلاک", (client, _) => client.DeletePlateAsync(row.Source));
        if (result is not null && IsCurrentCookie(tab, connection)) await LoadPlatesAsync();
    }
    private async void ViewFrontPlateImage_Click(object sender, RoutedEventArgs e) { if ((sender as FrameworkElement)?.DataContext is PlateRow row) await ViewImageAsync(row.FrontImage, "تصویر روی کارت خودرو"); }
    private async void ViewBackPlateImage_Click(object sender, RoutedEventArgs e) { if ((sender as FrameworkElement)?.DataContext is PlateRow row) await ViewImageAsync(row.BackImage, "تصویر پشت کارت خودرو"); }
    private async Task ViewImageAsync(string path, string title)
    {
        if (path.Length == 0) { Warn("تصویری ثبت نشده است."); return; }
        var tab = _cookieTabs[PlatesTab];
        var connection = tab.Connection;
        var bytes = await RunCookieAsync(tab, "دریافت تصویر", (client, _) => client.DownloadAsync(path));
        if (bytes is null || connection is null || !IsCurrentCookie(tab, connection)) return;
        using var stream = new MemoryStream(bytes); var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.StreamSource = stream; image.EndInit(); image.Freeze(); new Window { Owner = this, Title = title, Width = 850, Height = 650, WindowStartupLocation = WindowStartupLocation.CenterOwner, Background = Brushes.Black, Content = new Image { Source = image, Stretch = Stretch.Uniform, Margin = new Thickness(10) } }.ShowDialog();
    }

    private async void LoadPrices_Click(object sender, RoutedEventArgs e) => await LoadPricesAsync();
    private async Task LoadPricesAsync()
    {
        var tab = _cookieTabs[PricesTab];
        var connection = tab.Connection;
        const string title = "دریافت نرخ خدمات پل و لافت";
        JsonObject? data;
        if (connection is null)
        {
            using var client = _createClient();
            data = await RunAsync(title, () => client.GetPricesAsync(), false);
            if (tab.Connection is not null) return;
        }
        else
        {
            data = await RunCookieAsync(tab, title, (client, _) => client.GetPricesAsync(), false);
            if (!IsCurrentCookie(tab, connection)) return;
        }
        if (data is null || _closing) return;
        _prices.Clear();
        foreach (var row in (data.Array("data", "list") ?? []).OfType<JsonObject>())
            _prices.Add(new() { Id = row.Text("id"), Type = row.Text("type_name"), Price = row.Text("price_total") });
    }
    private async void LoadTraffic_Click(object sender, RoutedEventArgs e) => await LoadTrafficAsync();
    private async Task LoadTrafficAsync()
    {
        var tab = _cookieTabs[TrafficTab];
        var connection = tab.Connection;
        var page = _trafficPage;
        var data = await RunCookieAsync(tab, $"دریافت تردد - صفحه {page}", (client, _) => client.ListTrafficAsync(page), false);
        if (data is null || connection is null || !IsCurrentCookie(tab, connection) || page != _trafficPage) return;
        var body = data.Object("data") ?? data;
        _trafficPages = Math.Max(1, body.Int("totalPages", 1));
        TrafficPageText.Text = $"صفحه {_trafficPage} از {_trafficPages}";
        _traffic.Clear();
        foreach (var row in (body.Array("list") ?? []).OfType<JsonObject>()) _traffic.Add(new() { Source = row.CloneObject() });
    }
    private async void PreviousTrafficPage_Click(object sender, RoutedEventArgs e) { if (_trafficPage > 1) { _trafficPage--; await LoadTrafficAsync(); } }
    private async void NextTrafficPage_Click(object sender, RoutedEventArgs e) { if (_trafficPage < _trafficPages) { _trafficPage++; await LoadTrafficAsync(); } }
    private void ToggleTrafficDetails_Click(object sender, RoutedEventArgs e) => TrafficDetailsBox.Visibility = TrafficDetailsBox.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
    private void TrafficGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (TrafficGrid.SelectedItem is not TrafficRow row) return; var copy = row.Source.CloneObject(); foreach (var key in new[] { "code_melli", "mob" }) if (copy.Text(key) is { Length: > 0 } value) copy[key] = JsonHelpers.Mask(value); foreach (var key in new[] { "pan", "pan_laft" }) if (copy.ContainsKey(key)) copy[key] = "<masked>"; TrafficDetailsText.Text = copy.ToJsonString(JsonHelpers.Options);
    }

    private void ResetPlatesCookie()
    {
        _plates.Clear();
        _platePage = _platePages = 1;
        _plateCanAdd = false;
        AddPlateButton.IsEnabled = false;
        PlatePageText.Text = "صفحه ۱";
        PlateAddInfoText.Text = "";
    }

    private void ResetTrafficCookie()
    {
        _traffic.Clear();
        _trafficPage = _trafficPages = 1;
        TrafficPageText.Text = "صفحه ۱";
        TrafficDetailsText.Clear();
        TrafficDetailsBox.Visibility = Visibility.Collapsed;
    }

    private void PlateContract_Click(object sender, RoutedEventArgs e) => DiagnosticsText.Text = "قرارداد قطعی مدیریت پلاک\n\nPOST /api/private/pol-laft/plk  — لیست { pageNumber }\nPUT /api/private/pol-laft/plk   — ثبت { id, plk1..plk4, img1, img2 }\nPATCH /api/private/pol-laft/plk — ویرایش\nDELETE /api/private/pol-laft/plk — حذف { id }\n\nاطمینان: ۱۰۰٪ (برگرفته از JS سایت)";
    private void ReservationContract_Click(object sender, RoutedEventArgs e) => DiagnosticsText.Text = "قرارداد قطعی ثبت نوبت\n\nPUT /api/private/pelak/reservation\n{ sessionId, sessionDate, plkNumber, plkSeriesNumber, transferCode, sessionTypeId }\n\nاطمینان: ۱۰۰٪";
    private async void AuthDiagnostics_Click(object sender, RoutedEventArgs e) => await LoadAuthDiagnosticsAsync();

    private async Task LoadAuthDiagnosticsAsync()
    {
        var tab = _cookieTabs[DiagnosticsTab];
        var connection = tab.Connection;
        var result = await RunCookieAsync(tab, "بررسی وضعیت کوکی و CSRF", async (client, _) =>
        {
            if (!QeshmClient.SessionIsValid(await client.GetSessionAsync()))
                throw new QeshmApiException("کوکی حساب معتبر نیست.", HttpStatusCode.Unauthorized);
            await client.GetProvidersAsync();
            await client.GetCsrfAsync();
            return true;
        });
        if (result && connection is not null && IsCurrentCookie(tab, connection))
            DiagnosticsText.Text = "کوکی حساب فعال است.\nCSRF و Providers از سایت خوانده شدند.";
    }
}
