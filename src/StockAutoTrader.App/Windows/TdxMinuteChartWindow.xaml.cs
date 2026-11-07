using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using StockAutoTrader.Core.Entities;
using StockAutoTrader.Infrastructure.Providers;
using StockAutoTrader.Infrastructure.Services;

namespace StockAutoTrader.App.Windows;

/// <summary>
/// 通达信分钟线弹窗 code-behind
/// 从通达信安装目录的 vipdoc/sh/minline/*.lc1 读取分钟线数据并渲染
/// </summary>
public partial class TdxMinuteChartWindow : Window
{
    private readonly ServiceSettings _settings;
    private readonly string _stockCode;

    public TdxMinuteChartWindow(string stockCode, ServiceSettings settings)
    {
        InitializeComponent();
        _stockCode = stockCode;
        _settings = settings;
        TitleText.Text = $"分钟线图 — {stockCode}";
        LoadMinuteData();
    }

    private void LoadMinuteData()
    {
        try
        {
            StatusText.Text = "加载中...";

            var dir = _settings.TdxInstallDirectory;
            if (string.IsNullOrWhiteSpace(dir))
            {
                StatusText.Text = "⚠️ 未配置通达信安装目录";
                MinuteChart.Series = Array.Empty<ISeries>();
                return;
            }

            var points = TdxMinuteFileReader.ReadMinuteLines(dir, _stockCode);
            if (points.Count == 0)
            {
                StatusText.Text = $"⚠️ 未找到 {_stockCode} 的分钟线文件（请确认通达信已下载该股票分钟线数据）";
                MinuteChart.Series = Array.Empty<ISeries>();
                return;
            }

            // 渲染分时图（折线 + 成交量柱状图）
            MinuteChart.Series = new ISeries[]
            {
                new LineSeries<double>
                {
                    Name = "价格",
                    Values = points.Select(p => (double)p.Close).ToArray(),
                    GeometrySize = 2,
                    LineSmoothness = 0.6
                },
                new ColumnSeries<double>
                {
                    Name = "成交量",
                    Values = points.Select(p => (double)p.Volume / 100.0).ToArray(),
                    ScalesYAt = 1
                }
            };

            MinuteChart.YAxes = new[]
            {
                new Axis { Name = "价格", MinLimit = points.Min(p => p.Low) * 0.998, MaxLimit = points.Max(p => p.High) * 1.002 },
                new Axis { Name = "成交量(手)", MinLimit = 0, IsSeparated = true }
            };

            StatusText.Text = $"✅ 共 {points.Count} 根分钟线";
        }
        catch (Exception ex)
        {
            StatusText.Text = $"❌ 加载失败：{ex.Message}";
            MinuteChart.Series = Array.Empty<ISeries>();
        }
    }

    private void RefreshBtn_Click(object sender, RoutedEventArgs e) => LoadMinuteData();
    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();
}
