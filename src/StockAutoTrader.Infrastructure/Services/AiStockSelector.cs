using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace StockAutoTrader.Infrastructure.Services;

/// <summary>
/// AI 选股服务，仅返回已配置远程接口提供的真实选股结果。
/// </summary>
public class AiStockSelector
{
    private static readonly HashSet<string> SupportedMarkets =
        new(StringComparer.OrdinalIgnoreCase) { "all", "sh", "sz", "cyb", "kcb" };

    private readonly ServiceSettings _settings;
    private readonly HttpClient _httpClient;

    /// <summary>
    /// AI 选股结果项。
    /// </summary>
    public class StockResult
    {
        public string StockCode { get; set; } = string.Empty;
        public string StockName { get; set; } = string.Empty;
    }

    /// <summary>
    /// 使用生产环境默认 HTTP 客户端创建选股服务。
    /// </summary>
    public AiStockSelector(ServiceSettings settings)
        : this(settings, new HttpClient { Timeout = TimeSpan.FromSeconds(30) })
    {
    }

    /// <summary>
    /// 使用调用方提供的 HTTP 客户端创建选股服务，便于复用连接和测试。
    /// </summary>
    public AiStockSelector(ServiceSettings settings, HttpClient httpClient)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    /// <summary>
    /// 调用远程 AI 接口选股，并校验、规范化和限制返回结果。
    /// </summary>
    /// <param name="condition">选股条件（自然语言描述或公式）。</param>
    /// <param name="market">市场筛选：all / sh / sz / cyb / kcb。</param>
    /// <param name="maxCount">返回最大数量，必须大于零。</param>
    /// <param name="cancellationToken">取消令牌。</param>
    public async Task<List<StockResult>> SelectAsync(
        string condition,
        string market = "all",
        int maxCount = 50,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(condition))
        {
            throw new ArgumentException("选股条件不能为空。", nameof(condition));
        }

        if (maxCount <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCount), "返回数量必须大于零。");
        }

        var normalizedMarket = NormalizeMarket(market);
        var apiUri = GetApiUri();
        cancellationToken.ThrowIfCancellationRequested();
        var remoteResults = await CallRemoteApiAsync(
            condition.Trim(),
            normalizedMarket,
            maxCount,
            apiUri,
            cancellationToken).ConfigureAwait(false);
        return FilterResults(remoteResults, normalizedMarket, maxCount);
    }

    /// <summary>
    /// 校验市场参数并统一为小写。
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
    /// 校验远程接口配置，只允许绝对 HTTP/HTTPS 地址。
    /// </summary>
    private Uri GetApiUri()
    {
        var configuredUrl = _settings.AiStockApiUrl;
        if (string.IsNullOrWhiteSpace(configuredUrl))
        {
            throw new InvalidOperationException("未配置 AiStockApiUrl，无法执行真实 AI 选股。");
        }

        if (!Uri.TryCreate(configuredUrl.Trim(), UriKind.Absolute, out var apiUri) ||
            (apiUri.Scheme != Uri.UriSchemeHttp && apiUri.Scheme != Uri.UriSchemeHttps) ||
            string.IsNullOrWhiteSpace(apiUri.Host))
        {
            throw new InvalidOperationException(
                $"AiStockApiUrl 不是有效的绝对 HTTP/HTTPS 地址：{configuredUrl}");
        }

        return apiUri;
    }

    /// <summary>
    /// 发送真实远程请求并解析响应，不在失败时生成本地替代结果。
    /// </summary>
    private async Task<List<StockResult>> CallRemoteApiAsync(
        string condition,
        string market,
        int maxCount,
        Uri apiUri,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, apiUri);
        var payload = JsonSerializer.Serialize(new { condition, market, maxCount });
        request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
        if (!string.IsNullOrWhiteSpace(_settings.AiStockApiKey))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue(
                "Bearer",
                _settings.AiStockApiKey.Trim());
        }

        using var response = await SendAsync(request, apiUri, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"AI 选股接口 {apiUri} 返回 HTTP {(int)response.StatusCode} " +
                $"({response.ReasonPhrase})。");
        }

        var responseJson = await ReadResponseAsync(response, apiUri, cancellationToken)
            .ConfigureAwait(false);
        return ParseApiResponse(responseJson, apiUri);
    }

    /// <summary>
    /// 发送请求并为网络或超时错误补充接口上下文。
    /// </summary>
    private async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        Uri apiUri,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _httpClient.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is HttpRequestException or IOException or OperationCanceledException)
        {
            throw new HttpRequestException($"调用 AI 选股接口 {apiUri} 失败或超时。", exception);
        }
    }

    /// <summary>
    /// 读取响应正文并为读取错误补充接口上下文。
    /// </summary>
    private static async Task<string> ReadResponseAsync(
        HttpResponseMessage response,
        Uri apiUri,
        CancellationToken cancellationToken)
    {
        try
        {
            return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is HttpRequestException or IOException or OperationCanceledException)
        {
            throw new HttpRequestException($"读取 AI 选股接口 {apiUri} 的响应失败或超时。", exception);
        }
    }

    /// <summary>
    /// 解析 codes、stocks 或 data.codes 响应结构，契约错误明确抛出。
    /// </summary>
    private static List<StockResult> ParseApiResponse(string json, Uri apiUri)
    {
        using var document = ParseJson(json, apiUri);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw CreateJsonError(apiUri, "根节点必须是对象。");
        }

        if (root.TryGetProperty("codes", out var codes))
        {
            return ParseCodes(codes, apiUri);
        }

        if (root.TryGetProperty("stocks", out var stocks))
        {
            return ParseStocks(stocks, apiUri);
        }

        if (root.TryGetProperty("data", out var data) &&
            data.ValueKind == JsonValueKind.Object &&
            data.TryGetProperty("codes", out var nestedCodes))
        {
            return ParseCodes(nestedCodes, apiUri);
        }

        throw CreateJsonError(apiUri, "缺少 codes、stocks 或 data.codes 数组。");
    }

    /// <summary>
    /// 解析 JSON 文档并保留原始解析异常。
    /// </summary>
    private static JsonDocument ParseJson(string json, Uri apiUri)
    {
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException exception)
        {
            throw CreateJsonError(apiUri, "正文不是有效 JSON。", exception);
        }
    }

    /// <summary>
    /// 解析纯代码数组，跳过非字符串和空白项。
    /// </summary>
    private static List<StockResult> ParseCodes(JsonElement codes, Uri apiUri)
    {
        EnsureArray(codes, apiUri, "codes");
        var results = new List<StockResult>();
        foreach (var item in codes.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var code = item.GetString();
            if (!string.IsNullOrWhiteSpace(code))
            {
                results.Add(new StockResult { StockCode = code });
            }
        }

        return results;
    }

    /// <summary>
    /// 解析包含 code/name 的对象数组，跳过缺少有效代码的项。
    /// </summary>
    private static List<StockResult> ParseStocks(JsonElement stocks, Uri apiUri)
    {
        EnsureArray(stocks, apiUri, "stocks");
        var results = new List<StockResult>();
        foreach (var item in stocks.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object ||
                !item.TryGetProperty("code", out var codeElement) ||
                codeElement.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var code = codeElement.GetString();
            if (string.IsNullOrWhiteSpace(code))
            {
                continue;
            }

            var name = item.TryGetProperty("name", out var nameElement) &&
                nameElement.ValueKind == JsonValueKind.String
                ? nameElement.GetString() ?? string.Empty
                : string.Empty;
            results.Add(new StockResult { StockCode = code, StockName = name });
        }

        return results;
    }

    /// <summary>
    /// 确认响应字段类型符合数组约定。
    /// </summary>
    private static void EnsureArray(JsonElement element, Uri apiUri, string field)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            throw CreateJsonError(apiUri, $"{field} 必须是数组。");
        }
    }

    /// <summary>
    /// 过滤无效代码、按市场筛选、去重并应用最大返回数量。
    /// </summary>
    private static List<StockResult> FilterResults(
        IEnumerable<StockResult> source,
        string market,
        int maxCount)
    {
        var results = new List<StockResult>();
        var seenCodes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in source)
        {
            var code = NormalizeCode(item.StockCode);
            if (code.Length == 0 || !IsInMarket(code, market) || !seenCodes.Add(code))
            {
                continue;
            }

            results.Add(new StockResult { StockCode = code, StockName = item.StockName.Trim() });
            if (results.Count >= maxCount)
            {
                break;
            }
        }

        return results;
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

    /// <summary>
    /// 创建带接口地址的 JSON 契约异常。
    /// </summary>
    private static InvalidDataException CreateJsonError(
        Uri apiUri,
        string detail,
        Exception? innerException = null)
    {
        return new InvalidDataException(
            $"AI 选股接口 {apiUri} 返回的 JSON 无效：{detail}",
            innerException);
    }
}
