using System.Net;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace NobatQeshm.Wpf;

public partial class MainWindow
{
    private readonly Dictionary<TabItem, CookieTab> _cookieTabs = [];
    private readonly Dictionary<string, SavedProfile> _pendingCookieRenewals = [];
    private bool _changingCookiePickers;
    private bool _cookieLoginOpen;
    private bool _cookieTabsLoaded;

    private CookieTab? VisibleCookieTab => MainTabs.SelectedItem is TabItem tab ? _cookieTabs.GetValueOrDefault(tab) : null;

    private void InitializeCookieTabs()
    {
        RegisterCookieTab(BookingTab, BookingCookieCombo, ResetBookingCookie,
            () => Task.WhenAll(LoadServicesAsync(), LoadReservationsAsync(), LoadSelectedVehicleDocumentsAsync()));
        RegisterCookieTab(MonitorTab, MonitorCookieCombo, ResetMonitorCookie, LoadMonitorServicesAsync);
        RegisterCookieTab(ProfileTab, ProfileCookieCombo, ResetProfileCookie, LoadProfileAsync);
        RegisterCookieTab(PlatesTab, PlatesCookieCombo, ResetPlatesCookie, LoadPlatesAsync);
        RegisterCookieTab(PricesTab, PricesCookieCombo, _prices.Clear, LoadPricesAsync);
        RegisterCookieTab(TrafficTab, TrafficCookieCombo, ResetTrafficCookie, LoadTrafficAsync);
        RegisterCookieTab(DiagnosticsTab, DiagnosticsCookieCombo, DiagnosticsText.Clear, LoadAuthDiagnosticsAsync);
    }

    private void RegisterCookieTab(TabItem item, ComboBox picker, Action reset, Func<Task> load)
    {
        var tab = new CookieTab(picker, reset, load);
        _cookieTabs.Add(item, tab);
        picker.SelectionChanged += async (_, _) =>
        {
            if (_changingCookiePickers || !_cookieTabsLoaded || _activationLocked || _closing) return;
            ChangeCookie(tab, picker.SelectedItem as SavedProfile);
            UpdateCookieHeader();
            await LoadCookieTabAsync(tab);
        };
    }

    private void RefreshCookiePickers(string defaultCode = "", string updatedCode = "", CookieTab? selectIn = null)
    {
        var profiles = _sessionStore.Profiles();
        foreach (var removed in _pendingCookieRenewals.Keys.Where(code => profiles.All(profile => profile.NationalCode != code)).ToArray())
            _pendingCookieRenewals.Remove(removed);
        _changingCookiePickers = true;
        try
        {
            foreach (var tab in _cookieTabs.Values)
            {
                var previousCode = tab.Connection?.Profile.NationalCode;
                var code = tab == selectIn ? defaultCode : previousCode ?? defaultCode;
                var profile = profiles.FirstOrDefault(item => item.NationalCode == code);
                tab.Picker.ItemsSource = profiles;
                tab.Picker.SelectedItem = profile;
                if (profile?.NationalCode != previousCode || (profile is not null && code == updatedCode))
                    ChangeCookie(tab, profile);
            }
        }
        finally { _changingCookiePickers = false; }
        UpdateCookieHeader();
    }

    private void ChangeCookie(CookieTab tab, SavedProfile? profile)
    {
        var old = tab.Connection;
        tab.Connection = profile is null ? null : new CookieConnection(profile, _createClient());
        old?.Client.Dispose();
        tab.NeedsLoad = true;
        tab.Reset();
    }

    private async void MainTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_cookieTabsLoaded || !ReferenceEquals(e.OriginalSource, MainTabs)) return;
        UpdateCookieHeader();
        if (VisibleCookieTab is { } tab) await LoadCookieTabAsync(tab);
    }

    private async Task LoadCookieTabAsync(CookieTab tab)
    {
        if (!tab.NeedsLoad || _activationLocked || _closing) return;
        tab.NeedsLoad = false;
        if (tab.Connection is not null || ReferenceEquals(tab.Picker, PricesCookieCombo))
            await tab.Load();
    }

    private void UpdateCookieHeader()
    {
        SessionHeaderText.Text = VisibleCookieTab?.Picker.SelectedItem is SavedProfile selected
            ? $"کوکی انتخاب‌شده | {selected.Display}"
            : "کوکی موردنظر را در هر تب انتخاب کنید";
    }

    private async void AddCookie_Click(object sender, RoutedEventArgs e) => await OpenCookieLoginAsync();

    private async Task OpenCookieLoginAsync(SavedProfile? renewal = null)
    {
        if (_cookieLoginOpen || _activationLocked || _closing || !IsVisible) return;
        _cookieLoginOpen = true;
        var originTab = renewal is null ? MainTabs.SelectedItem as TabItem : null;
        var originCookieTab = renewal is null ? VisibleCookieTab : null;
        var originReservationTab = ReferenceEquals(originTab, BookingTab) ? ReservationTabs.SelectedItem : null;
        var code = "";
        try
        {
            using var client = _createClient();
            var owner = OwnedWindows.OfType<Window>().FirstOrDefault(window => window.IsActive) ?? this;
            var dialog = new CookieLoginWindow(_sessionStore, client, renewal) { Owner = owner };
            if (dialog.ShowDialog() == true) code = dialog.SavedCode;
        }
        finally { _cookieLoginOpen = false; }

        if (_closing) return;
        if (code.Length > 0)
        {
            _pendingCookieRenewals.Remove(code);
            RefreshCookiePickers(code, code, originCookieTab);
            if (originTab is not null)
            {
                if (originReservationTab is not null) ReservationTabs.SelectedItem = originReservationTab;
                MainTabs.SelectedItem = originTab;
            }
            SetStatus("کوکی ذخیره شد.");
        }
        else RefreshCookiePickers();

        var current = VisibleCookieTab;
        var monitor = _cookieTabs[MonitorTab];
        if (_monitors.Count > 0 && monitor != current) _ = LoadCookieTabAsync(monitor);
        if (current is not null) await LoadCookieTabAsync(current);
        ScheduleCookieRenewal();
    }

    private void ScheduleCookieRenewal()
    {
        if (_pendingCookieRenewals.Count == 0 || _closing) return;
        _ = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(async () =>
        {
            if (_cookieLoginOpen || _activationLocked || _closing || !IsVisible || _pendingCookieRenewals.Count == 0) return;
            var pending = _pendingCookieRenewals.First();
            _pendingCookieRenewals.Remove(pending.Key);
            await OpenCookieLoginAsync(pending.Value);
        }));
    }

    private void ExpireCookie(CookieTab tab, CookieConnection connection)
    {
        if (!IsCurrentCookie(tab, connection)) return;
        var profile = connection.Profile;
        if (!profile.Expired)
        {
            try { _sessionStore.MarkExpired(profile.NationalCode); }
            catch (Exception error) { Log($"ثبت انقضای کوکی: {error.Message}"); }
        }
        RefreshCookiePickers(updatedCode: profile.NationalCode);
        foreach (var affected in _cookieTabs.Values.Where(item => item.Connection?.Profile.NationalCode == profile.NationalCode))
            affected.NeedsLoad = false;
        _pendingCookieRenewals.TryAdd(profile.NationalCode, profile);
        SetStatus("کوکی منقضی شده است. دوباره وارد شوید.");
        ScheduleCookieRenewal();
    }

    private bool IsCurrentCookie(CookieTab tab, CookieConnection connection) =>
        !_closing && !_activationLocked && ReferenceEquals(tab.Connection, connection);

    private void CheckCookieExpirations()
    {
        foreach (var tab in _cookieTabs.Values)
        {
            if (tab.Connection is { Validation.IsCompletedSuccessfully: true } connection &&
                HasCookieExpired(connection, connection.Validation.Result))
                ExpireCookie(tab, connection);
        }
    }

    private static bool HasCookieExpired(CookieConnection connection, JsonObject session) =>
        JsonHelpers.IsExpired(session.TextOr(connection.Profile.Expires, "expires"));

    private async Task<JsonObject> ValidateCookieAsync(CookieConnection connection)
    {
        var profile = connection.Profile;
        if (profile.Expired || JsonHelpers.IsExpired(profile.Expires))
            throw new QeshmApiException("کوکی منقضی شده است.", HttpStatusCode.Unauthorized);
        var cookies = _sessionStore.LoadCookies(profile.NationalCode);
        if (cookies.Count == 0)
            throw new QeshmApiException("کوکی ذخیره‌شده قابل بازیابی نیست.", HttpStatusCode.Unauthorized);
        connection.Client.ImportCookies(cookies);
        var session = await connection.Client.GetSessionAsync();
        var code = JsonHelpers.NormalizeDigits(QeshmClient.SessionUser(session).TextOr(profile.NationalCode, "codeMelli", "MelliCode"));
        if (!QeshmClient.SessionIsValid(session) || code != profile.NationalCode)
            throw new QeshmApiException("کوکی حساب معتبر نیست.", HttpStatusCode.Unauthorized);
        return session;
    }

    private async Task<T> RequestWithCookieAsync<T>(CookieTab tab, CookieConnection connection,
        Func<QeshmClient, JsonObject, Task<T>> request)
    {
        if (!IsCurrentCookie(tab, connection)) throw new OperationCanceledException();
        try
        {
            if (connection.Validation is null || connection.Validation.IsFaulted || connection.Validation.IsCanceled)
                connection.Validation = ValidateCookieAsync(connection);
            var session = await connection.Validation;
            if (!IsCurrentCookie(tab, connection)) throw new OperationCanceledException();
            if (HasCookieExpired(connection, session))
                throw new QeshmApiException("کوکی منقضی شده است.", HttpStatusCode.Unauthorized);
            var result = await request(connection.Client, session);
            if (!IsCurrentCookie(tab, connection)) throw new OperationCanceledException();
            return result;
        }
        catch (Exception) when (!IsCurrentCookie(tab, connection)) { throw new OperationCanceledException(); }
        catch (QeshmApiException error) when (CookieUnauthorized(error))
        {
            ExpireCookie(tab, connection);
            throw new OperationCanceledException("کوکی منقضی شده است.", error);
        }
    }

    private static bool CookieUnauthorized(QeshmApiException error) =>
        error.HttpStatus == HttpStatusCode.Unauthorized || error.BusinessStatus == 401;

    private async Task<T?> RunCookieAsync<T>(CookieTab tab, string title, Func<QeshmClient, JsonObject, Task<T>> request, bool showErrors = true)
    {
        if (tab.Connection is not { } connection)
        {
            SetStatus("ابتدا کوکی موردنظر را انتخاب کنید.");
            return default;
        }
        return await RunAsync(title, () => RequestWithCookieAsync(tab, connection, request), showErrors);
    }

    private sealed class CookieTab(ComboBox picker, Action reset, Func<Task> load)
    {
        public ComboBox Picker { get; } = picker;
        public Action Reset { get; } = reset;
        public Func<Task> Load { get; } = load;
        public CookieConnection? Connection { get; set; }
        public bool NeedsLoad { get; set; } = true;
    }

    private sealed class CookieConnection(SavedProfile profile, QeshmClient client)
    {
        public SavedProfile Profile { get; } = profile;
        public QeshmClient Client { get; } = client;
        public Task<JsonObject>? Validation { get; set; }
    }
}
