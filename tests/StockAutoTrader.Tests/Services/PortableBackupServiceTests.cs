using System.IO.Compression;
using Microsoft.Data.Sqlite;
using StockAutoTrader.Infrastructure.Services;
using Xunit;

namespace StockAutoTrader.Tests.Services;

/// <summary>验证完整便携备份与安全暂存恢复。</summary>
public sealed class PortableBackupServiceTests
{
    [Fact]
    public async Task BackupAndPendingRestore_RoundTripsPortableStateBeforeStartup()
    {
        var root = CreateTempDirectory();
        try
        {
            var sourceDirectory = Path.Combine(root, "source");
            var targetDirectory = Path.Combine(root, "target");
            CreateSourceState(sourceDirectory);
            var archivePath = Path.Combine(root, "backup.zip");

            await new PortableBackupService(sourceDirectory).CreateBackupAsync(archivePath);

            using (var archive = ZipFile.OpenRead(archivePath))
            {
                Assert.Contains(archive.Entries, entry => entry.FullName == "appsettings.json");
                Assert.Contains(archive.Entries, entry => entry.FullName == "data/stock_auto_trader.db");
                Assert.Contains(archive.Entries, entry => entry.FullName == "data/stock_groups.json");
                Assert.Contains(archive.Entries, entry => entry.FullName == "data/strategies/trend.json");
                Assert.Contains(archive.Entries, entry => entry.FullName == "data/trading_diary.json");
                Assert.Contains(archive.Entries, entry => entry.FullName == "logs/trading.log");
            }

            var target = new PortableBackupService(targetDirectory);
            await target.ScheduleRestoreAsync(archivePath);
            Assert.False(File.Exists(Path.Combine(targetDirectory, "appsettings.json")));

            Assert.True(target.ApplyPendingRestore());
            Assert.Equal("{\"MarketDataProvider\":\"TdxQuant\"}", File.ReadAllText(Path.Combine(targetDirectory, "appsettings.json")));
            Assert.Equal("分组数据", File.ReadAllText(Path.Combine(targetDirectory, "data", "stock_groups.json")));
            Assert.Equal("策略数据", File.ReadAllText(Path.Combine(targetDirectory, "data", "strategies", "trend.json")));
            Assert.Equal("日记数据", File.ReadAllText(Path.Combine(targetDirectory, "data", "trading_diary.json")));
            Assert.Equal("日志数据", File.ReadAllText(Path.Combine(targetDirectory, "logs", "trading.log")));
            Assert.Equal(42, ReadDatabaseValue(targetDirectory));
            Assert.False(Directory.Exists(Path.Combine(targetDirectory, "restore-pending")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task ScheduleRestore_RejectsEntriesOutsidePayloadDirectory()
    {
        var root = CreateTempDirectory();
        try
        {
            var targetDirectory = Path.Combine(root, "target");
            var archivePath = Path.Combine(root, "malicious.zip");
            using (var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create))
            {
                var entry = archive.CreateEntry("../escaped.txt");
                await using var writer = new StreamWriter(entry.Open());
                await writer.WriteAsync("不允许");
            }

            var target = new PortableBackupService(targetDirectory);
            await Assert.ThrowsAsync<InvalidDataException>(() => target.ScheduleRestoreAsync(archivePath));
            Assert.False(File.Exists(Path.Combine(root, "escaped.txt")));
            Assert.False(target.ApplyPendingRestore());
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "StockAutoTraderTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void CreateSourceState(string appDirectory)
    {
        var dataDirectory = Path.Combine(appDirectory, "data");
        Directory.CreateDirectory(Path.Combine(dataDirectory, "strategies"));
        Directory.CreateDirectory(Path.Combine(appDirectory, "logs"));
        File.WriteAllText(Path.Combine(appDirectory, "appsettings.json"), "{\"MarketDataProvider\":\"TdxQuant\"}");
        File.WriteAllText(Path.Combine(dataDirectory, "stock_groups.json"), "分组数据");
        File.WriteAllText(Path.Combine(dataDirectory, "strategies", "trend.json"), "策略数据");
        File.WriteAllText(Path.Combine(dataDirectory, "trading_diary.json"), "日记数据");
        File.WriteAllText(Path.Combine(appDirectory, "logs", "trading.log"), "日志数据");
        // Pooling=False：连接池会保留文件句柄，Windows 上无法在测试结束时删除临时目录。
        using var connection = new SqliteConnection($"Data Source={Path.Combine(dataDirectory, "stock_auto_trader.db")};Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "CREATE TABLE BackupValue(Value INTEGER); INSERT INTO BackupValue VALUES(42);";
        command.ExecuteNonQuery();
    }

    private static int ReadDatabaseValue(string appDirectory)
    {
        var path = Path.Combine(appDirectory, "data", "stock_auto_trader.db");
        using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Value FROM BackupValue";
        return Convert.ToInt32(command.ExecuteScalar());
    }
}
