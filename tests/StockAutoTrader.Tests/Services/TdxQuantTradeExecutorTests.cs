using System.Net;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StockAutoTrader.Core.Enums;
using StockAutoTrader.Core.Interfaces;
using StockAutoTrader.Infrastructure.Data;
using StockAutoTrader.Infrastructure.Services;
using Xunit;

namespace StockAutoTrader.Tests.Services;

/// <summary>验证 TdxQuant 当日委托与撤单记录的真实同步规则。</summary>
public sealed class TdxQuantTradeExecutorTests
{
    [Fact]
    public async Task QueryOrdersAsync_SkipsCancelEntriesAndMapsOfficialStatusAndCodes()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<TradingDbContext>().UseSqlite(connection).Options;
        await using (var context = new TradingDbContext(options))
        {
            await context.Database.EnsureCreatedAsync();
        }
        var factory = new TestDbContextFactory(options);
        using var client = new TdxQuantClient("http://127.0.0.1:17709/", 10000, new OrdersHandler());
        var settings = new ServiceSettings { TdxQuantAccount = "test-account" };
        using var executor = new TdxQuantTradeExecutor(
            client,
            settings,
            new EfOrderManager(factory),
            factory,
            new TestLogger(),
            new NoopNotificationService());

        var orders = await executor.QueryOrdersAsync();

        Assert.Equal(2, orders.Count);
        var filled = orders.Single(order => order.OrderId == "1001");
        Assert.Equal("000001", filled.StockCode);
        Assert.Equal(OrderStatus.Filled, filled.Status);
        Assert.Equal(100, filled.FilledQuantity);
        var rejected = orders.Single(order => order.OrderId == "1003");
        Assert.Equal(OrderStatus.Rejected, rejected.Status);
        Assert.DoesNotContain(orders, order => order.OrderId == "1002");
    }

    [Fact]
    public async Task QueryTradesAsync_UsesOfficialHistoryAndDoesNotCreateCumulativePseudoTrades()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<TradingDbContext>().UseSqlite(connection).Options;
        await using (var context = new TradingDbContext(options))
        {
            await context.Database.EnsureCreatedAsync();
        }
        var factory = new TestDbContextFactory(options);
        var handler = new HistoryHandler();
        using var client = new TdxQuantClient("http://127.0.0.1:17709/", 10000, handler);
        var settings = new ServiceSettings { TdxQuantAccount = "test-account" };
        using var executor = new TdxQuantTradeExecutor(client, settings, new EfOrderManager(factory),
            factory, new TestLogger(), new NoopNotificationService());

        var trades = await executor.QueryTradesAsync();

        Assert.Equal(2, trades.Count);
        Assert.Equal(new[] { "000001", "600000" }, handler.RequestedCodes.OrderBy(code => code));
        Assert.All(trades, trade => Assert.StartsWith("TDXH:", trade.TradeId));
        Assert.All(trades, trade => Assert.Empty(trade.OrderId));
        Assert.All(trades, trade => Assert.Equal(0m, trade.Commission));
        var buy = trades.Single(trade => trade.StockCode == "000001");
        Assert.Equal(new DateTime(2026, 3, 18, 15, 0, 8), buy.TradeTime);
        Assert.Equal(1000m, buy.Amount);
        await using var verification = new TradingDbContext(options);
        Assert.Empty(await verification.Trades.ToListAsync());
    }

    private sealed class HistoryHandler : HttpMessageHandler
    {
        public List<string> RequestedCodes { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            using var document = System.Text.Json.JsonDocument.Parse(body);
            var root = document.RootElement;
            var method = root.GetProperty("method").GetString();
            var json = method switch
            {
                "stock_account" => @"{""result"":{""ErrorId"":""0"",""Value"":7}}",
                "query_stock_orders" => @"{""result"":{""ErrorId"":""0"",""Value"":[{"
                    + @"""Wtbh"":""2001"",""Code"":""000001.SZ"",""Time"":""093605"",""BSFlag"":0,""Status"":3,"
                    + @"""WtPrice"":""10"",""CjPrice"":""10"",""CjVol"":100,""WtVol"":100}]}}",
                "query_stock_positions" => @"{""result"":{""ErrorId"":""0"",""Value"":[{"
                    + @"""Code"":""600000.SH"",""Cbj"":""8.5"",""TotalVol"":200,""CanUseVol"":200}]}}",
                "query_history_trade" => HistoryJson(root.GetProperty("params").GetProperty("stock_code").GetString()!),
                _ => throw new InvalidOperationException($"Unexpected method {method}")
            };
            if (method == "query_history_trade")
                RequestedCodes.Add(root.GetProperty("params").GetProperty("stock_code").GetString()![..6]);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }

        private static string HistoryJson(string code)
            => @"{""result"":{""ErrorId"":""0"",""Value"":[{""Date"":""20260318"",""Time"":""150008"","
                + $@"""Code"":""{code}"",""Name"":""真实股票"",""BSFlag"":0,""CjPrice"":""10"",""CjVol"":100}}]}}}}";
    }

    private sealed class OrdersHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var requestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            var method = System.Text.Json.JsonDocument.Parse(requestBody).RootElement
                .GetProperty("method").GetString();
            var json = method switch
            {
                "stock_account" => @"{""result"":{""ErrorId"":""0"",""Value"":7}}",
                "query_stock_orders" => @"{""result"":{""ErrorId"":""0"",""Value"":["
                    + @"{""Wtbh"":""1001"",""Code"":""000001.SZ"",""Time"":""093605"",""BSFlag"":0,""Status"":3,""WtPrice"":""10.0"",""CjPrice"":""10.2"",""CjVol"":100,""WtVol"":100},"
                    + @"{""Wtbh"":""1002"",""Code"":""000001.SZ"",""Time"":""093610"",""BSFlag"":-1,""Status"":0,""WtPrice"":""0"",""CjPrice"":""0"",""CjVol"":0,""WtVol"":-100},"
                    + @"{""Wtbh"":""1003"",""Code"":""600000.SH"",""Time"":""093615"",""BSFlag"":1,""Status"":0,""WtPrice"":""9"",""CjPrice"":""0"",""CjVol"":0,""WtVol"":200}]}}",
                _ => throw new InvalidOperationException($"Unexpected method {method}")
            };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed class TestDbContextFactory : IDbContextFactory<TradingDbContext>
    {
        private readonly DbContextOptions<TradingDbContext> _options;
        public TestDbContextFactory(DbContextOptions<TradingDbContext> options) => _options = options;
        public TradingDbContext CreateDbContext() => new(_options);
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
