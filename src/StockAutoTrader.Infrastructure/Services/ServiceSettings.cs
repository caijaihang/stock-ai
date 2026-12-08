namespace StockAutoTrader.Infrastructure.Services;

/// <summary>
/// 应用设置
/// </summary>
public class ServiceSettings
{
    /// <summary>
    /// 行情源类型：TdxQuant（默认）/ TongDaXin / TongHuaShun / WebSocket
    /// </summary>
    public string MarketDataProvider { get; set; } = "TdxQuant";

    /// <summary>
    /// 交易执行器类型：TdxQuant（默认）/ Real（文件桥）
    /// </summary>
    public string TradeExecutor { get; set; } = "TdxQuant";

    /// <summary>
    /// 行情刷新频率（毫秒）
    /// </summary>
    public int RefreshIntervalMs { get; set; } = 3000;

    /// <summary>
    /// 初始资金
    /// </summary>
    public decimal InitialCapital { get; set; } = 1000000m;

    /// <summary>
    /// 手续费率
    /// </summary>
    public decimal CommissionRate { get; set; } = 0.0003m;

    /// <summary>
    /// 滑点
    /// </summary>
    public decimal Slippage { get; set; } = 0m;

    /// <summary>
    /// 是否启用 T+1
    /// </summary>
    public bool T1Enabled { get; set; } = true;

    /// <summary>
    /// 是否启用声音通知
    /// </summary>
    public bool SoundNotification { get; set; } = true;

    /// <summary>
    /// 是否启用弹窗通知
    /// </summary>
    public bool PopupNotification { get; set; } = true;

    /// <summary>
    /// 是否启用系统 Toast 通知
    /// </summary>
    public bool SystemToastNotification { get; set; } = false;

    /// <summary>
    /// Webhook 通知地址（飞书/钉钉/通用 Webhook 均可，留空则不启用）
    /// </summary>
    public string WebhookUrl { get; set; } = "";

    /// <summary>
    /// Webhook 通知类型：feishu / dingtalk / generic
    /// </summary>
    public string WebhookType { get; set; } = "feishu";

    /// <summary>
    /// 通达信可执行文件路径（用于内置启动）
    /// </summary>
    public string TongDaXinExePath { get; set; } = "";

    /// <summary>
    /// 同花顺可执行文件路径（用于内置启动）
    /// </summary>
    public string TongHuaShunExePath { get; set; } = "";

    /// <summary>
    /// AI 选股 API 地址（可选，接入智能选股服务）
    /// </summary>
    public string AiStockApiUrl { get; set; } = "";

    /// <summary>
    /// AI 选股 API Key
    /// </summary>
    public string AiStockApiKey { get; set; } = "";

    /// <summary>
    /// WebSocket 行情服务器地址（ws:// 或 wss://）
    /// </summary>
    public string WebSocketServerUrl { get; set; } = "";

    /// <summary>
    /// WebSocket 行情 API Key（可选）
    /// </summary>
    public string WebSocketApiKey { get; set; } = "";

    /// <summary>
    /// 通达信安装目录（用于读取 vipdoc 下的 .day 日数据文件）
    /// </summary>
    public string TdxInstallDirectory { get; set; } = @"";

    /// <summary>TdxQuant 本机 HTTP 地址，仅允许 localhost 或回环 IP。</summary>
    public string TdxQuantUrl { get; set; } = "http://127.0.0.1:17709/";

    /// <summary>TdxQuant 单次 HTTP 请求超时（毫秒）。</summary>
    public int TdxQuantTimeoutMs { get; set; } = 10000;

    /// <summary>通达信资金账号；默认留空，需在官方 TQ 中已登录。</summary>
    public string TdxQuantAccount { get; set; } = "";

    /// <summary>TdxQuant 账户类型，证券账号使用 STOCK。</summary>
    public string TdxQuantAccountType { get; set; } = "STOCK";

    /// <summary>最近一次连接测试返回的 account_id，仅用于显示状态，不代替运行时解析。</summary>
    public int TdxQuantAccountId { get; set; }

    /// <summary>真实发单前是否必须经过 UI 手动确认，默认开启并失败关闭。</summary>
    public bool TdxQuantRequireManualConfirmation { get; set; } = true;

    /// <summary>order_stock 的 notify 参数，默认关闭。</summary>
    public bool TdxQuantOrderNotify { get; set; }

    /// <summary>最近一次真实连接测试成功时间。</summary>
    public DateTime? TdxLastConnectionAt { get; set; }

    /// <summary>通达信连接状态：unauthorized / connected。</summary>
    public string TdxAuthState { get; set; } = "unauthorized";

    /// <summary>旧版 OAuth 兼容字段；TdxQuant 不使用访问令牌。</summary>
    public string TdxAccessToken { get; set; } = "";

    /// <summary>旧版 OAuth 兼容字段；TdxQuant 没有令牌过期时间。</summary>
    public DateTime TdxAuthExpiresAt { get; set; }

    /// <summary>
    /// 通达信行情文件目录（导出 CSV 放这里；留空则自动使用 data/market）
    /// </summary>
    public string TongDaXinExportDirectory { get; set; } = "";

    /// <summary>
    /// 同花顺行情文件目录（导出 CSV 放这里；留空则自动使用 data/market）
    /// </summary>
    public string TongHuaShunExportDirectory { get; set; } = "";

    /// <summary>
    /// 日志目录（留空则自动使用程序目录下的 logs/）
    /// </summary>
    public string LogDirectory { get; set; } = "";

    /// <summary>
    /// 数据库路径（留空则自动使用程序目录下的 data/stock_auto_trader.db，便携版）
    /// </summary>
    public string DatabasePath { get; set; } = "";

    /// <summary>
    /// 待处理订单目录（留空则自动使用程序目录下的 data/orders/pending/）
    /// </summary>
    public string PendingOrdersDirectory { get; set; } = "";

    /// <summary>
    /// 已成交回报目录（留空则自动使用程序目录下的 data/orders/filled/）
    /// </summary>
    public string FilledOrdersDirectory { get; set; } = "";

    /// <summary>
    /// 解析数据库路径：留空则使用便携目录 data/stock_auto_trader.db
    /// </summary>
    public string ResolveDatabasePath()
    {
        return string.IsNullOrWhiteSpace(DatabasePath)
            ? StockAutoTrader.Core.PortablePathHelper.GetDbPath()
            : DatabasePath;
    }

    /// <summary>
    /// 解析日志目录：留空则使用便携目录 logs/
    /// </summary>
    public string ResolveLogDirectory()
    {
        return string.IsNullOrWhiteSpace(LogDirectory)
            ? StockAutoTrader.Core.PortablePathHelper.GetLogDirectory()
            : LogDirectory;
    }

    /// <summary>
    /// 解析通达信行情文件目录：留空则使用便携目录 data/market
    /// </summary>
    public string ResolveTongDaXinExportDirectory()
    {
        return string.IsNullOrWhiteSpace(TongDaXinExportDirectory)
            ? StockAutoTrader.Core.PortablePathHelper.GetMarketDataDirectory()
            : TongDaXinExportDirectory;
    }

    /// <summary>
    /// 解析同花顺行情文件目录：留空则使用便携目录 data/market
    /// </summary>
    public string ResolveTongHuaShunExportDirectory()
    {
        return string.IsNullOrWhiteSpace(TongHuaShunExportDirectory)
            ? StockAutoTrader.Core.PortablePathHelper.GetMarketDataDirectory()
            : TongHuaShunExportDirectory;
    }

    /// <summary>
    /// 解析待处理订单目录：留空则使用便携目录 data/orders/pending
    /// </summary>
    public string ResolvePendingOrdersDirectory()
    {
        return string.IsNullOrWhiteSpace(PendingOrdersDirectory)
            ? StockAutoTrader.Core.PortablePathHelper.GetPendingOrdersDirectory()
            : PendingOrdersDirectory;
    }

    /// <summary>
    /// 解析已成交回报目录：留空则使用便携目录 data/orders/filled
    /// </summary>
    public string ResolveFilledOrdersDirectory()
    {
        return string.IsNullOrWhiteSpace(FilledOrdersDirectory)
            ? StockAutoTrader.Core.PortablePathHelper.GetFilledOrdersDirectory()
            : FilledOrdersDirectory;
    }
}
