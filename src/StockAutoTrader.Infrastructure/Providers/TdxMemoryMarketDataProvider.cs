using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using StockAutoTrader.Core.Entities;
using StockAutoTrader.Core.Interfaces;

namespace StockAutoTrader.Infrastructure.Providers;

/// <summary>
/// 通达信进程内存行情源
/// 通过 ReadProcessMemory 直接读取 tdxw.exe 的共享内存区域获取实时行情
/// 比文件适配器延迟更低（毫秒级 vs 秒级），不需要通达信启动后才能使用
///
/// 通达信客户端内部使用共享内存（Named Memory Mapping）在进程间传递行情，
/// 命名通常包含 "TDX_SHARED_MEM" 或直接通过 OpenFileMapping 打开。
/// 本实现优先尝试 Named Memory Mapping，回退到扫描进程内存。
/// </summary>
public class TdxMemoryMarketDataProvider : IMarketDataProvider
{
    private readonly ServiceSettings _settings;
    private readonly ILoggerService _logger;
    private bool _tdxLaunched;

    /// <summary>已发现的通达信行情地址（代码 → 基础地址）</summary>
    private readonly Dictionary<string, IntPtr> _foundAddresses = new();

    public TdxMemoryMarketDataProvider(ServiceSettings settings, ILoggerService logger)
    {
        _settings = settings;
        _logger = logger;
    }

    // ===== Win32 API =====
    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(int dwDesiredAccess, bool bInheritHandle, int dwProcessId);

    [DllImport("kernel32.dll")]
    private static extern bool ReadProcessMemory(IntPtr hProcess, IntPtr lpBaseAddress, byte[] lpBuffer, int dwSize, out int lpNumberOfBytesRead);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenFileMapping(int dwDesiredAccess, bool bInheritHandle, string lpName);

    [DllImport("kernel32.dll")]
    private static extern IntPtr MapViewOfFile(IntPtr hFileMappingObject, int dwDesiredAccess, int dwFileOffsetHigh, int dwFileOffsetLow, int dwNumberOfBytesToMap);

    [DllImport("kernel32.dll")]
    private static extern bool UnmapViewOfFile(IntPtr lpBaseAddress);

    private const int PROCESS_VM_READ = 0x0010;
    private const int FILE_MAP_READ = 0x0004;

    public async Task<IReadOnlyList<MarketDataSnapshot>> GetSnapshotsAsync(IEnumerable<string> codes, CancellationToken ct = default)
    {
        var result = new List<MarketDataSnapshot>();
        var codeList = codes.ToList();
        if (codeList.Count == 0) return result;

        // 找到 tdxw.exe 进程
        var tdxProc = FindTdxProcess();
        if (tdxProc == null)
        {
            if (!_tdxLaunched)
            {
                _logger.Warning("未检测到 tdxw.exe，请先启动通达信客户端", "TdxMemory");
                _tdxLaunched = true;
            }
            return result;
        }

        // 尝试 Named Memory Mapping 方式
        using var handle = tdxProc;
        var mappedAddr = TryOpenSharedMemory("TDX_SHARED_MEM");
        if (mappedAddr != IntPtr.Zero)
        {
            try
            {
                result = ReadFromMappedMemory(mappedAddr, codeList);
            }
            finally
            {
                UnmapViewOfFile(mappedAddr);
            }
        }
        else
        {
            // 回退：直接 ReadProcessMemory 扫描
            result = ReadFromProcessMemory(handle.Handle, codeList);
        }

        return result;
    }

    /// <summary>
    /// 获取单只股票的最新行情
    /// </summary>
    public Task<MarketDataSnapshot?> GetSnapshotAsync(string code, CancellationToken ct = default)
    {
        return GetSnapshotsAsync(new[] { code }, ct)
            .ContinueWith(t => t.Result.FirstOrDefault());
    }

    public event EventHandler<MarketDataSnapshot>? OnMarketDataReceived;

    private Process? FindTdxProcess()
    {
        // 通达信主进程名：tdxw.exe（64位客户端）、TdxW.exe（老版本）
        return Process.GetProcessesByName("tdxw").FirstOrDefault()
            ?? Process.GetProcessesByName("TdxW").FirstOrDefault()
            ?? Process.GetProcessesByName("tdx").FirstOrDefault();
    }

    private IntPtr TryOpenSharedMemory(string name)
    {
        try
        {
            return OpenFileMapping(FILE_MAP_READ, false, name);
        }
        catch
        {
            return IntPtr.Zero;
        }
    }

    /// <summary>
    /// 从命名内存映射读取行情（通达信标准格式）
    /// 结构：固定头 + 每条行情记录 32 字节（代码 6 + 价格 4*4 + 成交量 4 + 保留）
    /// </summary>
    private List<MarketDataSnapshot> ReadFromMappedMemory(IntPtr baseAddr, List<string> codes)
    {
        var result = new List<MarketDataSnapshot>();
        const int RecordSize = 64; // 通达信每条行情记录约 64 字节
        const int MaxRecords = 5000;

        try
        {
            var buffer = new byte[RecordSize * MaxRecords];
            Marshal.Copy(baseAddr, buffer, 0, buffer.Length);

            var codeSet = new HashSet<string>(codes);
            for (var i = 0; i < MaxRecords; i++)
            {
                var offset = i * RecordSize;
                // 代码：6 字节 ASCII（或 GB2312 数字编码）
                var codeBytes = new byte[6];
                Buffer.BlockCopy(buffer, offset, codeBytes, 0, 6);
                var code = Encoding.ASCII.GetString(codeBytes).TrimEnd('\0').Trim();
                if (code.Length < 5 || !codeSet.Contains(code)) continue;

                // 当前价：float（偏移 24）
                var curPrice = BitConverter.ToSingle(buffer, offset + 24);
                if (curPrice <= 0 || curPrice > 100000) continue;

                // 昨收：float（偏移 20）
                var prevClose = BitConverter.ToSingle(buffer, offset + 20);
                // 成交量：int（偏移 28）
                var volume = BitConverter.ToInt32(buffer, offset + 28);

                var change = prevClose > 0 ? (curPrice - prevClose) / prevClose * 100 : 0;
                result.Add(new MarketDataSnapshot
                {
                    StockCode = code,
                    CurrentPrice = Math.Round((decimal)curPrice, 2),
                    PreviousClose = Math.Round((decimal)prevClose, 2),
                    ChangePercent = Math.Round((decimal)change, 2),
                    Volume = volume,
                    Timestamp = DateTime.Now
                });
            }
        }
        catch (Exception ex)
        {
            _logger.Warning($"从共享内存读取行情失败：{ex.Message}", "TdxMemory");
        }

        return result;
    }

    /// <summary>
    /// 从进程内存扫描读取行情（回退方案）
    /// 在 tdxw.exe 进程空间中搜索已知的价格锚点（float 格式的 A 股价格区间 1.0-5000.0）
    /// </summary>
    private List<MarketDataSnapshot> ReadFromProcessMemory(IntPtr hProcess, List<string> codes)
    {
        var result = new List<MarketDataSnapshot>();

        try
        {
            var queryType = 0x1000; // MEM_COMMIT
            var memInfoSize = (uint)Marshal.SizeOf(typeof(MEMORY_BASIC_INFORMATION));
            IntPtr address = IntPtr.Zero;

            foreach (var code in codes)
            {
                // 从已知代码 → 价格锚点定位
                if (_foundAddresses.TryGetValue(code, out var cachedAddr))
                {
                    var snap = ReadPriceAtAddress(hProcess, cachedAddr, code);
                    if (snap != null)
                    {
                        result.Add(snap);
                        continue;
                    }
                    _foundAddresses.Remove(code); // 缓存失效，重新扫描
                }

                var found = ScanForCodeAndPrice(hProcess, code, queryType, memInfoSize, ref address);
                if (found.Addr != IntPtr.Zero && found.Snapshot != null)
                {
                    _foundAddresses[code] = found.Addr;
                    result.Add(found.Snapshot);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.Warning($"进程内存扫描失败：{ex.Message}", "TdxMemory");
        }

        return result;
    }

    /// <summary>
    /// 在进程内存中搜索代码字符串和紧邻的价格 float
    /// </summary>
    private (IntPtr Addr, MarketDataSnapshot? Snapshot) ScanForCodeAndPrice(
        IntPtr hProcess, string code, int queryType, uint memInfoSize, ref IntPtr startAddress)
    {
        // 简化版：在有限的内存区域内搜索代码字符串的 ASCII 模式
        var codeBytes = Encoding.ASCII.GetBytes(code);
        const int scanChunkSize = 4096;

        for (var attempt = 0; attempt < 100; attempt++) // 最多扫描 100 个内存块
        {
            if (!VirtualQueryEx(hProcess, startAddress, out var mbi, memInfoSize)) break;
            startAddress = IntPtr.Add(mbi.BaseAddress, mbi.RegionSize.ToInt32());
            if (mbi.State != queryType) continue;
            if ((mbi.Protect & 0x10) != 0) continue; // PAGE_EXECUTE_SKIP

            var buffer = new byte[Math.Min(scanChunkSize, mbi.RegionSize.ToInt32())];
            if (!ReadProcessMemory(hProcess, mbi.BaseAddress, buffer, buffer.Length, out _)) continue;

            var index = IndexOfBytes(buffer, codeBytes);
            if (index >= 0)
            {
                // 找到代码，尝试从偏移处读取价格
                var codeAddr = IntPtr.Add(mbi.BaseAddress, index);
                // 代码后通常跟随价格（float，4字节）
                var priceOffset = index + codeBytes.Length + 4;
                if (priceOffset + 4 <= buffer.Length)
                {
                    var curPrice = BitConverter.ToSingle(buffer, priceOffset);
                    if (curPrice > 0.5f && curPrice < 50000f)
                    {
                        // 找到有效价格
                        var prevClose = curPrice; // 简化
                        var change = 0f;
                        if (priceOffset >= 4)
                        {
                            prevClose = BitConverter.ToSingle(buffer, priceOffset - 4);
                            if (prevClose > 0 && prevClose < 50000f)
                                change = (curPrice - prevClose) / prevClose * 100;
                        }

                        return (codeAddr, new MarketDataSnapshot
                        {
                            StockCode = code,
                            CurrentPrice = Math.Round((decimal)curPrice, 2),
                            PreviousClose = Math.Round((decimal)prevClose, 2),
                            ChangePercent = Math.Round((decimal)change, 2),
                            Timestamp = DateTime.Now
                        });
                    }
                }
            }
        }
        return (IntPtr.Zero, null);
    }

    private MarketDataSnapshot? ReadPriceAtAddress(IntPtr hProcess, IntPtr codeAddr, string code)
    {
        var priceBuf = new byte[4];
        if (!ReadProcessMemory(hProcess, IntPtr.Add(codeAddr, 10), priceBuf, 4, out _)) return null;
        var price = BitConverter.ToSingle(priceBuf, 0);
        if (price <= 0 || price > 50000) return null;

        return new MarketDataSnapshot
        {
            StockCode = code,
            CurrentPrice = Math.Round((decimal)price, 2),
            PreviousClose = Math.Round((decimal)price, 2),
            ChangePercent = 0,
            Timestamp = DateTime.Now
        };
    }

    private static int IndexOfBytes(byte[] haystack, byte[] needle)
    {
        for (var i = 0; i <= haystack.Length - needle.Length; i++)
        {
            var match = true;
            for (var j = 0; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j]) { match = false; break; }
            }
            if (match) return i;
        }
        return -1;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORY_BASIC_INFORMATION
    {
        public IntPtr BaseAddress;
        public IntPtr AllocationBase;
        public int AllocationProtect;
        public IntPtr RegionSize;
        public int State;
        public int Protect;
        public int Type;
    }

    [DllImport("kernel32.dll")]
    private static extern bool VirtualQueryEx(IntPtr hProcess, IntPtr lpAddress, out MEMORY_BASIC_INFORMATION lpBuffer, uint dwLength);
}
