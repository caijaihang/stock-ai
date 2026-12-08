using System.IO;
using System.Threading;
using System.Windows;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using StockAutoTrader.App.Services;
using StockAutoTrader.Core.Entities;
using StockAutoTrader.Core.Interfaces;
using StockAutoTrader.Core.Strategies;
using StockAutoTrader.Infrastructure.Data;
using StockAutoTrader.Infrastructure.Logging;
using StockAutoTrader.Infrastructure.Providers;
using StockAutoTrader.Infrastructure.Services;

namespace StockAutoTrader.App;

/// <summary>
/// WPF 应用程序入口（单实例 + 崩溃恢复自动启动）
/// </summary>
public partial class App : Application
{
    private static Mutex? _mutex;
    private const string MutexName = "Global\\StockAutoTrader_SingleInstance";

    public static IServiceProvider ServiceProvider { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        // 单实例互斥锁，防止多开导致重复交易
        _mutex = new Mutex(true, MutexName, out var createdNew);
        if (!createdNew)
        {
            MessageBox.Show("StockAutoTrader 已在运行中，请勿重复启动。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        base.OnStartup(e);
        try
        {
            if (new PortableBackupService().ApplyPendingRestore())
            {
                MessageBox.Show("完整备份已恢复，应用将使用恢复后的设置和数据。", "恢复完成",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"恢复备份失败，应用未启动：{ex.Message}", "恢复失败",
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown();
            return;
        }
        ServiceProvider = ConfigureServices();

        using var scope = ServiceProvider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<TradingDbContext>();
        context.Database.EnsureCreated();

        var settings = scope.ServiceProvider.GetRequiredService<ServiceSettings>();
        _ = scope.ServiceProvider.GetRequiredService<MemoryMonitorService>();
        var accountManager = scope.ServiceProvider.GetRequiredService<IAccountManager>();
        if (!IsTdxQuant(settings.TradeExecutor))
        {
            accountManager.InitializeAsync(settings.InitialCapital).GetAwaiter().GetResult();
        }

        // 崩溃恢复只恢复已通过真实账号连接测试的监控，禁止启动时落入模拟器。
        var stockRepo = scope.ServiceProvider.GetRequiredService<IStockRepository>();
        var configs = stockRepo.GetAllConfigsAsync().GetAwaiter().GetResult();
        if (configs.Any(c => c.Status == Core.Enums.StockStatus.Running))
        {
            RestoreMonitoring(scope.ServiceProvider, settings);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (ServiceProvider is IDisposable disposable)
        {
            disposable.Dispose();
        }
        _mutex?.ReleaseMutex();
        _mutex?.Dispose();
        base.OnExit(e);
    }

    /// <summary>恢复监控前重新验证真实 TQ 服务与账号，失败时保留停止状态并记录原因。</summary>
    private static void RestoreMonitoring(IServiceProvider provider, ServiceSettings settings)
    {
        try
        {
            if (IsTdxQuant(settings.TradeExecutor) || IsTdxQuant(settings.MarketDataProvider))
            {
                provider.GetRequiredService<TdxOAuthService>()
                    .TestConnectionAsync().GetAwaiter().GetResult();
            }
            provider.GetRequiredService<ITradingService>().StartAsync().GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            provider.GetRequiredService<ILoggerService>()
                .Warning($"自动恢复监控失败：{ex.Message}", "Startup");
        }
    }

    /// <summary>在 UI 线程确认每一笔真实委托；取消或关闭窗口均不发送。</summary>
    private static Task<bool> ConfirmTdxOrderAsync(Order order, CancellationToken cancellationToken)
    {
        var application = Current;
        if (application == null)
        {
            return Task.FromResult(false);
        }
        return application.Dispatcher.InvokeAsync(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var message = $"确认发送真实{order.Side}委托？\n\n" +
                          $"{order.StockCode} {order.StockName}\n" +
                          $"数量：{order.Quantity} 股\n价格：{order.Price}\n类型：{order.OrderType}";
            return MessageBox.Show(
                application.MainWindow,
                message,
                "TdxQuant 真实交易确认",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning,
                MessageBoxResult.No) == MessageBoxResult.Yes;
        }, System.Windows.Threading.DispatcherPriority.Normal, cancellationToken).Task;
    }

    private static bool IsTdxQuant(string value)
        => string.Equals(value, "TdxQuant", StringComparison.OrdinalIgnoreCase);

    private static IServiceProvider ConfigureServices()
    {
        var services = new ServiceCollection();
        var settings = LoadSettings();
        services.AddSingleton(settings);

        services.AddDbContextFactory<TradingDbContext>(options =>
            options.UseSqlite($"Data Source={settings.ResolveDatabasePath()}"));

        services.AddSingleton<ILoggerService>(provider =>
        {
            var factory = provider.GetRequiredService<IDbContextFactory<TradingDbContext>>();
            using var ctx = factory.CreateDbContext();
            return new SerilogLoggerService(settings.ResolveLogDirectory(), ctx);
        });

        services.AddScoped<IStockRepository, EfStockRepository>();
        services.AddScoped<IOrderManager, EfOrderManager>();
        services.AddScoped<IPositionManager, EfPositionManager>();
        services.AddScoped<IAccountManager, EfAccountManager>();
        services.AddScoped<ITradeQueryService, EfTradeQueryService>();

        services.AddSingleton<IMarketDataProvider>(provider =>
        {
            var logger = provider.GetRequiredService<ILoggerService>();
            return MarketDataProviderFactory.Create(settings, logger);
        });
        services.AddSingleton<ITradeExecutor>(provider =>
        {
            var factory = provider.GetRequiredService<IDbContextFactory<TradingDbContext>>();
            var logger = provider.GetRequiredService<ILoggerService>();
            var notification = provider.GetRequiredService<INotificationService>();
            return TradeExecutorFactory.Create(
                settings,
                factory,
                logger,
                notification,
                ConfirmTdxOrderAsync);
        });

        services.AddSingleton<INotificationService, WindowsNotificationService>();
        services.AddSingleton<IStrategyEngine, ThresholdStrategyEngine>();
        services.AddSingleton<AiStockSelector>();
        services.AddSingleton<WebhookNotifier>();
        services.AddSingleton<TradingDiaryService>();
        services.AddSingleton<StrategySquareService>();
        services.AddSingleton(provider => new MarketSentimentService(
            provider.GetRequiredService<IMarketDataProvider>()));
        services.AddSingleton<PythonBridgeService>();
        services.AddSingleton<PortableBackupService>();
        services.AddSingleton<ExternalTradingAppLauncher>();
        services.AddSingleton<MemoryMonitorService>();
        services.AddSingleton(new StockGroupStore(Path.Combine(
            StockAutoTrader.Core.PortablePathHelper.GetDataDirectory(),
            "stock_groups.json")));
        services.AddSingleton<TdxOAuthService>();
        services.AddSingleton<ITradingService>(provider =>
        {
            var market = provider.GetRequiredService<IMarketDataProvider>();
            var trade = provider.GetRequiredService<ITradeExecutor>();
            var strategy = provider.GetRequiredService<IStrategyEngine>();
            var stockRepo = provider.GetRequiredService<IStockRepository>();
            var orderMgr = provider.GetRequiredService<IOrderManager>();
            var posMgr = provider.GetRequiredService<IPositionManager>();
            var accountMgr = provider.GetRequiredService<IAccountManager>();
            var tradeQuery = provider.GetRequiredService<ITradeQueryService>();
            var logger = provider.GetRequiredService<ILoggerService>();
            var notification = provider.GetRequiredService<INotificationService>();
            return new TradingService(market, trade, strategy, stockRepo, orderMgr, posMgr, accountMgr, tradeQuery, logger, notification, settings.RefreshIntervalMs);
        });

        return services.BuildServiceProvider();
    }

    private static ServiceSettings LoadSettings()
    {
        var configPath = StockAutoTrader.Core.PortablePathHelper.GetConfigPath();
        if (File.Exists(configPath))
        {
            try
            {
                var json = File.ReadAllText(configPath);
                var loaded = System.Text.Json.JsonSerializer.Deserialize<ServiceSettings>(json);
                if (loaded != null) return NormalizeRealSettings(loaded);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"应用设置无法解析，将使用真实 TdxQuant 默认设置：{ex.Message}",
                    "设置读取失败", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
        return new ServiceSettings();
    }

    /// <summary>迁移旧版模拟/内存扫描配置，避免升级后误用已删除的假实现。</summary>
    private static ServiceSettings NormalizeRealSettings(ServiceSettings settings)
    {
        if (settings.MarketDataProvider.Equals("Simulated", StringComparison.OrdinalIgnoreCase)
            || settings.MarketDataProvider.Equals("TongDaXinMemory", StringComparison.OrdinalIgnoreCase))
        {
            settings.MarketDataProvider = "TdxQuant";
        }
        if (settings.TradeExecutor.Equals("Simulated", StringComparison.OrdinalIgnoreCase))
        {
            settings.TradeExecutor = "TdxQuant";
        }
        return settings;
    }
}
