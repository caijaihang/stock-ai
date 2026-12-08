using System.Globalization;
using StockAutoTrader.Core.Interfaces;
using StockAutoTrader.Core.Models;
using StockAutoTrader.Infrastructure.Services;

namespace StockAutoTrader.Infrastructure.Providers;

/// <summary>
/// 真实 TdxQuant 行情源：使用官方批量快照取得现价、昨收和当日 OHLC。
/// 历史 K 线使用 get_market_data；不生成随机价格，字段缺失时保持未知而不伪造。
/// </summary>
public sealed class TdxQuantMarketDataProvider : IMarketDataProvider, IDisposable
{
    private readonly TdxQuantClient _client;
    private readonly ILoggerService _logger;

    /// <summary>使用应用设置创建本机 HTTP 行情源。</summary>
    public TdxQuantMarketDataProvider(ServiceSettings settings, ILoggerService logger)
        : this(new TdxQuantClient(settings), logger)
    {
    }

    /// <summary>使用指定客户端创建行情源，便于复用和测试。</summary>
    public TdxQuantMarketDataProvider(TdxQuantClient client, ILoggerService logger)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public string Name => "TdxQuant";

    /// <inheritdoc />
    public bool IsConnected { get; private set; }

    /// <inheritdoc />
    /// <remarks>TQ 是主动轮询协议，不提供推送订阅；TradingService 通过定时批量查询刷新。</remarks>
    public event EventHandler<MarketDataSnapshot>? OnMarketData { add { } remove { } }

    /// <summary>通过一次真实批量快照查询验证本机服务可用；TQ HTTP 无长连接订阅。</summary>
    public async Task ConnectAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            _ = await _client.GetMarketSnapshotsAsync(new[] { "000001.SZ" }, cancellationToken)
                .ConfigureAwait(false);
            IsConnected = true;
            _logger.Info("TdxQuant 本机行情连接测试成功", "TdxQuant");
        }
        catch
        {
            IsConnected = false;
            throw;
        }
    }

    /// <summary>标记断开；TQ HTTP 协议没有需要关闭的持久会话。</summary>
    public Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        IsConnected = false;
        return Task.CompletedTask;
    }

    /// <summary>获取单只真实行情快照。</summary>
    public async Task<MarketDataSnapshot?> GetSnapshotAsync(
        string stockCode,
        CancellationToken cancellationToken = default)
    {
        var snapshots = await GetSnapshotsAsync(new[] { stockCode }, cancellationToken).ConfigureAwait(false);
        return snapshots.FirstOrDefault();
    }

    /// <summary>批量获取真实快照，一次 HTTP 请求返回全部股票。</summary>
    public async Task<IReadOnlyList<MarketDataSnapshot>> GetSnapshotsAsync(
        IEnumerable<string> stockCodes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stockCodes);
        var codeMap = BuildCodeMap(stockCodes);
        if (codeMap.Count == 0)
        {
            return Array.Empty<MarketDataSnapshot>();
        }

        try
        {
            var data = await _client.GetMarketSnapshotsAsync(codeMap.Keys.ToArray(), cancellationToken)
                .ConfigureAwait(false);
            var snapshots = new List<MarketDataSnapshot>(codeMap.Count);
            foreach (var (code, displayCode) in codeMap)
            {
                if (!data.TryGetValue(code, out var item) || string.IsNullOrWhiteSpace(item.Now))
                {
                    continue;
                }
                snapshots.Add(CreateSnapshot(displayCode, item, code));
            }
            IsConnected = true;
            return snapshots;
        }
        catch
        {
            IsConnected = false;
            throw;
        }
    }

    /// <summary>查询真实历史 K 线，供 UI 直接使用；period 可为 1m、1d 等 TQ 支持值。</summary>
    public async Task<IReadOnlyList<KlineRecord>> GetKlinesAsync(
        string stockCode,
        int count = 240,
        string period = "1m",
        string dividendType = "none",
        CancellationToken cancellationToken = default)
    {
        if (count <= 0) throw new ArgumentOutOfRangeException(nameof(count));
        var code = TdxQuantSymbol.Normalize(stockCode);
        var data = await _client.GetMarketDataAsync(new[] { code }, count, period, dividendType, cancellationToken)
            .ConfigureAwait(false);
        return data.TryGetValue(code, out var series)
            ? ConvertSeries(series, code).OrderBy(item => item.DateTime).ToList()
            : Array.Empty<KlineRecord>();
    }

    /// <summary>释放行情源持有的 HTTP 客户端。</summary>
    public void Dispose() => _client.Dispose();

    /// <summary>保留调用方原始代码用于现有 UI 匹配，同时以规范代码请求 TQ。</summary>
    private static Dictionary<string, string> BuildCodeMap(IEnumerable<string> stockCodes)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var original in stockCodes.Where(code => !string.IsNullOrWhiteSpace(code)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var normalized = TdxQuantSymbol.Normalize(original);
            if (!map.ContainsKey(normalized))
            {
                map.Add(normalized, original.Trim());
            }
        }
        return map;
    }

    /// <summary>把官方快照字段逐项转换为现有 UI 模型。</summary>
    private static MarketDataSnapshot CreateSnapshot(
        string displayCode,
        TdxMarketSnapshot item,
        string normalizedCode)
    {
        var currentPrice = ParseDecimal(item.Now, normalizedCode, "Now");
        var previousClose = ParseDecimal(item.LastClose, normalizedCode, "LastClose");
        return new MarketDataSnapshot
        {
            StockCode = displayCode,
            CurrentPrice = currentPrice,
            PreviousClose = previousClose,
            ChangePercent = previousClose > 0 ? (currentPrice - previousClose) / previousClose * 100m : 0m,
            Open = ParseDecimal(item.Open, normalizedCode, "Open"),
            High = ParseDecimal(item.Max, normalizedCode, "Max"),
            Low = ParseDecimal(item.Min, normalizedCode, "Min"),
            Volume = ParseVolume(item.Volume, normalizedCode),
            Timestamp = ParseSnapshotTime(item.RefreshTime)
        };
    }

    /// <summary>解析官方 HHmmss 刷新时间；无该字段时记录本地接收时间。</summary>
    private static DateTime ParseSnapshotTime(string value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? DateTime.Now
            : TdxQuantTimeParser.Parse(string.Empty, value);
    }

    /// <summary>严格转换等长字符串数组，保持 TQ 原始成交量单位。</summary>
    private static IReadOnlyList<KlineRecord> ConvertSeries(TdxMarketDataSeries series, string code)
    {
        var count = series.Close?.Count ?? 0;
        if (count == 0)
        {
            return Array.Empty<KlineRecord>();
        }
        var arrays = new[] { series.Date, series.Time, series.Open, series.High, series.Low, series.Volume, series.Amount };
        if (arrays.Any(values => values == null || values.Count != count))
        {
            throw new TdxQuantException($"{code} 行情数组长度不一致", "get_market_data");
        }

        var records = new List<KlineRecord>(count);
        for (var index = 0; index < count; index++)
        {
            records.Add(new KlineRecord
            {
                DateTime = TdxQuantTimeParser.Parse(series.Date[index], series.Time[index]),
                Open = ParseDecimal(series.Open[index], code, "Open"),
                High = ParseDecimal(series.High[index], code, "High"),
                Low = ParseDecimal(series.Low[index], code, "Low"),
                Close = ParseDecimal(series.Close![index], code, "Close"),
                Volume = ParseVolume(series.Volume[index], code),
                Amount = ParseDecimal(series.Amount[index], code, "Amount")
            });
        }
        return records;
    }

    /// <summary>以不变文化解析真实十进制字段。</summary>
    private static decimal ParseDecimal(string value, string code, string field)
    {
        if (!decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            throw new TdxQuantException($"{code} 的 {field} 不是有效数值：{value}", "get_market_data");
        }
        return parsed;
    }

    /// <summary>解析可能带科学计数法的成交量，禁止负数和long溢出。</summary>
    private static long ParseVolume(string value, string code)
    {
        var parsed = ParseDecimal(value, code, "Volume");
        if (parsed < 0 || parsed > long.MaxValue)
        {
            throw new TdxQuantException($"{code} 的 Volume 超出有效范围：{value}", "get_market_data");
        }
        return decimal.ToInt64(decimal.Truncate(parsed));
    }
}
