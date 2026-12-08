using System.IO.Compression;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StockAutoTrader.Infrastructure.Services;

/// <summary>
/// 完整便携备份服务：归档设置、SQLite、分组、策略、日记、订单及日志。
/// 恢复先安全解包到暂存目录，下次启动且文件尚未打开时再替换正式数据。
/// </summary>
public sealed class PortableBackupService
{
    private const int FormatVersion = 1;
    private const string ManifestName = "manifest.json";
    private const string ReadyMarkerName = "ready.marker";
    private readonly string _appDirectory;
    private readonly string _pendingDirectory;
    private readonly string _rollbackDirectory;

    private sealed record BackupManifest(int Version, DateTimeOffset CreatedAt);

    /// <summary>使用当前便携程序目录创建服务。</summary>
    public PortableBackupService() : this(StockAutoTrader.Core.PortablePathHelper.AppDirectory)
    {
    }

    /// <summary>使用指定程序目录创建服务，便于隔离测试。</summary>
    public PortableBackupService(string appDirectory)
    {
        if (string.IsNullOrWhiteSpace(appDirectory))
            throw new ArgumentException("程序目录不能为空。", nameof(appDirectory));
        _appDirectory = Path.GetFullPath(appDirectory);
        _pendingDirectory = Path.Combine(_appDirectory, "restore-pending");
        _rollbackDirectory = Path.Combine(_appDirectory, "restore-rollback");
    }

    /// <summary>创建包含完整便携状态的 ZIP；SQLite 使用在线备份保证一致性。</summary>
    public async Task CreateBackupAsync(string destinationPath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(destinationPath))
            throw new ArgumentException("备份路径不能为空。", nameof(destinationPath));
        var fullDestination = Path.GetFullPath(destinationPath);
        var parent = Path.GetDirectoryName(fullDestination)
            ?? throw new InvalidOperationException("无法确定备份目录。");
        Directory.CreateDirectory(parent);
        var staging = Path.Combine(Path.GetTempPath(), "StockAutoTraderBackup", Guid.NewGuid().ToString("N"));
        try
        {
            await Task.Run(() => BuildSnapshot(staging, fullDestination, cancellationToken), cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (File.Exists(fullDestination)) File.Delete(fullDestination);
            ZipFile.CreateFromDirectory(staging, fullDestination, CompressionLevel.Optimal, false);
        }
        finally
        {
            DeleteDirectory(staging);
        }
    }

    /// <summary>校验并解包到暂存目录；此过程不会修改当前设置、数据库或日志。</summary>
    public async Task ScheduleRestoreAsync(string archivePath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(archivePath) || !File.Exists(archivePath))
            throw new FileNotFoundException("恢复包不存在。", archivePath);
        DeleteDirectory(_pendingDirectory);
        var payload = Path.Combine(_pendingDirectory, "payload");
        Directory.CreateDirectory(payload);
        try
        {
            await ExtractArchiveAsync(archivePath, payload, cancellationToken);
            ValidatePayload(payload);
            await File.WriteAllTextAsync(
                Path.Combine(_pendingDirectory, ReadyMarkerName),
                DateTimeOffset.Now.ToString("O"), cancellationToken);
        }
        catch
        {
            DeleteDirectory(_pendingDirectory);
            throw;
        }
    }

    /// <summary>在应用服务启动前应用已校验恢复包；返回 false 表示没有待恢复数据。</summary>
    public bool ApplyPendingRestore()
    {
        if (!File.Exists(Path.Combine(_pendingDirectory, ReadyMarkerName))) return false;
        var payload = Path.Combine(_pendingDirectory, "payload");
        ValidatePayload(payload);
        DeleteDirectory(_rollbackDirectory);
        Directory.CreateDirectory(_rollbackDirectory);
        var applied = new List<string>();
        try
        {
            SwapPayloadPath(payload, "appsettings.json", applied);
            SwapPayloadPath(payload, "data", applied);
            SwapPayloadPath(payload, "logs", applied);
        }
        catch
        {
            Rollback(applied);
            throw;
        }
        DeleteDirectory(_rollbackDirectory);
        DeleteDirectory(_pendingDirectory);
        return true;
    }

    /// <summary>在临时目录生成归档内容，跳过数据库活动日志和旧备份文件。</summary>
    private void BuildSnapshot(string staging, string destination, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(staging);
        var manifest = new BackupManifest(FormatVersion, DateTimeOffset.Now);
        File.WriteAllText(Path.Combine(staging, ManifestName),
            JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
        CopyFileIfExists(Path.Combine(_appDirectory, "appsettings.json"),
            Path.Combine(staging, "appsettings.json"));
        var databasePath = Path.Combine(_appDirectory, "data", "stock_auto_trader.db");
        CopyDirectory(Path.Combine(_appDirectory, "data"), Path.Combine(staging, "data"),
            databasePath, destination, cancellationToken);
        CopyDirectory(Path.Combine(_appDirectory, "logs"), Path.Combine(staging, "logs"),
            databasePath, destination, cancellationToken);
        BackupDatabase(databasePath, Path.Combine(staging, "data", "stock_auto_trader.db"));
    }

    /// <summary>递归复制数据文件；日志允许其他进程继续写入或删除。</summary>
    private static void CopyDirectory(string source, string destination, string databasePath,
        string archivePath, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(source)) return;
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsDatabaseFile(file, databasePath) || PathsEqual(file, archivePath)) continue;
            CopyFileIfExists(file, Path.Combine(destination, Path.GetFileName(file)));
        }
        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)),
                databasePath, archivePath, cancellationToken);
        }
    }

    /// <summary>使用共享读取复制单个文件，并确保目标父目录存在。</summary>
    private static void CopyFileIfExists(string source, string destination)
    {
        if (!File.Exists(source)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        using var input = new FileStream(source, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None);
        input.CopyTo(output);
    }

    /// <summary>通过 SQLite Backup API 复制数据库当前一致视图。
    /// 使用 Pooling=False：连接池会保留文件句柄，Windows 上会导致后续移动/删除失败。</summary>
    private static void BackupDatabase(string sourcePath, string destinationPath)
    {
        if (!File.Exists(sourcePath)) return;
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        using var source = new SqliteConnection($"Data Source={sourcePath};Mode=ReadOnly;Pooling=False");
        using var destination = new SqliteConnection($"Data Source={destinationPath};Pooling=False");
        source.Open();
        destination.Open();
        source.BackupDatabase(destination);
    }

    /// <summary>逐项安全解包，统一分隔符后阻止绝对路径和 .. 路径穿越。</summary>
    private static async Task ExtractArchiveAsync(string archivePath, string payload,
        CancellationToken cancellationToken)
    {
        using var archive = ZipFile.OpenRead(archivePath);
        var root = Path.GetFullPath(payload);
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var destination = GetSafeEntryPath(root, entry.FullName);
            if (entry.FullName.EndsWith("/") || entry.FullName.EndsWith("\\"))
            {
                Directory.CreateDirectory(destination);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            await using var input = entry.Open();
            await using var output = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None);
            await input.CopyToAsync(output, cancellationToken);
        }
    }

    /// <summary>计算归档项目标路径，并确保其位于暂存目录内。</summary>
    private static string GetSafeEntryPath(string root, string entryName)
    {
        var separator = Path.DirectorySeparatorChar;
        var relative = entryName.Replace('/', separator).Replace('\\', separator);
        if (Path.IsPathRooted(relative)) throw new InvalidDataException("恢复包包含绝对路径。");
        var destination = Path.GetFullPath(Path.Combine(root, relative));
        var prefix = root.TrimEnd(separator) + separator;
        if (!destination.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidDataException("恢复包包含越界路径，已拒绝恢复。");
        return destination;
    }

    /// <summary>校验清单版本、设置 JSON 和 SQLite quick_check。</summary>
    private static void ValidatePayload(string payload)
    {
        var manifestPath = Path.Combine(payload, ManifestName);
        if (!File.Exists(manifestPath)) throw new InvalidDataException("恢复包缺少清单。");
        var manifest = JsonSerializer.Deserialize<BackupManifest>(File.ReadAllText(manifestPath));
        if (manifest?.Version != FormatVersion) throw new InvalidDataException("恢复包版本不受支持。");
        var settingsPath = Path.Combine(payload, "appsettings.json");
        if (File.Exists(settingsPath))
            _ = JsonSerializer.Deserialize<ServiceSettings>(File.ReadAllText(settingsPath))
                ?? throw new InvalidDataException("恢复包设置为空。");
        ValidateDatabase(Path.Combine(payload, "data", "stock_auto_trader.db"));
    }

    /// <summary>确认暂存数据库可打开且 SQLite quick_check 返回 ok。
    /// Pooling=False 确保校验后立即释放文件，Windows 上才能移动恢复目录。</summary>
    private static void ValidateDatabase(string path)
    {
        if (!File.Exists(path)) return;
        using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA quick_check;";
        if (!string.Equals(Convert.ToString(command.ExecuteScalar()), "ok", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("恢复包中的 SQLite 数据库校验失败。");
    }

    /// <summary>将单个正式文件或目录移入回滚区，再移入恢复版本。</summary>
    private void SwapPayloadPath(string payload, string name, ICollection<string> applied)
    {
        var staged = Path.Combine(payload, name);
        if (!PathExists(staged)) return;
        var target = Path.Combine(_appDirectory, name);
        var rollback = Path.Combine(_rollbackDirectory, name);
        if (PathExists(target)) MovePath(target, rollback);
        applied.Add(name);
        MovePath(staged, target);
    }

    /// <summary>替换失败时按相反顺序恢复旧文件，避免留下半套数据。</summary>
    private void Rollback(IEnumerable<string> applied)
    {
        foreach (var name in applied.Reverse())
        {
            var target = Path.Combine(_appDirectory, name);
            var rollback = Path.Combine(_rollbackDirectory, name);
            DeletePath(target);
            if (PathExists(rollback)) MovePath(rollback, target);
        }
    }

    private static bool IsDatabaseFile(string path, string databasePath)
        => PathsEqual(path, databasePath) || PathsEqual(path, databasePath + "-wal")
            || PathsEqual(path, databasePath + "-shm");

    private static bool PathsEqual(string left, string right)
        => string.Equals(Path.GetFullPath(left), Path.GetFullPath(right),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private static bool PathExists(string path) => File.Exists(path) || Directory.Exists(path);

    private static void MovePath(string source, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        if (Directory.Exists(source)) Directory.Move(source, destination);
        else File.Move(source, destination);
    }

    private static void DeletePath(string path)
    {
        if (File.Exists(path)) File.Delete(path);
        else if (Directory.Exists(path)) Directory.Delete(path, true);
    }

    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path)) Directory.Delete(path, true);
    }
}
