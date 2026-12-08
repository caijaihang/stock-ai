using System.Globalization;
using Microsoft.EntityFrameworkCore;
using StockAutoTrader.Core.Entities;
using StockAutoTrader.Core.Enums;
using StockAutoTrader.Core.Interfaces;
using StockAutoTrader.Infrastructure.Data;

namespace StockAutoTrader.Infrastructure.Services;

/// <summary>
/// TdxQuant 真实交易执行器。下单受理不等于成交；真实状态以 query_stock_orders 为准。
/// 仅持久化真实委托；成交通过 query_history_trade 查询，不更新本地模拟现金或模拟持仓。
/// </summary>
public sealed class TdxQuantTradeExecutor : ITradeExecutor, IDisposable
{
    private const string LocalOrderPrefix = "TDXLOCAL-";
    private readonly TdxQuantClient _client;
    private readonly ServiceSettings _settings;
    private readonly IOrderManager _orderManager;
    private readonly IDbContextFactory<TradingDbContext> _contextFactory;
    private readonly ILoggerService _logger;
    private readonly INotificationService _notificationService;
    private readonly Func<Order, CancellationToken, Task<bool>>? _confirmOrder;
    private readonly SemaphoreSlim _accountLock = new(1, 1);
    private readonly SemaphoreSlim _submitLock = new(1, 1);
    private int _accountId;

    /// <summary>从应用设置创建真实执行器。</summary>
    public TdxQuantTradeExecutor(
        ServiceSettings settings,
        IOrderManager orderManager,
        IDbContextFactory<TradingDbContext> contextFactory,
        ILoggerService logger,
        INotificationService notificationService,
        Func<Order, CancellationToken, Task<bool>>? confirmOrder = null)
        : this(new TdxQuantClient(settings), settings, orderManager, contextFactory, logger, notificationService, confirmOrder)
    {
    }

    /// <summary>使用指定客户端创建真实执行器；确认回调返回 true 才会发单。</summary>
    public TdxQuantTradeExecutor(
        TdxQuantClient client,
        ServiceSettings settings,
        IOrderManager orderManager,
        IDbContextFactory<TradingDbContext> contextFactory,
        ILoggerService logger,
        INotificationService notificationService,
        Func<Order, CancellationToken, Task<bool>>? confirmOrder = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _orderManager = orderManager ?? throw new ArgumentNullException(nameof(orderManager));
        _contextFactory = contextFactory ?? throw new ArgumentNullException(nameof(contextFactory));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _notificationService = notificationService ?? throw new ArgumentNullException(nameof(notificationService));
        _confirmOrder = confirmOrder;
    }

    /// <inheritdoc />
    public string Name => "TdxQuantTradeExecutor";

    /// <inheritdoc />
    public bool IsSimulated => false;

    /// <summary>提交真实买入委托。</summary>
    public Task<Order> BuyAsync(
        string stockCode,
        string stockName,
        int quantity,
        decimal price,
        OrderType orderType,
        CancellationToken cancellationToken = default)
        => PlaceOrderAsync(stockCode, stockName, quantity, price, orderType, OrderSide.Buy, cancellationToken);

    /// <summary>提交真实卖出委托；可用持仓由券商端校验，不依赖本地模拟持仓。</summary>
    public Task<Order> SellAsync(
        string stockCode,
        string stockName,
        int quantity,
        decimal price,
        OrderType orderType,
        CancellationToken cancellationToken = default)
        => PlaceOrderAsync(stockCode, stockName, quantity, price, orderType, OrderSide.Sell, cancellationToken);

    /// <summary>发送真实撤单；返回 true 表示请求已受理，本地状态先置为撤单中。</summary>
    public async Task<bool> CancelOrderAsync(string orderId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(orderId))
        {
            return false;
        }
        var order = await _orderManager.GetOrderAsync(orderId, cancellationToken).ConfigureAwait(false);
        order ??= await FindRemoteOrderAsync(orderId, cancellationToken).ConfigureAwait(false);
        if (order == null || !CanCancel(order.Status))
        {
            return false;
        }

        var externalOrderId = GetExternalOrderId(order);
        if (string.IsNullOrWhiteSpace(externalOrderId))
        {
            _logger.Warning("该委托尚无 TdxQuant Wtbh，不能撤单", "TdxQuant", order.StockCode);
            return false;
        }

        var accountId = await GetAccountIdAsync(cancellationToken).ConfigureAwait(false);
        await _client.CancelOrderStockAsync(accountId, order.StockCode, externalOrderId, cancellationToken)
            .ConfigureAwait(false);
        order.Status = OrderStatus.Cancelling;
        order.Remark = AppendRemark(order.Remark, "撤单请求已受理，等待 query_stock_orders 确认");
        await _orderManager.UpdateOrderAsync(order, CancellationToken.None).ConfigureAwait(false);
        _logger.Order(order.StockCode, $"TdxQuant 撤单请求已受理：{externalOrderId}");
        return true;
    }

    /// <summary>直接返回 TQ 真实资金，不读取或覆盖本地模拟账户。</summary>
    public async Task<Account> QueryAccountAsync(CancellationToken cancellationToken = default)
    {
        var accountId = await GetAccountIdAsync(cancellationToken).ConfigureAwait(false);
        var asset = await _client.QueryStockAssetAsync(accountId, cancellationToken).ConfigureAwait(false);
        return new Account
        {
            AccountName = "TdxQuant 真实账户",
            // Core 暂时没有 Balance 字段，保留原值但不把它用于虚假盈亏计算。
            InitialCapital = asset.Balance,
            AvailableCash = asset.Cash,
            TotalMarketValue = asset.MarketValue,
            TotalAssets = asset.Asset,
            TotalPnl = 0m,
            TotalPnlPercent = 0m,
            UpdatedAt = DateTime.Now
        };
    }

    /// <summary>直接返回 TQ 真实持仓；接口未提供的现价、市值和盈亏保持 0。</summary>
    public async Task<IReadOnlyList<Position>> QueryPositionsAsync(CancellationToken cancellationToken = default)
    {
        var accountId = await GetAccountIdAsync(cancellationToken).ConfigureAwait(false);
        var positions = await _client.QueryStockPositionsAsync(accountId, cancellationToken).ConfigureAwait(false);
        return positions.Select(position => new Position
        {
            StockCode = TdxQuantSymbol.ToDisplayCode(position.Code),
            TotalQuantity = position.TotalVol,
            AvailableQuantity = position.CanUseVol,
            AverageCost = position.Cbj,
            CurrentPrice = 0m,
            MarketValue = 0m,
            UnrealizedPnl = 0m,
            UnrealizedPnlPercent = 0m,
            LastBuyDate = DateTime.MinValue,
            UpdatedAt = DateTime.Now
        }).ToList();
    }

    /// <summary>查询并持久化真实委托；累计成交字段只用于委托状态，不生成伪逐笔成交。</summary>
    public async Task<IReadOnlyList<Order>> QueryOrdersAsync(CancellationToken cancellationToken = default)
    {
        var accountId = await GetAccountIdAsync(cancellationToken).ConfigureAwait(false);
        var remoteOrders = await _client.QueryStockOrdersAsync(accountId, cancellationToken).ConfigureAwait(false);
        var tradeOrders = remoteOrders.Where(order => order.BSFlag.Trim() != "-1").ToList();
        if (tradeOrders.Any(order => string.IsNullOrWhiteSpace(order.Wtbh)))
        {
            throw new TdxQuantException("query_stock_orders 返回了缺少 Wtbh 的委托", "query_stock_orders");
        }
        return await SynchronizeOrdersAsync(tradeOrders, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 查询当前持仓及当日委托涉及证券的真实历史成交。
    /// 官方 query_history_trade 必须逐只查询，未提供委托编号和费用的字段保持未知。
    /// </summary>
    public async Task<IReadOnlyList<Trade>> QueryTradesAsync(CancellationToken cancellationToken = default)
    {
        var accountId = await GetAccountIdAsync(cancellationToken).ConfigureAwait(false);
        var orders = await QueryOrdersAsync(cancellationToken).ConfigureAwait(false);
        var positions = await QueryPositionsAsync(cancellationToken).ConfigureAwait(false);
        var codes = orders.Select(order => order.StockCode)
            .Concat(positions.Select(position => position.StockCode))
            .Where(code => !string.IsNullOrWhiteSpace(code))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var trades = new List<Trade>();
        foreach (var code in codes)
        {
            var history = await _client.QueryHistoryTradesAsync(accountId, code, cancellationToken)
                .ConfigureAwait(false);
            trades.AddRange(history.Select((item, index) => CreateHistoryTrade(item, index)));
        }
        return trades.OrderByDescending(trade => trade.TradeTime).ToList();
    }

    /// <summary>按官方真实成交字段创建界面记录，不用本地同步时间冒充成交时间。</summary>
    private static Trade CreateHistoryTrade(TdxHistoryTrade item, int index)
    {
        if (string.IsNullOrWhiteSpace(item.Code) || item.CjVol <= 0 || item.CjPrice <= 0)
            throw new TdxQuantException("query_history_trade 返回了无效证券代码、价格或数量", "query_history_trade");
        var code = TdxQuantSymbol.ToDisplayCode(item.Code);
        return new Trade
        {
            TradeId = $"TDXH:{item.Date}:{item.Time}:{code}:{index}",
            OrderId = string.Empty,
            StockCode = code,
            StockName = item.Name,
            Side = ParseSide(item.BSFlag, item.Code),
            Quantity = item.CjVol,
            Price = item.CjPrice,
            Amount = item.CjPrice * item.CjVol,
            Commission = 0m,
            StampTax = 0m,
            TransferFee = 0m,
            TradeTime = TdxQuantTimeParser.Parse(item.Date, item.Time),
            Remark = "TdxQuant query_history_trade 真实成交；官方未提供委托编号及费用"
        };
    }

    /// <summary>释放客户端和同步原语。</summary>
    public void Dispose()
    {
        _client.Dispose();
        _accountLock.Dispose();
        _submitLock.Dispose();
    }

    /// <summary>执行确认、落本地待报记录、发送委托并保存真实受理结果。</summary>
    private async Task<Order> PlaceOrderAsync(
        string stockCode,
        string stockName,
        int quantity,
        decimal price,
        OrderType orderType,
        OrderSide side,
        CancellationToken cancellationToken)
    {
        ValidateOrder(stockCode, quantity, price, orderType);
        var order = CreateLocalOrder(stockCode, stockName, quantity, price, orderType, side);
        await _submitLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!await ConfirmOrderAsync(order, cancellationToken).ConfigureAwait(false))
            {
                order.Status = OrderStatus.Rejected;
                order.Remark = "用户取消确认，委托未发送至 TdxQuant";
                await _orderManager.CreateOrderAsync(order, cancellationToken).ConfigureAwait(false);
                return order;
            }

            await _orderManager.CreateOrderAsync(order, cancellationToken).ConfigureAwait(false);
            return await SendOrderAsync(order, side, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _submitLock.Release();
        }
    }

    /// <summary>发送委托；超时等不确定结果保持待处理并禁止调用方盲目重试。</summary>
    private async Task<Order> SendOrderAsync(Order order, OrderSide side, CancellationToken cancellationToken)
    {
        TdxOrderStockResult result;
        try
        {
            var accountId = await GetAccountIdAsync(cancellationToken).ConfigureAwait(false);
            result = await _client.OrderStockAsync(
                accountId,
                order.StockCode,
                side == OrderSide.Buy ? 0 : 1,
                order.Quantity,
                GetPriceType(order.OrderType),
                order.Price,
                _settings.TdxQuantOrderNotify,
                cancellationToken).ConfigureAwait(false);
            ApplySubmissionResult(order, result);
            await _orderManager.UpdateOrderAsync(order, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            order.Status = OrderStatus.Pending;
            order.Remark = AppendRemark(order.Remark, "下单结果未知，禁止自动重试；请先查询 TdxQuant 真实委托");
            await _orderManager.UpdateOrderAsync(order, CancellationToken.None).ConfigureAwait(false);
            _logger.Error("TdxQuant 下单结果未知，请人工核对真实委托", ex, "TdxQuant", order.StockCode);
            throw;
        }

        NotifySubmission(order, result);
        return order;
    }

    /// <summary>按需执行 UI 确认；默认配置缺少回调时失败关闭，绝不直接发单。</summary>
    private async Task<bool> ConfirmOrderAsync(Order order, CancellationToken cancellationToken)
    {
        if (!_settings.TdxQuantRequireManualConfirmation)
        {
            return true;
        }
        if (_confirmOrder == null)
        {
            throw new InvalidOperationException(
                "TdxQuant 已启用手动确认，但尚未接入确认回调；请由 UI 传入 confirmOrder，或明确关闭该安全设置");
        }
        return await _confirmOrder(order, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>获取并缓存当前进程内的 account_id，TQ 重启后应重建执行器重新获取。</summary>
    private async Task<int> GetAccountIdAsync(CancellationToken cancellationToken)
    {
        if (_accountId > 0)
        {
            return _accountId;
        }
        await _accountLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_accountId > 0)
            {
                return _accountId;
            }
            if (string.IsNullOrWhiteSpace(_settings.TdxQuantAccount))
            {
                throw new InvalidOperationException("请先在 TdxQuant 连接窗口填写资金账号并完成连接测试");
            }
            _accountId = await _client.GetStockAccountIdAsync(
                _settings.TdxQuantAccount,
                _settings.TdxQuantAccountType,
                cancellationToken).ConfigureAwait(false);
            return _accountId;
        }
        finally
        {
            _accountLock.Release();
        }
    }

    /// <summary>如果本地没有找到，先同步真实委托再按 Wtbh 查找。</summary>
    private async Task<Order?> FindRemoteOrderAsync(string orderId, CancellationToken cancellationToken)
    {
        var orders = await QueryOrdersAsync(cancellationToken).ConfigureAwait(false);
        return orders.FirstOrDefault(order => string.Equals(order.OrderId, orderId, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>将真实委托合并到本地数据库，不触碰资金、持仓或成交表。</summary>
    private async Task<IReadOnlyList<Order>> SynchronizeOrdersAsync(
        IReadOnlyList<TdxStockOrder> remoteOrders,
        CancellationToken cancellationToken)
    {
        await using var context = _contextFactory.CreateDbContext();
        var localOrders = await context.Orders.ToListAsync(cancellationToken).ConfigureAwait(false);
        var synchronized = new List<Order>(remoteOrders.Count);
        foreach (var remote in remoteOrders)
        {
            var local = localOrders.FirstOrDefault(order => order.OrderId == remote.Wtbh);
            if (local == null)
            {
                local = new Order { OrderId = remote.Wtbh, StrategyTrigger = "TdxQuant" };
                context.Orders.Add(local);
                localOrders.Add(local);
            }
            ApplyRemoteOrder(local, remote);
            synchronized.Add(local);
        }
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return synchronized.OrderByDescending(order => order.OrderTime).ToList();
    }

    /// <summary>按真实字段更新委托，未提供的成交时间和费用保持未知。</summary>
    private static void ApplyRemoteOrder(Order local, TdxStockOrder remote)
    {
        if (string.IsNullOrWhiteSpace(remote.Code))
        {
            throw new TdxQuantException($"委托 {remote.Wtbh} 缺少 Code", "query_stock_orders");
        }
        var displayCode = TdxQuantSymbol.ToDisplayCode(remote.Code);
        local.StockCode = string.IsNullOrWhiteSpace(local.StockCode) ? displayCode : local.StockCode;
        local.Side = ParseSide(remote.BSFlag, remote.Wtbh);
        local.Status = ParseStatus(remote.Status, remote.Wtbh);
        local.Quantity = remote.WtVol;
        local.FilledQuantity = remote.CjVol;
        local.Price = remote.WtPrice;
        local.FilledPrice = remote.CjPrice;
        local.OrderTime = TdxQuantTimeParser.Parse(string.Empty, remote.Time);
        if (local.Id == 0)
        {
            local.OrderType = remote.WtPrice > 0 ? OrderType.Limit : OrderType.Market;
        }
        local.FillTime = null;
        local.StrategyTrigger = string.IsNullOrWhiteSpace(local.StrategyTrigger) ? "TdxQuant" : local.StrategyTrigger;
        local.Remark = "TdxQuant 真实委托；CjVol/CjPrice 为累计成交；接口未提供逐笔成交时间和费用";
    }

    /// <summary>把 order_stock 的受理值映射为待确认/已报/失败，不映射为成交。</summary>
    private static void ApplySubmissionResult(Order order, TdxOrderStockResult result)
    {
        if (!string.IsNullOrWhiteSpace(result.Wtbh))
        {
            order.OrderId = result.Wtbh.Trim();
        }
        order.Status = result.Value switch
        {
            0 => OrderStatus.Rejected,
            1 => OrderStatus.Pending,
            2 => OrderStatus.Submitted,
            _ => throw new TdxQuantException($"order_stock 返回未知 Value：{result.Value}", "order_stock")
        };
        var external = string.IsNullOrWhiteSpace(result.Wtbh) ? "Wtbh 未返回" : $"Wtbh={result.Wtbh.Trim()}";
        var message = string.IsNullOrWhiteSpace(result.Msg) ? string.Empty : $"；Msg={result.Msg.Trim()}";
        order.Remark = $"TdxQuant 受理结果 Value={result.Value}；{external}{message}";
        order.FilledQuantity = 0;
        order.FilledPrice = 0m;
        order.FillTime = null;
    }

    /// <summary>记录真实受理日志与通知，避免使用“已成交”措辞。</summary>
    private void NotifySubmission(Order order, TdxOrderStockResult result)
    {
        var side = order.Side == OrderSide.Buy ? "买入" : "卖出";
        var state = result.Value == 0 ? "委托失败" : result.Value == 1 ? "待确认" : "已提交";
        var externalId = string.IsNullOrWhiteSpace(result.Wtbh) ? "未返回" : result.Wtbh;
        _logger.Order(order.StockCode,
            $"TdxQuant {side}{state}：{order.Quantity} 股 @ {order.Price}，Wtbh={externalId}，{result.Msg}");
        _notificationService.Notify(
            $"TdxQuant {side}{state}",
            $"{order.StockName} {order.Quantity} 股 @ {order.Price}；{result.Msg}",
            order.Side == OrderSide.Buy);
    }

    /// <summary>创建本地待报订单，使用可识别前缀避免把本地 ID 当成 Wtbh。</summary>
    private static Order CreateLocalOrder(
        string stockCode,
        string stockName,
        int quantity,
        decimal price,
        OrderType orderType,
        OrderSide side)
        => new()
        {
            OrderId = LocalOrderPrefix + Guid.NewGuid().ToString("N"),
            StockCode = stockCode.Trim(),
            StockName = stockName,
            Side = side,
            OrderType = orderType,
            Quantity = quantity,
            Price = price,
            Status = OrderStatus.Pending,
            StrategyTrigger = "Auto",
            Remark = "TdxQuant 待发送"
        };

    /// <summary>在发送前校验基础参数，不代替券商端风控。</summary>
    private static void ValidateOrder(string stockCode, int quantity, decimal price, OrderType orderType)
    {
        _ = TdxQuantSymbol.Normalize(stockCode);
        if (quantity <= 0) throw new ArgumentOutOfRangeException(nameof(quantity));
        if (orderType == OrderType.Limit && price <= 0) throw new ArgumentOutOfRangeException(nameof(price), "限价单价格必须大于 0");
        if (orderType != OrderType.Limit && price < 0) throw new ArgumentOutOfRangeException(nameof(price));
        if (orderType is not (OrderType.Limit or OrderType.Market or OrderType.SimulatedImmediate))
        {
            throw new ArgumentOutOfRangeException(nameof(orderType));
        }
    }

    /// <summary>映射 TQ price_type；一键清仓的 SimulatedImmediate 在真实执行器中按市价处理。</summary>
    private static int GetPriceType(OrderType orderType) => orderType == OrderType.Limit ? 0 : 1;

    /// <summary>只有未终结的真实委托可撤。</summary>
    private static bool CanCancel(OrderStatus status)
        => status is OrderStatus.Pending or OrderStatus.Submitted or OrderStatus.PartiallyFilled or OrderStatus.Cancelling;

    /// <summary>从订单或受理备注提取外部 Wtbh。</summary>
    private static string GetExternalOrderId(Order order)
    {
        if (!order.OrderId.StartsWith(LocalOrderPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return order.OrderId;
        }
        const string marker = "Wtbh=";
        var start = order.Remark.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (start < 0)
        {
            return string.Empty;
        }
        var value = order.Remark[(start + marker.Length)..];
        var end = value.IndexOfAny(new[] { '；', ';', '\r', '\n' });
        return (end >= 0 ? value[..end] : value).Trim();
    }

    /// <summary>解析真实买卖标志。</summary>
    private static OrderSide ParseSide(string value, string orderId)
    {
        return (value ?? string.Empty).Trim().ToUpperInvariant() switch
        {
            "0" or "B" or "BUY" or "买" or "买入" => OrderSide.Buy,
            "1" or "S" or "SELL" or "卖" or "卖出" => OrderSide.Sell,
            _ => throw new TdxQuantException($"委托 {orderId} 的 BSFlag 无法识别：{value}", "query_stock_orders")
        };
    }

    /// <summary>按官方 1-5 状态映射，不使用下单 Value 冒充委托状态。</summary>
    private static OrderStatus ParseStatus(string value, string orderId)
    {
        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var status))
        {
            throw new TdxQuantException($"委托 {orderId} 的 Status 无法识别：{value}", "query_stock_orders");
        }
        return status switch
        {
            0 => OrderStatus.Rejected,
            1 => OrderStatus.Submitted,
            2 => OrderStatus.PartiallyFilled,
            3 => OrderStatus.Filled,
            4 or 5 => OrderStatus.Cancelled,
            _ => throw new TdxQuantException($"委托 {orderId} 的 Status 未知：{status}", "query_stock_orders")
        };
    }

    /// <summary>追加状态备注并避免覆盖原有审计信息。</summary>
    private static string AppendRemark(string original, string message)
        => string.IsNullOrWhiteSpace(original) ? message : $"{original}；{message}";
}
