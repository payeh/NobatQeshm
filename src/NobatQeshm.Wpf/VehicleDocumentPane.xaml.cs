using Microsoft.Win32;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NobatQeshm.Wpf;

public partial class VehicleDocumentPane : UserControl
{
    private VehicleDocumentKind _kind;
    private Func<Task<List<VehicleDocumentListItem>?>>? _load;
    private Func<VehicleDocumentRequest, Task<JsonObject?>>? _issue;
    private Func<string, Task<JsonObject?>>? _detail;
    private bool _hasAccount;
    private bool _historyLoaded;
    private bool _busy;
    private int _accountRevision;
    private string? _html;
    private string _serial = "";

    public VehicleDocumentPane() => InitializeComponent();

    public VehicleDocumentKind Kind
    {
        get => _kind;
        set
        {
            _kind = value;
            AttorneyFields.Visibility = value == VehicleDocumentKind.TrafficPermit ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    internal void Configure(IEnumerable<SavedPlate> plates, Func<Task<List<VehicleDocumentListItem>?>> load,
        Func<VehicleDocumentRequest, Task<JsonObject?>> issue, Func<string, Task<JsonObject?>> detail)
    {
        SavedPlateBox.ItemsSource = plates;
        _load = load;
        _issue = issue;
        _detail = detail;
    }

    internal void ResetAccount(bool hasAccount)
    {
        _accountRevision++;
        _hasAccount = hasAccount;
        _historyLoaded = false;
        _busy = false;
        HistoryGrid.ItemsSource = null;
        ClearPlate();
        FirstNameBox.Clear();
        LastNameBox.Clear();
        NationalCodeBox.Clear();
        AttorneyNumberBox.Clear();
        _html = null;
        _serial = "";
        DocumentActions.Visibility = Visibility.Collapsed;
        StatusText.Text = hasAccount ? "برای صدور برگه، مشخصات خودرو را وارد کنید." : "ابتدا کوکی حساب موردنظر را در نوبت‌دهی انتخاب کنید.";
        UpdateButtons();
    }

    private void SavedPlate_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SavedPlateBox.SelectedItem is not SavedPlate plate) return;
        TransferCodeBox.Text = plate.TransferCode;
        PlateBox.Text = plate.Number;
        SeriesBox.Text = plate.Series;
    }

    private void ClearPlate_Click(object sender, RoutedEventArgs e)
    {
        ClearPlate();
        TransferCodeBox.Focus();
    }

    private void ClearPlate()
    {
        SavedPlateBox.SelectedIndex = -1;
        TransferCodeBox.Clear();
        PlateBox.Clear();
        SeriesBox.Clear();
    }

    internal async Task LoadHistoryAsync(bool refresh = false)
    {
        if (!_hasAccount || _load is null || _busy || (!refresh && _historyLoaded)) return;
        var revision = _accountRevision;
        _busy = true;
        UpdateButtons();
        try { await RefreshHistoryAsync(revision); }
        finally { FinishRequest(revision); }
    }

    private async Task RefreshHistoryAsync(int revision)
    {
        var rows = await _load!();
        if (revision != _accountRevision || rows is null) return;
        HistoryGrid.ItemsSource = rows;
        _historyLoaded = true;
    }

    private async void Reload_Click(object sender, RoutedEventArgs e) => await LoadHistoryAsync(refresh: true);

    private async void Issue_Click(object sender, RoutedEventArgs e)
    {
        if (_issue is null || !_hasAccount || _busy || !TryReadRequest(out var request)) return;
        var revision = _accountRevision;
        _busy = true;
        UpdateButtons();
        try
        {
            StatusText.Text = "در حال دریافت برگه از سامانه…";
            var data = await _issue(request);
            if (revision != _accountRevision) return;
            if (!ReadDocument(data)) return;
            _historyLoaded = false;
            await RefreshHistoryAsync(revision);
        }
        finally { FinishRequest(revision); }
    }

    private bool TryReadRequest(out VehicleDocumentRequest request)
    {
        request = new VehicleDocumentRequest(JsonHelpers.NormalizeDigits(TransferCodeBox.Text), JsonHelpers.NormalizeDigits(PlateBox.Text),
            JsonHelpers.NormalizeDigits(SeriesBox.Text), FirstNameBox.Text.Trim(), LastNameBox.Text.Trim(),
            JsonHelpers.NormalizeDigits(NationalCodeBox.Text), JsonHelpers.NormalizeDigits(AttorneyNumberBox.Text));
        if (request.TransferCode.Length == 0 || !request.TransferCode.All(char.IsAsciiDigit) ||
            request.PlateNumber.Length == 0 || !request.PlateNumber.All(char.IsAsciiDigit) || !request.Series.All(char.IsAsciiDigit))
        {
            StatusText.Text = "کد شماره‌گذاری و شماره پلاک را وارد کنید. سری پلاک اختیاری و عددی است.";
            return false;
        }
        var enteredAttorney = request.ClientFirstName.Length + request.ClientLastName.Length +
            request.ClientNationalCode.Length + request.PowerOfAttorneyNumber.Length > 0;
        if (Kind == VehicleDocumentKind.TrafficPermit && enteredAttorney &&
            (request.ClientFirstName.Length == 0 || request.ClientLastName.Length == 0 || request.ClientNationalCode.Length != 10 ||
             !request.ClientNationalCode.All(char.IsAsciiDigit) || request.PowerOfAttorneyNumber.Length == 0))
        {
            StatusText.Text = "نام، نام خانوادگی، کد ملی ۱۰ رقمی و شمارهٔ وکالت‌نامه را کامل کنید.";
            return false;
        }
        return true;
    }

    private async void LoadSelected_Click(object sender, RoutedEventArgs e) => await LoadSelectedAsync();

    private async void History_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if ((e.OriginalSource as FrameworkElement)?.DataContext is VehicleDocumentListItem)
            await LoadSelectedAsync();
    }

    private async Task LoadSelectedAsync()
    {
        if (_detail is null || !_hasAccount || _busy || HistoryGrid.SelectedItem is not VehicleDocumentListItem { Id.Length: > 0 } selected) return;
        var revision = _accountRevision;
        _busy = true;
        UpdateButtons();
        try
        {
            var data = await _detail(selected.Id);
            if (revision == _accountRevision) ReadDocument(data);
        }
        finally { FinishRequest(revision); }
    }

    private bool ReadDocument(JsonObject? data)
    {
        if (data is null)
        {
            StatusText.Text = "دریافت برگه انجام نشد.";
            return false;
        }
        try
        {
            _html = VehicleDocumentHtml.Build(Kind, data);
            _serial = data.Object("letterInfo").Text("serialNumber");
            DocumentActions.Visibility = Visibility.Visible;
            StatusText.Text = $"برگهٔ شمارهٔ {_serial} برای پیش‌نمایش، چاپ و ذخیره آماده است.";
            return true;
        }
        catch (Exception error) when (error is IOException or InvalidOperationException)
        {
            StatusText.Text = $"آماده‌سازی HTML برگه انجام نشد. {error.Message}";
            return false;
        }
    }

    private void FinishRequest(int revision)
    {
        if (revision != _accountRevision) return;
        _busy = false;
        UpdateButtons();
    }

    private void History_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateButtons();

    private void UpdateButtons()
    {
        IssueButton.IsEnabled = ReloadButton.IsEnabled = _hasAccount && !_busy;
        LoadButton.IsEnabled = _hasAccount && !_busy && HistoryGrid.SelectedItem is VehicleDocumentListItem { Id.Length: > 0 };
        DocumentActions.IsEnabled = !_busy;
    }

    private void Preview_Click(object sender, RoutedEventArgs e)
    {
        if (_html is not { } html) return;
        new VehicleDocumentWindow(VehicleDocumentHtml.Title(Kind), html) { Owner = Window.GetWindow(this) }.ShowDialog();
    }

    private void SaveHtml_Click(object sender, RoutedEventArgs e)
    {
        if (_html is not { } html) return;
        var serial = ReceiptService.SafeFilePart(_serial, "document");
        var dialog = new SaveFileDialog { Filter = "HTML (*.html)|*.html", DefaultExt = ".html", FileName = $"{Kind}-{serial}.html" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, html, new UTF8Encoding(false));
            StatusText.Text = "فایل HTML برگه ذخیره شد.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            StatusText.Text = $"ذخیرهٔ برگه انجام نشد. {error.Message}";
        }
    }
}
