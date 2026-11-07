using System.Windows;
using StockAutoTrader.Infrastructure.Services;

namespace StockAutoTrader.App.Windows;

/// <summary>
/// 通达信 OAuth 授权弹窗 code-behind
/// </summary>
public partial class TdxOAuthWindow : Window
{
    private readonly TdxOAuthService _authService;

    /// <summary>授权成功后 Result=true</summary>
    public bool Authorized { get; private set; }

    public string AuthUrl { get; }

    public TdxOAuthWindow(TdxOAuthService authService)
    {
        _authService = authService;
        AuthUrl = _authService.BuildAuthorizeUrl();
        InitializeComponent();
        DataContext = this;
    }

    private void CopyUrlBtn_Click(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(AuthUrl);
        StatusText.Text = "✅ 授权链接已复制到剪贴板";
    }

    private void OpenBrowserBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = AuthUrl,
                UseShellExecute = true
            });
            StatusText.Text = "🌐 浏览器已打开，请在页面上点击「授权」";
        }
        catch (System.Exception ex)
        {
            StatusText.Text = $"❌ 无法打开浏览器：{ex.Message}";
        }
    }

    private async void WaitCallbackBtn_Click(object sender, RoutedEventArgs e)
    {
        WaitBtn.IsEnabled = false;
        StatusText.Text = "⏳ 等待授权回调中...（请先在浏览器完成授权）";

        try
        {
            var code = await _authService.WaitForCallbackAsync(120);
            if (string.IsNullOrWhiteSpace(code))
            {
                StatusText.Text = "❌ 等待超时或端口被占用，请使用手动输入";
                return;
            }

            StatusText.Text = "🔄 正在交换 Access Token...";
            var ok = await _authService.ExchangeCodeForTokenAsync(code);

            if (ok)
            {
                Authorized = true;
                StatusText.Text = "✅ 授权成功！";
                MessageBox.Show("通达信授权成功，现在可以使用「内存直读」行情源了。", "授权成功");
                DialogResult = true;
                Close();
            }
            else
            {
                StatusText.Text = "❌ 授权失败，请重试或使用手动输入";
            }
        }
        catch (System.Exception ex)
        {
            StatusText.Text = $"❌ 异常：{ex.Message}";
        }
        finally
        {
            WaitBtn.IsEnabled = true;
        }
    }

    private void ManualCodeBtn_Click(object sender, RoutedEventArgs e)
    {
        ManualCodeBox.Visibility = Visibility.Visible;
        ConfirmManualBtn.Visibility = Visibility.Visible;
    }

    private async void ConfirmManualBtn_Click(object sender, RoutedEventArgs e)
    {
        var code = ManualCodeBox.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(code))
        {
            MessageBox.Show("请输入授权码");
            return;
        }

        StatusText.Text = "🔄 正在交换 Access Token...";
        var ok = await _authService.ManualAuthorizeAsync(code);
        if (ok)
        {
            Authorized = true;
            MessageBox.Show("✅ 授权成功！", "成功");
            DialogResult = true;
            Close();
        }
        else
        {
            StatusText.Text = "❌ 授权码无效";
        }
    }

    private void CloseBtn_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = Authorized;
        Close();
    }
}
