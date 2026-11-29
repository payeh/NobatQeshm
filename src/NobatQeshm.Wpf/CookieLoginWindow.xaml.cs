using System.Windows;

namespace NobatQeshm.Wpf;

public partial class CookieLoginWindow : Window
{
    private readonly QeshmClient _client;
    private readonly SessionStore _store;
    private readonly CancellationTokenSource _lifetime = new();
    private string _captchaId = "";
    private bool _busy;
    private bool _closed;

    internal CookieLoginWindow(SessionStore store, QeshmClient client, SavedProfile? renewal)
    {
        _store = store;
        _client = client;
        InitializeComponent();
        ReloadSavedCookies();
        if (renewal is null) return;
        Title = "تمدید کوکی";
        NationalCodeText.Text = renewal.NationalCode;
        MobileText.Text = renewal.Mobile;
        LoginStatusTitle.Text = "کوکی منقضی شده است";
        LoginStatusText.Text = "برای تمدید کوکی این حساب، دوباره وارد شوید.";
        ManageCookies.Visibility = Visibility.Collapsed;
    }

    internal string SavedCode { get; private set; } = "";

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        Loaded -= Window_Loaded;
        await RefreshCaptchaAsync();
    }

    private async void RefreshCaptcha_Click(object sender, RoutedEventArgs e) => await RefreshCaptchaAsync();

    private Task RefreshCaptchaAsync() => RunLoginAsync(async token =>
    {
        _captchaId = "";
        CaptchaText.Clear();
        CaptchaImage.Source = null;
        CaptchaStatusText.Text = "در حال دریافت تصویر…";
        try
        {
            var data = await _client.GetCaptchaAsync(token);
            token.ThrowIfCancellationRequested();
            CaptchaImage.Source = CaptchaImageRenderer.Render(data.Text("svg"));
            _captchaId = data.Text("captchaId");
            var detected = data.Text("detectedCode");
            if (AutoCaptchaCheck.IsChecked == true && detected.Length == 5) CaptchaText.Text = detected;
            CaptchaStatusText.Text = CaptchaText.Text.Length == 0
                ? "پنج رقم تصویر را وارد کنید." : "کد وارد شد. می‌توانید آن را با تصویر تطبیق دهید.";
        }
        catch
        {
            if (!_closed) CaptchaStatusText.Text = "تصویر دریافت نشد. «تصویر جدید» را بزنید.";
            throw;
        }
    });

    private async void RequestOtp_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || _captchaId.Length == 0 || !ReadIdentity(out var code, out var mobile)) return;
        var captcha = JsonHelpers.NormalizeDigits(CaptchaText.Text);
        if (captcha.Length != 5 || !captcha.All(char.IsAsciiDigit))
        {
            LoginStatusText.Text = "پنج رقم تصویر کد امنیتی را وارد کنید.";
            return;
        }
        await RunLoginAsync(async token =>
        {
            var captchaId = _captchaId;
            _captchaId = "";
            CaptchaStatusText.Text = "برای درخواست دوبارهٔ پیامک، «تصویر جدید» را بزنید.";
            var data = await _client.RequestOtpAsync(code, mobile, captchaId, captcha, token);
            token.ThrowIfCancellationRequested();
            LoginStatusTitle.Text = "پاسخ سامانه";
            LoginStatusText.Text = data.TextOr("کد پیامک‌شده را وارد کنید.", "msg", "message");
        });
        if (!_closed) OtpText.Focus();
    }

    private async void VerifyOtp_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !ReadIdentity(out var code, out var mobile)) return;
        var otp = JsonHelpers.NormalizeDigits(OtpText.Password);
        if (otp.Length == 0)
        {
            LoginStatusText.Text = "کد پیامک‌شده را وارد کنید.";
            return;
        }
        await RunLoginAsync(async token =>
        {
            LoginStatusText.Text = "در حال تأیید کد ورود…";
            var session = await _client.VerifyOtpAsync(code, mobile, otp, token);
            var user = QeshmClient.SessionUser(session);
            var confirmedCode = JsonHelpers.NormalizeDigits(user.TextOr(code, "codeMelli", "MelliCode"));
            if (confirmedCode != code)
                throw new QeshmApiException("کد ملی حساب با کد ملی واردشده مطابقت ندارد.");

            var name = MainWindow.FirstPersonName(user.Text("name", "fullName"), _store.Get(code)?.Name);
            if (name.Length == 0)
            {
                try
                {
                    var person = QeshmClient.ExtractPerson(await _client.GetProfileAsync(token));
                    var personCode = JsonHelpers.NormalizeDigits(person.Text("MelliCode", "codeMelli"));
                    if (personCode.Length == 0 || personCode == code)
                        name = MainWindow.FirstPersonName($"{person.Text("FirstName")} {person.Text("LastName")}", person.Text("name", "fullName"));
                }
                catch (QeshmApiException) when (!token.IsCancellationRequested) { }
            }
            token.ThrowIfCancellationRequested();
            var cookies = _client.ExportCookies();
            if (cookies.Count == 0) throw new QeshmApiException("سامانه کوکی قابل ذخیره برنگرداند.");
            _store.Save(name, code, mobile, session.Text("expires"), cookies);
            SavedCode = code;
            DialogResult = true;
        });
    }

    private bool ReadIdentity(out string code, out string mobile)
    {
        code = JsonHelpers.NormalizeDigits(NationalCodeText.Text);
        mobile = JsonHelpers.NormalizeDigits(MobileText.Text);
        if (code.Length == 10 && mobile.Length == 11 && code.All(char.IsAsciiDigit) && mobile.All(char.IsAsciiDigit))
            return true;
        LoginStatusText.Text = "کد ملی ۱۰ رقمی و شماره موبایل ۱۱ رقمی را وارد کنید.";
        return false;
    }

    private async Task RunLoginAsync(Func<CancellationToken, Task> work)
    {
        if (_busy || _closed) return;
        _busy = true;
        LoginForm.IsEnabled = false;
        ManageCookies.IsEnabled = false;
        try { await work(_lifetime.Token); }
        catch (Exception) when (_closed) { }
        catch (Exception error)
        {
            LoginStatusTitle.Text = "خطا در ورود";
            LoginStatusText.Text = error.Message;
        }
        finally
        {
            _busy = false;
            if (!_closed)
            {
                LoginForm.IsEnabled = true;
                ManageCookies.IsEnabled = true;
                RequestOtpButton.IsEnabled = _captchaId.Length > 0;
            }
        }
    }

    private void ReloadSavedCookies() => SavedCookiesCombo.ItemsSource = _store.Profiles();

    private void DeleteCookie_Click(object sender, RoutedEventArgs e)
    {
        if (SavedCookiesCombo.SelectedItem is not SavedProfile profile ||
            MessageBox.Show(this, $"کوکی «{profile.Name}» حذف شود؟", "حذف کوکی", MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        try
        {
            _store.Delete(profile.NationalCode);
            ReloadSavedCookies();
        }
        catch (Exception error) { LoginStatusText.Text = error.Message; }
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
        base.OnClosed(e);
    }
}
