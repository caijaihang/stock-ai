using StockAutoTrader.Core.Interfaces;
using StockAutoTrader.Infrastructure.Services;
using Xunit;

namespace StockAutoTrader.Tests.Services;

/// <summary>验证内存监控分别报告工作集、私有提交和进程硬上限。</summary>
public class MemoryMonitorServiceTests
{
    [Fact]
    public void RefreshMemory_ReportsBothMetricsAndTwoGiBLimit()
    {
        // 使用极高告警阈值，避免测试进程触发 GC 或通知。
        var logger = new RecordingLogger();
        using var service = new MemoryMonitorService(
            new NoopNotificationService(), logger,
            alertThresholdMb: 1_000_000,
            criticalThresholdMb: 1_000_000,
            checkIntervalMs: 600_000);

        service.RefreshMemory();

        Assert.Equal(2048, service.HardLimitMb);
        Assert.True(service.WorkingSet64 > 0);
        Assert.True(service.PrivateMemorySize64 > 0);
        Assert.Equal(service.WorkingSet64 / (1024 * 1024), service.WorkingSetMb);
        Assert.Equal(service.PrivateMemorySize64 / (1024 * 1024), service.PrivateMemoryMb);
        Assert.Equal(service.PrivateMemoryMb, service.CurrentMemoryMb);
    }

    [Fact]
    public void UsagePercent_UsesPrivateCommitInsteadOfWorkingSet()
    {
        var logger = new RecordingLogger();
        using var service = new MemoryMonitorService(
            new NoopNotificationService(), logger,
            alertThresholdMb: 1_000_000,
            criticalThresholdMb: 1_000_000,
            checkIntervalMs: 600_000);

        service.RefreshMemory();

        var expected = (double)service.PrivateMemorySize64 / (2048d * 1024 * 1024) * 100;
        Assert.Equal(expected, service.UsagePercent, precision: 10);
        Assert.Contains(
            logger.DebugMessages,
            message => message.Contains("工作集") &&
                       message.Contains("私有提交") &&
                       message.Contains("2048MB"));
    }

    /// <summary>记录监控输出，避免依赖真实日志文件。</summary>
    private sealed class RecordingLogger : ILoggerService
    {
        public List<string> DebugMessages { get; } = new();

        public void Debug(string message, string category = "General", string stockCode = "")
            => DebugMessages.Add(message);

        public void Info(string message, string category = "General", string stockCode = "")
        {
        }

        public void Warning(string message, string category = "General", string stockCode = "")
        {
        }

        public void Error(
            string message, Exception? exception = null,
            string category = "General", string stockCode = "")
        {
        }

        public void MarketData(string stockCode, string message)
        {
        }

        public void Strategy(string stockCode, string message)
        {
        }

        public void Order(string stockCode, string message)
        {
        }

        public void Trade(string stockCode, string message)
        {
        }
    }
}
