using System.Media;
using System.Windows;
using Icon = System.Drawing.Icon;
using NotifyIcon = System.Windows.Forms.NotifyIcon;
using ToolTipIcon = System.Windows.Forms.ToolTipIcon;
using System.Windows.Controls;
using System.Windows.Threading;
using StockAutoTrader.Core.Interfaces;
using StockAutoTrader.Infrastructure.Services;

namespace StockAutoTrader.App.Services;

/// <summary>
/// Windows 通知服务（声音 + 非阻塞弹窗 + 系统气泡）
/// 弹窗使用独立 Window 而非 MessageBox，避免阻塞 UI 线程；
/// 系统气泡使用兼容 Windows 7 的 NotifyIcon，不依赖 Windows.UI.Notifications。
/// </summary>
public class WindowsNotificationService : INotificationService, IDisposable
{
    private readonly Dispatcher _dispatcher;
    private readonly ServiceSettings _settings;
    private readonly WebhookNotifier _webhookNotifier;
    private NotifyIcon? _notifyIcon;
    private Icon? _notificationIcon;
    private volatile bool _disposed;

    public WindowsNotificationService(ServiceSettings settings, WebhookNotifier webhookNotifier)
    {
        _dispatcher = Dispatcher.CurrentDispatcher;
        _settings = settings;
        _webhookNotifier = webhookNotifier;
    }

    public bool SoundEnabled
    {
        get => _settings.SoundNotification;
        set => _settings.SoundNotification = value;
    }

    public bool PopupEnabled
    {
        get => _settings.PopupNotification;
        set => _settings.PopupNotification = value;
    }

    public bool SystemToastEnabled
    {
        get => _settings.SystemToastNotification;
        set => _settings.SystemToastNotification = value;
    }

    /// <summary>
    /// 发出通知（非阻塞）
    /// </summary>
    public void Notify(string title, string message, bool isBuy = false)
    {
        if (SoundEnabled)
        {
            PlaySound(isBuy ? SystemSounds.Beep : SystemSounds.Exclamation);
        }

        if (PopupEnabled)
        {
            ShowPopup(title, message);
        }

        if (SystemToastEnabled)
        {
            ShowSystemBalloon(title, message, isBuy);
        }

        // Webhook 推送（飞书/钉钉等），异步不阻塞
        if (!string.IsNullOrWhiteSpace(_settings.WebhookUrl))
        {
            _ = _webhookNotifier.SendAsync(title, message);
        }
    }

    private void PlaySound(SystemSound sound)
    {
        _dispatcher.BeginInvoke(new Action(() => sound.Play()));
    }

    /// <summary>
    /// 通过现有 Dispatcher 异步显示系统气泡，支持非 UI 线程调用。
    /// </summary>
    private void ShowSystemBalloon(string title, string message, bool isBuy)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            _dispatcher.BeginInvoke(new Action(() => ShowSystemBalloonOnUi(title, message, isBuy)));
        }
        catch (Exception ex)
        {
            // Dispatcher 关闭等辅助通知故障不能中断交易流程。
            System.Diagnostics.Debug.WriteLine($"调度系统气泡通知失败：{ex.GetType().Name}");
        }
    }

    /// <summary>
    /// 在 UI 线程按需初始化托盘图标并显示气泡。
    /// </summary>
    private void ShowSystemBalloonOnUi(string title, string message, bool isBuy)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            var notifyIcon = GetOrCreateNotifyIcon();
            var tipIcon = isBuy ? ToolTipIcon.Info : ToolTipIcon.Warning;
            notifyIcon.ShowBalloonTip(5000, title, message, tipIcon);
        }
        catch (Exception ex)
        {
            // 通知区域可能因 Explorer 未就绪或不可用而失败，此处隔离异常。
            System.Diagnostics.Debug.WriteLine($"显示系统气泡通知失败：{ex.GetType().Name}");
        }
    }

    /// <summary>
    /// 首次显示气泡时创建 NotifyIcon，并持有可独立释放的系统图标副本。
    /// </summary>
    private NotifyIcon GetOrCreateNotifyIcon()
    {
        if (_notifyIcon is not null)
        {
            return _notifyIcon;
        }

        var icon = (Icon)System.Drawing.SystemIcons.Information.Clone();
        var notifyIcon = new NotifyIcon
        {
            Icon = icon,
            Text = "StockAutoTrader"
        };

        try
        {
            notifyIcon.Visible = true;
            _notificationIcon = icon;
            _notifyIcon = notifyIcon;
            return notifyIcon;
        }
        catch
        {
            try
            {
                notifyIcon.Dispose();
            }
            finally
            {
                icon.Dispose();
            }

            throw;
        }
    }

    /// <summary>
    /// 在 UI 线程释放托盘图标及其图标资源。
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            if (_dispatcher.CheckAccess())
            {
                DisposeNotifyIcon();
            }
            else
            {
                _dispatcher.Invoke(new Action(DisposeNotifyIcon));
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"释放系统气泡图标失败：{ex.GetType().Name}");
        }
        finally
        {
            GC.SuppressFinalize(this);
        }
    }

    /// <summary>
    /// 清理 NotifyIcon；先清空字段，避免已排队的通知再次访问资源。
    /// </summary>
    private void DisposeNotifyIcon()
    {
        var notifyIcon = _notifyIcon;
        var icon = _notificationIcon;
        _notifyIcon = null;
        _notificationIcon = null;

        try
        {
            if (notifyIcon is not null)
            {
                try
                {
                    notifyIcon.Visible = false;
                }
                finally
                {
                    notifyIcon.Dispose();
                }
            }
        }
        finally
        {
            icon?.Dispose();
        }
    }

    /// <summary>
    /// 非阻塞弹窗：使用独立 Window 并自动关闭
    /// </summary>
    private void ShowPopup(string title, string message)
    {
        _dispatcher.BeginInvoke(new Action(() =>
        {
            var win = new Window
            {
                Title = "StockAutoTrader 通知",
                Width = 320,
                Height = 140,
                WindowStartupLocation = WindowStartupLocation.Manual,
                WindowStyle = WindowStyle.ToolWindow,
                ShowInTaskbar = false,
                Topmost = true,
                Background = System.Windows.Media.Brushes.White,
                Content = new StackPanel
                {
                    Margin = new Thickness(15),
                    Children =
                    {
                        new TextBlock { Text = title, FontWeight = FontWeights.Bold, FontSize = 14, Margin = new Thickness(0,0,0,8) },
                        new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }
                    }
                }
            };
            // 定位到右下角
            var area = SystemParameters.WorkArea;
            win.Left = area.Right - win.Width - 20;
            win.Top = area.Bottom - win.Height - 20;
            win.Show();
            // 3 秒后自动关闭
            var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            timer.Tick += (_, _) => { win.Close(); timer.Stop(); };
            timer.Start();
        }));
    }
}
