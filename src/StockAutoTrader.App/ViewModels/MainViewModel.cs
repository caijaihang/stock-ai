using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LiveChartsCore;
using LiveChartsCore.SkiaSharpView;
using Microsoft.Extensions.DependencyInjection;
using StockAutoTrader.Core.Entities;
using StockAutoTrader.Core.Enums;
using StockAutoTrader.Core.Interfaces;
using StockAutoTrader.Core.Models;
using StockAutoTrader.Infrastructure.Providers;
using StockAutoTrader.Infrastructure.Services;

namespace StockAutoTrader.App.ViewModels;

/// <summary>
/// 主界面视图模型（完整功能：实时行情列、编辑、设置、导入导出、暂停、筛选、撤单）
/// </summary>
public partial class MainViewModel : ObservableObject
{
    private readonly ITradingService _tradingService;
    private readonly IStockRepository _stockRepository;
    private readonly IMarketDataProvider _marketDataProvider;
    private readonly ILoggerService _logger;
    private readonly ServiceSettings _settings;
    private readonly AiStockSelector _aiStockSelector;
    private readonly TradingDiaryService _diaryService;
    private readonly StrategySquareService _strategyService;
    private readonly TdxOAuthService _tdxAuthService;
    private readonly MarketSentimentService _sentimentService;
    private readonly MemoryMonitorService _memoryMonitorService;
    private readonly StockGroupStore _stockGroupStore;
    private readonly PortableBackupService _portableBackupService;
    private readonly DispatcherTimer _uiTimer;
    private int _priceChartRequestId;
    private string _lastPriceChartCode = string.Empty;
    private DateTime _lastPriceChartLoadedAt = DateTime.MinValue;
    private DateTime _lastTradesLoadedAt = DateTime.MinValue;

    [ObservableProperty] private Account _account = new();
    [ObservableProperty] private string _statusText = "已停止";
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private bool _isPaused;
    [ObservableProperty] private int _refreshIntervalSeconds = 3;
    [ObservableProperty] private ObservableCollection<StockRow> _stocks = new();
    [ObservableProperty] private ObservableCollection<Position> _positions = new();
    [ObservableProperty] private ObservableCollection<Order> _orders = new();
    [ObservableProperty] private ObservableCollection<Trade> _trades = new();
    [ObservableProperty] private ObservableCollection<TradingLog> _logs = new();
    [ObservableProperty] private StockRow? _selectedStock;
    [ObservableProperty] private Order? _selectedOrder;
    [ObservableProperty] private Position? _selectedPosition;
    [ObservableProperty] private ISeries[] _priceChartSeries = Array.Empty<ISeries>();
    [ObservableProperty] private ISeries[] _positionPieSeries = Array.Empty<ISeries>();
    [ObservableProperty] private ISeries[] _profitLossColumnSeries = Array.Empty<ISeries>();
    [ObservableProperty] private Axis[] _priceChartXAxes = Array.Empty<Axis>();
    [ObservableProperty] private Axis[] _profitLossXAxes = Array.Empty<Axis>();
    [ObservableProperty] private string _priceChartStatus = "请选择持仓";
    [ObservableProperty] private string _tdxAuthStatusText = "未连接";
    [ObservableProperty] private string _memoryStatusText = "内存监控待采样";
    [ObservableProperty] private string _sentimentText = "尚未计算";
    [ObservableProperty] private ICollectionView? _stocksView;

    // AI 选股
    [ObservableProperty] private string _aiCondition = string.Empty;
    [ObservableProperty] private string _aiMarket = "all";
    [ObservableProperty] private int _aiMaxCount = 50;
    [ObservableProperty] private string _aiInputMode = "自然语言";
    [ObservableProperty] private ObservableCollection<StockRow> _aiResults = new();
    [ObservableProperty] private StockRow? _selectedAiResult;

    // 股票分组
    [ObservableProperty] private ObservableCollection<StockGroup> _stockGroups = new();
    [ObservableProperty] private StockGroup? _selectedStockGroup;

    // 交易日记
    [ObservableProperty] private string _diaryTitle = string.Empty;
    [ObservableProperty] private string _diaryContent = string.Empty;
    [ObservableProperty] private string _diaryType = "note";
    [ObservableProperty] private string _diaryStockCode = string.Empty;
    [ObservableProperty] private ObservableCollection<TradingDiaryEntry> _diaryEntries = new();
    [ObservableProperty] private TradingDiaryEntry? _selectedDiaryEntry;

    // 策略广场
    [ObservableProperty] private ObservableCollection<StrategyDefinition> _strategies = new();
    [ObservableProperty] private StrategyDefinition? _selectedStrategy;

    // 添加股票输入
    [ObservableProperty] private string _newStockCode = string.Empty;
    [ObservableProperty] private string _newStockName = string.Empty;
    [ObservableProperty] private MarketType _newMarket = MarketType.Shanghai;
    [ObservableProperty] private BenchmarkPriceType _newBenchmarkType = BenchmarkPriceType.PreviousClose;
    [ObservableProperty] private decimal _newCustomBenchmarkPrice;
    [ObservableProperty] private decimal _newBuyThreshold = 2.0m;
    [ObservableProperty] private decimal _newSellThreshold = 2.0m;
    [ObservableProperty] private int _newBuyQuantity = 100;
    [ObservableProperty] private int _newSellQuantity = 100;
    [ObservableProperty] private int _newCooldownSeconds = 60;

    // 日志筛选
    [ObservableProperty] private string _logFilterStock = string.Empty;
    [ObservableProperty] private string _logFilterCategory = string.Empty;
    [ObservableProperty] private string _logFilterLevel = string.Empty;

    // 设置
    [ObservableProperty] private string _settingsMarketProvider = "TdxQuant";
    [ObservableProperty] private string _settingsTradeExecutor = "TdxQuant";
    [ObservableProperty] private decimal _settingsCommissionRate = 0.0003m;
    [ObservableProperty] private decimal _settingsSlippage;
    [ObservableProperty] private bool _settingsT1Enabled = true;
    [ObservableProperty] private bool _settingsSoundNotification = true;
    [ObservableProperty] private bool _settingsPopupNotification = true;
    [ObservableProperty] private bool _settingsSystemToastNotification;
    [ObservableProperty] private decimal _settingsInitialCapital = 1000000m;
    [ObservableProperty] private string _settingsTongDaXinExePath = string.Empty;
    [ObservableProperty] private string _settingsTongHuaShunExePath = string.Empty;
    [ObservableProperty] private string _settingsAiStockApiUrl = string.Empty;
    [ObservableProperty] private string _settingsAiStockApiKey = string.Empty;
    [ObservableProperty] private string _settingsWebSocketServerUrl = string.Empty;
    [ObservableProperty] private string _settingsWebSocketApiKey = string.Empty;
    [ObservableProperty] private string _settingsWebhookUrl = string.Empty;
    [ObservableProperty] private string _settingsWebhookType = "feishu";

    public Array MarketTypes => Enum.GetValues(typeof(MarketType));
    public Array BenchmarkTypes => Enum.GetValues(typeof(BenchmarkPriceType));
    public Array OrderTypes => Enum.GetValues(typeof(OrderType)).Cast<OrderType>()
        .Where(type => type != OrderType.SimulatedImmediate).ToArray();
    public Array RefreshIntervals => new[] { 1, 3, 5, 10 };

    public MainViewModel()
    {
        _tradingService = App.ServiceProvider.GetRequiredService<ITradingService>();
        _stockRepository = App.ServiceProvider.GetRequiredService<IStockRepository>();
        _marketDataProvider = App.ServiceProvider.GetRequiredService<IMarketDataProvider>();
        _logger = App.ServiceProvider.GetRequiredService<ILoggerService>();
        _settings = App.ServiceProvider.GetRequiredService<ServiceSettings>();
        _aiStockSelector = App.ServiceProvider.GetRequiredService<AiStockSelector>();
        _diaryService = App.ServiceProvider.GetRequiredService<TradingDiaryService>();
        _strategyService = App.ServiceProvider.GetRequiredService<StrategySquareService>();
        _tdxAuthService = App.ServiceProvider.GetRequiredService<TdxOAuthService>();
        _sentimentService = App.ServiceProvider.GetRequiredService<MarketSentimentService>();
        _memoryMonitorService = App.ServiceProvider.GetRequiredService<MemoryMonitorService>();
        _stockGroupStore = App.ServiceProvider.GetRequiredService<StockGroupStore>();
        _portableBackupService = App.ServiceProvider.GetRequiredService<PortableBackupService>();

        LoadSettingsToUi();
        LoadDiary();
        LoadStrategies();
        LoadStockGroups();
        UpdateTdxAuthStatus();
        UpdateMemoryStatus();

        _uiTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _uiTimer.Tick += async (_, _) => await RefreshUiAsync();
        _tradingService.OnRefreshed += (_, _) => _ = RefreshUiAsync();
        _ = LoadDataAsync();
    }

    private void LoadSettingsToUi(ServiceSettings? source = null)
    {
        source ??= _settings;
        SettingsMarketProvider = source.MarketDataProvider;
        SettingsTradeExecutor = source.TradeExecutor;
        SettingsCommissionRate = source.CommissionRate;
        SettingsSlippage = source.Slippage;
        SettingsT1Enabled = source.T1Enabled;
        SettingsSoundNotification = source.SoundNotification;
        SettingsPopupNotification = source.PopupNotification;
        SettingsSystemToastNotification = source.SystemToastNotification;
        SettingsInitialCapital = source.InitialCapital;
        SettingsTongDaXinExePath = source.TongDaXinExePath;
        SettingsTongHuaShunExePath = source.TongHuaShunExePath;
        SettingsAiStockApiUrl = source.AiStockApiUrl;
        SettingsAiStockApiKey = source.AiStockApiKey;
        SettingsWebSocketServerUrl = source.WebSocketServerUrl;
        SettingsWebSocketApiKey = source.WebSocketApiKey;
        SettingsWebhookUrl = source.WebhookUrl;
        SettingsWebhookType = source.WebhookType;
        RefreshIntervalSeconds = source.RefreshIntervalMs / 1000;
    }

    [RelayCommand]
    private async Task StartAsync()
    {
        if (UsesTdxQuant() && !_tdxAuthService.IsAuthorized)
        {
            ShowTdxAuth();
        }
        if (UsesTdxQuant() && !_tdxAuthService.IsAuthorized)
        {
            StatusText = "未完成 TdxQuant 连接";
            return;
        }

        try
        {
            await _tradingService.StartAsync();
            IsRunning = _tradingService.IsRunning;
            IsPaused = _tradingService.IsPaused;
            StatusText = IsRunning ? "真实监控运行中" : "已停止";
            _uiTimer.Start();
            _logger.Info("用户启动真实行情与交易监控", "UI");
            await LoadDataAsync();
        }
        catch (Exception ex)
        {
            StatusText = "启动失败";
            _logger.Error("启动真实监控失败", ex, "UI");
            MessageBox.Show($"启动失败：{ex.Message}");
        }
    }

    [RelayCommand]
    private async Task StopAsync()
    {
        await _tradingService.StopAsync();
        IsRunning = false; IsPaused = false;
        StatusText = "已停止";
        _uiTimer.Stop();
        _logger.Info("用户点击停止", "UI");
    }

    [RelayCommand]
    private async Task PauseAsync()
    {
        await _tradingService.PauseAllAsync();
        IsPaused = true;
        StatusText = "已暂停";
        _logger.Info("用户点击一键暂停", "UI");
    }

    [RelayCommand]
    private async Task ResumeAsync()
    {
        await _tradingService.ResumeAllAsync();
        IsPaused = false;
        StatusText = IsRunning ? "运行中" : "已停止";
        _logger.Info("用户点击恢复", "UI");
    }

    [RelayCommand]
    private async Task StartAllAsync()
    {
        await _tradingService.StartAllAsync();
        _logger.Info("全部启动", "UI");
    }

    [RelayCommand]
    private async Task StopAllAsync()
    {
        await _tradingService.StopAllAsync();
        _logger.Info("全部停止", "UI");
    }

    [RelayCommand]
    private async Task LiquidateAsync()
    {
        if (MessageBox.Show("确定要一键清仓吗？", "确认", MessageBoxButton.YesNo) == MessageBoxResult.Yes)
        {
            await _tradingService.LiquidateAllAsync();
            _logger.Info("一键清仓", "UI");
        }
    }

    [RelayCommand]
    private async Task AddStockAsync()
    {
        if (string.IsNullOrWhiteSpace(NewStockCode))
        {
            MessageBox.Show("请输入股票代码");
            return;
        }
        var config = new StockConfig
        {
            StockCode = NewStockCode.Trim(),
            StockName = NewStockName.Trim(),
            Market = NewMarket,
            BenchmarkPriceType = NewBenchmarkType,
            CustomBenchmarkPrice = NewCustomBenchmarkPrice,
            BuyThresholdPercent = NewBuyThreshold,
            SellThresholdPercent = NewSellThreshold,
            BuyQuantity = NewBuyQuantity,
            SellQuantity = NewSellQuantity,
            CooldownSeconds = NewCooldownSeconds,
            Status = StockStatus.Running
        };
        await _stockRepository.SaveConfigAsync(config);
        NewStockCode = string.Empty; NewStockName = string.Empty;
        await LoadDataAsync();
        _logger.Info($"添加股票 {config.StockCode}", "UI");
    }

    [RelayCommand]
    private async Task DeleteStockAsync()
    {
        if (SelectedStock == null) return;
        var stockCode = SelectedStock.StockCode;
        await _stockRepository.DeleteConfigAsync(stockCode);
        foreach (var group in _stockGroupStore.Load())
        {
            _stockGroupStore.RemoveStock(group.Name, stockCode);
        }
        LoadStockGroups();
        await LoadDataAsync();
        _logger.Info($"删除股票 {stockCode}", "UI");
    }

    [RelayCommand]
    private async Task ToggleStockAsync()
    {
        if (SelectedStock == null) return;
        if (SelectedStock.Status == StockStatus.Running)
            await _tradingService.StopStockAsync(SelectedStock.StockCode);
        else
            await _tradingService.StartStockAsync(SelectedStock.StockCode);
        await LoadDataAsync();
    }

    [RelayCommand]
    private void EditStock()
    {
        if (SelectedStock == null) return;
        var cfg = SelectedStock.Config;
        var dlg = new EditStockDialog(cfg);
        if (dlg.ShowDialog() == true)
        {
            _stockRepository.SaveConfigAsync(cfg).GetAwaiter().GetResult();
            _ = LoadDataAsync();
            _logger.Info($"编辑股票 {cfg.StockCode}", "UI");
        }
    }

    /// <summary>
    /// 从通达信自选股板块导入股票
    /// </summary>
    [RelayCommand]
    private async Task ImportWatchlistAsync()
    {
        try
        {
            var tdxDir = _settings.TdxInstallDirectory;
            if (string.IsNullOrWhiteSpace(tdxDir))
            {
                MessageBox.Show("请先在设置页配置通达信安装目录");
                return;
            }

            var codes = StockAutoTrader.Infrastructure.Providers.TdxBlockNewReader.ReadBlock(tdxDir);
            if (codes.Count == 0)
            {
                MessageBox.Show("未读取到自选股，请确认通达信目录下 T0002/blocknew/ 存在自选股文件");
                return;
            }

            var imported = 0;
            foreach (var code in codes)
            {
                var existing = await _stockRepository.GetConfigAsync(code);
                if (existing != null) continue; // 已存在则跳过

                var market = code.StartsWith("6") ? MarketType.Shanghai : MarketType.Shenzhen;
                var cfg = new StockConfig
                {
                    StockCode = code,
                    StockName = code,
                    Market = market,
                    BenchmarkPriceType = BenchmarkPriceType.PreviousClose,
                    BuyThresholdPercent = 2.0m,
                    SellThresholdPercent = 2.0m,
                    BuyQuantity = 100,
                    SellQuantity = 100,
                    CooldownSeconds = 60,
                    MaxBuyTimesPerDay = 1,
                    MaxSellTimesPerDay = 1,
                    Status = StockStatus.Stopped,
                    TradingHours = "09:30-11:30,13:00-15:00"
                };
                await _stockRepository.SaveConfigAsync(cfg);
                imported++;
            }

            MessageBox.Show($"成功导入 {imported} 只自选股（跳过已存在的 {codes.Count - imported} 只）");
            _logger.Info($"从通达信导入自选股 {imported} 只", "UI");
            await LoadDataAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"导入失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 运行 AI 选股
    /// </summary>
    [RelayCommand]
    private async Task RunAiSelectionAsync()
    {
        if (string.IsNullOrWhiteSpace(AiCondition))
        {
            MessageBox.Show("请输入选股条件");
            return;
        }

        StatusText = "AI 选股中...";
        try
        {
            List<AiStockSelector.StockResult> results;
            if (AiInputMode == "公式")
            {
                results = await SelectByRealFormulaAsync(AiCondition);
            }
            else
            {
                results = await _aiStockSelector.SelectAsync(AiCondition, AiMarket, AiMaxCount);
            }

            AiResults.Clear();
            if (results.Count == 0)
            {
                MessageBox.Show("未找到符合条件的股票，或 AI 接口未配置/不可用");
            }
            else
            {
                // 补充行情数据
                var snapshots = await _marketDataProvider.GetSnapshotsAsync(results.Select(r => r.StockCode).ToList());
                var snapMap = snapshots.ToDictionary(s => s.StockCode);

                foreach (var r in results)
                {
                    var row = new StockRow { Config = new StockConfig { StockCode = r.StockCode, StockName = r.StockName } };
                    if (snapMap.TryGetValue(r.StockCode, out var snap))
                    {
                        row.CurrentPrice = snap.CurrentPrice;
                        row.ChangePercent = snap.ChangePercent;
                    }
                    AiResults.Add(row);
                }
            }
            _logger.Info($"AI 选股完成（模式：{AiInputMode}），返回 {results.Count} 只", "AI");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"AI 选股失败：{ex.Message}");
        }
        finally
        {
            StatusText = IsRunning ? "运行中" : "已停止";
        }
    }

    /// <summary>使用监控股票的真实 TQ 日线执行本地公式，不构造伪 K 线。</summary>
    private async Task<List<AiStockSelector.StockResult>> SelectByRealFormulaAsync(string formula)
    {
        if (_marketDataProvider is not TdxQuantMarketDataProvider tdxQuant)
        {
            throw new InvalidOperationException("公式选股需要 TdxQuant 真实历史行情");
        }
        var candidates = Stocks.Where(row => IsInAiMarket(row.StockCode)).Take(AiMaxCount).ToList();
        if (candidates.Count == 0)
        {
            throw new InvalidOperationException("请先把候选股票加入监控列表，再执行本地公式选股");
        }

        var stockData = new Dictionary<string, List<StockFormulaParser.KlinePoint>>();
        foreach (var row in candidates)
        {
            var klines = await tdxQuant.GetKlinesAsync(row.StockCode, 260, "1d", "none");
            if (klines.Count == 0) continue;
            stockData[row.StockCode] = klines.Select(kline => new StockFormulaParser.KlinePoint
            {
                Open = kline.Open,
                Close = kline.Close,
                High = kline.High,
                Low = kline.Low,
                Volume = kline.Volume
            }).ToList();
        }
        if (stockData.Count == 0)
        {
            throw new InvalidOperationException("候选股票没有可用的真实日线数据");
        }

        var matched = StockFormulaParser.SelectByFormula(formula, stockData);
        return matched.Select(code => new AiStockSelector.StockResult
        {
            StockCode = code,
            StockName = Stocks.FirstOrDefault(row => row.StockCode == code)?.StockName ?? code
        }).ToList();
    }

    private bool IsInAiMarket(string code)
    {
        var digits = code.Length >= 6 ? code[..6] : code;
        return AiMarket switch
        {
            "sh" => digits.StartsWith("6"),
            "sz" => digits.StartsWith("0") || digits.StartsWith("3"),
            "cyb" => digits.StartsWith("3"),
            "kcb" => digits.StartsWith("688"),
            _ => true
        };
    }

    /// <summary>按当前监控股票的真实快照计算市场情绪。</summary>
    [RelayCommand]
    private async Task CalculateSentimentAsync()
    {
        try
        {
            var sentiment = await _sentimentService.GetSentimentAsync(
                Stocks.Select(row => row.StockCode).ToList(),
                AiMarket);
            SentimentText = $"上涨 {sentiment.BullishPercent:F1}% / 下跌 {sentiment.BearishPercent:F1}% / " +
                            $"平盘 {sentiment.FlatPercent:F1}%（{sentiment.Source}，{sentiment.UpdatedAt:HH:mm:ss}）";
        }
        catch (Exception ex)
        {
            SentimentText = "无法计算";
            MessageBox.Show($"市场情绪计算失败：{ex.Message}");
        }
    }

    /// <summary>
    /// 将 AI 选股结果全部添加到监控列表
    /// </summary>
    [RelayCommand]
    private async Task AddAiResultsToWatchAsync()
    {
        if (AiResults.Count == 0)
        {
            MessageBox.Show("没有可添加的选股结果");
            return;
        }

        var added = 0;
        foreach (var row in AiResults)
        {
            var code = row.Config.StockCode;
            var existing = await _stockRepository.GetConfigAsync(code);
            if (existing != null) continue;

            var market = code.StartsWith("6") ? MarketType.Shanghai : MarketType.Shenzhen;
            var cfg = new StockConfig
            {
                StockCode = code,
                StockName = row.Config.StockName,
                Market = market,
                BenchmarkPriceType = BenchmarkPriceType.PreviousClose,
                BuyThresholdPercent = 2.0m,
                SellThresholdPercent = 2.0m,
                BuyQuantity = 100,
                SellQuantity = 100,
                CooldownSeconds = 60,
                MaxBuyTimesPerDay = 1,
                MaxSellTimesPerDay = 1,
                Status = StockStatus.Stopped,
                TradingHours = "09:30-11:30,13:00-15:00"
            };
            await _stockRepository.SaveConfigAsync(cfg);
            added++;
        }

        MessageBox.Show($"已添加 {added} 只股票到监控列表");
        _logger.Info($"从 AI 选股结果添加 {added} 只股票到监控", "AI");
        await LoadDataAsync();
    }

    /// <summary>
    /// 加载交易日记
    /// </summary>
    private void LoadDiary()
    {
        DiaryEntries.Clear();
        foreach (var entry in _diaryService.GetAll())
            DiaryEntries.Add(entry);
    }

    /// <summary>
    /// 添加日记条目
    /// </summary>
    [RelayCommand]
    private void AddDiary()
    {
        if (string.IsNullOrWhiteSpace(DiaryTitle) && string.IsNullOrWhiteSpace(DiaryContent))
        {
            MessageBox.Show("请输入标题或内容");
            return;
        }

        var entry = _diaryService.Add(DiaryTitle, DiaryContent, DiaryType, DiaryStockCode);
        DiaryEntries.Insert(0, entry);
        DiaryTitle = string.Empty;
        DiaryContent = string.Empty;
        DiaryStockCode = string.Empty;
        _logger.Info($"添加日记：{entry.Title}", "Diary");
    }

    /// <summary>
    /// 加载策略列表
    /// </summary>
    private void LoadStrategies()
    {
        Strategies.Clear();
        foreach (var s in _strategyService.GetAll())
            Strategies.Add(s);
    }

    /// <summary>
    /// 新建策略
    /// </summary>
    [RelayCommand]
    private void NewStrategy()
    {
        var name = Microsoft.VisualBasic.Interaction.InputBox("请输入策略名称", "新建策略", "新策略");
        if (string.IsNullOrWhiteSpace(name)) return;

        var formula = Microsoft.VisualBasic.Interaction.InputBox("请输入选股公式（如 CROSS(MA(C,5),MA(C,10))）", "新建策略", "");
        var desc = Microsoft.VisualBasic.Interaction.InputBox("请输入策略描述", "新建策略", "");

        var strategy = new StrategyDefinition
        {
            Name = name,
            Formula = formula,
            Description = desc,
            Author = "用户",
            BuyThresholdPercent = 2.0m,
            SellThresholdPercent = 2.0m,
            BuyQuantity = 100,
            SellQuantity = 100,
            CooldownSeconds = 60
        };
        _strategyService.Save(strategy);
        LoadStrategies();
        _logger.Info($"新建策略：{name}", "Strategy");
    }

    /// <summary>
    /// 导出策略到剪贴板
    /// </summary>
    [RelayCommand]
    private void ExportStrategy()
    {
        if (SelectedStrategy == null)
        {
            MessageBox.Show("请先选择要导出的策略");
            return;
        }
        var json = _strategyService.Export(SelectedStrategy.Id);
        Clipboard.SetText(json);
        MessageBox.Show("策略 JSON 已复制到剪贴板");
    }

    /// <summary>
    /// 从剪贴板导入策略
    /// </summary>
    [RelayCommand]
    private void ImportStrategy()
    {
        var json = Clipboard.GetText();
        if (string.IsNullOrWhiteSpace(json))
        {
            MessageBox.Show("剪贴板为空，请先复制策略 JSON");
            return;
        }
        var s = _strategyService.Import(json);
        if (s != null)
        {
            LoadStrategies();
            MessageBox.Show($"已导入策略：{s.Name}");
        }
        else
        {
            MessageBox.Show("导入失败，JSON 格式不正确");
        }
    }

    /// <summary>
    /// 将策略参数应用到当前选中的监控股票
    /// </summary>
    [RelayCommand]
    private async Task ApplyStrategyAsync()
    {
        if (SelectedStrategy == null)
        {
            MessageBox.Show("请先选择策略");
            return;
        }
        if (SelectedStock == null)
        {
            MessageBox.Show("请先在股票监控页选择一只股票");
            return;
        }

        var cfg = SelectedStock.Config;
        cfg.BuyThresholdPercent = SelectedStrategy.BuyThresholdPercent;
        cfg.SellThresholdPercent = SelectedStrategy.SellThresholdPercent;
        cfg.BuyQuantity = SelectedStrategy.BuyQuantity;
        cfg.SellQuantity = SelectedStrategy.SellQuantity;
        cfg.CooldownSeconds = SelectedStrategy.CooldownSeconds;
        await _stockRepository.SaveConfigAsync(cfg);

        SelectedStrategy.UseCount++;
        _strategyService.Save(SelectedStrategy);
        LoadStrategies();
        await LoadDataAsync();
        MessageBox.Show($"已将策略「{SelectedStrategy.Name}」应用到 {cfg.StockCode}");
    }

    /// <summary>
    /// 删除策略
    /// </summary>
    [RelayCommand]
    private void DeleteStrategy()
    {
        if (SelectedStrategy == null)
        {
            MessageBox.Show("请先选择要删除的策略");
            return;
        }
        if (MessageBox.Show($"确定删除策略「{SelectedStrategy.Name}」？", "确认", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
            return;

        _strategyService.Delete(SelectedStrategy.Id);
        LoadStrategies();
    }

    [RelayCommand]
    private void ChangeRefreshInterval()
    {
        _tradingService.SetRefreshInterval(RefreshIntervalSeconds * 1000);
        _logger.Info($"设置刷新间隔为 {RefreshIntervalSeconds} 秒", "UI");
    }

    [RelayCommand]
    private async Task CancelOrderAsync()
    {
        if (SelectedOrder == null) return;
        if (SelectedOrder.Status is not (OrderStatus.Pending or OrderStatus.Submitted
            or OrderStatus.PartiallyFilled))
        {
            MessageBox.Show("只有待报、已报或部分成交的委托可申请撤单");
            return;
        }
        var ok = await _tradingService.CancelOrderAsync(SelectedOrder.OrderId);
        MessageBox.Show(ok ? "撤单请求已受理，请等待真实委托回报确认" : "撤单请求未受理");
        await RefreshUiAsync();
    }

    [RelayCommand]
    private void SaveSettings()
    {
        _settings.MarketDataProvider = SettingsMarketProvider;
        _settings.TradeExecutor = SettingsTradeExecutor;
        _settings.CommissionRate = SettingsCommissionRate;
        _settings.Slippage = SettingsSlippage;
        _settings.T1Enabled = SettingsT1Enabled;
        _settings.SoundNotification = SettingsSoundNotification;
        _settings.PopupNotification = SettingsPopupNotification;
        _settings.SystemToastNotification = SettingsSystemToastNotification;
        _settings.InitialCapital = SettingsInitialCapital;
        _settings.TongDaXinExePath = SettingsTongDaXinExePath;
        _settings.TongHuaShunExePath = SettingsTongHuaShunExePath;
        _settings.AiStockApiUrl = SettingsAiStockApiUrl;
        _settings.AiStockApiKey = SettingsAiStockApiKey;
        _settings.WebSocketServerUrl = SettingsWebSocketServerUrl;
        _settings.WebSocketApiKey = SettingsWebSocketApiKey;
        _settings.WebhookUrl = SettingsWebhookUrl;
        _settings.WebhookType = SettingsWebhookType;
        _settings.RefreshIntervalMs = RefreshIntervalSeconds * 1000;

        var json = JsonSerializer.Serialize(_settings, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(StockAutoTrader.Core.PortablePathHelper.GetConfigPath(), json);
        MessageBox.Show("设置已保存，重启程序后生效");
        _logger.Info("保存设置", "UI");
    }

    [RelayCommand]
    private void ResetSettings()
    {
        var def = new ServiceSettings();
        var json = JsonSerializer.Serialize(def, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(StockAutoTrader.Core.PortablePathHelper.GetConfigPath(), json);
        LoadSettingsToUi(def);
        MessageBox.Show("已恢复默认真实 TdxQuant 设置，重启程序后生效");
    }

    [RelayCommand]
    private async Task ExportConfig()
    {
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Filter = "完整便携备份|*.zip",
            FileName = $"stock_auto_trader_backup_{DateTime.Now:yyyyMMdd_HHmmss}.zip"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            await _portableBackupService.CreateBackupAsync(dlg.FileName);
            MessageBox.Show("完整备份已创建，包含设置、数据库、分组、策略、日记、订单和日志。\n" +
                "备份含当前接口配置，请妥善保管。", "备份完成");
        }
        catch (Exception ex)
        {
            MessageBox.Show("备份失败：" + ex.Message, "备份失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    private async Task ImportConfig()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "完整便携备份|*.zip|旧版股票配置|*.json"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            if (Path.GetExtension(dlg.FileName).Equals(".json", StringComparison.OrdinalIgnoreCase))
            {
                await ImportLegacyStockConfigsAsync(dlg.FileName);
                return;
            }
            await _portableBackupService.ScheduleRestoreAsync(dlg.FileName);
            MessageBox.Show("恢复包已通过安全校验并暂存，当前数据尚未修改。\n" +
                "请关闭并重新启动程序，启动时会在数据库和日志打开前完成恢复。", "等待重启恢复");
        }
        catch (Exception ex)
        {
            MessageBox.Show("恢复包无效或暂存失败：" + ex.Message, "恢复失败",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>兼容旧版纯股票配置 JSON；新备份统一使用完整 ZIP。</summary>
    private async Task ImportLegacyStockConfigsAsync(string path)
    {
        var json = await File.ReadAllTextAsync(path);
        var configs = JsonSerializer.Deserialize<List<StockConfig>>(json)
            ?? throw new InvalidDataException("股票配置 JSON 为空。");
        if (configs.Any(config => string.IsNullOrWhiteSpace(config.StockCode)
            || config.StockCode.Length != 6 || !config.StockCode.All(char.IsDigit)))
            throw new InvalidDataException("股票配置包含无效的 6 位股票代码。");
        foreach (var config in configs)
        {
            await _stockRepository.SaveConfigAsync(config);
        }
        await LoadDataAsync();
        MessageBox.Show($"已导入 {configs.Count} 条旧版股票配置");
    }

    [RelayCommand]
    private async Task FilterLogsAsync()
    {
        var logs = await _tradingService.GetLogsAsync(
            string.IsNullOrWhiteSpace(LogFilterLevel) ? null : LogFilterLevel,
            string.IsNullOrWhiteSpace(LogFilterCategory) ? null : LogFilterCategory,
            string.IsNullOrWhiteSpace(LogFilterStock) ? null : LogFilterStock);
        Logs = new ObservableCollection<TradingLog>(logs);
    }

    [RelayCommand]
    private void LaunchTongDaXin()
    {
        if (string.IsNullOrWhiteSpace(_settings.TongDaXinExePath) || !File.Exists(_settings.TongDaXinExePath))
        {
            MessageBox.Show("请先在设置页配置通达信可执行文件路径");
            return;
        }
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_settings.TongDaXinExePath) { UseShellExecute = true });
    }

    [RelayCommand]
    private void LaunchTongHuaShun()
    {
        if (string.IsNullOrWhiteSpace(_settings.TongHuaShunExePath) || !File.Exists(_settings.TongHuaShunExePath))
        {
            MessageBox.Show("请先在设置页配置同花顺可执行文件路径");
            return;
        }
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_settings.TongHuaShunExePath) { UseShellExecute = true });
    }

    private async Task LoadDataAsync()
    {
        var configs = await _stockRepository.GetAllConfigsAsync();
        var positions = await _tradingService.GetPositionsAsync();
        var posMap = positions.ToDictionary(p => p.StockCode, p => p);
        var snapshots = await _marketDataProvider.GetSnapshotsAsync(configs.Select(c => c.StockCode));
        var snapMap = snapshots.ToDictionary(s => s.StockCode, s => s);

        var rows = new ObservableCollection<StockRow>();
        foreach (var cfg in configs)
        {
            var row = new StockRow { Config = cfg };
            if (snapMap.TryGetValue(cfg.StockCode, out var snap))
            {
                row.CurrentPrice = snap.CurrentPrice;
                row.ChangePercent = snap.ChangePercent;
                row.BenchmarkPrice = cfg.BenchmarkPriceType switch
                {
                    BenchmarkPriceType.PreviousClose => snap.PreviousClose,
                    BenchmarkPriceType.Open => snap.Open,
                    BenchmarkPriceType.Latest => snap.CurrentPrice,
                    BenchmarkPriceType.PositionCost => posMap.TryGetValue(cfg.StockCode, out var p) ? p.AverageCost : 0,
                    BenchmarkPriceType.Custom => cfg.CustomBenchmarkPrice,
                    _ => snap.PreviousClose
                };
            }
            if (posMap.TryGetValue(cfg.StockCode, out var pos))
            {
                row.HoldingQuantity = pos.TotalQuantity;
                row.AvailableQuantity = pos.AvailableQuantity;
                row.CostPrice = pos.AverageCost;
                row.MarketValue = pos.MarketValue;
                row.UnrealizedPnl = pos.UnrealizedPnl;
                row.UnrealizedPnlPercent = pos.UnrealizedPnlPercent;
            }
            rows.Add(row);
        }
        Stocks = rows;
        RefreshStocksView();

        await RefreshUiAsync();
    }

    private async Task RefreshUiAsync()
    {
        try
        {
            var selectedCode = SelectedPosition?.StockCode;
            Account = await _tradingService.GetAccountAsync();
            var positions = await _tradingService.GetPositionsAsync();
            Orders = new ObservableCollection<Order>(await _tradingService.GetOrdersAsync());
            if (DateTime.Now - _lastTradesLoadedAt >= TimeSpan.FromMinutes(1))
            {
                Trades = new ObservableCollection<Trade>(await _tradingService.GetTradesAsync());
                _lastTradesLoadedAt = DateTime.Now;
            }
            Logs = new ObservableCollection<TradingLog>(await _tradingService.GetLogsAsync());

            var configs = await _stockRepository.GetAllConfigsAsync();
            var codes = configs.Select(config => config.StockCode)
                .Concat(positions.Select(position => position.StockCode))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var snapshots = await _marketDataProvider.GetSnapshotsAsync(codes);
            var snapMap = snapshots.ToDictionary(s => s.StockCode, s => s, StringComparer.OrdinalIgnoreCase);
            EnrichPositions(positions, configs, snapMap);
            Positions = new ObservableCollection<Position>(positions);
            SelectedPosition = Positions.FirstOrDefault(position => position.StockCode == selectedCode);

            var posMap = positions.ToDictionary(p => p.StockCode, p => p, StringComparer.OrdinalIgnoreCase);
            foreach (var row in Stocks)
            {
                if (snapMap.TryGetValue(row.StockCode, out var snap))
                {
                    row.CurrentPrice = snap.CurrentPrice;
                    row.ChangePercent = snap.ChangePercent;
                }
                if (posMap.TryGetValue(row.StockCode, out var pos))
                {
                    UpdateStockRowPosition(row, pos);
                }
                else
                {
                    UpdateStockRowPosition(row, null);
                }
            }
            UpdatePortfolioCharts();
            UpdateMemoryStatus();
        }
        catch (Exception ex)
        {
            StatusText = "数据刷新失败";
            _logger.Error("刷新真实账户或行情失败", ex, "UI");
        }
    }

    /// <summary>用真实快照补齐 TQ 持仓接口未提供的名称、现价、市值和浮动盈亏。</summary>
    private static void EnrichPositions(
        IEnumerable<Position> positions,
        IReadOnlyCollection<StockConfig> configs,
        IReadOnlyDictionary<string, MarketDataSnapshot> snapshots)
    {
        foreach (var position in positions)
        {
            var config = configs.FirstOrDefault(item =>
                item.StockCode.Equals(position.StockCode, StringComparison.OrdinalIgnoreCase));
            position.StockName = config?.StockName ?? position.StockCode;
            if (!snapshots.TryGetValue(position.StockCode, out var snapshot)) continue;
            position.CurrentPrice = snapshot.CurrentPrice;
            position.MarketValue = snapshot.CurrentPrice * position.TotalQuantity;
            position.UnrealizedPnl = (snapshot.CurrentPrice - position.AverageCost) * position.TotalQuantity;
            position.UnrealizedPnlPercent = position.AverageCost > 0
                ? (snapshot.CurrentPrice - position.AverageCost) / position.AverageCost * 100m
                : 0m;
            position.UpdatedAt = snapshot.Timestamp;
        }
    }

    private static void UpdateStockRowPosition(StockRow row, Position? position)
    {
        row.HoldingQuantity = position?.TotalQuantity ?? 0;
        row.AvailableQuantity = position?.AvailableQuantity ?? 0;
        row.CostPrice = position?.AverageCost ?? 0m;
        row.MarketValue = position?.MarketValue ?? 0m;
        row.UnrealizedPnl = position?.UnrealizedPnl ?? 0m;
        row.UnrealizedPnlPercent = position?.UnrealizedPnlPercent ?? 0m;
    }

    /// <summary>选中持仓变化时读取真实历史价格，60 秒内避免重复请求同一股票。</summary>
    partial void OnSelectedPositionChanged(Position? value)
    {
        _ = UpdatePriceChartAsync(value);
    }

    private async Task UpdatePriceChartAsync(Position? position)
    {
        var requestId = Interlocked.Increment(ref _priceChartRequestId);
        if (position == null)
        {
            ClearPriceChart("请选择持仓");
            return;
        }
        if (position.StockCode == _lastPriceChartCode
            && DateTime.Now - _lastPriceChartLoadedAt < TimeSpan.FromMinutes(1))
        {
            return;
        }
        if (_marketDataProvider is not TdxQuantMarketDataProvider tdxQuant)
        {
            ClearPriceChart("价格走势需要 TdxQuant 真实历史行情");
            return;
        }

        PriceChartStatus = $"正在加载 {position.StockCode} 真实日线...";
        try
        {
            var klines = await tdxQuant.GetKlinesAsync(position.StockCode, 30, "1d", "none");
            if (requestId != _priceChartRequestId) return;
            if (klines.Count == 0)
            {
                ClearPriceChart("该股票没有可用真实日线");
                return;
            }
            PriceChartSeries = new ISeries[]
            {
                new LineSeries<double>
                {
                    Name = position.StockName,
                    Values = klines.Select(kline => (double)kline.Close).ToArray(),
                    GeometrySize = 3,
                    LineSmoothness = 0
                }
            };
            PriceChartXAxes = new[]
            {
                new Axis { Labels = klines.Select(kline => kline.DateTime.ToString("MM-dd")).ToArray() }
            };
            PriceChartStatus = $"{klines.Count} 根真实日线；截至 {klines[^1].DateTime:yyyy-MM-dd}";
            _lastPriceChartCode = position.StockCode;
            _lastPriceChartLoadedAt = DateTime.Now;
        }
        catch (Exception ex)
        {
            if (requestId == _priceChartRequestId) ClearPriceChart($"历史行情加载失败：{ex.Message}");
        }
    }

    private void ClearPriceChart(string status)
    {
        PriceChartSeries = Array.Empty<ISeries>();
        PriceChartXAxes = Array.Empty<Axis>();
        PriceChartStatus = status;
        _lastPriceChartCode = string.Empty;
        _lastPriceChartLoadedAt = DateTime.MinValue;
    }

    /// <summary>仓位与盈亏图只使用当前真实持仓数据。</summary>
    private void UpdatePortfolioCharts()
    {
        PositionPieSeries = Positions.Where(position => position.MarketValue > 0)
            .Select(position => new PieSeries<double>
            {
                Name = $"{position.StockCode} {position.StockName}",
                Values = new[] { (double)position.MarketValue },
                InnerRadius = 50
            })
            .Cast<ISeries>()
            .ToArray();
        ProfitLossColumnSeries = Positions.Count == 0
            ? Array.Empty<ISeries>()
            : new ISeries[]
            {
                new ColumnSeries<double>
                {
                    Name = "浮动盈亏",
                    Values = Positions.Select(position => (double)position.UnrealizedPnl).ToArray()
                }
            };
        ProfitLossXAxes = new[]
        {
            new Axis { Labels = Positions.Select(position => position.StockCode).ToArray() }
        };
    }

    private void UpdateTdxAuthStatus()
    {
        TdxAuthStatusText = _tdxAuthService.IsAuthorized
            ? $"连接测试成功：account_id={_settings.TdxQuantAccountId}，{_settings.TdxLastConnectionAt:yyyy-MM-dd HH:mm:ss}"
            : "未完成 TdxQuant 真实连接测试";
    }

    private bool UsesTdxQuant()
        => string.Equals(_settings.MarketDataProvider, "TdxQuant", StringComparison.OrdinalIgnoreCase)
           || string.Equals(_settings.TradeExecutor, "TdxQuant", StringComparison.OrdinalIgnoreCase);

    private void UpdateMemoryStatus()
    {
        _memoryMonitorService.RefreshMemory();
        MemoryStatusText = $"私有内存 {_memoryMonitorService.PrivateMemoryMb}MB / " +
                           $"{_memoryMonitorService.HardLimitMb}MB；工作集 {_memoryMonitorService.WorkingSetMb}MB";
    }

    [RelayCommand]
    private void ShowTdxAuth()
    {
        var window = new StockAutoTrader.App.Windows.TdxOAuthWindow(_tdxAuthService)
        {
            Owner = Application.Current.MainWindow
        };
        window.ShowDialog();
        UpdateTdxAuthStatus();
        if (!window.Authorized)
        {
            StatusText = "TdxQuant 尚未完成真实连接测试";
            return;
        }
        SaveSettingsCommand.Execute(null); // 仅在真实 stock_account 测试成功后持久化。
        StatusText = "TdxQuant 连接成功";
        _ = LoadDataAsync();
    }

    [RelayCommand]
    private void RevokeTdxAuth()
    {
        if (MessageBox.Show("确定撤销通达信授权？", "确认", MessageBoxButton.YesNo) != MessageBoxResult.Yes)
            return;
        _tdxAuthService.Revoke();
        UpdateTdxAuthStatus();
        SaveSettingsCommand.Execute(null);
    }

    /// <summary>
    /// 将选中股票分到指定分组
    /// </summary>
    [RelayCommand]
    private void GroupStocks()
    {
        if (SelectedStock == null)
        {
            MessageBox.Show("请先选择一只股票");
            return;
        }
        var groupName = Microsoft.VisualBasic.Interaction.InputBox(
            $"请输入分组名称（将 {SelectedStock.StockCode} {SelectedStock.StockName} 分到该分组）",
            "分组管理",
            "自选股");
        if (string.IsNullOrWhiteSpace(groupName)) return;

        try
        {
            _stockGroupStore.AddStock(groupName, SelectedStock.StockCode);
            LoadStockGroups(groupName.Trim());
            _logger.Info($"将 {SelectedStock.StockCode} 持久化到分组「{groupName.Trim()}」", "UI");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"保存分组失败：{ex.Message}");
        }
    }

    /// <summary>从当前筛选分组移除选中股票，并立即写入磁盘。</summary>
    [RelayCommand]
    private void UngroupStocks()
    {
        if (SelectedStock == null || SelectedStockGroup == null || SelectedStockGroup.Name == "全部")
        {
            MessageBox.Show("请先选择具体分组和股票");
            return;
        }
        try
        {
            _stockGroupStore.RemoveStock(SelectedStockGroup.Name, SelectedStock.StockCode);
            LoadStockGroups(SelectedStockGroup.Name);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"移出分组失败：{ex.Message}");
        }
    }

    private void LoadStockGroups(string? selectedName = null)
    {
        StockGroups.Clear();
        StockGroups.Add(new StockGroup { Name = "全部" });
        foreach (var data in _stockGroupStore.Load())
        {
            StockGroups.Add(new StockGroup
            {
                Name = data.Name,
                Codes = new ObservableCollection<string>(data.Codes)
            });
        }
        SelectedStockGroup = StockGroups.FirstOrDefault(group => group.Name == selectedName)
            ?? StockGroups[0];
    }

    private void RefreshStocksView()
    {
        var view = CollectionViewSource.GetDefaultView(Stocks);
        view.Filter = item => item is StockRow row
            && (SelectedStockGroup == null || SelectedStockGroup.Name == "全部"
                || SelectedStockGroup.Codes.Contains(row.StockCode));
        StocksView = view;
        StocksView.Refresh();
    }

    partial void OnSelectedStockGroupChanged(StockGroup? value)
    {
        StocksView?.Refresh();
    }
}

/// <summary>
/// 股票分组
/// </summary>
public class StockGroup
{
    public string Name { get; set; } = string.Empty;
    public ObservableCollection<string> Codes { get; set; } = new();
}
