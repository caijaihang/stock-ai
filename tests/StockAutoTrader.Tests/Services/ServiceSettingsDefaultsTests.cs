using StockAutoTrader.Infrastructure.Services;
using Xunit;

namespace StockAutoTrader.Tests.Services;

/// <summary>验证新安装默认使用真实通达信而非模拟配置。</summary>
public sealed class ServiceSettingsDefaultsTests
{
    [Fact]
    public void Defaults_UseTdxQuantForMarketAndTrading()
    {
        var settings = new ServiceSettings();

        Assert.Equal("TdxQuant", settings.MarketDataProvider);
        Assert.Equal("TdxQuant", settings.TradeExecutor);
        Assert.True(settings.TdxQuantRequireManualConfirmation);
        Assert.Equal("http://127.0.0.1:17709/", settings.TdxQuantUrl);
    }
}
