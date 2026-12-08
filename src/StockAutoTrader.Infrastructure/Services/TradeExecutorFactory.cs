using Microsoft.EntityFrameworkCore;
using StockAutoTrader.Core.Entities;
using StockAutoTrader.Core.Interfaces;
using StockAutoTrader.Infrastructure.Data;
using StockAutoTrader.Infrastructure.Logging;

namespace StockAutoTrader.Infrastructure.Services;

/// <summary>
/// 交易执行器工厂
/// </summary>
public static class TradeExecutorFactory
{
    /// <summary>
    /// 创建交易执行器实例
    /// </summary>
    public static ITradeExecutor Create(
        ServiceSettings settings,
        IDbContextFactory<TradingDbContext> contextFactory,
        ILoggerService logger,
        INotificationService notificationService,
        Func<Order, CancellationToken, Task<bool>>? tdxOrderConfirmation = null)
    {
        var orderManager = new EfOrderManager(contextFactory);
        var positionManager = new EfPositionManager(contextFactory);
        var accountManager = new EfAccountManager(contextFactory);

        return settings.TradeExecutor.ToLowerInvariant() switch
        {
            "real" => new RealTradeExecutor(
                orderManager,
                positionManager,
                accountManager,
                contextFactory,
                logger,
                notificationService,
                settings.ResolvePendingOrdersDirectory(),
                settings.ResolveFilledOrdersDirectory(),
                settings.CommissionRate),

            "tdxquant" => new TdxQuantTradeExecutor(
                settings,
                orderManager,
                contextFactory,
                logger,
                notificationService,
                tdxOrderConfirmation),

            "simulated" => throw new InvalidOperationException("生产运行已禁用模拟交易，请改用 TdxQuant"),

            _ => throw new InvalidOperationException($"未知交易执行器：{settings.TradeExecutor}")
        };
    }
}
