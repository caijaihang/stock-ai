using CommunityToolkit.Mvvm.ComponentModel;

namespace StockAutoTrader.Core.Entities;

/// <summary>
/// 账户资金快照；生产环境由真实交易执行器返回。
/// </summary>
public partial class Account : ObservableObject
{
    [ObservableProperty]
    private int _id;

    [ObservableProperty]
    private string _accountName = "未连接账户";

    [ObservableProperty]
    private decimal _initialCapital;

    [ObservableProperty]
    private decimal _availableCash;

    [ObservableProperty]
    private decimal _totalMarketValue;

    [ObservableProperty]
    private decimal _totalAssets;

    [ObservableProperty]
    private decimal _totalPnl;

    [ObservableProperty]
    private decimal _totalPnlPercent;

    [ObservableProperty]
    private DateTime _updatedAt = DateTime.Now;
}
