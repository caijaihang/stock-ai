using StockAutoTrader.Infrastructure.Services;
using Xunit;

namespace StockAutoTrader.Tests.Services;

/// <summary>
/// 技术指标计算器边界与回归测试
/// </summary>
public class TechnicalIndicatorCalculatorTests
{
    /// <summary>
    /// 验证 MA 历史不足返回 null，后续窗口正确滚动
    /// </summary>
    [Fact]
    public void CalcMA_InsufficientHistory_ReturnsNullsThenRollingValues()
    {
        var prices = new List<decimal> { 1m, 2m, 3m, 4m };

        var result = TechnicalIndicatorCalculator.CalcMA(prices, 3);

        Assert.Equal(new decimal?[] { null, null, 2m, 3m }, result);
        Assert.All(
            TechnicalIndicatorCalculator.CalcMA(prices, 5),
            value => Assert.Null(value));
    }

    /// <summary>
    /// 验证 MA 拒绝非正周期
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void CalcMA_InvalidPeriod_ThrowsArgumentOutOfRangeException(int period)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => TechnicalIndicatorCalculator.CalcMA(new List<decimal> { 1m }, period));
    }

    /// <summary>
    /// 验证常量价格下 MACD 各序列长度正确且数值均为零
    /// </summary>
    [Fact]
    public void CalcMACD_ConstantPrices_ReturnsZeroSeries()
    {
        var prices = new List<decimal> { 10m, 10m, 10m };

        var result = TechnicalIndicatorCalculator.CalcMACD(prices, 2, 3, 2);

        Assert.Equal(prices.Count, result.Count);
        Assert.All(result, item =>
        {
            Assert.Equal((decimal?)0m, item.Dif);
            Assert.Equal((decimal?)0m, item.Dea);
            Assert.Equal((decimal?)0m, item.Macd);
        });
        Assert.Empty(TechnicalIndicatorCalculator.CalcMACD(new List<decimal>()));
    }

    /// <summary>
    /// 验证 MACD 任一周期非法时都明确抛出参数异常
    /// </summary>
    [Theory]
    [InlineData(0, 26, 9)]
    [InlineData(12, 0, 9)]
    [InlineData(12, 26, 0)]
    [InlineData(-1, 26, 9)]
    public void CalcMACD_InvalidPeriods_ThrowsArgumentOutOfRangeException(
        int fast,
        int slow,
        int signal)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => TechnicalIndicatorCalculator.CalcMACD(
                new List<decimal> { 10m },
                fast,
                slow,
                signal));
    }

    /// <summary>
    /// 验证最大周期参与 EMA 计算时不会发生周期加一的整数溢出
    /// </summary>
    [Fact]
    public void CalcMACD_MaximumPeriod_DoesNotOverflow()
    {
        var prices = new List<decimal> { 10m, 11m };

        var result = TechnicalIndicatorCalculator.CalcMACD(prices, 1, int.MaxValue, 1);

        Assert.Equal(prices.Count, result.Count);
    }

    /// <summary>
    /// 验证 KDJ 最高价等于最低价时使用中性 RSV，结果保持稳定
    /// </summary>
    [Fact]
    public void CalcKDJ_FlatWindow_ReturnsNeutralValues()
    {
        var values = new List<decimal> { 10m, 10m, 10m };

        var result = TechnicalIndicatorCalculator.CalcKDJ(values, values, values);

        Assert.Equal(values.Count, result.Count);
        Assert.All(result, item =>
        {
            Assert.Equal(50m, item.K);
            Assert.Equal(50m, item.D);
            Assert.Equal(50m, item.J);
        });
    }

    /// <summary>
    /// 验证 KDJ 拒绝非正周期及非正平滑分母
    /// </summary>
    [Fact]
    public void CalcKDJ_InvalidParameters_ThrowArgumentOutOfRangeException()
    {
        var values = new List<decimal> { 10m };

        Assert.Throws<ArgumentOutOfRangeException>(
            () => TechnicalIndicatorCalculator.CalcKDJ(values, values, values, period: 0));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => TechnicalIndicatorCalculator.CalcKDJ(values, values, values, k: 0));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => TechnicalIndicatorCalculator.CalcKDJ(values, values, values, d: 0));
    }

    /// <summary>
    /// 验证 KDJ 输入序列长度不一致时给出明确参数异常
    /// </summary>
    [Fact]
    public void CalcKDJ_MismatchedLengths_ThrowsArgumentException()
    {
        var values = new List<decimal> { 10m, 11m };
        var longer = new List<decimal> { 10m, 11m, 12m };

        Assert.Throws<ArgumentException>(
            () => TechnicalIndicatorCalculator.CalcKDJ(longer, values, values));
        Assert.Throws<ArgumentException>(
            () => TechnicalIndicatorCalculator.CalcKDJ(values, longer, values));
    }
}
