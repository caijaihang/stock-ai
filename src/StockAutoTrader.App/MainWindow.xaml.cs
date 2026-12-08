using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Extensions.DependencyInjection;
using StockAutoTrader.App.ViewModels;
using StockAutoTrader.App.Windows;
using StockAutoTrader.Core.Interfaces;
using StockAutoTrader.Infrastructure.Services;

namespace StockAutoTrader.App;

/// <summary>
/// MainWindow.xaml 的交互逻辑
/// </summary>
public partial class MainWindow : Window
{
    private readonly ServiceSettings _settings;

    public MainWindow()
    {
        InitializeComponent();
        _settings = App.ServiceProvider.GetRequiredService<ServiceSettings>();
        Loaded += MainWindow_Loaded;
    }

    /// <summary>首次使用真实 TdxQuant 时弹出官方文档与本机账号连接窗口。</summary>
    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        var usesTdxQuant = string.Equals(_settings.MarketDataProvider, "TdxQuant", StringComparison.OrdinalIgnoreCase)
            || string.Equals(_settings.TradeExecutor, "TdxQuant", StringComparison.OrdinalIgnoreCase);
        var connection = App.ServiceProvider.GetRequiredService<TdxOAuthService>();
        if (usesTdxQuant && !connection.IsAuthorized && DataContext is MainViewModel viewModel)
        {
            viewModel.ShowTdxAuthCommand.Execute(null);
        }
    }

    /// <summary>
    /// 刷新间隔下拉框变更时通知 ViewModel
    /// </summary>
    private void RefreshInterval_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DataContext is MainViewModel vm && vm.ChangeRefreshIntervalCommand.CanExecute(null))
        {
            vm.ChangeRefreshIntervalCommand.Execute(null);
        }
    }

    /// <summary>
    /// 股票监控 DataGrid 双击打开分钟线图
    /// </summary>
    private void StockDataGrid_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (StockDataGrid.SelectedItem is ViewModels.StockRow selected && !string.IsNullOrWhiteSpace(selected.StockCode))
        {
            var marketDataProvider = App.ServiceProvider.GetRequiredService<IMarketDataProvider>();
            var chartWindow = new TdxMinuteChartWindow(selected.StockCode, marketDataProvider)
            {
                Owner = this
            };
            chartWindow.ShowDialog();
        }
    }
}
