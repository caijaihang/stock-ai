using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using StockAutoTrader.Core.Entities;
using StockAutoTrader.Core.Enums;
using StockAutoTrader.Core.Interfaces;
using StockAutoTrader.Core.Models;
using StockAutoTrader.Core.Strategies;
using StockAutoTrader.Infrastructure.Data;
using StockAutoTrader.Infrastructure.Services;
using Xunit;

namespace StockAutoTrader.Tests.Services;

/// <summary>验证交易服务读取执行器的真实账户与交易数据。</summary>
public sealed class TradingServiceRealDataTests
{
    [Fact]
    public async Task Queries_DelegateToTradeExecutorInsteadOfLocalSimulationTables()
    {
        var options = new DbContextOptionsBuilder<TradingDbContext>()
            .UseSqlite("DataSource=:memory:")
            .Options;
        await using var context = new TradingDbContext(options);
        await context.Database.EnsureCreatedAsync();
        var factory = new TestDbContextFactory(options);
        var executor = new RealDataExecutor();
        var service = CreateService(factory, executor);

        Assert.Equal(45678m, (await service.GetAccountAsync()).AvailableCash);
        Assert.Equal(600, (await service.GetPositionsAsync())[0].TotalQuantity);
        Assert.Equal("REMOTE-1", (await service.GetOrdersAsync())[0].OrderId);
        Assert.Equal("REMOTE-TRADE-1", (await service.GetTradesAsync())[0].TradeId);
        Assert.Equal(1, executor.AccountQueries);
        Assert.Equal(1, executor.PositionQueries);
        Assert.Equal(1, executor.OrderQueries);
        Assert.Equal(1, executor.TradeQueries);
    }

    [Fact]
    public async Task LiquidateAllAsync_UsesRealExecutorPositionsAndRealMarketPrice()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<TradingDbContext>().UseSqlite(connection).Options;
        await using var context = new TradingDbContext(options);
        await context.Database.EnsureCreatedAsync();
        var executor = new RealDataExecutor();
        var market = new EmptyMarketProvider(new[]
        {
            new MarketDataSnapshot { StockCode = "000001", CurrentPrice = 12.30m, PreviousClose = 12m }
        });
        var service = CreateService(new TestDbContextFactory(options), executor, market);

        await service.LiquidateAllAsync();

        var order = await executor.SellCompleted.Task.WaitAsync(TimeSpan.FromSeconds(2));
        Assert.Equal("000001", order.StockCode);
        Assert.Equal(600, order.Quantity);
        Assert.Equal(12.30m, order.Price);
    }

    [Fact]
    public async Task LiquidateAllAsync_DoesNotReportRejectedOrderAsSubmitted()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<TradingDbContext>().UseSqlite(connection).Options;
        await using var context = new TradingDbContext(options);
        await context.Database.EnsureCreatedAsync();
        var executor = new RealDataExecutor { SellStatus = OrderStatus.Rejected };
        var notifications = new CaptureNotificationService();
        var market = new EmptyMarketProvider(new[]
        {
            new MarketDataSnapshot { StockCode = "000001", CurrentPrice = 12.30m, PreviousClose = 12m }
        });
        var service = CreateService(new TestDbContextFactory(options), executor, market, notifications);

        await service.LiquidateAllAsync();
        await executor.SellCompleted.Task.WaitAsync(TimeSpan.FromSeconds(2));

        var notification = Assert.Single(notifications.Messages.Where(item => item.Title == "清仓委托已提交"));
        Assert.Contains("共提交 0", notification.Message);
    }

    [Fact]
    public async Task MonitorLoop_UsesRealPositionForSellStrategy()
    {
        using var connection = new SqliteConnection("DataSource=:memory:");
        connection.Open();
        var options = new DbContextOptionsBuilder<TradingDbContext>().UseSqlite(connection).Options;
        var factory = new TestDbContextFactory(options);
        await using var context = new TradingDbContext(options);
        await context.Database.EnsureCreatedAsync();
        await new EfStockRepository(factory).SaveConfigAsync(new StockConfig
        {
            StockCode = "000001",
            StockName = "平安银行",
            Status = StockStatus.Running,
            BenchmarkPriceType = BenchmarkPriceType.PreviousClose,
            BuyThresholdPercent = 2m,
            SellThresholdPercent = 2m,
            SellQuantity = 100,
            TradingHours = "00:00-23:59",
            CooldownSeconds = 0
        });
        var executor = new RealDataExecutor();
        var market = new EmptyMarketProvider(new[]
        {
            new MarketDataSnapshot { StockCode = "000001", CurrentPrice = 9m, PreviousClose = 10m }
        });
        var service = CreateService(factory, executor, market);

        await service.StartAsync();
        try
        {
            var order = await executor.SellCompleted.Task.WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(100, order.Quantity);
        }
        finally
        {
            await service.StopAsync();
        }
    }

    private static TradingService CreateService(
        IDbContextFactory<TradingDbContext> factory,
        ITradeExecutor executor,
        IMarketDataProvider? marketDataProvider = null,
        INotificationService? notificationService = null)
        => new(
            marketDataProvider ?? new EmptyMarketProvider(),
            executor,
            new ThresholdStrategyEngine(),
            new EfStockRepository(factory),
            new EfOrderManager(factory),
            new EfPositionManager(factory),
            new EfAccountManager(factory),
            new EfTradeQueryService(factory),
            new TestLogger(),
            notificationService ?? new NoopNotificationService());

    private sealed class TestDbContextFactory : IDbContextFactory<TradingDbContext>
    {
        private readonly DbContextOptions<TradingDbContext> _options;

        public TestDbContextFactory(DbContextOptions<TradingDbContext> options) => _options = options;

        public TradingDbContext CreateDbContext() => new(_options);
    }

    private sealed class RealDataExecutor : ITradeExecutor
    {
        public string Name => "RealTest";
        public bool IsSimulated => false;
        public int AccountQueries { get; private set; }
        public int PositionQueries { get; private set; }
        public int OrderQueries { get; private set; }
        public int TradeQueries { get; private set; }
        public OrderStatus SellStatus { get; set; } = OrderStatus.Submitted;
        public TaskCompletionSource<Order> SellCompleted { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<Order> BuyAsync(string stockCode, string stockName, int quantity, decimal price, OrderType orderType, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public Task<Order> SellAsync(string stockCode, string stockName, int quantity, decimal price, OrderType orderType, CancellationToken cancellationToken = default)
        {
            var order = new Order
            {
                OrderId = Guid.NewGuid().ToString("N"),
                StockCode = stockCode,
                Quantity = quantity,
                Price = price,
                Status = SellStatus
            };
            SellCompleted.TrySetResult(order);
            return Task.FromResult(order);
        }
        public Task<bool> CancelOrderAsync(string orderId, CancellationToken cancellationToken = default)
            => Task.FromResult(false);
        public Task<Account> QueryAccountAsync(CancellationToken cancellationToken = default)
        {
            AccountQueries++;
            return Task.FromResult(new Account { AvailableCash = 45678m });
        }
        public Task<IReadOnlyList<Position>> QueryPositionsAsync(CancellationToken cancellationToken = default)
        {
            PositionQueries++;
            return Task.FromResult<IReadOnlyList<Position>>(new[]
            {
                new Position { StockCode = "000001", TotalQuantity = 600, AvailableQuantity = 600, AverageCost = 10m }
            });
        }
        public Task<IReadOnlyList<Order>> QueryOrdersAsync(CancellationToken cancellationToken = default)
        {
            OrderQueries++;
            return Task.FromResult<IReadOnlyList<Order>>(new[] { new Order { OrderId = "REMOTE-1" } });
        }
        public Task<IReadOnlyList<Trade>> QueryTradesAsync(CancellationToken cancellationToken = default)
        {
            TradeQueries++;
            return Task.FromResult<IReadOnlyList<Trade>>(new[] { new Trade { TradeId = "REMOTE-TRADE-1" } });
        }
    }

    private sealed class CaptureNotificationService : INotificationService
    {
        public List<(string Title, string Message)> Messages { get; } = new();
        public bool SoundEnabled { get; set; }
        public bool PopupEnabled { get; set; }
        public bool SystemToastEnabled { get; set; }
        public void Notify(string title, string message, bool isBuy = false)
            => Messages.Add((title, message));
    }

    private sealed class EmptyMarketProvider : IMarketDataProvider
    {
        private readonly IReadOnlyList<MarketDataSnapshot> _snapshots;

        public EmptyMarketProvider(IReadOnlyList<MarketDataSnapshot>? snapshots = null)
            => _snapshots = snapshots ?? Array.Empty<MarketDataSnapshot>();

        public string Name => "RealTestMarket";
        public bool IsConnected => true;
        public event EventHandler<MarketDataSnapshot>? OnMarketData { add { } remove { } }
        public Task ConnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<MarketDataSnapshot?> GetSnapshotAsync(string stockCode, CancellationToken cancellationToken = default)
            => Task.FromResult(_snapshots.FirstOrDefault(snapshot => snapshot.StockCode == stockCode));
        public Task<IReadOnlyList<MarketDataSnapshot>> GetSnapshotsAsync(IEnumerable<string> stockCodes, CancellationToken cancellationToken = default)
            => Task.FromResult(_snapshots);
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
