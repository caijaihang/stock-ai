using System.Text;
using System.Text.Json;

namespace StockAutoTrader.Infrastructure.Services;

/// <summary>
/// 持久化股票分组数据。
/// </summary>
public sealed class StockGroupData
{
    public string Name { get; set; } = string.Empty;

    public List<string> Codes { get; set; } = new();
}

/// <summary>
/// 使用 JSON 文件保存股票分组，并通过同目录临时文件原子替换目标文件。
/// </summary>
public sealed class StockGroupStore
{
    private static readonly UTF8Encoding Utf8WithoutBom = new(false, true);
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };
    private readonly string _filePath;

    public StockGroupStore(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            throw new ArgumentException("股票分组文件路径不能为空。", nameof(filePath));

        _filePath = filePath;
    }

    /// <summary>
    /// 读取全部股票分组；文件不存在时返回空列表。
    /// </summary>
    public IReadOnlyList<StockGroupData> Load() => LoadGroups();

    /// <summary>
    /// 向指定分组添加股票，必要时创建分组。
    /// </summary>
    public void AddStock(string groupName, string stockCode)
    {
        var normalizedName = NormalizeGroupName(groupName);
        var normalizedCode = NormalizeStockCode(stockCode);
        var groups = LoadGroups();
        var group = FindGroup(groups, normalizedName);

        if (group != null && group.Codes.Contains(normalizedCode, StringComparer.Ordinal))
            return;

        if (group == null)
        {
            group = new StockGroupData { Name = normalizedName };
            groups.Add(group);
        }

        group.Codes.Add(normalizedCode);
        Save(groups);
    }

    /// <summary>
    /// 从指定分组移除股票；分组或股票不存在时不修改文件。
    /// </summary>
    public void RemoveStock(string groupName, string stockCode)
    {
        var normalizedName = NormalizeGroupName(groupName);
        var normalizedCode = NormalizeStockCode(stockCode);
        var groups = LoadGroups();
        var group = FindGroup(groups, normalizedName);

        if (group == null || !group.Codes.Remove(normalizedCode))
            return;

        Save(groups);
    }

    /// <summary>
    /// 删除指定分组；分组不存在时不修改文件。
    /// </summary>
    public void DeleteGroup(string groupName)
    {
        var normalizedName = NormalizeGroupName(groupName);
        var groups = LoadGroups();

        if (groups.RemoveAll(group => string.Equals(group.Name, normalizedName, StringComparison.Ordinal)) == 0)
            return;

        Save(groups);
    }

    private List<StockGroupData> LoadGroups()
    {
        if (!File.Exists(_filePath))
            return new List<StockGroupData>();

        try
        {
            return ReadGroups();
        }
        catch (IOException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is JsonException or ArgumentException or DecoderFallbackException)
        {
            throw new IOException($"股票分组文件 '{_filePath}' 内容无效。", exception);
        }
    }

    private List<StockGroupData> ReadGroups()
    {
        var json = File.ReadAllText(_filePath, Utf8WithoutBom);
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
            throw InvalidFileStructure();

        var groups = new List<StockGroupData>();
        foreach (var element in document.RootElement.EnumerateArray())
        {
            var loadedGroup = ReadGroup(element);
            var existingGroup = FindGroup(groups, loadedGroup.Name);
            if (existingGroup == null)
            {
                groups.Add(loadedGroup);
                continue;
            }

            foreach (var code in loadedGroup.Codes)
                AddCodeIfMissing(existingGroup, code);
        }

        return groups.OrderBy(group => group.Name, StringComparer.Ordinal).ToList();
    }

    private StockGroupData ReadGroup(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object ||
            !element.TryGetProperty("Name", out var nameElement) ||
            nameElement.ValueKind != JsonValueKind.String ||
            !element.TryGetProperty("Codes", out var codesElement) ||
            codesElement.ValueKind != JsonValueKind.Array)
        {
            throw InvalidFileStructure();
        }

        var group = new StockGroupData
        {
            Name = NormalizeGroupName(nameElement.GetString())
        };

        foreach (var codeElement in codesElement.EnumerateArray())
        {
            if (codeElement.ValueKind != JsonValueKind.String)
                throw InvalidFileStructure();

            AddCodeIfMissing(group, NormalizeStockCode(codeElement.GetString()));
        }

        return group;
    }

    private void Save(List<StockGroupData> groups)
    {
        var directory = Path.GetDirectoryName(_filePath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var orderedGroups = groups.OrderBy(group => group.Name, StringComparer.Ordinal).ToList();
        var json = JsonSerializer.Serialize(orderedGroups, SerializerOptions);
        var tempFilePath = _filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";

        try
        {
            File.WriteAllText(tempFilePath, json, Utf8WithoutBom);
            if (File.Exists(_filePath))
                File.Replace(tempFilePath, _filePath, null);
            else
                File.Move(tempFilePath, _filePath);
        }
        finally
        {
            if (File.Exists(tempFilePath))
                File.Delete(tempFilePath);
        }
    }

    private static string NormalizeGroupName(string? groupName)
    {
        var normalizedName = groupName?.Trim();
        if (string.IsNullOrEmpty(normalizedName))
            throw new ArgumentException("股票分组名称不能为空。", nameof(groupName));

        return normalizedName;
    }

    private static string NormalizeStockCode(string? stockCode)
    {
        var normalizedCode = stockCode?.Trim().ToUpperInvariant();
        if (normalizedCode == null || normalizedCode.Length != 6 ||
            normalizedCode.Any(character => character < '0' || character > '9'))
        {
            throw new ArgumentException("股票代码必须为 6 位数字。", nameof(stockCode));
        }

        return normalizedCode;
    }

    private static StockGroupData? FindGroup(IEnumerable<StockGroupData> groups, string name)
    {
        return groups.FirstOrDefault(group => string.Equals(group.Name, name, StringComparison.Ordinal));
    }

    private static void AddCodeIfMissing(StockGroupData group, string code)
    {
        if (!group.Codes.Contains(code, StringComparer.Ordinal))
            group.Codes.Add(code);
    }

    private IOException InvalidFileStructure()
    {
        return new IOException($"股票分组文件 '{_filePath}' 结构无效。");
    }
}
