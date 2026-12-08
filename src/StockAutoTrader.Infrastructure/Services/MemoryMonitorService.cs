using System.Diagnostics;
using StockAutoTrader.Core.Interfaces;

namespace StockAutoTrader.Infrastructure.Services;

/// <summary>
/// 内存监控服务：分别报告进程工作集和私有提交。
/// 默认 2 GiB 上限由原生启动器的 Job Object 强制执行；GC 堆上限不等同进程总内存。
/// 工作集仅用于观察，告警和上限百分比均以 PrivateMemorySize64 为准。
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

    /// <summary>当前进程工作集（字节），仅供观察，不是提交硬限制指标。</summary>
    public long WorkingSet64 { get; private set; }

    /// <summary>当前进程私有提交（字节），用于判断 Job Object 进程内存上限。</summary>
    public long PrivateMemorySize64 { get; private set; }

    /// <summary>当前进程工作集（MB）。</summary>
    public long WorkingSetMb => WorkingSet64 / (1024 * 1024);

    /// <summary>当前进程私有提交（MB）。</summary>
    public long PrivateMemoryMb => PrivateMemorySize64 / (1024 * 1024);

    /// <summary>兼容原有调用：当前内存指私有提交（MB），不再指工作集。</summary>
    public long CurrentMemoryMb => PrivateMemoryMb;

    /// <summary>原生启动器设置的进程私有提交硬上限（MB）。</summary>
    public long HardLimitMb { get; }

    /// <summary>进程私有提交相对于硬上限的百分比。</summary>
    public double UsagePercent => _hardLimitBytes > 0 ? (double)PrivateMemorySize64 / _hardLimitBytes * 100 : 0;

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
        _logger.Info(
            $"内存监控启动：进程私有提交上限 {hardLimitMb}MB（由原生启动器 Job Object 强制执行），" +
            $"告警 {alertThresholdMb}MB，严重 {criticalThresholdMb}MB",
            "Memory");
    }

    /// <summary>立即刷新工作集、私有提交和上限占比。</summary>
    public void RefreshMemory()
    {
        using var proc = Process.GetCurrentProcess();
        WorkingSet64 = proc.WorkingSet64;
        PrivateMemorySize64 = proc.PrivateMemorySize64;
        _logger.Debug(
            $"工作集 {WorkingSetMb}MB；私有提交 {PrivateMemoryMb}MB / {HardLimitMb}MB" +
            $"（{UsagePercent:F1}%）",
            "Memory");
    }

    /// <summary>定时检查私有提交，异常写入日志而不是静默忽略。</summary>
    private void CheckMemory()
    {
        try
        {
            RefreshMemory();
            if (PrivateMemorySize64 > _criticalThresholdBytes)
            {
                _logger.Warning(
                    $"进程私有提交严重偏高：{PrivateMemoryMb}MB / {HardLimitMb}MB" +
                    $"（工作集 {WorkingSetMb}MB），触发强制 GC",
                    "Memory");
                CollectGarbage();
                RefreshMemory();
                NotifyCriticalMemory();
            }
            else if (PrivateMemorySize64 > _alertThresholdBytes)
            {
                _logger.Warning(
                    $"进程私有提交偏高：{PrivateMemoryMb}MB / {HardLimitMb}MB" +
                    $"（工作集 {WorkingSetMb}MB，{UsagePercent:F1}%）",
                    "Memory");
            }
        }
        catch (Exception ex)
        {
            _logger.Error("读取进程内存或执行内存告警失败", ex, "Memory");
        }
    }

    /// <summary>按三分钟间隔发送严重内存告警。</summary>
    private void NotifyCriticalMemory()
    {
        if ((DateTime.Now - _lastAlertTime).TotalMinutes < 3)
        {
            return;
        }

        _notificationService.Notify(
            "内存告警",
            $"私有提交 {PrivateMemoryMb}MB / {HardLimitMb}MB，工作集 {WorkingSetMb}MB，已尝试回收",
            isBuy: false);
        _lastAlertTime = DateTime.Now;
    }

    /// <summary>执行两轮完整 GC，并等待终结器完成。</summary>
    private static void CollectGarbage()
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
    }

    /// <summary>手动回收后重新采样并报告两项内存指标。</summary>
    public void ForceCollect()
    {
        CollectGarbage();
        RefreshMemory();
        _logger.Info(
            $"手动 GC 完成：工作集 {WorkingSetMb}MB，私有提交 {PrivateMemoryMb}MB / {HardLimitMb}MB",
            "Memory");
    }

    public void Dispose() => _timer.Dispose();
}
