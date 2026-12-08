using StockAutoTrader.Core.Interfaces;
using StockAutoTrader.Core.Models;
using StockAutoTrader.Infrastructure.Services;
using Xunit;

namespace StockAutoTrader.Tests.Services;

/// <summary>
/// 市场情绪服务的真实行情统计与边界行为测试。
/// </summary>
public class MarketSentimentServiceTests
{
    /// <summary>
    /// 验证空涨跌幅输入明确失败，不再伪造各半的中性情绪。
    /// </summary>
    [Fact]
    public void CalcFromPriceChanges_EmptyInput_ThrowsInvalidOperationException()
    {
        var exception = Assert.Throws<InvalidOperationException>(
            () => MarketSentimentService.CalcFromPriceChanges(new List<decimal>()));

        Assert.Contains("数据", exception.Message);
    }

    /// <summary>
    /// 验证涨跌幅统计包含上涨、下跌和平盘比例以及真实样本数。
    /// </summary>
    [Fact]
    public void CalcFromPriceChanges_MixedChanges_ReturnsAllRatiosAndSampleCount()
    {
        var result = MarketSentimentService.CalcFromPriceChanges(
            new List<decimal> { 1.2m, 0m, -0.8m });

        Assert.Equal(33.3m, result.BullishPercent);
        Assert.Equal(33.3m, result.BearishPercent);
        Assert.Equal(33.3m, result.FlatPercent);
        Assert.Equal(3, result.SampleCount);
        Assert.Equal(0m, result.SentimentScore);
        Assert.Contains("3", result.Source);
    }

    /// <summary>
    /// 验证服务通过调用方行情源获取真实快照，并标明来源与样本数。
    /// </summary>
    [Fact]
    public async Task GetSentimentAsync_RealProviderSnapshots_CalculatesSentimentAndSource()
    {
        var provider = new FakeMarketDataProvider("TdxQuant", new[]
        {
            Snapshot("600000", 1m),
            Snapshot("000001", -1m),
            Snapshot("300750", 0m),
            Snapshot("601318", 2m)
        });
        var service = new MarketSentimentService(provider);
        var codes = new[] { "600000", "000001", "300750", "601318" };

        var result = await service.GetSentimentAsync(codes, "all");

        Assert.Equal(codes, provider.RequestedCodes);
        Assert.Equal(50m, result.BullishPercent);
        Assert.Equal(25m, result.BearishPercent);
        Assert.Equal(25m, result.FlatPercent);
        Assert.Equal(25m, result.SentimentScore);
        Assert.Equal(4, result.SampleCount);
        Assert.Contains("TdxQuant", result.Source);
        Assert.Contains("4", result.Source);
    }

    /// <summary>
    /// 验证各市场按规范化股票代码过滤后再计算比例。
    /// </summary>
    [Theory]
    [InlineData("all", 40.0, 40.0, 20.0, 5)]
    [InlineData("sh", 50.0, 50.0, 0.0, 2)]
    [InlineData("sz", 33.3, 33.3, 33.3, 3)]
    [InlineData("cyb", 50.0, 50.0, 0.0, 2)]
    [InlineData("kcb", 0.0, 100.0, 0.0, 1)]
    public void CalcFromSnapshots_MarketFilter_CalculatesOnlyMatchingSnapshots(
        string market,
        double bullish,
        double bearish,
        double flat,
        int sampleCount)
    {
        var snapshots = new[]
        {
            Snapshot("600000.SH", 1m),
            Snapshot("SH688001", -1m),
            Snapshot("000001.SZ", 0m),
            Snapshot("300750", 2m),
            Snapshot("sz301001", -2m)
        };

        var result = MarketSentimentService.CalcFromSnapshots(
            snapshots,
            market,
            "调用方行情源");

        Assert.Equal((decimal)bullish, result.BullishPercent);
        Assert.Equal((decimal)bearish, result.BearishPercent);
        Assert.Equal((decimal)flat, result.FlatPercent);
        Assert.Equal(sampleCount, result.SampleCount);
        Assert.Contains("调用方行情源", result.Source);
        Assert.Contains(sampleCount.ToString(), result.Source);
    }

    /// <summary>
    /// 验证空集合、无效快照和筛选后无样本都明确报错。
    /// </summary>
    [Fact]
    public void CalcFromSnapshots_NoValidData_ThrowsInvalidOperationException()
    {
        Assert.Throws<InvalidOperationException>(
            () => MarketSentimentService.CalcFromSnapshots(
                Array.Empty<MarketDataSnapshot>()));
        Assert.Throws<InvalidOperationException>(
            () => MarketSentimentService.CalcFromSnapshots(new[]
            {
                new MarketDataSnapshot
                {
                    StockCode = "600000",
                    CurrentPrice = 0m,
                    ChangePercent = 1m
                }
            }));
        Assert.Throws<InvalidOperationException>(
            () => MarketSentimentService.CalcFromSnapshots(
                new[] { Snapshot("600000", 1m) },
                "sz"));
    }

    /// <summary>
    /// 验证行情源没有返回有效数据时不会回退到固定中性结果。
    /// </summary>
    [Fact]
    public async Task GetSentimentAsync_NoValidProviderData_ThrowsInvalidOperationException()
    {
        var provider = new FakeMarketDataProvider(
            "TdxQuant",
            Array.Empty<MarketDataSnapshot>());
        var service = new MarketSentimentService(provider);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.GetSentimentAsync(new[] { "600000" }, "sh"));
    }

    /// <summary>
    /// 验证市场参数仅接受 sh、sz、cyb、kcb 和 all。
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("bj")]
    public void CalcFromSnapshots_InvalidMarket_ThrowsArgumentException(string? market)
    {
        Assert.Throws<ArgumentException>(
            () => MarketSentimentService.CalcFromSnapshots(
                new[] { Snapshot("600000", 1m) },
                market!));
    }

    /// <summary>
    /// 验证取消令牌原样传给行情源。
    /// </summary>
    [Fact]
    public async Task GetSentimentAsync_CancellationRequested_PropagatesCancellation()
    {
        var provider = new FakeMarketDataProvider(
            "TdxQuant",
            new[] { Snapshot("600000", 1m) });
        var service = new MarketSentimentService(provider);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.GetSentimentAsync(
                new[] { "600000" },
                "sh",
                cancellation.Token));
    }

    /// <summary>
    /// 创建带有效价格和时间的真实快照测试输入。
    /// </summary>
    private static MarketDataSnapshot Snapshot(string code, decimal changePercent)
    {
        return new MarketDataSnapshot
        {
            StockCode = code,
            CurrentPrice = 10m,
            ChangePercent = changePercent,
            Timestamp = new DateTime(2026, 12, 7, 10, 0, 0)
        };
    }

    /// <summary>
    /// 返回调用方预设快照的行情源，不生成任何行情数据。
    /// </summary>
    private sealed class FakeMarketDataProvider : IMarketDataProvider
    {
        private readonly IReadOnlyList<MarketDataSnapshot> _snapshots;

        public FakeMarketDataProvider(
            string name,
            IReadOnlyList<MarketDataSnapshot> snapshots)
        {
            Name = name;
            _snapshots = snapshots;
        }

        public string Name { get; }

        public bool IsConnected { get; private set; }

        public IReadOnlyList<string> RequestedCodes { get; private set; } =
            Array.Empty<string>();

        public event EventHandler<MarketDataSnapshot>? OnMarketData
        {
            add { }
            remove { }
        }

        public Task ConnectAsync(CancellationToken cancellationToken = default)
        {
            IsConnected = true;
            return Task.CompletedTask;
        }

        public Task DisconnectAsync(CancellationToken cancellationToken = default)
        {
            IsConnected = false;
            return Task.CompletedTask;
        }

        public async Task<MarketDataSnapshot?> GetSnapshotAsync(
            string stockCode,
            CancellationToken cancellationToken = default)
        {
            var snapshots = await GetSnapshotsAsync(
                new[] { stockCode },
                cancellationToken);
            return snapshots.FirstOrDefault();
        }

        public Task<IReadOnlyList<MarketDataSnapshot>> GetSnapshotsAsync(
            IEnumerable<string> stockCodes,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            RequestedCodes = stockCodes.ToArray();
            return Task.FromResult(_snapshots);
        }
    }
}
