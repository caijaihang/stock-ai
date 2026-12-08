using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace StockAutoTrader.Infrastructure.Services;

/// <summary>TdxQuant 本机 HTTP 调用或协议错误。</summary>
public class TdxQuantException : Exception
{
    /// <summary>创建带调用上下文的异常，不记录账号或完整响应。</summary>
    public TdxQuantException(string message, string? method = null, string? errorId = null, Exception? innerException = null)
        : base(message, innerException)
    {
        Method = method;
        ErrorId = errorId;
    }

    /// <summary>失败的 RPC 方法名。</summary>
    public string? Method { get; }

    /// <summary>服务端返回的 ErrorId。</summary>
    public string? ErrorId { get; }
}

/// <summary>
/// 可复用的 TdxQuant 强类型客户端。
/// 仅允许访问本机回环地址，每次调用检查 HTTP 状态、超时和 result.ErrorId。
/// </summary>
public sealed class TdxQuantClient : IDisposable
{
    private readonly HttpClient _httpClient;
    private readonly TimeSpan _timeout;
    private readonly JsonSerializerOptions _jsonOptions;
    private long _requestId;

    /// <summary>从应用设置创建独立客户端。</summary>
    public TdxQuantClient(ServiceSettings settings)
        : this(settings.TdxQuantUrl, settings.TdxQuantTimeoutMs)
    {
    }

    /// <summary>创建客户端；handler 主要用于测试，生产默认禁用代理直连本机。</summary>
    public TdxQuantClient(string baseUrl, int timeoutMs = 10000, HttpMessageHandler? handler = null)
    {
        var endpoint = ValidateEndpoint(baseUrl);
        if (timeoutMs is < 100 or > 120000)
        {
            throw new ArgumentOutOfRangeException(nameof(timeoutMs), "TdxQuant 超时必须在 100 至 120000 毫秒之间");
        }

        _timeout = TimeSpan.FromMilliseconds(timeoutMs);
        _httpClient = new HttpClient(handler ?? new HttpClientHandler { UseProxy = false }, disposeHandler: true)
        {
            BaseAddress = endpoint,
            Timeout = Timeout.InfiniteTimeSpan
        };
        _jsonOptions = CreateJsonOptions();
    }

    /// <summary>调用任意 TdxQuant 方法并反序列化 result.Value，供未封装接口复用。</summary>
    public async Task<T> InvokeAsync<T>(string method, object parameters, CancellationToken cancellationToken = default)
    {
        var result = await InvokeRawAsync(method, parameters, cancellationToken).ConfigureAwait(false);
        if (result.Value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            throw new TdxQuantException($"TdxQuant {method} 未返回 Value", method, result.ErrorId);
        }

        return Deserialize<T>(result.Value, method);
    }

    /// <summary>批量获取真实 K 线字符串数组。</summary>
    public async Task<IReadOnlyDictionary<string, TdxMarketDataSeries>> GetMarketDataAsync(
        IReadOnlyCollection<string> stockCodes,
        int count,
        string period = "1m",
        string dividendType = "none",
        CancellationToken cancellationToken = default)
    {
        if (stockCodes.Count == 0) throw new ArgumentException("股票列表不能为空", nameof(stockCodes));
        if (count <= 0) throw new ArgumentOutOfRangeException(nameof(count));
        if (string.IsNullOrWhiteSpace(period)) throw new ArgumentException("period 不能为空", nameof(period));
        if (string.IsNullOrWhiteSpace(dividendType)) throw new ArgumentException("dividend_type 不能为空", nameof(dividendType));

        var parameters = new TdxMarketDataRequest
        {
            StockList = stockCodes.ToArray(),
            Count = count,
            Period = period,
            DividendType = dividendType
        };
        var result = await InvokeRawAsync("get_market_data", parameters, cancellationToken).ConfigureAwait(false);
        return ParseMarketData(result.Value);
    }

    /// <summary>批量获取官方实时快照，避免用分钟 K 线伪造实时行情。</summary>
    public async Task<IReadOnlyDictionary<string, TdxMarketSnapshot>> GetMarketSnapshotsAsync(
        IReadOnlyCollection<string> stockCodes,
        CancellationToken cancellationToken = default)
    {
        if (stockCodes.Count == 0) throw new ArgumentException("股票列表不能为空", nameof(stockCodes));
        var parameters = new TdxMarketSnapshotRequest { StockList = stockCodes.ToArray() };
        var result = await InvokeRawAsync("get_market_snapshot_batch", parameters, cancellationToken)
            .ConfigureAwait(false);
        return ParseMarketSnapshots(result.Value);
    }

    /// <summary>注册/获取资金账号对应的 account_id。</summary>
    public async Task<int> GetStockAccountIdAsync(
        string account,
        string accountType = "STOCK",
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(account)) throw new ArgumentException("资金账号不能为空", nameof(account));
        if (string.IsNullOrWhiteSpace(accountType)) throw new ArgumentException("账户类型不能为空", nameof(accountType));

        var parameters = new TdxStockAccountRequest { Account = account.Trim(), AccountType = accountType.Trim() };
        var result = await InvokeRawAsync("stock_account", parameters, cancellationToken).ConfigureAwait(false);
        return ParseAccountId(result);
    }

    /// <summary>提交真实委托；返回值的 Value 不解释为成交。</summary>
    public async Task<TdxOrderStockResult> OrderStockAsync(
        int accountId,
        string stockCode,
        int orderType,
        int orderVolume,
        int priceType,
        decimal price,
        bool notify = false,
        CancellationToken cancellationToken = default)
    {
        if (accountId <= 0) throw new ArgumentOutOfRangeException(nameof(accountId));
        if (orderType is not (0 or 1)) throw new ArgumentOutOfRangeException(nameof(orderType));
        if (orderVolume <= 0) throw new ArgumentOutOfRangeException(nameof(orderVolume));
        if (priceType is not (0 or 1)) throw new ArgumentOutOfRangeException(nameof(priceType));

        var parameters = new TdxOrderStockRequest
        {
            AccountId = accountId,
            StockCode = TdxQuantSymbol.Normalize(stockCode),
            OrderType = orderType,
            OrderVolume = orderVolume,
            PriceType = priceType,
            Price = price,
            Notify = notify
        };
        var result = await InvokeRawAsync("order_stock", parameters, cancellationToken).ConfigureAwait(false);
        return ParseOrderStockResult(result);
    }

    /// <summary>发送真实撤单请求；ErrorId 为 0 仅表示请求被服务接受。</summary>
    public async Task CancelOrderStockAsync(
        int accountId,
        string stockCode,
        string orderId,
        CancellationToken cancellationToken = default)
    {
        if (accountId <= 0) throw new ArgumentOutOfRangeException(nameof(accountId));
        if (string.IsNullOrWhiteSpace(orderId)) throw new ArgumentException("委托编号不能为空", nameof(orderId));

        var parameters = new TdxCancelOrderStockRequest
        {
            AccountId = accountId,
            StockCode = TdxQuantSymbol.Normalize(stockCode),
            OrderId = orderId.Trim()
        };
        _ = await InvokeRawAsync("cancel_order_stock", parameters, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>查询真实资金快照。</summary>
    public async Task<TdxStockAsset> QueryStockAssetAsync(int accountId, CancellationToken cancellationToken = default)
    {
        var result = await QueryAccountValueAsync("query_stock_asset", accountId, cancellationToken).ConfigureAwait(false);
        var value = SelectAssetValue(result);
        return Deserialize<TdxStockAsset>(value, "query_stock_asset");
    }

    /// <summary>查询真实持仓，不修改本地模拟持仓。</summary>
    public async Task<IReadOnlyList<TdxStockPosition>> QueryStockPositionsAsync(
        int accountId,
        CancellationToken cancellationToken = default)
    {
        var result = await QueryAccountValueAsync("query_stock_positions", accountId, cancellationToken).ConfigureAwait(false);
        return DeserializeList<TdxStockPosition>(result.Value, "Code", "positions", "query_stock_positions");
    }

    /// <summary>查询真实委托及接口提供的累计成交数据。</summary>
    public async Task<IReadOnlyList<TdxStockOrder>> QueryStockOrdersAsync(
        int accountId,
        CancellationToken cancellationToken = default)
    {
        if (accountId <= 0) throw new ArgumentOutOfRangeException(nameof(accountId));
        var parameters = new TdxStockOrdersQueryRequest { AccountId = accountId };
        var result = await InvokeRawAsync("query_stock_orders", parameters, cancellationToken).ConfigureAwait(false);
        return DeserializeList<TdxStockOrder>(result.Value, "Wtbh", "orders", "query_stock_orders");
    }

    /// <summary>查询指定证券的真实历史成交；官方接口不允许空股票代码。</summary>
    public async Task<IReadOnlyList<TdxHistoryTrade>> QueryHistoryTradesAsync(
        int accountId, string stockCode, CancellationToken cancellationToken = default)
    {
        if (accountId <= 0) throw new ArgumentOutOfRangeException(nameof(accountId));
        var parameters = new TdxHistoryTradeQueryRequest
        {
            AccountId = accountId,
            StockCode = TdxQuantSymbol.Normalize(stockCode)
        };
        var result = await InvokeRawAsync("query_history_trade", parameters, cancellationToken)
            .ConfigureAwait(false);
        return DeserializeList<TdxHistoryTrade>(result.Value, "Code", "trades", "query_history_trade");
    }

    /// <summary>释放本客户端创建的 HttpClient。</summary>
    public void Dispose() => _httpClient.Dispose();

    /// <summary>执行带 account_id 的查询并保留原始结果以兼容官方返回形态。</summary>
    private async Task<TdxRpcResult> QueryAccountValueAsync(
        string method,
        int accountId,
        CancellationToken cancellationToken)
    {
        if (accountId <= 0) throw new ArgumentOutOfRangeException(nameof(accountId));
        return await InvokeRawAsync(method, new TdxAccountQueryRequest { AccountId = accountId }, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>执行 JSON RPC，并对调用方取消与请求超时分别处理。</summary>
    private async Task<TdxRpcResult> InvokeRawAsync(
        string method,
        object parameters,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(method)) throw new ArgumentException("method 不能为空", nameof(method));
        ArgumentNullException.ThrowIfNull(parameters);

        var id = Interlocked.Increment(ref _requestId);
        var request = new TdxQuantRequest { Id = id, Method = method, Params = parameters };
        var json = JsonSerializer.Serialize(request, _jsonOptions);
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(_timeout);

        try
        {
            using var response = await _httpClient.PostAsync(string.Empty, content, timeoutSource.Token).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(timeoutSource.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new TdxQuantException(
                    $"TdxQuant {method} HTTP {(int)response.StatusCode}：{Abbreviate(body)}", method);
            }

            return ParseRpcResult(body, id, method);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"TdxQuant {method} 请求超过 {_timeout.TotalMilliseconds:0} ms");
        }
        catch (HttpRequestException ex)
        {
            throw new TdxQuantException($"无法连接 TdxQuant {method}：{ex.Message}", method, innerException: ex);
        }
        catch (JsonException ex)
        {
            throw new TdxQuantException($"TdxQuant {method} 返回了无效 JSON", method, innerException: ex);
        }
    }

    /// <summary>校验本机回环端点，防止账号信息被误发到远程地址。</summary>
    private static Uri ValidateEndpoint(string baseUrl)
    {
        if (!Uri.TryCreate(baseUrl?.Trim(), UriKind.Absolute, out var endpoint)
            || endpoint.Scheme is not ("http" or "https"))
        {
            throw new ArgumentException("TdxQuant URL 必须是有效的 http/https 绝对地址", nameof(baseUrl));
        }

        var isLocalhost = string.Equals(endpoint.Host, "localhost", StringComparison.OrdinalIgnoreCase);
        var isLoopback = IPAddress.TryParse(endpoint.Host, out var address) && IPAddress.IsLoopback(address);
        if ((!isLocalhost && !isLoopback) || !string.IsNullOrEmpty(endpoint.UserInfo))
        {
            throw new ArgumentException("TdxQuant 仅允许无用户信息的 localhost/回环地址", nameof(baseUrl));
        }

        return endpoint;
    }

    /// <summary>创建兼容数字字符串及数字型字符串字段的序列化设置。</summary>
    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true,
            NumberHandling = JsonNumberHandling.AllowReadingFromString
        };
        options.Converters.Add(new TdxFlexibleStringConverter());
        return options;
    }

    /// <summary>解析响应包并强制检查 ErrorId。</summary>
    private static TdxRpcResult ParseRpcResult(string body, long requestId, string method)
    {
        using var document = JsonDocument.Parse(body);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !TryGetProperty(root, "result", out var result)
            || result.ValueKind != JsonValueKind.Object)
        {
            throw new TdxQuantException($"TdxQuant {method} 响应缺少 result 对象", method);
        }

        if (TryGetProperty(root, "id", out var responseId)
            && TryReadInt64(responseId, out var actualId) && actualId != requestId)
        {
            throw new TdxQuantException($"TdxQuant {method} 响应 id 不匹配", method);
        }

        if (!TryGetProperty(result, "ErrorId", out var errorElement))
        {
            throw new TdxQuantException($"TdxQuant {method} 响应缺少 ErrorId", method);
        }

        var errorId = ReadString(errorElement);
        if (errorId != "0")
        {
            var message = ReadResultString(result, "ErrorMsg")
                ?? ReadResultString(result, "ErrorMessage")
                ?? ReadResultString(result, "Message")
                ?? ReadResultString(result, "Msg")
                ?? "未知错误";
            throw new TdxQuantException($"TdxQuant {method} 失败（ErrorId={errorId}）：{message}", method, errorId);
        }

        TryGetProperty(result, "Value", out var value);
        var clonedValue = value.ValueKind == JsonValueKind.Undefined ? default : value.Clone();
        return new TdxRpcResult(errorId, result.Clone(), clonedValue);
    }

    /// <summary>解析 Value[code] 实时快照字典，键匹配不区分大小写。</summary>
    private IReadOnlyDictionary<string, TdxMarketSnapshot> ParseMarketSnapshots(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new TdxQuantException(
                "get_market_snapshot_batch 的 Value 必须是股票代码字典",
                "get_market_snapshot_batch");
        }

        var snapshots = new Dictionary<string, TdxMarketSnapshot>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in value.EnumerateObject())
        {
            if (property.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            {
                continue;
            }
            var snapshot = Deserialize<TdxMarketSnapshot>(property.Value, "get_market_snapshot_batch");
            if (!string.IsNullOrWhiteSpace(snapshot.ErrorId) && snapshot.ErrorId != "0")
            {
                throw new TdxQuantException(
                    $"{property.Name} 快照返回 ErrorId={snapshot.ErrorId}",
                    "get_market_snapshot_batch",
                    snapshot.ErrorId);
            }
            snapshots[property.Name] = snapshot;
        }
        return snapshots;
    }

    /// <summary>解析 Value[code] 行情字典，键匹配不区分大小写。</summary>
    private IReadOnlyDictionary<string, TdxMarketDataSeries> ParseMarketData(JsonElement value)
    {
        var result = new Dictionary<string, TdxMarketDataSeries>(StringComparer.OrdinalIgnoreCase);
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return result;
        }
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new TdxQuantException("get_market_data 的 Value 必须是股票代码字典", "get_market_data");
        }

        foreach (var property in value.EnumerateObject())
        {
            result[property.Name] = Deserialize<TdxMarketDataSeries>(property.Value, "get_market_data");
        }
        return result;
    }

    /// <summary>兼容直接数字、account_id 对象或单元素数组的账号返回。</summary>
    private static int ParseAccountId(TdxRpcResult result)
    {
        var value = result.Value;
        if (value.ValueKind == JsonValueKind.Array && value.GetArrayLength() == 1)
        {
            value = value[0];
        }
        if (TryReadInt32(value, out var directId) && directId > 0)
        {
            return directId;
        }

        if (value.ValueKind == JsonValueKind.Object && TryGetProperty(value, "account_id", out var accountId)
            && TryReadInt32(accountId, out var objectId) && objectId > 0)
        {
            return objectId;
        }
        if (TryGetProperty(result.RawResult, "account_id", out var rawAccountId)
            && TryReadInt32(rawAccountId, out var rawId) && rawId > 0)
        {
            return rawId;
        }

        throw new TdxQuantException("stock_account 未返回有效 account_id", "stock_account", result.ErrorId);
    }

    /// <summary>解析官方 result.Value/Wtbh/Msg 同级的下单结果，也兼容 Value 内嵌对象。</summary>
    private static TdxOrderStockResult ParseOrderStockResult(TdxRpcResult result)
    {
        int status;
        if (TryReadInt32(result.Value, out var directStatus))
        {
            status = directStatus;
        }
        else if (result.Value.ValueKind == JsonValueKind.Object
                 && TryGetProperty(result.Value, "Value", out var nestedStatus)
                 && TryReadInt32(nestedStatus, out status))
        {
            // 状态已从 Value 对象读取。
        }
        else
        {
            throw new TdxQuantException("order_stock 未返回数值 Value", "order_stock", result.ErrorId);
        }

        return new TdxOrderStockResult
        {
            Value = status,
            Wtbh = ReadValueThenResultString(result, "Wtbh") ?? string.Empty,
            Msg = ReadValueThenResultString(result, "Msg") ?? string.Empty
        };
    }

    /// <summary>选择资金对象，兼容 Value 为对象、数组或直接字段位于 result 的情况。</summary>
    private static JsonElement SelectAssetValue(TdxRpcResult result)
    {
        var value = result.Value;
        if (value.ValueKind == JsonValueKind.Array && value.GetArrayLength() > 0)
        {
            value = value[0];
        }
        if (value.ValueKind == JsonValueKind.Object && TryGetProperty(value, "Cash", out _))
        {
            return value;
        }
        if (value.ValueKind == JsonValueKind.Object && TryGetProperty(value, "asset", out var asset))
        {
            return asset;
        }
        if (TryGetProperty(result.RawResult, "Cash", out _))
        {
            return result.RawResult;
        }

        throw new TdxQuantException("query_stock_asset 未返回 Cash/Asset 资金对象", "query_stock_asset");
    }

    /// <summary>反序列化数组、单对象或字典值列表。</summary>
    private IReadOnlyList<T> DeserializeList<T>(
        JsonElement value,
        string itemProperty,
        string collectionProperty,
        string method)
    {
        if (value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return Array.Empty<T>();
        }
        if (value.ValueKind == JsonValueKind.Array)
        {
            return value.EnumerateArray().Select(item => Deserialize<T>(item, method)).ToList();
        }
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new TdxQuantException($"{method} 的 Value 不是对象或数组", method);
        }
        if (TryGetProperty(value, itemProperty, out _))
        {
            return new[] { Deserialize<T>(value, method) };
        }
        if (TryGetProperty(value, collectionProperty, out var collection)
            || TryGetProperty(value, "data", out collection)
            || TryGetProperty(value, "list", out collection))
        {
            return DeserializeList<T>(collection, itemProperty, collectionProperty, method);
        }

        return value.EnumerateObject()
            .Where(property => property.Value.ValueKind == JsonValueKind.Object)
            .Select(property => Deserialize<T>(property.Value, method))
            .ToList();
    }

    /// <summary>反序列化单个值并附加方法上下文。</summary>
    private T Deserialize<T>(JsonElement value, string method)
    {
        try
        {
            return value.Deserialize<T>(_jsonOptions)
                ?? throw new TdxQuantException($"TdxQuant {method} 返回了空对象", method);
        }
        catch (JsonException ex)
        {
            throw new TdxQuantException($"TdxQuant {method} 返回字段格式无效：{ex.Message}", method, innerException: ex);
        }
    }

    /// <summary>查找属性，大小写不敏感。</summary>
    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        value = default;
        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }
        return false;
    }

    /// <summary>读取数字或数字字符串的 Int32。</summary>
    private static bool TryReadInt32(JsonElement value, out int result)
    {
        result = default;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out result))
        {
            return true;
        }
        return value.ValueKind == JsonValueKind.String
            && int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
    }

    /// <summary>读取数字或数字字符串的 Int64。</summary>
    private static bool TryReadInt64(JsonElement value, out long result)
    {
        result = default;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out result))
        {
            return true;
        }
        return value.ValueKind == JsonValueKind.String
            && long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out result);
    }

    /// <summary>将字符串或标量值转换为字符串。</summary>
    private static string ReadString(JsonElement value)
    {
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString()?.Trim() ?? string.Empty,
            JsonValueKind.Number => value.GetRawText(),
            _ => string.Empty
        };
    }

    /// <summary>从 result 读取字符串属性。</summary>
    private static string? ReadResultString(JsonElement result, string name)
    {
        return TryGetProperty(result, name, out var value) ? ReadString(value) : null;
    }

    /// <summary>优先从 Value 对象读取，再回退到 result 同级字段。</summary>
    private static string? ReadValueThenResultString(TdxRpcResult result, string name)
    {
        if (TryGetProperty(result.Value, name, out var value))
        {
            return ReadString(value);
        }
        return ReadResultString(result.RawResult, name);
    }

    /// <summary>限制错误正文长度，避免异常和日志过大。</summary>
    private static string Abbreviate(string body)
    {
        var text = body.Trim();
        return text.Length <= 500 ? text : text[..500];
    }

    /// <summary>RPC 请求体，字段名严格使用官方协议。</summary>
    private sealed class TdxQuantRequest
    {
        [JsonPropertyName("id")]
        public long Id { get; init; }

        [JsonPropertyName("method")]
        public string Method { get; init; } = string.Empty;

        [JsonPropertyName("params")]
        public object Params { get; init; } = new();
    }

    /// <summary>已检查 ErrorId 的原始结果。</summary>
    private sealed record TdxRpcResult(string ErrorId, JsonElement RawResult, JsonElement Value);

    /// <summary>允许服务端把字符串字段序列化为数字标量。</summary>
    private sealed class TdxFlexibleStringConverter : JsonConverter<string>
    {
        /// <summary>读取字符串或数字，不擅自转换复杂对象。</summary>
        public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            return reader.TokenType switch
            {
                JsonTokenType.String => reader.GetString(),
                JsonTokenType.Number => ReadNumber(ref reader),
                JsonTokenType.True => "true",
                JsonTokenType.False => "false",
                _ => throw new JsonException($"无法把 {reader.TokenType} 读取为字符串")
            };
        }

        /// <summary>保留数字原始文本，避免长委托号或时间戳损失精度。</summary>
        private static string ReadNumber(ref Utf8JsonReader reader)
        {
            using var document = JsonDocument.ParseValue(ref reader);
            return document.RootElement.GetRawText();
        }

        /// <summary>按普通 JSON 字符串写出。</summary>
        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
            => writer.WriteStringValue(value);
    }
}
