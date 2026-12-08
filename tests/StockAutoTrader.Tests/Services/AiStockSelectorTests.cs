using System.Net;
using System.Text;
using System.Text.Json;
using StockAutoTrader.Infrastructure.Services;
using Xunit;

namespace StockAutoTrader.Tests.Services;

/// <summary>
/// AI 选股服务的参数校验、远程响应与取消行为测试。
/// </summary>
public class AiStockSelectorTests
{
    private const string ApiUrl = "https://ai.example.com/select";

    /// <summary>
    /// 验证未配置远程接口时明确失败，绝不返回示例股票。
    /// </summary>
    [Fact]
    public async Task SelectAsync_MissingApiUrl_ThrowsInvalidOperationException()
    {
        var selector = new AiStockSelector(new ServiceSettings());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => selector.SelectAsync("市盈率小于20"));

        Assert.Contains("AiStockApiUrl", exception.Message);
    }

    /// <summary>
    /// 验证空白选股条件会被拒绝。
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task SelectAsync_InvalidCondition_ThrowsArgumentException(string? condition)
    {
        var selector = new AiStockSelector(new ServiceSettings());

        await Assert.ThrowsAsync<ArgumentException>(
            () => selector.SelectAsync(condition!));
    }

    /// <summary>
    /// 验证返回数量必须为正数。
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task SelectAsync_InvalidMaxCount_ThrowsArgumentOutOfRangeException(int maxCount)
    {
        var selector = new AiStockSelector(new ServiceSettings());

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => selector.SelectAsync("市盈率小于20", maxCount: maxCount));
    }

    /// <summary>
    /// 验证市场参数仅接受明确支持的值。
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("bj")]
    public async Task SelectAsync_InvalidMarket_ThrowsArgumentException(string? market)
    {
        var selector = new AiStockSelector(new ServiceSettings());

        await Assert.ThrowsAsync<ArgumentException>(
            () => selector.SelectAsync("市盈率小于20", market!));
    }

    /// <summary>
    /// 验证 API 地址必须是绝对 HTTP 或 HTTPS 地址，且不会发出请求。
    /// </summary>
    [Theory]
    [InlineData("relative/select")]
    [InlineData("ftp://example.com/select")]
    [InlineData("https://")]
    public async Task SelectAsync_InvalidApiUrl_ThrowsInvalidOperationException(string apiUrl)
    {
        var handler = CreateHandler("{\"codes\":[]}");
        var selector = CreateSelector(handler, apiUrl);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => selector.SelectAsync("市盈率小于20"));

        Assert.Contains("AiStockApiUrl", exception.Message);
        Assert.Equal(0, handler.RequestCount);
    }

    /// <summary>
    /// 验证支持顶层 codes、data.codes 和 stocks 三种真实响应结构。
    /// </summary>
    [Theory]
    [InlineData("{\"codes\":[\"SH600519\",\"000001.SZ\"]}", "600519,000001")]
    [InlineData("{\"data\":{\"codes\":[\"600519.SH\",\"SZ000001\"]}}", "600519,000001")]
    [InlineData("{\"stocks\":[{\"code\":\"600519\",\"name\":\"贵州茅台\"},{\"code\":\"000001\",\"name\":\"平安银行\"}]}", "600519,000001")]
    public async Task SelectAsync_SupportedJsonShapes_ReturnsRemoteResults(
        string responseJson,
        string expectedCodes)
    {
        var handler = CreateHandler(responseJson);
        var selector = CreateSelector(handler);

        var results = await selector.SelectAsync("  市盈率小于20  ", " ALL ", 50);

        Assert.Equal(expectedCodes.Split(','), results.Select(result => result.StockCode));
        using var payload = JsonDocument.Parse(handler.LastPayload!);
        Assert.Equal("市盈率小于20", payload.RootElement.GetProperty("condition").GetString());
        Assert.Equal("all", payload.RootElement.GetProperty("market").GetString());
        Assert.Equal(50, payload.RootElement.GetProperty("maxCount").GetInt32());
    }

    /// <summary>
    /// 验证股票名称、代码规范化、无效项过滤、去重和数量限制均在本地执行。
    /// </summary>
    [Fact]
    public async Task SelectAsync_StocksResponse_NormalizesFiltersDeduplicatesAndLimits()
    {
        const string responseJson = "{\"stocks\":[" +
            "{\"code\":\"SH600519\",\"name\":\" 贵州茅台 \"}," +
            "{\"code\":\"600519.SH\",\"name\":\"重复项\"}," +
            "{\"code\":\"bad\",\"name\":\"无效项\"}," +
            "{\"code\":\"000001.SZ\",\"name\":\"平安银行\"}," +
            "{\"code\":\"300750\",\"name\":\"宁德时代\"}]}";
        var selector = CreateSelector(CreateHandler(responseJson));

        var results = await selector.SelectAsync("成长股", maxCount: 2);

        Assert.Equal(2, results.Count);
        Assert.Equal("600519", results[0].StockCode);
        Assert.Equal("贵州茅台", results[0].StockName);
        Assert.Equal("000001", results[1].StockCode);
        Assert.Equal("平安银行", results[1].StockName);
    }

    /// <summary>
    /// 验证即使远程服务未过滤，本地仍按所选市场筛选真实结果。
    /// </summary>
    [Theory]
    [InlineData("all", "600000,688001,000001,300750,301001")]
    [InlineData("sh", "600000,688001")]
    [InlineData("sz", "000001,300750,301001")]
    [InlineData("cyb", "300750,301001")]
    [InlineData("kcb", "688001")]
    public async Task SelectAsync_RemoteResults_FiltersByMarket(string market, string expectedCodes)
    {
        const string responseJson = "{\"codes\":[\"600000\",\"688001\",\"000001\",\"300750\",\"301001\",\"123\"]}";
        var selector = CreateSelector(CreateHandler(responseJson));

        var results = await selector.SelectAsync("成长股", market);

        Assert.Equal(expectedCodes.Split(','), results.Select(result => result.StockCode));
    }

    /// <summary>
    /// 验证合法空结果原样返回，不用示例数据填充。
    /// </summary>
    [Fact]
    public async Task SelectAsync_EmptyRemoteResult_ReturnsEmptyList()
    {
        var selector = CreateSelector(CreateHandler("{\"codes\":[]}"));

        var results = await selector.SelectAsync("没有匹配股票的条件");

        Assert.Empty(results);
    }

    /// <summary>
    /// 验证非成功 HTTP 状态包含接口地址和状态码上下文。
    /// </summary>
    [Fact]
    public async Task SelectAsync_HttpError_ThrowsWithRequestContext()
    {
        var handler = new StubHttpMessageHandler(
            (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            {
                Content = new StringContent("temporarily unavailable")
            }));
        var selector = CreateSelector(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => selector.SelectAsync("成长股"));

        Assert.Contains("503", exception.Message);
        Assert.Contains(ApiUrl, exception.Message);
        Assert.Contains("AI", exception.Message);
    }

    /// <summary>
    /// 验证网络异常保留内部原因并补充接口上下文。
    /// </summary>
    [Fact]
    public async Task SelectAsync_NetworkError_ThrowsWithRequestContext()
    {
        var handler = new StubHttpMessageHandler(
            (_, _) => Task.FromException<HttpResponseMessage>(new HttpRequestException("network down")));
        var selector = CreateSelector(handler);

        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => selector.SelectAsync("成长股"));

        Assert.Contains(ApiUrl, exception.Message);
        Assert.Equal("network down", exception.InnerException?.Message);
    }

    /// <summary>
    /// 验证损坏 JSON 和不符合约定的 JSON 均不会静默变成空结果。
    /// </summary>
    [Theory]
    [InlineData("not-json")]
    [InlineData("{\"unexpected\":[]}")]
    public async Task SelectAsync_InvalidJson_ThrowsWithResponseContext(string responseJson)
    {
        var selector = CreateSelector(CreateHandler(responseJson));

        var exception = await Assert.ThrowsAsync<InvalidDataException>(
            () => selector.SelectAsync("成长股"));

        Assert.Contains(ApiUrl, exception.Message);
        Assert.Contains("JSON", exception.Message);
    }

    /// <summary>
    /// 验证取消令牌传入 HTTP 管道，取消不会包装成其他远程错误。
    /// </summary>
    [Fact]
    public async Task SelectAsync_CancellationRequested_PropagatesCancellation()
    {
        var handler = new StubHttpMessageHandler(async (_, cancellationToken) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            throw new InvalidOperationException("取消后不应到达这里");
        });
        var selector = CreateSelector(handler);
        using var cancellation = new CancellationTokenSource();

        var pending = selector.SelectAsync("成长股", cancellationToken: cancellation.Token);
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.Equal(1, handler.RequestCount);
    }

    /// <summary>
    /// 使用指定响应处理器创建可测试的选股服务。
    /// </summary>
    private static AiStockSelector CreateSelector(
        HttpMessageHandler handler,
        string apiUrl = ApiUrl)
    {
        return new AiStockSelector(
            new ServiceSettings { AiStockApiUrl = apiUrl },
            new HttpClient(handler));
    }

    /// <summary>
    /// 创建固定 JSON 响应处理器。
    /// </summary>
    private static StubHttpMessageHandler CreateHandler(string responseJson)
    {
        return new StubHttpMessageHandler(
            (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            }));
    }

    /// <summary>
    /// 可编程 HTTP 处理器，同时记录请求正文用于验证真实出站参数。
    /// </summary>
    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _handler;

        public StubHttpMessageHandler(
            Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        public int RequestCount { get; private set; }

        public string? LastPayload { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestCount++;
            if (request.Content != null)
            {
                LastPayload = await request.Content.ReadAsStringAsync(cancellationToken);
            }

            return await _handler(request, cancellationToken);
        }
    }
}
