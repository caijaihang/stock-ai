using System.Text;
using System.Text.Json;
using StockAutoTrader.Infrastructure.Services;
using Xunit;

namespace StockAutoTrader.Tests.Services;

/// <summary>
/// 验证股票分组持久化、规范化及文件异常行为。
/// </summary>
public sealed class StockGroupStoreTests
{
    [Fact]
    public void Load_MissingFile_ReturnsEmptyWithoutCreatingFile()
    {
        using var file = new TestFile();
        var store = new StockGroupStore(file.FilePath);

        var groups = store.Load();

        Assert.Empty(groups);
        Assert.False(File.Exists(file.FilePath));
    }

    [Fact]
    public void AddStock_NormalizesSortsDeduplicatesAndPersistsUtf8Json()
    {
        using var file = new TestFile();
        var store = new StockGroupStore(file.FilePath);

        store.AddStock("  自选股  ", " 000001 ");
        store.AddStock("Alpha", "600000");
        store.AddStock("自选股", "600000");
        store.AddStock("自选股", "000001");

        var groups = new StockGroupStore(file.FilePath).Load();
        Assert.Equal(new[] { "Alpha", "自选股" }, groups.Select(group => group.Name).ToArray());
        Assert.Equal(new[] { "600000" }, groups[0].Codes);
        Assert.Equal(new[] { "000001", "600000" }, groups[1].Codes);

        var bytes = File.ReadAllBytes(file.FilePath);
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
        using var document = JsonDocument.Parse(bytes);
        Assert.Equal(JsonValueKind.Array, document.RootElement.ValueKind);
        Assert.Empty(Directory.GetFiles(file.DirectoryPath, "*.tmp"));
    }

    [Fact]
    public void Load_ValidJson_NormalizesSortsAndDeduplicates()
    {
        using var file = new TestFile();
        const string json = "[" +
            "{\"Name\":\" Zeta \",\"Codes\":[\" 600000 \",\"000001\",\"000001\"]}," +
            "{\"Name\":\"Alpha\",\"Codes\":[\"300750\"]}" +
            "]";
        File.WriteAllText(file.FilePath, json, new UTF8Encoding(false));
        var store = new StockGroupStore(file.FilePath);

        var groups = store.Load();

        Assert.Equal(new[] { "Alpha", "Zeta" }, groups.Select(group => group.Name).ToArray());
        Assert.Equal(new[] { "300750" }, groups[0].Codes);
        Assert.Equal(new[] { "600000", "000001" }, groups[1].Codes);
    }

    [Fact]
    public void RemoveStock_NormalizesInputsAndKeepsEmptyGroup()
    {
        using var file = new TestFile();
        var store = new StockGroupStore(file.FilePath);
        store.AddStock("Group", "000001");
        store.AddStock("Group", "000002");

        store.RemoveStock(" Group ", " 000001 ");
        store.RemoveStock("Group", "000002");

        var group = Assert.Single(new StockGroupStore(file.FilePath).Load());
        Assert.Equal("Group", group.Name);
        Assert.Empty(group.Codes);
    }

    [Fact]
    public void DeleteGroup_RemovesOnlyRequestedGroup()
    {
        using var file = new TestFile();
        var store = new StockGroupStore(file.FilePath);
        store.AddStock("GroupA", "000001");
        store.AddStock("GroupB", "000002");

        store.DeleteGroup(" GroupA ");

        var group = Assert.Single(new StockGroupStore(file.FilePath).Load());
        Assert.Equal("GroupB", group.Name);
        Assert.Equal(new[] { "000002" }, group.Codes);
    }

    [Fact]
    public void MissingItemsAndDuplicateAdd_DoNotWriteFile()
    {
        using var file = new TestFile();
        var store = new StockGroupStore(file.FilePath);

        store.DeleteGroup("Missing");
        store.RemoveStock("Missing", "000001");
        Assert.False(File.Exists(file.FilePath));

        store.AddStock("Group", "000001");
        var originalBytes = File.ReadAllBytes(file.FilePath);
        var originalTimestamp = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file.FilePath, originalTimestamp);

        store.AddStock(" Group ", " 000001 ");
        store.RemoveStock("Group", "600000");
        store.DeleteGroup("Missing");

        Assert.Equal(originalBytes, File.ReadAllBytes(file.FilePath));
        Assert.Equal(originalTimestamp, File.GetLastWriteTimeUtc(file.FilePath));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t ")]
    public void AddStock_InvalidGroupName_ThrowsArgumentException(string? groupName)
    {
        using var file = new TestFile();
        var store = new StockGroupStore(file.FilePath);

        Assert.Throws<ArgumentException>(() => store.AddStock(groupName!, "000001"));
        Assert.False(File.Exists(file.FilePath));
    }

    [Fact]
    public void RemoveAndDelete_InvalidGroupName_ThrowArgumentException()
    {
        using var file = new TestFile();
        var store = new StockGroupStore(file.FilePath);

        Assert.Throws<ArgumentException>(() => store.RemoveStock(" ", "000001"));
        Assert.Throws<ArgumentException>(() => store.DeleteGroup(" "));
        Assert.False(File.Exists(file.FilePath));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("12345")]
    [InlineData("1234567")]
    [InlineData("12 456")]
    [InlineData("abcdef")]
    public void AddStock_InvalidStockCode_ThrowsArgumentException(string? stockCode)
    {
        using var file = new TestFile();
        var store = new StockGroupStore(file.FilePath);

        Assert.Throws<ArgumentException>(() => store.AddStock("Group", stockCode!));
        Assert.False(File.Exists(file.FilePath));
    }

    [Fact]
    public void RemoveStock_InvalidStockCode_ThrowsArgumentException()
    {
        using var file = new TestFile();
        var store = new StockGroupStore(file.FilePath);

        Assert.Throws<ArgumentException>(() => store.RemoveStock("Group", "ABC"));
        Assert.False(File.Exists(file.FilePath));
    }

    [Fact]
    public void CorruptJson_LoadAndMutationThrowWithoutClearingFile()
    {
        using var file = new TestFile();
        var originalBytes = Encoding.UTF8.GetBytes("{ definitely not json");
        File.WriteAllBytes(file.FilePath, originalBytes);
        var store = new StockGroupStore(file.FilePath);

        var loadException = Assert.Throws<IOException>(() => store.Load());
        var addException = Assert.Throws<IOException>(() => store.AddStock("Group", "000001"));

        Assert.False(string.IsNullOrWhiteSpace(loadException.Message));
        Assert.False(string.IsNullOrWhiteSpace(addException.Message));
        Assert.Equal(originalBytes, File.ReadAllBytes(file.FilePath));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("[null]")]
    [InlineData("[{}]")]
    [InlineData("[{\"Name\":\"Group\"}]")]
    [InlineData("[{\"Codes\":[]}]")]
    [InlineData("[{\"Name\":\" \",\"Codes\":[]}]")]
    [InlineData("[{\"Name\":\"Group\",\"Codes\":null}]")]
    [InlineData("[{\"Name\":\"Group\",\"Codes\":[null]}]")]
    [InlineData("[{\"Name\":\"Group\",\"Codes\":[\"12345\"]}]")]
    [InlineData("[{\"Name\":1,\"Codes\":[]}]")]
    [InlineData("[{\"Name\":\"Group\",\"Codes\":\"000001\"}]")]
    public void Load_InvalidStructure_ThrowsIOException(string json)
    {
        using var file = new TestFile();
        File.WriteAllText(file.FilePath, json, new UTF8Encoding(false));
        var store = new StockGroupStore(file.FilePath);

        var exception = Assert.Throws<IOException>(() => store.Load());

        Assert.False(string.IsNullOrWhiteSpace(exception.Message));
    }

    private sealed class TestFile : IDisposable
    {
        public TestFile()
        {
            DirectoryPath = Path.Combine(
                Path.GetTempPath(),
                "StockGroupStoreTests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(DirectoryPath);
            FilePath = Path.Combine(DirectoryPath, "stock_groups.json");
        }

        public string DirectoryPath { get; }

        public string FilePath { get; }

        public void Dispose()
        {
            if (Directory.Exists(DirectoryPath))
                Directory.Delete(DirectoryPath, recursive: true);
        }
    }
}
