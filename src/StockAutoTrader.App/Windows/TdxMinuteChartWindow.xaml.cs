using System.Windows;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using StockAutoTrader.Core.Interfaces;
using StockAutoTrader.Core.Models;
using StockAutoTrader.Infrastructure.Providers;
using StockAutoTrader.Infrastructure.Services;

namespace StockAutoTrader.App.Windows;

/// <summary>使用 TdxQuant 真实分钟 K 线显示主图、均线和 MACD/KDJ 副图。</summary>
public partial class TdxMinuteChartWindow : Window
{
    private readonly IMarketDataProvider _marketDataProvider;
    private readonly string _stockCode;

    public TdxMinuteChartWindow(string stockCode, IMarketDataProvider marketDataProvider)
    {
        InitializeComponent();
        _stockCode = stockCode;
        _marketDataProvider = marketDataProvider;
        TitleText.Text = $"分钟线图 — {stockCode}";
        _ = LoadMinuteDataAsync();
    }

    /// <summary>从真实行情源加载分钟线；无数据或权限不足时明确显示错误。</summary>
    private async Task LoadMinuteDataAsync()
    {
        RefreshButton.IsEnabled = false;
        StatusText.Text = "正在从 TdxQuant 加载真实分钟线...";
        try
        {
            var points = await GetRealMinuteLinesAsync();
            if (points.Count == 0)
            {
                ClearCharts("未返回分钟线；请检查 TQ 权限及盘后数据下载情况");
                return;
            }
            RenderMainChart(points);
            RenderMacdChart(points);
            RenderKdjChart(points);
            StatusText.Text = $"共 {points.Count} 根真实分钟线；数据时间 {points[^1].DateTime:yyyy-MM-dd HH:mm:ss}";
        }
        catch (Exception ex)
        {
            ClearCharts($"加载失败：{ex.Message}");
        }
        finally
        {
            RefreshButton.IsEnabled = true;
        }
    }

    /// <summary>仅调用真实 TdxQuant 历史接口，不使用随机或单点数据替代。</summary>
    private async Task<IReadOnlyList<KlineRecord>> GetRealMinuteLinesAsync()
    {
        if (_marketDataProvider is not TdxQuantMarketDataProvider tdxQuant)
        {
            throw new InvalidOperationException("分钟图需要选择 TdxQuant 行情源");
        }
        var points = await tdxQuant.GetKlinesAsync(_stockCode, 240, "1m", "none");
        return points.OrderBy(point => point.DateTime).ToList();
    }

    /// <summary>绘制价格、成交量及 MA5/MA10/MA20 主图。</summary>
    private void RenderMainChart(IReadOnlyList<KlineRecord> points)
    {
        var prices = points.Select(point => point.Close).ToList();
        MinuteChart.Series = new ISeries[]
        {
            PriceSeries("价格", points.Select(point => (double)point.Close).ToArray()),
            MaSeries("MA5", TechnicalIndicatorCalculator.CalcMA(prices, 5)),
            MaSeries("MA10", TechnicalIndicatorCalculator.CalcMA(prices, 10)),
            MaSeries("MA20", TechnicalIndicatorCalculator.CalcMA(prices, 20)),
            new ColumnSeries<double>
            {
                Name = "成交量(手)",
                Values = points.Select(point => (double)point.Volume).ToArray(),
                ScalesYAt = 1
            }
        };
        MinuteChart.XAxes = CreateTimeAxes(points);
        MinuteChart.YAxes = CreatePriceAndVolumeAxes(points);
    }

    /// <summary>绘制由真实收盘价计算的 DIF、DEA 和 MACD 柱。</summary>
    private void RenderMacdChart(IReadOnlyList<KlineRecord> points)
    {
        var values = TechnicalIndicatorCalculator.CalcMACD(
            points.Select(point => point.Close).ToList());
        MacdChart.Series = new ISeries[]
        {
            NullableLine("DIF", values.Select(value => ToDouble(value.Dif)).ToArray()),
            NullableLine("DEA", values.Select(value => ToDouble(value.Dea)).ToArray()),
            new ColumnSeries<double?>
            {
                Name = "MACD",
                Values = values.Select(value => ToDouble(value.Macd)).ToArray()
            }
        };
        MacdChart.XAxes = CreateTimeAxes(points);
    }

    /// <summary>绘制由真实最高价、最低价和收盘价计算的 KDJ。</summary>
    private void RenderKdjChart(IReadOnlyList<KlineRecord> points)
    {
        var values = TechnicalIndicatorCalculator.CalcKDJ(
            points.Select(point => point.High).ToList(),
            points.Select(point => point.Low).ToList(),
            points.Select(point => point.Close).ToList());
        KdjChart.Series = new ISeries[]
        {
            PriceSeries("K", values.Select(value => (double)value.K).ToArray()),
            PriceSeries("D", values.Select(value => (double)value.D).ToArray()),
            PriceSeries("J", values.Select(value => (double)value.J).ToArray())
        };
        KdjChart.XAxes = CreateTimeAxes(points);
    }

    private static LineSeries<double> PriceSeries(string name, double[] values)
        => new() { Name = name, Values = values, GeometrySize = 0, LineSmoothness = 0 };

    private static LineSeries<double?> NullableLine(string name, double?[] values)
        => new() { Name = name, Values = values, GeometrySize = 0, LineSmoothness = 0 };

    private static LineSeries<double?> MaSeries(string name, IEnumerable<decimal?> values)
        => NullableLine(name, values.Select(ToDouble).ToArray());

    private static double? ToDouble(decimal? value)
        => value.HasValue ? (double)value.Value : null;

    private static Axis[] CreateTimeAxes(IReadOnlyList<KlineRecord> points)
        => new[]
        {
            new Axis
            {
                Labels = points.Select(point => point.DateTime.ToString("MM-dd HH:mm")).ToArray(),
                LabelsRotation = 45
            }
        };

    private static Axis[] CreatePriceAndVolumeAxes(IReadOnlyList<KlineRecord> points)
    {
        var low = (double)points.Min(point => point.Low);
        var high = (double)points.Max(point => point.High);
        var padding = Math.Max((high - low) * 0.02, 0.01);
        return new[]
        {
            new Axis { Name = "价格", MinLimit = low - padding, MaxLimit = high + padding },
            new Axis { Name = "成交量(手)", MinLimit = 0, ShowSeparatorLines = false }
        };
    }

    private void ClearCharts(string status)
    {
        StatusText.Text = status;
        MinuteChart.Series = Array.Empty<ISeries>();
        MacdChart.Series = Array.Empty<ISeries>();
        KdjChart.Series = Array.Empty<ISeries>();
    }

    private async void RefreshBtn_Click(object sender, RoutedEventArgs e) => await LoadMinuteDataAsync();

    private void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();
}
