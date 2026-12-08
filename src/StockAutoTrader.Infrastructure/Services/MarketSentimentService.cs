using StockAutoTrader.Core.Interfaces;
using StockAutoTrader.Core.Models;

namespace StockAutoTrader.Infrastructure.Services;

/// <summary>
/// 基于调用方行情源的真实快照计算市场情绪，不提供固定比例或伪数据回退。
/// </summary>
public class MarketSentimentService
{
    private static readonly HashSet<string> SupportedMarkets =
        new(StringComparer.OrdinalIgnoreCase) { "all", "sh", "sz", "cyb", "kcb" };

    private readonly IMarketDataProvider _marketDataProvider;

    /// <summary>
    /// 使用调用方行情源创建情绪服务。
    /// </summary>
    public MarketSentimentService(IMarketDataProvider marketDataProvider)
    {
        _marketDataProvider = marketDataProvider ??
            throw new ArgumentNullException(nameof(marketDataProvider));
    }

    /// <summary>
    /// 情绪数据。
    /// </summary>
    public class SentimentData
    {
        /// <summary>
        /// 看涨比例 0-100。
        /// </summary>
        public decimal BullishPercent { get; set; }

        /// <summary>
        /// 看跌比例 0-100。
        /// </summary>
        public decimal BearishPercent { get; set; }

        /// <summary>
        /// 平盘比例 0-100。
        /// </summary>
        public decimal FlatPercent { get; set; }

        /// <summary>
        /// 情绪分数：-100（极度看空）到 +100（极度看多）。
        /// </summary>
        public decimal SentimentScore => BullishPercent - BearishPercent;

        /// <summary>
        /// 参与计算的有效样本数。
        /// </summary>
        public int SampleCount { get; set; }

        /// <summary>
        /// 行情来源及有效样本数。
        /// </summary>
        public string Source { get; set; } = string.Empty;

        /// <summary>
        /// 更新时间。
        /// </summary>
        public DateTime UpdatedAt { get; set; } = DateTime.Now;
    }

    /// <summary>
    /// 从行情源获取指定股票的真实快照并计算市场情绪。
    /// </summary>
    /// <param name="stockCodes">参与统计的股票代码。</param>
    /// <param name="market">市场筛选：all / sh / sz / cyb / kcb。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task<SentimentData> GetSentimentAsync(
        IEnumerable<string> stockCodes,
        string market = "all",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stockCodes);
        var normalizedMarket = NormalizeMarket(market);
        cancellationToken.ThrowIfCancellationRequested();
        var snapshots = await _marketDataProvider.GetSnapshotsAsync(
            stockCodes,
            cancellationToken).ConfigureAwait(false);
        return CalcFromSnapshots(snapshots, normalizedMarket, _marketDataProvider.Name);
    }

    /// <summary>
    /// 根据真实行情快照的 ChangePercent 计算上涨、下跌和平盘比例。
    /// </summary>
    /// <param name="snapshots">调用方取得的行情快照。</param>
    /// <param name="market">市场筛选：all / sh / sz / cyb / kcb。</param>
    /// <param name="source">行情来源名称，用于结果溯源。</param>
    public static SentimentData CalcFromSnapshots(
        IEnumerable<MarketDataSnapshot> snapshots,
        string market = "all",
        string source = "MarketData")
    {
        ArgumentNullException.ThrowIfNull(snapshots);
        var normalizedMarket = NormalizeMarket(market);
        if (string.IsNullOrWhiteSpace(source))
        {
            throw new ArgumentException("行情来源不能为空。", nameof(source));
        }

        var changes = snapshots
            .Where(snapshot => snapshot is { IsValid: true })
            .Select(snapshot => new
            {
                Code = NormalizeCode(snapshot.StockCode),
                snapshot.ChangePercent
            })
            .Where(item => item.Code.Length > 0 && IsInMarket(item.Code, normalizedMarket))
            .Select(item => item.ChangePercent)
            .ToList();
        return BuildSentiment(changes, source.Trim());
    }

    /// <summary>
    /// 根据已有真实涨跌幅列表计算简易情绪指标。
    /// </summary>
    /// <param name="recentChanges">最近涨跌幅列表。</param>
    public static SentimentData CalcFromPriceChanges(List<decimal> recentChanges)
    {
        ArgumentNullException.ThrowIfNull(recentChanges);
        return BuildSentiment(recentChanges, "calculated");
    }

    /// <summary>
    /// 统计三类样本并计算各自占比；没有数据时明确失败。
    /// </summary>
    private static SentimentData BuildSentiment(
        IReadOnlyCollection<decimal> changes,
        string source)
    {
        if (changes.Count == 0)
        {
            throw new InvalidOperationException("没有可用于计算市场情绪的有效行情数据。");
        }

        var upCount = changes.Count(change => change > 0m);
        var downCount = changes.Count(change => change < 0m);
        var flatCount = changes.Count - upCount - downCount;
        return new SentimentData
        {
            BullishPercent = CalculatePercent(upCount, changes.Count),
            BearishPercent = CalculatePercent(downCount, changes.Count),
            FlatPercent = CalculatePercent(flatCount, changes.Count),
            SampleCount = changes.Count,
            Source = $"{source}，样本数={changes.Count}",
            UpdatedAt = DateTime.Now
        };
    }

    /// <summary>
    /// 将样本计数转换为保留一位小数的百分比。
    /// </summary>
    private static decimal CalculatePercent(int count, int total)
    {
        return Math.Round((decimal)count / total * 100m, 1);
    }

    /// <summary>
    /// 校验并规范化市场参数。
    /// </summary>
    private static string NormalizeMarket(string market)
    {
        if (string.IsNullOrWhiteSpace(market) || !SupportedMarkets.Contains(market.Trim()))
        {
            throw new ArgumentException("市场仅支持 all、sh、sz、cyb、kcb。", nameof(market));
        }

        return market.Trim().ToLowerInvariant();
    }

    /// <summary>
    /// 判断六位股票代码是否属于目标市场。
    /// </summary>
    private static bool IsInMarket(string code, string market)
    {
        return market switch
        {
            "sh" => code.StartsWith('6'),
            "sz" => code.StartsWith('0') || code.StartsWith('3'),
            "cyb" => code.StartsWith('3'),
            "kcb" => code.StartsWith("688", StringComparison.Ordinal),
            _ => true
        };
    }

    /// <summary>
    /// 将常见带交易所前后缀的代码规范化为六位数字；无效代码返回空字符串。
    /// </summary>
    private static string NormalizeCode(string code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return string.Empty;
        }

        var value = code.Trim().ToUpperInvariant();
        if (value.StartsWith("SH", StringComparison.Ordinal) ||
            value.StartsWith("SZ", StringComparison.Ordinal))
        {
            value = value[2..].TrimStart('.');
        }

        foreach (var suffix in new[] { ".XSHG", ".XSHE", ".SH", ".SZ", ".SS" })
        {
            if (value.EndsWith(suffix, StringComparison.Ordinal))
            {
                value = value[..^suffix.Length];
                break;
            }
        }

        return value.Length == 6 && value.All(char.IsDigit) ? value : string.Empty;
    }
}
