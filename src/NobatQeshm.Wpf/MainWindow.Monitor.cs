using System.Media;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace NobatQeshm.Wpf;

public partial class MainWindow
{
    private const string DefaultMonitorSound = "اعلان ویندوز";
    private const int MaxMonitorInterval = 1440;
    private const int MaxMonitorAlarmCount = 20;
    private readonly Dictionary<string, string> _windowsSounds = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _alarmQueue = new(1, 1);
    private readonly CancellationTokenSource _alarmCancellation = new();
    private bool _monitorCookieReady;

    private void SavedPlateMonitorCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SavedPlateMonitorCombo.SelectedItem is not SavedPlate p) return; MonitorTransferText.Text = p.TransferCode; MonitorPlateText.Text = p.Number; MonitorSeriesText.Text = p.Series;
    }

    private void ClearMonitorVehicle_Click(object sender, RoutedEventArgs e)
    {
        SavedPlateMonitorCombo.SelectedIndex = -1;
        MonitorTransferText.Clear();
        MonitorPlateText.Clear();
        MonitorSeriesText.Clear();
        MonitorTransferText.Focus();
    }

    private void ResetMonitorCookie()
    {
        _monitorCookieReady = false;
        _monitorServices.Clear();
        AddMonitorButton.IsEnabled = false;
        RefreshMonitorServicesButton.IsEnabled = _cookieTabs[MonitorTab].Connection is not null;
        MonitorAccountStatusText.Text = "کوکی پایش را انتخاب کنید.";
        foreach (var item in _monitors)
        {
            item.TotalSlots = 0;
            item.LastCheck = null;
            item.NextDue = null;
            item.LastResult = item.Enabled ? "در انتظار کوکی" : "متوقف";
            item.Refresh();
        }
        UpdateMonitorSummary();
    }

    private async void RefreshMonitorServices_Click(object sender, RoutedEventArgs e) => await LoadMonitorServicesAsync();

    private async Task LoadMonitorServicesAsync()
    {
        var tab = _cookieTabs[MonitorTab];
        if (tab.Connection is not { } connection) return;
        MonitorAccountStatusText.Text = "در حال دریافت خدمات پایش…";
        var rows = await RunCookieAsync(tab, "دریافت خدمات پایش", (client, _) => client.GetReservationServiceTypesAsync());
        if (!IsCurrentCookie(tab, connection)) return;
        if (rows is null)
        {
            MonitorAccountStatusText.Text = "دریافت خدمات ناموفق بود.";
            return;
        }
        var selected = _monitorServices.Where(x => x.Selected).Select(x => x.Id).ToHashSet();
        _monitorServices.Clear();
        foreach (var service in rows)
        {
            service.Selected = selected.Contains(service.Id);
            _monitorServices.Add(service);
        }
        if (!_monitorCookieReady)
        {
            _monitorCookieReady = true;
            foreach (var item in _monitors.Where(x => x.Enabled))
            {
                item.LastResult = "در صف بررسی";
                item.NextDue = DateTime.Now;
                item.Refresh();
            }
            UpdateMonitorSummary();
        }
        AddMonitorButton.IsEnabled = rows.Count > 0;
        MonitorAccountStatusText.Text = $"کوکی پایش فعال است. {rows.Count} خدمت در دسترس است.";
    }

    private async void AddMonitor_Click(object sender, RoutedEventArgs e)
    {
        if (!TryReadMonitorVehicle(out var vehicle)) return;
        var (transfer, plate, series) = vehicle;
        if (!TryReadMonitorNumber(MonitorIntervalText.Text, MaxMonitorInterval, out var interval))
        {
            Warn("فاصله بررسی باید بین ۱ تا ۱۴۴۰ دقیقه باشد.");
            return;
        }
        if (!TryReadMonitorNumber(MonitorAlarmCountText.Text, MaxMonitorAlarmCount, out var alarmCount))
        {
            Warn("تعداد پخش هشدار را بین ۱ و ۲۰ وارد کنید.");
            return;
        }
        var services = _monitorServices.Where(x => x.Selected).ToList(); if (services.Count == 0) { Warn("حداقل یک خدمت را برای پایش انتخاب کنید."); return; }
        var sound = MonitorSoundCombo.SelectedItem as string ?? DefaultMonitorSound;
        var created = new List<MonitorItem>();
        foreach (var service in services)
        {
            if (_monitors.Any(x => x.TransferCode == transfer && x.PlateNumber == plate && x.PlateSeries == series && x.ServiceId == service.Id)) continue;
            var item = new MonitorItem { TransferCode = transfer, PlateNumber = plate, PlateSeries = series, ServiceId = service.Id, ServiceName = service.Name, IntervalMinutes = interval, AlarmEnabled = MonitorAlarmCheck.IsChecked == true, AlarmCount = alarmCount, BalloonEnabled = MonitorBalloonCheck.IsChecked == true, AlarmSound = sound, NextDue = DateTime.Now };
            _monitors.Add(item); created.Add(item);
        }
        if (created.Count == 0) { MessageBox.Show(this, "همه خدمت‌های انتخاب‌شده قبلاً برای این پلاک اضافه شده‌اند.", "پایش"); return; }
        UpdateMonitorSummary(); foreach (var item in created) await CheckMonitorItemAsync(item);
    }

    private async void CheckAllServices_Click(object sender, RoutedEventArgs e)
    {
        var tab = _cookieTabs[MonitorTab];
        if (tab.Connection is not { } connection)
        {
            Warn("ابتدا یک کوکی برای پایش انتخاب کنید.");
            return;
        }
        if (!TryReadMonitorVehicle(out var vehicle)) return;
        var (transfer, plate, series) = vehicle;
        var cookies = await RunCookieAsync(tab, "بررسی کوکی پایش", (account, _) => Task.FromResult(account.ExportCookies()));
        if (cookies is null || !IsCurrentCookie(tab, connection)) return;
        using var client = _createClient();
        client.ImportCookies(cookies);
        var dialog = new ServiceAvailabilityWindow(client, transfer, plate, series) { Owner = this };
        dialog.CookieExpired += () =>
        {
            ExpireCookie(tab, connection);
            dialog.Close();
        };
        dialog.ShowDialog();
    }

    private bool TryReadMonitorVehicle(out (string Transfer, string Plate, string Series) vehicle)
    {
        vehicle = (JsonHelpers.NormalizeDigits(MonitorTransferText.Text),
            JsonHelpers.NormalizeDigits(MonitorPlateText.Text), JsonHelpers.NormalizeDigits(MonitorSeriesText.Text));
        if (vehicle.Transfer.Length > 0 && vehicle.Plate.Length > 0 &&
            vehicle.Transfer.All(char.IsAsciiDigit) && vehicle.Plate.All(char.IsAsciiDigit) && vehicle.Series.All(char.IsAsciiDigit))
            return true;
        Warn("کد شماره‌گذاری و شماره پلاک باید عددی و الزامی باشند؛ سری اختیاری و عددی است.");
        return false;
    }
    private async void CheckMonitorNow_Click(object sender, RoutedEventArgs e) { if (MonitorGrid.SelectedItem is MonitorItem item && !item.Checking) { item.Enabled = true; await CheckMonitorItemAsync(item); } else Warn("یک مورد را از جدول انتخاب کنید."); }
    private void ToggleMonitor_Click(object sender, RoutedEventArgs e) { if (MonitorGrid.SelectedItem is not MonitorItem item) { Warn("یک مورد را انتخاب کنید."); return; } item.Enabled = !item.Enabled; if (item.Enabled) { item.NextDue = DateTime.Now; item.LastResult = "در صف بررسی"; } item.Refresh(); UpdateMonitorSummary(); }
    private void DeleteMonitor_Click(object sender, RoutedEventArgs e) { if (MonitorGrid.SelectedItem is not MonitorItem item) { Warn("یک مورد را انتخاب کنید."); return; } _monitors.Remove(item); UpdateMonitorSummary(); }
    private void PreviewSound_Click(object sender, RoutedEventArgs e) =>
        PlayAlarm(MonitorSoundCombo.SelectedItem as string ?? DefaultMonitorSound, 1);
    private async void MonitorTimer_Tick(object? sender, EventArgs e)
    {
        if (_closing || _activationLocked) return;
        CheckCookieExpirations();
        if (!_monitorCookieReady) return;
        var now = DateTime.Now;
        foreach (var item in _monitors.Where(x => x.Enabled && !x.Checking && x.NextDue is not null && x.NextDue <= now).ToList()) await CheckMonitorItemAsync(item);
    }
    private async Task CheckMonitorItemAsync(MonitorItem item)
    {
        var tab = _cookieTabs[MonitorTab];
        if (tab.Connection is not { } connection || item.Checking || !item.Enabled || !IsCurrentCookie(tab, connection)) return;
        item.Checking = true;
        item.Refresh();
        try
        {
            var response = await RequestWithCookieAsync(tab, connection,
                (client, _) => client.ReservationAvailabilityAsync(item.ServiceId, item.TransferCode, item.PlateNumber, item.PlateSeries));
            if (!IsCurrentCookie(tab, connection) || !_monitors.Contains(item)) return;
            var count = response.Array("sessions")?.Count ?? 0; item.TotalSlots = count; item.LastResult = count > 0 ? $"نوبت موجود است؛ {count} بازه" : "نوبت موجود نیست";
            if (count > 0)
            {
                if (item.AlarmEnabled) PlayAlarm(item.AlarmSound, item.AlarmCount);
                if (item.BalloonEnabled)
                    ShowMonitorNotification(item.ServiceName, $"{count} بازهٔ آزاد\nپلاک {item.PlateNumber} / {(item.PlateSeries.Length == 0 ? "—" : item.PlateSeries)}");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { item.TotalSlots = 0; item.LastResult = "خطا: " + ex.Message; Log("خطا در پایش نوبت: " + ex.Message); }
        finally
        {
            item.Checking = false;
            if (IsCurrentCookie(tab, connection))
            {
                item.LastCheck = DateTime.Now;
                item.NextDue = DateTime.Now.AddMinutes(item.IntervalMinutes);
            }
            item.Refresh();
            UpdateMonitorSummary();
        }
    }
    private void InitializeMonitorSounds()
    {
        try
        {
            var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            foreach (var path in Directory.EnumerateFiles(Path.Combine(windows, "Media"), "*.wav").Order(StringComparer.OrdinalIgnoreCase))
                _windowsSounds.TryAdd(Path.GetFileName(path), path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"فهرست صداهای ویندوز در دسترس نیست: {ex.Message}");
        }
        MonitorSoundCombo.ItemsSource = new[] { DefaultMonitorSound, "هشدار ویندوز", "صدای خطا" }.Concat(_windowsSounds.Keys).ToArray();
    }

    private void InitializeMonitorSettings(string path)
    {
        var defaults = new MonitorSettings();
        var saved = defaults;
        try
        {
            if (File.Exists(path))
                saved = JsonSerializer.Deserialize<MonitorSettings>(File.ReadAllText(path)) ?? defaults;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            Log($"خواندن تنظیمات پایش ممکن نبود: {error.Message}");
        }

        saved = saved with
        {
            IntervalMinutes = IsValidMonitorNumber(saved.IntervalMinutes, MaxMonitorInterval) ? saved.IntervalMinutes : defaults.IntervalMinutes,
            AlarmCount = IsValidMonitorNumber(saved.AlarmCount, MaxMonitorAlarmCount) ? saved.AlarmCount : defaults.AlarmCount,
            Sound = MonitorSoundCombo.Items.Contains(saved.Sound) ? saved.Sound : defaults.Sound
        };
        MonitorIntervalText.Text = saved.IntervalMinutes.ToString();
        MonitorAlarmCountText.Text = saved.AlarmCount.ToString();
        MonitorSoundCombo.SelectedItem = saved.Sound;
        MonitorAlarmCheck.IsChecked = saved.AlarmEnabled;

        void SaveSettings()
        {
            var settings = new MonitorSettings(
                TryReadMonitorNumber(MonitorIntervalText.Text, MaxMonitorInterval, out var interval) ? interval : saved.IntervalMinutes,
                TryReadMonitorNumber(MonitorAlarmCountText.Text, MaxMonitorAlarmCount, out var count) ? count : saved.AlarmCount,
                MonitorSoundCombo.SelectedItem as string ?? saved.Sound,
                MonitorAlarmCheck.IsChecked == true);
            if (settings == saved) return;
            try
            {
                var temporary = path + ".tmp";
                File.WriteAllText(temporary, JsonSerializer.Serialize(settings));
                File.Move(temporary, path, overwrite: true);
                saved = settings;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Log($"ذخیرهٔ تنظیمات پایش انجام نشد: {error.Message}");
            }
        }

        MonitorIntervalText.TextChanged += (_, _) => SaveSettings();
        MonitorAlarmCountText.TextChanged += (_, _) => SaveSettings();
        MonitorSoundCombo.SelectionChanged += (_, _) => SaveSettings();
        MonitorAlarmCheck.Checked += (_, _) => SaveSettings();
        MonitorAlarmCheck.Unchecked += (_, _) => SaveSettings();
    }

    private static bool TryReadMonitorNumber(string text, int max, out int value) =>
        int.TryParse(JsonHelpers.NormalizeDigits(text), out value) && IsValidMonitorNumber(value, max);

    private static bool IsValidMonitorNumber(int value, int max) => value >= 1 && value <= max;

    private sealed record MonitorSettings(int IntervalMinutes = 5, int AlarmCount = 3, string Sound = DefaultMonitorSound, bool AlarmEnabled = true);

    private void PlayAlarm(string name, int repeat)
    {
        if (_closing) return;
        _windowsSounds.TryGetValue(name, out var path);
        var cancellation = _alarmCancellation.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await _alarmQueue.WaitAsync(cancellation);
                try
                {
                    using var player = path is null ? null : new SoundPlayer(path);
                    var systemSound = name switch
                    {
                        "هشدار ویندوز" => SystemSounds.Exclamation,
                        "صدای خطا" => SystemSounds.Hand,
                        _ => SystemSounds.Asterisk
                    };
                    for (var index = 0; index < repeat; index++)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (player is null) systemSound.Play(); else player.PlaySync();
                        if (index + 1 < repeat) await Task.Delay(player is null ? 900 : 150, cancellation);
                    }
                }
                finally { _alarmQueue.Release(); }
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (!cancellation.IsCancellationRequested)
                    _ = Dispatcher.InvokeAsync(() => { if (!_closing) Log($"پخش صدای پایش: {ex.Message}"); });
            }
        });
    }
    private void UpdateMonitorSummary()
    {
        var active = _monitors.Count(x => x.Enabled && _monitorCookieReady); var available = _monitors.Count(x => x.TotalSlots > 0); MonitorSummaryText.Text = _monitors.Count == 0 ? "هنوز موردی به پایش اضافه نشده است." : $"{_monitors.Count} مورد | {active} فعال | {available} مورد دارای نوبت";
    }
}
