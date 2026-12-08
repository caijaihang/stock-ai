using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using StockAutoTrader.Core.Entities;
using StockAutoTrader.Core.Enums;

namespace StockAutoTrader.App;

/// <summary>
/// 编辑股票策略对话框，所有绑定均指向独立草稿。
/// </summary>
public partial class EditStockDialog : Window
{
    private static readonly Regex StockCodeRegex = new("^[0-9]{6}$", RegexOptions.Compiled);
    private static readonly Regex TradingHoursRegex = new(
        @"^[0-9]{2}:[0-9]{2}-[0-9]{2}:[0-9]{2}(,[0-9]{2}:[0-9]{2}-[0-9]{2}:[0-9]{2})*$",
        RegexOptions.Compiled);

    private readonly StockConfig _config;

    public EditStockDialog(StockConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        InitializeComponent();
        _config = config;
        Draft = CreateDraft(config);
        DataContext = this;
    }

    public StockConfig Draft { get; }

    public MarketType[] MarketTypes { get; } = Enum.GetValues<MarketType>();

    public BenchmarkPriceType[] BenchmarkPriceTypes { get; } = Enum.GetValues<BenchmarkPriceType>();

    public OrderType[] OrderTypes { get; } = Enum.GetValues<OrderType>()
        .Where(type => type != OrderType.SimulatedImmediate).ToArray();

    public StockStatus[] StockStatuses { get; } = Enum.GetValues<StockStatus>();

    /// <summary>
    /// 完整复制原配置，确保取消或直接关闭窗口不会写回原对象。
    /// </summary>
    private static StockConfig CreateDraft(StockConfig config) => new()
    {
        Id = config.Id,
        StockCode = config.StockCode,
        StockName = config.StockName,
        Market = config.Market,
        BenchmarkPriceType = config.BenchmarkPriceType,
        CustomBenchmarkPrice = config.CustomBenchmarkPrice,
        BuyThresholdPercent = config.BuyThresholdPercent,
        SellThresholdPercent = config.SellThresholdPercent,
        BuyQuantity = config.BuyQuantity,
        SellQuantity = config.SellQuantity,
        CooldownSeconds = config.CooldownSeconds,
        MaxBuyTimesPerDay = config.MaxBuyTimesPerDay,
        MaxSellTimesPerDay = config.MaxSellTimesPerDay,
        TradingHours = config.TradingHours,
        T1Enabled = config.T1Enabled,
        AllowRepeatBuy = config.AllowRepeatBuy,
        AllowPartialSell = config.AllowPartialSell,
        OrderType = config.OrderType == OrderType.SimulatedImmediate ? OrderType.Market : config.OrderType,
        Status = config.Status,
        LastBuyTriggerTime = config.LastBuyTriggerTime,
        LastSellTriggerTime = config.LastSellTriggerTime,
        CreatedAt = config.CreatedAt,
        UpdatedAt = config.UpdatedAt
    };

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        // 数字转换失败时绑定不会更新草稿，必须先拦截这些输入错误。
        if (HasValidationErrors(this))
        {
            ShowValidationError("存在无法识别的数值，请检查基准价、阈值、数量、每日次数和冷却时间。");
            return;
        }

        if (!TryValidateDraft(out string errorMessage))
        {
            ShowValidationError(errorMessage);
            return;
        }

        ApplyDraft();
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
    }

    /// <summary>
    /// 校验通过后才回写可编辑字段，Id、时间戳和最近触发时间保持原值。
    /// </summary>
    private void ApplyDraft()
    {
        _config.StockCode = Draft.StockCode.Trim();
        _config.StockName = Draft.StockName.Trim();
        _config.Market = Draft.Market;
        _config.BenchmarkPriceType = Draft.BenchmarkPriceType;
        _config.CustomBenchmarkPrice = Draft.CustomBenchmarkPrice;
        _config.BuyThresholdPercent = Draft.BuyThresholdPercent;
        _config.SellThresholdPercent = Draft.SellThresholdPercent;
        _config.BuyQuantity = Draft.BuyQuantity;
        _config.SellQuantity = Draft.SellQuantity;
        _config.CooldownSeconds = Draft.CooldownSeconds;
        _config.MaxBuyTimesPerDay = Draft.MaxBuyTimesPerDay;
        _config.MaxSellTimesPerDay = Draft.MaxSellTimesPerDay;
        _config.TradingHours = Draft.TradingHours.Trim();
        _config.T1Enabled = Draft.T1Enabled;
        _config.AllowRepeatBuy = Draft.AllowRepeatBuy;
        _config.AllowPartialSell = Draft.AllowPartialSell;
        _config.OrderType = Draft.OrderType;
        _config.Status = Draft.Status;
    }

    private bool TryValidateDraft(out string errorMessage)
    {
        errorMessage = string.Empty;
        if (!StockCodeRegex.IsMatch(Draft.StockCode.Trim()))
        {
            errorMessage = "股票代码必须为 6 位数字。";
        }
        else if (string.IsNullOrWhiteSpace(Draft.StockName))
        {
            errorMessage = "股票名称不能为空。";
        }
        else if (Draft.BuyThresholdPercent < 0 || Draft.SellThresholdPercent < 0)
        {
            errorMessage = "买入阈值和卖出阈值不能为负数。";
        }
        else if (Draft.BenchmarkPriceType == BenchmarkPriceType.Custom && Draft.CustomBenchmarkPrice <= 0)
        {
            errorMessage = "基准价类型为 Custom 时，自定义基准价必须大于 0。";
        }
        else if (Draft.BuyQuantity <= 0 || Draft.SellQuantity <= 0)
        {
            errorMessage = "买入数量和卖出数量必须大于 0。";
        }
        else if (Draft.CooldownSeconds < 0)
        {
            errorMessage = "冷却时间不能为负数。";
        }
        else if (Draft.MaxBuyTimesPerDay <= 0 || Draft.MaxSellTimesPerDay <= 0)
        {
            errorMessage = "每日最大买入次数和每日最大卖出次数必须大于 0。";
        }
        else if (!IsValidTradingHours(Draft.TradingHours.Trim()))
        {
            errorMessage = "交易时段格式不正确，应形如 09:30-11:30,13:00-15:00，且开始时间须早于结束时间。";
        }

        return string.IsNullOrEmpty(errorMessage);
    }

    private static bool IsValidTradingHours(string value)
    {
        if (!TradingHoursRegex.IsMatch(value))
        {
            return false;
        }

        foreach (string period in value.Split(','))
        {
            string[] bounds = period.Split('-');
            if (!TimeSpan.TryParseExact(bounds[0], @"hh\:mm", CultureInfo.InvariantCulture, out TimeSpan start)
                || !TimeSpan.TryParseExact(bounds[1], @"hh\:mm", CultureInfo.InvariantCulture, out TimeSpan end))
            {
                return false;
            }

            if (start >= end)
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasValidationErrors(DependencyObject element)
    {
        if (Validation.GetHasError(element))
        {
            return true;
        }

        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
        {
            if (HasValidationErrors(VisualTreeHelper.GetChild(element, i)))
            {
                return true;
            }
        }

        return false;
    }

    private void ShowValidationError(string message)
    {
        MessageBox.Show(this, message, "输入校验失败", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
}
