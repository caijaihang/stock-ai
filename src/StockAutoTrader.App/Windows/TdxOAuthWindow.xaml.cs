using System.Diagnostics;
using System.Windows;
using StockAutoTrader.Infrastructure.Services;

namespace StockAutoTrader.App.Windows;

/// <summary>通达信 TQ 本机连接和资金账号测试窗口，不包含 OAuth 回调。</summary>
public partial class TdxOAuthWindow : Window
{
    private readonly TdxOAuthService _connectionService;

    /// <summary>保留旧属性名：true 表示本次真实连接测试成功。</summary>
    public bool Authorized { get; private set; }

    /// <summary>创建窗口并载入已保存的非密钥连接配置。</summary>
    public TdxOAuthWindow(TdxOAuthService connectionService)
    {
        _connectionService = connectionService ?? throw new ArgumentNullException(nameof(connectionService));
        InitializeComponent();
        UrlTextBox.Text = _connectionService.BaseUrl;
        AccountTextBox.Text = _connectionService.Account;
        AccountTypeComboBox.Text = _connectionService.AccountType;
        StatusText.Text = _connectionService.IsAuthorized
            ? "上次连接测试成功；如需确认当前状态，请重新测试。"
            : "尚未完成真实连接测试";
    }

    /// <summary>在默认浏览器打开官方 TQ 文档。</summary>
    private void OpenDocsBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = TdxOAuthService.DocumentationUrl,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            StatusText.Text = $"无法打开官方文档：{ex.Message}";
        }
    }

    /// <summary>真实调用 stock_account，成功后由调用方按现有流程保存设置。</summary>
    private async void TestButton_Click(object sender, RoutedEventArgs e)
    {
        TestButton.IsEnabled = false;
        Authorized = false;
        StatusText.Text = "正在连接本机 TdxQuant 并验证资金账号...";
        try
        {
            var result = await _connectionService.TestConnectionAsync(
                UrlTextBox.Text,
                AccountTextBox.Text,
                AccountTypeComboBox.Text);
            Authorized = true;
            StatusText.Text = $"连接成功，account_id={result.AccountId}；测试时间 {result.TestedAt:yyyy-MM-dd HH:mm:ss}。"
                + "关闭窗口后设置将按主界面流程保存。";
        }
        catch (OperationCanceledException)
        {
            StatusText.Text = "连接测试已取消";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"连接失败：{ex.Message}";
        }
        finally
        {
            TestButton.IsEnabled = true;
        }
    }

    /// <summary>关闭窗口并返回本次测试是否成功。</summary>
    private void CloseBtn_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = Authorized;
        Close();
    }
}
