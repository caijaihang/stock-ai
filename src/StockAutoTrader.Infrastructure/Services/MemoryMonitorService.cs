using System.Diagnostics;
using StockAutoTrader.Core.Interfaces;

namespace StockAutoTrader.Infrastructure.Services;

/// <summary>
/// 内存监控服务（硬限制 2GB 可用）
/// 定期检测进程内存占用，超过阈值时主动触发 GC 并通知用户
/// 与 csproj 中 System.GC.HeapHardLimit=2GB 配合工作
/// </summary>
public class MemoryMonitorService : IDisposable
{
    private readonly INotificationService _notificationService;
    private readonly ILoggerService _logger;
    private readonly Timer _timer;
    private readonly long _alertThresholdBytes;
    private readonly long _criticalThresholdBytes;
    private readonly long _hardLimitBytes;
    private DateTime _lastAlertTime = DateTime.MinValue;

    /// <summary>当前进程内存（MB）</summary>
    public long CurrentMemoryMb { get; private set; }

    /// <summary>硬限制（MB），来自 csproj HeapHardLimit=2GB</summary>
    public long HardLimitMb { get; }

    /// <summary>堆使用百分比（相对于硬限制）</summary>
    public double UsagePercent => _hardLimitBytes > 0 ? (double)CurrentMemoryMb * 1024 * 1024 / _hardLimitBytes * 100 : 0;

    public MemoryMonitorService(
        INotificationService notificationService,
        ILoggerService logger,
        long alertThresholdMb = 1500,
        long criticalThresholdMb = 1800,
        long hardLimitMb = 2048,
        int checkIntervalMs = 15000)
    {
        _notificationService = notificationService;
        _logger = logger;
        _alertThresholdBytes = alertThresholdMb * 1024 * 1024;
        _criticalThresholdBytes = criticalThresholdMb * 1024 * 1024;
        _hardLimitBytes = hardLimitMb * 1024 * 1024;
        HardLimitMb = hardLimitMb;

        _timer = new Timer(_ => CheckMemory(), null, TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(checkIntervalMs));
        _logger.Info($"内存监控启动：硬限制 {hardLimitMb}MB，告警 {alertThresholdMb}MB，严重 {criticalThresholdMb}MB", "Memory");
    }

    private void CheckMemory()
    {
        try
        {
            using var proc = Process.GetCurrentProcess();
            var memBytes = proc.WorkingSet64;
            CurrentMemoryMb = memBytes / (1024 * 1024);

            if (memBytes > _criticalThresholdBytes)
            {
                _logger.Warning($"内存严重超限：{CurrentMemoryMb}MB / {HardLimitMb}MB，触发强制 GC", "Memory");
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
                GC.WaitForPendingFinalizers();
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);

                if ((DateTime.Now - _lastAlertTime).TotalMinutes >= 3)
                {
                    _notificationService.Notify("内存告警",
                        $"当前 {CurrentMemoryMb}MB / {HardLimitMb}MB，已强制回收", isBuy: false);
                    _lastAlertTime = DateTime.Now;
                }
            }
            else if (memBytes > _alertThresholdBytes)
            {
                _logger.Warning($"内存偏高：{CurrentMemoryMb}MB / {HardLimitMb}MB（{UsagePercent:F1}%）", "Memory");
            }
        }
        catch { }
    }

    public void ForceCollect()
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
        _logger.Info($"手动 GC 完成，当前内存 {CurrentMemoryMb}MB", "Memory");
    }

    public void Dispose() => _timer.Dispose();
}
