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
            "tdxquant" or "tdxmemory" when logger != null => new TdxQuantMarketDataProvider(settings, logger),
            "tdxquant" or "tdxmemory" => throw new InvalidOperationException("TdxQuant 行情源需要注入 ILoggerService"),
            "tonghuashun" => new TongHuaShunMarketDataProvider(
                settings.ResolveTongHuaShunExportDirectory()),
            "websocket" => new WebSocketMarketDataProvider(
                settings.WebSocketServerUrl,
                settings.WebSocketApiKey),
            "simulated" => throw new InvalidOperationException("生产运行已禁用模拟行情，请改用 TdxQuant"),
            _ => throw new InvalidOperationException($"未知行情源：{settings.MarketDataProvider}")
        };
    }
}
