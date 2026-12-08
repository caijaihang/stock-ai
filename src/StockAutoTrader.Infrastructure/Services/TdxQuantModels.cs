using System.Globalization;
using System.Text.Json.Serialization;

namespace StockAutoTrader.Infrastructure.Services;

/// <summary>get_market_data 请求参数。</summary>
public sealed class TdxMarketDataRequest
{
    [JsonPropertyName("stock_list")]
    public IReadOnlyList<string> StockList { get; init; } = Array.Empty<string>();

    [JsonPropertyName("count")]
    public int Count { get; init; }

    [JsonPropertyName("dividend_type")]
    public string DividendType { get; init; } = "none";

    [JsonPropertyName("period")]
    public string Period { get; init; } = "1m";
}

/// <summary>get_market_snapshot_batch 请求参数。</summary>
public sealed class TdxMarketSnapshotRequest
{
    [JsonPropertyName("stock_list")]
    public IReadOnlyList<string> StockList { get; init; } = Array.Empty<string>();

    [JsonPropertyName("field_list")]
    public IReadOnlyList<string> FieldList { get; init; } = new[]
    {
        "LastClose", "Open", "Max", "Min", "Now", "Volume", "RefreshTime"
    };

    [JsonPropertyName("return_df")]
    public bool ReturnDataFrame { get; init; }
}

/// <summary>get_market_snapshot_batch 返回的单只真实快照。</summary>
public sealed class TdxMarketSnapshot
{
    [JsonPropertyName("LastClose")]
    public string LastClose { get; set; } = string.Empty;

    [JsonPropertyName("Open")]
    public string Open { get; set; } = string.Empty;

    [JsonPropertyName("Max")]
    public string Max { get; set; } = string.Empty;

    [JsonPropertyName("Min")]
    public string Min { get; set; } = string.Empty;

    [JsonPropertyName("Now")]
    public string Now { get; set; } = string.Empty;

    [JsonPropertyName("Volume")]
    public string Volume { get; set; } = string.Empty;

    [JsonPropertyName("RefreshTime")]
    public string RefreshTime { get; set; } = string.Empty;

    [JsonPropertyName("ErrorId")]
    public string ErrorId { get; set; } = string.Empty;
}

/// <summary>stock_account 请求参数。</summary>
public sealed class TdxStockAccountRequest
{
    [JsonPropertyName("account")]
    public string Account { get; init; } = string.Empty;

    [JsonPropertyName("account_type")]
    public string AccountType { get; init; } = "STOCK";
}

/// <summary>order_stock 请求参数。</summary>
public sealed class TdxOrderStockRequest
{
    [JsonPropertyName("account_id")]
    public int AccountId { get; init; }

    [JsonPropertyName("stock_code")]
    public string StockCode { get; init; } = string.Empty;

    [JsonPropertyName("order_type")]
    public int OrderType { get; init; }

    [JsonPropertyName("order_volume")]
    public int OrderVolume { get; init; }

    [JsonPropertyName("price_type")]
    public int PriceType { get; init; }

    [JsonPropertyName("price")]
    public decimal Price { get; init; }

    [JsonPropertyName("notify")]
    public bool Notify { get; init; }
}

/// <summary>cancel_order_stock 请求参数。</summary>
public sealed class TdxCancelOrderStockRequest
{
    [JsonPropertyName("account_id")]
    public int AccountId { get; init; }

    [JsonPropertyName("stock_code")]
    public string StockCode { get; init; } = string.Empty;

    [JsonPropertyName("order_id")]
    public string OrderId { get; init; } = string.Empty;
}

/// <summary>仅需 account_id 的查询请求参数。</summary>
public sealed class TdxAccountQueryRequest
{
    [JsonPropertyName("account_id")]
    public int AccountId { get; init; }
}

/// <summary>query_stock_orders 请求参数；空股票代码表示当日全部委托。</summary>
public sealed class TdxStockOrdersQueryRequest
{
    [JsonPropertyName("account_id")]
    public int AccountId { get; init; }

    [JsonPropertyName("stock_code")]
    public string StockCode { get; init; } = string.Empty;

    [JsonPropertyName("cancelable_only")]
    public bool CancelableOnly { get; init; }
}

/// <summary>query_history_trade 请求参数；官方要求指定单只证券。</summary>
public sealed class TdxHistoryTradeQueryRequest
{
    [JsonPropertyName("account_id")]
    public int AccountId { get; init; }

    [JsonPropertyName("stock_code")]
    public string StockCode { get; init; } = string.Empty;
}

/// <summary>query_history_trade 返回的真实成交字段。</summary>
public sealed class TdxHistoryTrade
{
    [JsonPropertyName("Date")]
    public string Date { get; set; } = string.Empty;

    [JsonPropertyName("Time")]
    public string Time { get; set; } = string.Empty;

    [JsonPropertyName("Code")]
    public string Code { get; set; } = string.Empty;

    [JsonPropertyName("Name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("BSFlag")]
    public string BSFlag { get; set; } = string.Empty;

    [JsonPropertyName("CjPrice")]
    public decimal CjPrice { get; set; }

    [JsonPropertyName("CjVol")]
    public int CjVol { get; set; }
}

/// <summary>单只股票的行情字符串数组。</summary>
public sealed class TdxMarketDataSeries
{
    [JsonPropertyName("Date")]
    public List<string> Date { get; set; } = new();

    [JsonPropertyName("Time")]
    public List<string> Time { get; set; } = new();

    [JsonPropertyName("Open")]
    public List<string> Open { get; set; } = new();

    [JsonPropertyName("High")]
    public List<string> High { get; set; } = new();

    [JsonPropertyName("Low")]
    public List<string> Low { get; set; } = new();

    [JsonPropertyName("Close")]
    public List<string> Close { get; set; } = new();

    [JsonPropertyName("Volume")]
    public List<string> Volume { get; set; } = new();

    [JsonPropertyName("Amount")]
    public List<string> Amount { get; set; } = new();
}

/// <summary>order_stock 的业务结果；Value 仅表示受理状态，不表示成交。</summary>
public sealed class TdxOrderStockResult
{
    [JsonPropertyName("Value")]
    public int Value { get; set; }

    [JsonPropertyName("Wtbh")]
    public string Wtbh { get; set; } = string.Empty;

    [JsonPropertyName("Msg")]
    public string Msg { get; set; } = string.Empty;
}

/// <summary>query_stock_asset 的真实资金快照。</summary>
public sealed class TdxStockAsset
{
    [JsonPropertyName("Cash")]
    public decimal Cash { get; set; }

    [JsonPropertyName("Asset")]
    public decimal Asset { get; set; }

    [JsonPropertyName("MarketValue")]
    public decimal MarketValue { get; set; }

    [JsonPropertyName("Balance")]
    public decimal Balance { get; set; }
}

/// <summary>query_stock_positions 的真实持仓。</summary>
public sealed class TdxStockPosition
{
    [JsonPropertyName("Code")]
    public string Code { get; set; } = string.Empty;

    [JsonPropertyName("Cbj")]
    public decimal Cbj { get; set; }

    [JsonPropertyName("TotalVol")]
    public int TotalVol { get; set; }

    [JsonPropertyName("CanUseVol")]
    public int CanUseVol { get; set; }
}

/// <summary>query_stock_orders 的真实委托及累计成交数量。</summary>
public sealed class TdxStockOrder
{
    [JsonPropertyName("Wtbh")]
    public string Wtbh { get; set; } = string.Empty;

    [JsonPropertyName("Code")]
    public string Code { get; set; } = string.Empty;

    [JsonPropertyName("Time")]
    public string Time { get; set; } = string.Empty;

    [JsonPropertyName("BSFlag")]
    public string BSFlag { get; set; } = string.Empty;

    [JsonPropertyName("Status")]
    public string Status { get; set; } = string.Empty;

    [JsonPropertyName("CjPrice")]
    public decimal CjPrice { get; set; }

    [JsonPropertyName("CjVol")]
    public int CjVol { get; set; }

    [JsonPropertyName("WtPrice")]
    public decimal WtPrice { get; set; }

    [JsonPropertyName("WtVol")]
    public int WtVol { get; set; }
}

/// <summary>TdxQuant 证券代码规范化。</summary>
internal static class TdxQuantSymbol
{
    /// <summary>将常见代码写法转换为 688318.SH 形式，不猜测含显式市场的代码。</summary>
    internal static string Normalize(string stockCode)
    {
        if (string.IsNullOrWhiteSpace(stockCode))
        {
            throw new ArgumentException("股票代码不能为空", nameof(stockCode));
        }

        var code = stockCode.Trim().ToUpperInvariant().Replace(" ", string.Empty);
        if (code.Contains('.'))
        {
            return NormalizeQualifiedCode(code, stockCode);
        }

        if (code.Length == 8 && (code.StartsWith("SH") || code.StartsWith("SZ") || code.StartsWith("BJ")))
        {
            return $"{code[2..]}.{code[..2]}";
        }

        if (code.Length != 6 || !code.All(char.IsDigit))
        {
            throw new ArgumentException($"无法识别股票代码：{stockCode}", nameof(stockCode));
        }

        var market = code[0] is '4' or '8' ? "BJ" : code[0] is '5' or '6' or '9' ? "SH" : "SZ";
        return $"{code}.{market}";
    }

    /// <summary>转换为现有界面和数据库使用的 6 位代码。</summary>
    internal static string ToDisplayCode(string stockCode) => Normalize(stockCode)[..6];

    /// <summary>校验并规范化已带市场后缀的代码。</summary>
    private static string NormalizeQualifiedCode(string code, string original)
    {
        var parts = code.Split('.');
        if (parts.Length != 2 || parts[0].Length != 6 || !parts[0].All(char.IsDigit)
            || parts[1] is not ("SH" or "SZ" or "BJ"))
        {
            throw new ArgumentException($"无法识别股票代码：{original}", nameof(original));
        }

        return $"{parts[0]}.{parts[1]}";
    }
}

/// <summary>TdxQuant 日期和时间字段解析。</summary>
internal static class TdxQuantTimeParser
{
    /// <summary>解析行情的 Date/Time 组合，失败时明确抛出协议异常。</summary>
    internal static DateTime Parse(string? date, string? time)
    {
        var dateText = date?.Trim() ?? string.Empty;
        var timeText = time?.Trim() ?? string.Empty;
        if (TryParseEpoch(timeText, out var epoch))
        {
            return epoch;
        }

        if (TryParseFullDateTime(timeText, out var fullTime))
        {
            return fullTime;
        }

        var datePart = ParseDate(dateText);
        if (TryParseClock(timeText, out var clock))
        {
            return (datePart == default ? DateTime.Today : datePart).Add(clock);
        }

        if (DateTime.TryParse($"{dateText} {timeText}", CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces, out var combined))
        {
            return combined;
        }

        if (datePart != default && string.IsNullOrEmpty(timeText))
        {
            return datePart;
        }

        throw new TdxQuantException($"无法解析 TdxQuant 时间字段：Date='{dateText}', Time='{timeText}'");
    }

    /// <summary>解析包含日期的标准或紧凑时间格式。</summary>
    private static bool TryParseFullDateTime(string value, out DateTime result)
    {
        if (value.Length > 10 && DateTime.TryParse(
                value, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out result))
        {
            return true;
        }

        return DateTime.TryParseExact(
            value,
            new[] { "yyyyMMddHHmmss", "yyyyMMddHHmmssfff", "yyyyMMddHHmm" },
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out result);
    }

    /// <summary>解析 yyyyMMdd 等常见日期；空日期返回 DateTime.MinValue。</summary>
    private static DateTime ParseDate(string value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return default;
        }

        if (DateTime.TryParseExact(value, new[] { "yyyyMMdd", "yyyy-MM-dd", "yyyy/MM/dd" },
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var exact))
        {
            return exact;
        }

        return DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var parsed)
            ? parsed.Date
            : throw new TdxQuantException($"无法解析 TdxQuant 日期字段：{value}");
    }

    /// <summary>解析 HHmmss、HHmmssfff、带冒号时间等格式。</summary>
    private static bool TryParseClock(string value, out TimeSpan clock)
    {
        clock = default;
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        if (value.All(char.IsDigit))
        {
            var digits = value.Length is 7 or 8 or 9
                ? value.PadLeft(9, '0')
                : value.Length <= 4
                    ? value.PadLeft(4, '0')
                    : value.Length is 5 or 6 ? value.PadLeft(6, '0') : value;
            var format = digits.Length == 9 ? "HHmmssfff" : digits.Length == 6 ? "HHmmss" : "HHmm";
            if (digits.Length is 4 or 6 or 9
                && DateTime.TryParseExact(digits, format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed))
            {
                clock = parsed.TimeOfDay;
                return true;
            }
        }

        if (value.Contains(':') && DateTime.TryParse(
                value, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var time))
        {
            clock = time.TimeOfDay;
            return true;
        }

        return false;
    }

    /// <summary>解析 10 位秒或 13 位毫秒 Unix 时间戳，并转为本地时间。</summary>
    private static bool TryParseEpoch(string value, out DateTime result)
    {
        result = default;
        if (!value.All(char.IsDigit) || value.Length is not (10 or 13) || !long.TryParse(value, out var timestamp))
        {
            return false;
        }

        try
        {
            result = value.Length == 13
                ? DateTimeOffset.FromUnixTimeMilliseconds(timestamp).LocalDateTime
                : DateTimeOffset.FromUnixTimeSeconds(timestamp).LocalDateTime;
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
    }
}
