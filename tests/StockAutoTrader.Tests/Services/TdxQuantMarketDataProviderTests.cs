using System.Net;
using System.Text;
using StockAutoTrader.Core.Interfaces;
using StockAutoTrader.Infrastructure.Providers;
using StockAutoTrader.Infrastructure.Services;
using Xunit;

namespace StockAutoTrader.Tests.Services;

/// <summary>验证 TdxQuant 行情源使用官方真实快照接口并映射原始字段。</summary>
public sealed class TdxQuantMarketDataProviderTests
{
    [Fact]
    public async Task GetSnapshotsAsync_UsesBatchSnapshotAndMapsOfficialFields()
    {
        var handler = new SnapshotOnlyHandler();
        using var client = new TdxQuantClient("http://127.0.0.1:17709/", 10000, handler);
        using var provider = new TdxQuantMarketDataProvider(client, new TestLogger());

        var snapshots = await provider.GetSnapshotsAsync(new[] { "000001" });

        var snapshot = Assert.Single(snapshots);
        Assert.Equal("000001", snapshot.StockCode);
        Assert.Equal(10.20m, snapshot.CurrentPrice);
        Assert.Equal(10.00m, snapshot.PreviousClose);
        Assert.Equal(10.10m, snapshot.Open);
        Assert.Equal(10.40m, snapshot.High);
        Assert.Equal(9.90m, snapshot.Low);
        Assert.Equal(12345, snapshot.Volume);
        Assert.Equal(2.00m, snapshot.ChangePercent);
        Assert.All(handler.Methods, method => Assert.Equal("get_market_snapshot_batch", method));
    }

    private sealed class SnapshotOnlyHandler : HttpMessageHandler
    {
        public List<string> Methods { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            using var document = System.Text.Json.JsonDocument.Parse(body);
            var method = document.RootElement.GetProperty("method").GetString() ?? string.Empty;
            Methods.Add(method);
            if (method != "get_market_snapshot_batch")
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("unexpected method", Encoding.UTF8, "text/plain")
                };
            }

            const string json = @"{""id"":1,""result"":{""ErrorId"":""0"",""Value"":{""000001.SZ"":{
                ""LastClose"":""10.00"",""Open"":""10.10"",""Max"":""10.40"",""Min"":""9.90"",
                ""Now"":""10.20"",""Volume"":""12345"",""RefreshTime"":""093001""}}}}";
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed class TestLogger : ILoggerService
    {
        public void Debug(string message, string category = "General", string stockCode = "") { }
        public void Info(string message, string category = "General", string stockCode = "") { }
        public void Warning(string message, string category = "General", string stockCode = "") { }
        public void Error(string message, Exception? exception = null, string category = "General", string stockCode = "") { }
        public void MarketData(string stockCode, string message) { }
        public void Strategy(string stockCode, string message) { }
        public void Order(string stockCode, string message) { }
        public void Trade(string stockCode, string message) { }
    }
}
