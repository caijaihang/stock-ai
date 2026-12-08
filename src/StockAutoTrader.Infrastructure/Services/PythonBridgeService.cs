using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace StockAutoTrader.Infrastructure.Services;

/// <summary>
/// 通用 Python 进程桥接服务，负责安全传参、执行脚本或内联代码并收集输出。
/// </summary>
public class PythonBridgeService
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);
    private static readonly Regex ScriptFileNamePattern = new(
        "^[A-Za-z0-9][A-Za-z0-9_-]*\\.py$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private readonly string _pythonPath;
    private readonly string _scriptsDir;
    private readonly string _scriptsDirPrefix;

    public PythonBridgeService()
        : this(
            "python",
            Path.Combine(StockAutoTrader.Core.PortablePathHelper.GetDataDirectory(), "python_scripts"))
    {
    }

    /// <summary>
    /// 使用指定解释器和脚本目录创建桥接服务，便于独立环境及测试使用。
    /// </summary>
    public PythonBridgeService(string pythonPath, string scriptsDir)
    {
        if (string.IsNullOrWhiteSpace(pythonPath)) throw new ArgumentException("Python 路径不能为空。", nameof(pythonPath));
        if (string.IsNullOrWhiteSpace(scriptsDir)) throw new ArgumentException("脚本目录不能为空。", nameof(scriptsDir));

        _pythonPath = pythonPath;
        _scriptsDir = Path.GetFullPath(scriptsDir);
        _scriptsDirPrefix = Path.EndsInDirectorySeparator(_scriptsDir)
            ? _scriptsDir
            : _scriptsDir + Path.DirectorySeparatorChar;
        Directory.CreateDirectory(_scriptsDir);
    }

    /// <summary>
    /// 执行 Python 脚本并返回输出，默认超时为 30 秒。
    /// </summary>
    /// <param name="scriptPath">脚本路径（绝对路径或相对于 scripts 目录）</param>
    /// <param name="args">命令行参数</param>
    /// <returns>(标准输出, 标准错误, 退出码)</returns>
    public Task<(string stdout, string stderr, int exitCode)> RunScriptAsync(
        string scriptPath, params string[] args) =>
        RunScriptAsync(scriptPath, DefaultTimeout, CancellationToken.None, args);

    /// <summary>使用取消令牌执行 Python 脚本，默认超时为 30 秒。</summary>
    public Task<(string stdout, string stderr, int exitCode)> RunScriptAsync(
        string scriptPath, CancellationToken cancellationToken, params string[] args) =>
        RunScriptAsync(scriptPath, DefaultTimeout, cancellationToken, args);

    /// <summary>使用指定超时和取消令牌执行 Python 脚本。</summary>
    public async Task<(string stdout, string stderr, int exitCode)> RunScriptAsync(
        string scriptPath, TimeSpan timeout, CancellationToken cancellationToken, params string[] args)
    {
        var fullPath = ResolveScriptPath(scriptPath);
        if (!File.Exists(fullPath))
        {
            return (string.Empty, $"脚本不存在：{fullPath}", -1);
        }

        var arguments = BuildArguments(new[] { fullPath }, args);
        return await ExecuteAsync(arguments, timeout, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>执行内联 Python 代码，默认超时为 30 秒。</summary>
    /// <param name="code">Python 代码</param>
    /// <param name="args">命令行参数</param>
    public Task<(string stdout, string stderr, int exitCode)> RunInlineAsync(
        string code, params string[] args) =>
        RunInlineAsync(code, DefaultTimeout, CancellationToken.None, args);

    /// <summary>使用取消令牌执行内联 Python 代码，默认超时为 30 秒。</summary>
    public Task<(string stdout, string stderr, int exitCode)> RunInlineAsync(
        string code, CancellationToken cancellationToken, params string[] args) =>
        RunInlineAsync(code, DefaultTimeout, cancellationToken, args);

    /// <summary>使用指定超时和取消令牌执行内联 Python 代码。</summary>
    public Task<(string stdout, string stderr, int exitCode)> RunInlineAsync(
        string code, TimeSpan timeout, CancellationToken cancellationToken, params string[] args)
    {
        if (code is null) throw new ArgumentNullException(nameof(code));

        var arguments = BuildArguments(new[] { "-c", code }, args);
        return ExecuteAsync(arguments, timeout, cancellationToken);
    }

    /// <summary>检查 Python 环境是否可用，启动或执行失败时返回 false。</summary>
    public async Task<bool> IsPythonAvailableAsync()
    {
        try
        {
            var (_, _, exitCode) = await RunInlineAsync("import sys; print(sys.version)").ConfigureAwait(false);
            return exitCode == 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>获取 Python 版本，执行失败或未返回版本时抛出明确异常。</summary>
    public async Task<string> GetPythonVersionAsync()
    {
        var (stdout, stderr, exitCode) = await RunInlineAsync(
            "import sys; print(sys.version.split()[0])").ConfigureAwait(false);
        if (exitCode != 0)
        {
            throw new InvalidOperationException($"获取 Python 版本失败，退出码 {exitCode}：{stderr}");
        }
        if (string.IsNullOrWhiteSpace(stdout))
        {
            throw new InvalidOperationException("获取 Python 版本失败：解释器未返回版本信息。");
        }

        return stdout;
    }

    /// <summary>保存简单命名的 .py 脚本到 scripts 目录。</summary>
    /// <param name="fileName">不含目录的文件名</param>
    /// <param name="content">脚本内容</param>
    public string SaveScript(string fileName, string content)
    {
        if (!IsSimpleScriptFileName(fileName))
        {
            throw new ArgumentException("只允许简单的 .py 文件名，不能包含目录或路径穿越。", nameof(fileName));
        }

        Directory.CreateDirectory(_scriptsDir);
        var path = Path.Combine(_scriptsDir, fileName);
        File.WriteAllText(path, content, Encoding.UTF8);
        return path;
    }

    /// <summary>获取 scripts 目录顶层的有效 Python 脚本文件名。</summary>
    public List<string> ListScripts()
    {
        if (!Directory.Exists(_scriptsDir)) return new List<string>();

        return Directory.EnumerateFiles(_scriptsDir, "*", SearchOption.TopDirectoryOnly)
            .Select(path => Path.GetFileName(path)!)
            .Where(IsSimpleScriptFileName)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private string ResolveScriptPath(string scriptPath)
    {
        if (string.IsNullOrWhiteSpace(scriptPath)) throw new ArgumentException("脚本路径不能为空。", nameof(scriptPath));

        var isRelative = !Path.IsPathRooted(scriptPath);
        var fullPath = Path.GetFullPath(isRelative ? Path.Combine(_scriptsDir, scriptPath) : scriptPath);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (isRelative && !fullPath.StartsWith(_scriptsDirPrefix, comparison))
        {
            throw new ArgumentException("相对脚本路径不能逃逸 scripts 目录。", nameof(scriptPath));
        }

        return fullPath;
    }

    private async Task<(string stdout, string stderr, int exitCode)> ExecuteAsync(
        IReadOnlyCollection<string> arguments, TimeSpan timeout, CancellationToken cancellationToken)
    {
        ValidateTimeout(timeout);
        cancellationToken.ThrowIfCancellationRequested();

        using var process = new Process { StartInfo = CreateStartInfo(arguments) };
        StartProcess(process);
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        using var linkedCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linkedCancellation.CancelAfter(timeout);

        try
        {
            await process.WaitForExitAsync(linkedCancellation.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!process.HasExited)
        {
            await TerminateAsync(process, stdoutTask, stderrTask).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException("Python 执行已取消，进程树已终止。", cancellationToken);
            }

            throw new TimeoutException($"Python 执行超时（{timeout.TotalSeconds:0.###} 秒），进程树已终止。");
        }

        var outputs = await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
        return (outputs[0].Trim(), outputs[1].Trim(), process.ExitCode);
    }

    private ProcessStartInfo CreateStartInfo(IEnumerable<string> arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = _pythonPath,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
        return startInfo;
    }

    private void StartProcess(Process process)
    {
        try
        {
            if (process.Start()) return;
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            throw new InvalidOperationException($"无法启动 Python 解释器：{_pythonPath}", exception);
        }

        throw new InvalidOperationException($"无法启动 Python 解释器：{_pythonPath}");
    }

    private static async Task TerminateAsync(Process process, Task<string> stdoutTask, Task<string> stderrTask)
    {
        try
        {
            // 超时或取消时终止整棵进程树，避免遗留 Python 子进程。
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) when (process.HasExited)
        {
            // 进程恰好在终止前退出，仍继续回收并读取剩余输出。
        }

        await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
        await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
    }

    private static List<string> BuildArguments(IEnumerable<string> commandArguments, string[]? args)
    {
        var arguments = new List<string>(commandArguments);
        if (args is not null) arguments.AddRange(args);
        return arguments;
    }

    private static void ValidateTimeout(TimeSpan timeout)
    {
        if (timeout != Timeout.InfiniteTimeSpan && timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "超时时间必须大于零，或使用无限超时。");
        }
    }

    private static bool IsSimpleScriptFileName(string fileName) =>
        !string.IsNullOrWhiteSpace(fileName) && ScriptFileNamePattern.IsMatch(fileName);
}
