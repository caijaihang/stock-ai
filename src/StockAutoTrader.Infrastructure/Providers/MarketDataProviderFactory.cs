using StockAutoTrader.Core.Interfaces;
using StockAutoTrader.Infrastructure.Services;

namespace StockAutoTrader.Infrastructure.Providers;

/// <summary>
/// 行情源工厂
/// </summary>
public static class MarketDataProviderFactory
{
    /// <summary>
    /// 创建行情源实例
    /// </summary>
    public static IMarketDataProvider Create(ServiceSettings settings, ILoggerService? logger = null)
    {
        return settings.MarketDataProvider.ToLowerInvariant() switch
        {
            "tongdaxin" => new TongDaXinMarketDataProvider(
                settings.ResolveTongDaXinExportDirectory(),
                settings.TdxInstallDirectory),
            "tdxmemory" when logger != null => new TdxMemoryMarketDataProvider(settings, logger),
            "tdxmemory" => throw new InvalidOperationException("TdxMemory 行情源需要注入 ILoggerService"),
            "tonghuashun" => new TongHuaShunMarketDataProvider(
                settings.ResolveTongHuaShunExportDirectory()),
            "websocket" => new WebSocketMarketDataProvider(
                settings.WebSocketServerUrl,
                settings.WebSocketApiKey),
            _ => new SimulatedMarketDataProvider(0.005)
        };
    }
}
