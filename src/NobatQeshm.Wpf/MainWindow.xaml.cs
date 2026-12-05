using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace NobatQeshm.Wpf;

public partial class MainWindow : Window
{
    private readonly SessionStore _sessionStore;
    private readonly Func<QeshmClient> _createClient;
    private readonly SavedPlateStore _savedPlateStore = new();
    private readonly ObservableCollection<SavedPlate> _savedPlates = [];
    private readonly ObservableCollection<PlateRow> _plates = [];
    private readonly ObservableCollection<PriceRow> _prices = [];
    private readonly ObservableCollection<TrafficRow> _traffic = [];
    private readonly ObservableCollection<ReservationRow> _reservations = [];
    private readonly ObservableCollection<AvailableSessionRow> _available = [];
    private readonly ObservableCollection<MonitorItem> _monitors = [];
    private readonly ObservableCollection<ServiceOption> _monitorServices = [];
    private readonly DispatcherTimer _monitorTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly LogWindow _logWindow = new();
    private JsonObject? _bookingSearch;
    private JsonObject _lastReceipt = [];
    private ReceiptAdvertising _advertising = AdvertisingStore.Load();
    private int _busyCount;
    private bool _closing;
    private bool _activationLocked;
    private int _platePage = 1, _platePages = 1, _trafficPage = 1, _trafficPages = 1;
    private bool _plateCanAdd;

    public MainWindow() : this(new SessionStore()) { }

    internal MainWindow(SessionStore sessionStore, Func<QeshmClient>? createClient = null, string? monitorSettingsPath = null)
    {
        _sessionStore = sessionStore;
        _createClient = createClient ?? (() => new QeshmClient(logger: Log));
        InitializeComponent();
        RestoreWindowSize(AppPaths.WindowSize);
        SavedPlateBookingCombo.ItemsSource = _savedPlates;
        SavedPlateMonitorCombo.ItemsSource = _savedPlates;
        PlatesGrid.ItemsSource = _plates; PricesGrid.ItemsSource = _prices; TrafficGrid.ItemsSource = _traffic;
        ReservationCards.ItemsSource = _reservations; AvailableSessionsGrid.ItemsSource = _available;
        MonitorGrid.ItemsSource = _monitors; MonitorServicesItems.ItemsSource = _monitorServices;
        MonitorServicesItems.ItemTemplate = BuildMonitorServiceTemplate();
        InitializeCookieTabs();
        InitializeVehicleDocuments();
        ResetPlatesCookie();
        InitializeMonitorSounds();
        InitializeMonitorSettings(monitorSettingsPath ?? AppPaths.MonitorSettings);
        _logWindow.Closing += (_, e) => { if (!_closing) { e.Cancel = true; _logWindow.Hide(); } };
        _monitorTimer.Tick += MonitorTimer_Tick;
        Loaded += MainWindow_Loaded;
        ShowSystemInfo();
        RenderReceipt();
    }

    private static DataTemplate BuildMonitorServiceTemplate()
    {
        var template = new DataTemplate(typeof(ServiceOption));
        var check = new FrameworkElementFactory(typeof(CheckBox));
        check.SetBinding(CheckBox.ContentProperty, new System.Windows.Data.Binding("Name"));
        check.SetBinding(CheckBox.IsCheckedProperty, new System.Windows.Data.Binding("Selected") { Mode = System.Windows.Data.BindingMode.TwoWay });
        check.SetValue(FrameworkElement.MarginProperty, new Thickness(10, 4, 10, 4));
        template.VisualTree = check;
        return template;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        Loaded -= MainWindow_Loaded;
        RefreshCookiePickers(_sessionStore.LastCode());
        RefreshSavedPlates();
        _cookieTabsLoaded = true;
        _monitorTimer.Start();
        if (VisibleCookieTab is { } tab) await LoadCookieTabAsync(tab);
    }

    private void RefreshSavedPlates()
    {
        _savedPlates.Clear();
        try { foreach (var plate in _savedPlateStore.Load()) _savedPlates.Add(plate); }
        catch (Exception ex) { SetStatus($"خواندن پلاک‌های ذخیره‌شده ممکن نبود: {ex.Message}"); }
    }

    private async Task<T?> RunAsync<T>(string title, Func<Task<T>> work, bool showErrors = true)
    {
        if (_activationLocked) return default;
        Busy(true, title);
        try { var result = await work(); SetStatus($"{title} انجام شد."); return result; }
        catch (OperationCanceledException) { SetStatus($"{title} لغو شد."); }
        catch (Exception ex)
        {
            Log($"خطا در {title}: {ex}"); SetStatus($"خطا: {ex.Message}");
            if (showErrors && IsVisible && !_closing) MessageBox.Show(this, ex.Message, title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally { Busy(false, ""); }
        return default;
    }
    private async Task RunAsync(string title, Func<Task> work, bool showErrors = true) => await RunAsync(title, async () => { await work(); return true; }, showErrors);
    private void Busy(bool value, string title)
    {
        _busyCount = Math.Max(0, _busyCount + (value ? 1 : -1));
        BusyProgress.Visibility = _busyCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (value) SetStatus(title + " ...");
    }
    private void SetStatus(string value) => StatusText.Text = value;
    private void Log(string value)
    {
        Dispatcher.Invoke(() =>
        {
            _logWindow.TextBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {value}{Environment.NewLine}");
            _logWindow.TextBox.ScrollToEnd();
        });
    }

    private void ToggleLog_Click(object sender, RoutedEventArgs e)
    {
        if (_logWindow.IsVisible)
        {
            _logWindow.Hide();
            return;
        }

        _logWindow.Owner ??= this;
        _logWindow.Show();
        _logWindow.Activate();
    }
    private void ManageSavedPlates_Click(object sender, RoutedEventArgs e)
    {
        var tab = VisibleCookieTab ?? _cookieTabs[BookingTab];
        new SavedPlatesWindow(_savedPlateStore, (plate, original) => VerifySavedPlateAsync(tab, plate, original))
        {
            Owner = this,
            Changed = RefreshSavedPlates
        }.ShowDialog();
    }

    private Task<SavedPlate> VerifySavedPlateAsync(CookieTab tab, SavedPlate plate, SavedPlate? original)
    {
        if (original is not null && original.TransferCode == plate.TransferCode && original.Number == plate.Number && original.Series == plate.Series)
            return Task.FromResult(plate with { VehicleName = original.VehicleName });
        if (tab.Connection is not { } connection)
            throw new QeshmApiException("برای بررسی پلاک یک کوکی انتخاب کنید یا از «افزودن کوکی» وارد شوید.");
        return RequestWithCookieAsync(tab, connection, async (client, _) =>
        {
            var services = ReferenceEquals(tab.Picker, BookingCookieCombo) ? ServiceCombo.ItemsSource as IEnumerable<ServiceOption> : null;
            services ??= await client.GetReservationServiceTypesAsync();
            var service = services.FirstOrDefault(item => item.Name.Contains("نقل و انتقال")) ?? services.FirstOrDefault()
                ?? throw new QeshmApiException("خدمت فعالی برای بررسی پلاک پیدا نشد.");
            return await client.VerifySavedPlateAsync(plate, service.Id);
        });
    }

    private async void LoadProfile_Click(object sender, RoutedEventArgs e) => await LoadProfileAsync();
    private async Task LoadProfileAsync()
    {
        var tab = _cookieTabs[ProfileTab];
        if (tab.Connection is not { } connection) return;
        var data = await RunCookieAsync(tab, "دریافت مشخصات کاربر", (client, _) => client.GetProfileAsync());
        if (data is null || !IsCurrentCookie(tab, connection)) return;
        var p = QeshmClient.ExtractPerson(data); if (p.Count == 0) { Warn("شیء مشخصات شخص در پاسخ پیدا نشد."); return; }
        var sessionCode = connection.Profile.NationalCode;
        var personCode = JsonHelpers.NormalizeDigits(p.Text("MelliCode", "codeMelli"));
        if (sessionCode.Length > 0 && personCode.Length > 0 && sessionCode != personCode)
        {
            SetStatus("مشخصات دریافتی با حساب فعال مطابقت ندارد.");
            return;
        }
        string V(params string[] keys) => p.TextOr("—", keys);
        string D(params string[] keys) { var raw = V(keys); var digits = new string(raw.Where(char.IsDigit).ToArray()); return digits.Length == 8 ? $"{digits[..4]}/{digits[4..6]}/{digits[6..]}" : raw; }
        var fullName = FirstPersonName($"{p.Text("FirstName")} {p.Text("LastName")}", p.Text("name", "fullName"));
        CopyProfileNameButton.IsEnabled = fullName.Length > 0;
        if (fullName.Length == 0) fullName = "کاربر";
        ProfileNameText.Text = fullName;
        ProfileStatusText.Text = $"نمایش مشخصات: {fullName}"; ProfileStatusText.Foreground = Brushes.SeaGreen; ProfileStatusText.FontWeight = FontWeights.Bold;
        PersonalFields.ItemsSource = Fields(("نوع عضویت", V("GroupTitle")), ("ملیت", V("NationalityTitle")), ("نام", V("FirstName")), ("نام خانوادگی", V("LastName")), ("نام لاتین", V("LatinFirstName")), ("نام خانوادگی لاتین", V("LatinLastName")), ("نام پدر", V("Father")), ("کد ملی", V("MelliCode")), ("تاریخ اعتبار کد ملی", D("MelliExpiredDate2", "MelliExpiredDate")), ("شماره پاسپورت", V("PassportNum")), ("تاریخ اعتبار پاسپورت", D("PassportExpiredDate2", "PassportExpiredDate")), ("تاریخ تولد", D("BirthDate2", "BirthDate")), ("محل تولد", V("BirthPlaceTitle")), ("صادره", V("IdPlaceTitle")), ("تحصیلات", V("EducationTitle")), ("دین و مذهب", V("ReligionTitle")));
        ResidenceFields.ItemsSource = Fields(("کد پستی", V("PostalCode")), ("تلفن", V("Phone")), ("تلفن همراه", V("CellPhone")), ("فکس", V("Fax")), ("آدرس محل سکونت", V("StayAdr")));
        JobFields.ItemsSource = Fields(("شغل", V("Job")), ("کد پستی", V("JobPostalCode")), ("تلفن", V("JobPhone")), ("فکس", V("JobFax")), ("آدرس محل کار", V("JobAdr")));
        ExtraFields.ItemsSource = Fields(("وضعیت تأهل", p.Bool("IsSingle") ? "مجرد" : "متأهل"), ("جنسیت", p.Bool("IsMale") ? "مرد" : "زن"), ("مقیم", p.Bool("IsResident") ? "بله" : "خیر"), ("ایمیل", V("Email")), ("شماره بیمه", V("InsurNum")), ("اشتراک برق", V("EshterkBargh")));
        ProfileImage.Source = null;
        CopyProfilePhotoButton.IsEnabled = false;
        if (fullName != "کاربر" && fullName != _sessionStore.Get(sessionCode)?.Name)
        {
            try { _sessionStore.UpdateName(sessionCode, fullName); RefreshCookiePickers(); UpdateBookingAccountMessage(); }
            catch (Exception error) { Log($"ذخیرهٔ نام حساب: {error.Message}"); }
        }
        try
        {
            var photo = p.Text("userPic");
            if (photo.Length == 0) return;
            var bytes = photo.StartsWith("data:image")
                ? Convert.FromBase64String(photo[(photo.IndexOf(',') + 1)..])
                : photo.Length > 300 && !photo.StartsWith("http")
                    ? Convert.FromBase64String(photo)
                    : await RequestWithCookieAsync(tab, connection, (client, _) => client.DownloadAsync(photo));
            if (IsCurrentCookie(tab, connection)) ProfilePhoto(bytes);
        }
        catch (Exception ex) { Log("نمایش عکس پروفایل ناموفق بود: " + ex.Message); }
    }

    private void ResetProfileCookie()
    {
        ProfileNameText.Text = "مشخصات کاربر هنوز بارگذاری نشده است";
        ProfileStatusText.Text = "کوکی حساب را انتخاب کنید.";
        ProfileStatusText.Foreground = (Brush)FindResource("MutedBrush");
        ProfileImage.Source = null;
        CopyProfileNameButton.IsEnabled = false;
        CopyProfilePhotoButton.IsEnabled = false;
        PersonalFields.ItemsSource = null;
        ResidenceFields.ItemsSource = null;
        JobFields.ItemsSource = null;
        ExtraFields.ItemsSource = null;
    }
    private static List<ProfileField> Fields(params (string Label, string Value)[] fields) => fields.Select(x => new ProfileField { Label = x.Label, Value = x.Value }).ToList();
    private void ProfilePhoto(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes); var image = new BitmapImage(); image.BeginInit(); image.CacheOption = BitmapCacheOption.OnLoad; image.StreamSource = stream; image.DecodePixelWidth = 130; image.EndInit(); image.Freeze();
        ProfileImage.Source = image;
        CopyProfilePhotoButton.IsEnabled = true;
    }

    private void CopyProfileValue_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            switch ((sender as Button)?.CommandParameter)
            {
                case string text when !string.IsNullOrWhiteSpace(text) && text != "—":
                    Clipboard.SetText(text);
                    SetStatus("مقدار در کلیپ‌بورد کپی شد.");
                    break;
                case BitmapSource image:
                    Clipboard.SetImage(image);
                    SetStatus("عکس کاربر در کلیپ‌بورد کپی شد.");
                    break;
            }
        }
        catch (ExternalException)
        {
            SetStatus("کلیپ‌بورد در دسترس نیست. دوباره تلاش کنید.");
        }
    }
    private void ShowSystemInfo()
    {
        var mem = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        var appVersion = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "—";
        SystemInfoGrid.ItemsSource = Fields(("سیستم‌عامل", RuntimeInformation.OSDescription), ("پردازنده", Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER") ?? "—"), ("پردازنده‌های منطقی", Environment.ProcessorCount.ToString()), ("معماری", RuntimeInformation.OSArchitecture.ToString()), ("حافظه رم قابل استفاده", mem > 0 ? $"{mem / 1024d / 1024 / 1024:0.0} GiB" : "—"), ("نسخه .NET", Environment.Version.ToString()), ("نسخه برنامه", appVersion));
    }
    private void Warn(string text) => MessageBox.Show(this, text, "توجه", MessageBoxButton.OK, MessageBoxImage.Warning);

    internal void SetActivationLocked(bool locked)
    {
        _activationLocked = locked;
        IsEnabled = !locked;
        if (locked)
        {
            _monitorTimer.Stop();
            _notifications.Clear();
            foreach (var notification in _visibleNotifications.ToArray()) notification.Close();
        }
        else if (!_closing)
        {
            _monitorTimer.Start();
            ScheduleCookieRenewal();
        }
    }
}
