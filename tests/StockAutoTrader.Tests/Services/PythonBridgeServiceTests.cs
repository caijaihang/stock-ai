using System.Diagnostics;
using System.Text.Json;
using StockAutoTrader.Infrastructure.Services;
using Xunit;

namespace StockAutoTrader.Tests.Services;

/// <summary>验证 Python 桥接进程的参数传递、生命周期与脚本目录边界。</summary>
public sealed class PythonBridgeServiceTests : IDisposable
{
    private const string SpawnChildCode =
        "import pathlib, subprocess, sys, time; "
        + "child = subprocess.Popen([sys.executable, '-c', 'import time; time.sleep(60)']); "
        + "pathlib.Path(sys.argv[1]).write_text(str(child.pid)); time.sleep(60)";

    private static readonly string PythonCommand = OperatingSystem.IsWindows() ? "python" : "python3";
    private readonly string _tempDirectory = Path.Combine(
        Path.GetTempPath(), "PythonBridgeServiceTests", Guid.NewGuid().ToString("N"));
    private readonly string _scriptsDirectory;

    public PythonBridgeServiceTests()
    {
        _scriptsDirectory = Path.Combine(_tempDirectory, "scripts");
        Directory.CreateDirectory(_scriptsDirectory);
    }

    [Fact]
    public async Task RunInlineAsync_PreservesArgumentsContainingSpacesQuotesAndShellCharacters()
    {
        var service = CreateService();
        var args = new[] { "hello world", "quote\"value", "$(printf hacked)", "line1\nline2" };

        var result = await service.RunInlineAsync(
            "import json, sys; print(json.dumps(sys.argv[1:]))", args);

        Assert.Equal(0, result.exitCode);
        Assert.Equal(args, JsonSerializer.Deserialize<string[]>(result.stdout));
        Assert.Equal(string.Empty, result.stderr);
    }

    [Fact]
    public async Task RunScriptAsync_PreservesRelativeScriptPathAndArguments()
    {
        var service = CreateService();
        const string fileName = "script with spaces.py";
        File.WriteAllText(
            Path.Combine(_scriptsDirectory, fileName),
            "import json, sys; print(json.dumps(sys.argv[1:]))");
        var args = new[] { "value with spaces", "double\"quote", "中文" };

        var result = await service.RunScriptAsync(fileName, args);

        Assert.Equal(0, result.exitCode);
        Assert.Equal(args, JsonSerializer.Deserialize<string[]>(result.stdout));
    }

    [Fact]
    public async Task RunScriptAsync_AllowsExistingAbsoluteScriptPath()
    {
        var service = CreateService();
        var scriptPath = Path.Combine(_tempDirectory, "absolute script.py");
        await File.WriteAllTextAsync(scriptPath, "print(\"absolute\")");

        var result = await service.RunScriptAsync(scriptPath);

        Assert.Equal(0, result.exitCode);
        Assert.Equal("absolute", result.stdout);
    }

    [Fact]
    public async Task RunScriptAsync_ReturnsErrorForMissingScript()
    {
        var result = await CreateService().RunScriptAsync("missing.py");

        Assert.Equal(-1, result.exitCode);
        Assert.Contains("missing.py", result.stderr);
        Assert.Equal(string.Empty, result.stdout);
    }

    [Fact]
    public async Task RunScriptAsync_RejectsRelativePathEscapingScriptsDirectory()
    {
        var service = CreateService();
        await File.WriteAllTextAsync(Path.Combine(_tempDirectory, "outside.py"), "print('unsafe')");

        await Assert.ThrowsAsync<ArgumentException>(() => service.RunScriptAsync("../outside.py"));
    }

    [Theory]
    [InlineData("../outside.py")]
    [InlineData("..\\outside.py")]
    [InlineData("nested/outside.py")]
    [InlineData("/tmp/outside.py")]
    [InlineData("outside.txt")]
    [InlineData(".py")]
    public void SaveScript_RejectsNonSimpleOrNonPythonFileNames(string fileName)
    {
        var service = CreateService();

        Assert.Throws<ArgumentException>(() => service.SaveScript(fileName, "print('unsafe')"));
    }

    [Fact]
    public void SaveScriptAndListScripts_StayWithinScriptsDirectory()
    {
        var service = CreateService();
        var savedPath = service.SaveScript("valid_script-1.py", "print('saved')");
        File.WriteAllText(Path.Combine(_scriptsDirectory, "notes.txt"), "ignored");
        Directory.CreateDirectory(Path.Combine(_scriptsDirectory, "nested"));
        File.WriteAllText(Path.Combine(_scriptsDirectory, "nested", "hidden.py"), "ignored");

        Assert.Equal(Path.Combine(_scriptsDirectory, "valid_script-1.py"), savedPath);
        Assert.Equal("print('saved')", File.ReadAllText(savedPath));
        Assert.Equal(new[] { "valid_script-1.py" }, service.ListScripts());
    }

    [Fact]
    public async Task RunInlineAsync_ReadsAllOutputAndErrorBeforeReturningExitCode()
    {
        const string code = "import sys; sys.stdout.write('x' * 200000); "
            + "sys.stderr.write('y' * 200000); sys.exit(7)";

        var result = await CreateService().RunInlineAsync(code);

        Assert.Equal(7, result.exitCode);
        Assert.Equal(200000, result.stdout.Length);
        Assert.Equal(200000, result.stderr.Length);
    }

    [Fact]
    public async Task RunInlineAsync_TimeoutKillsEntireProcessTree()
    {
        var service = CreateService();
        var pidFile = Path.Combine(_tempDirectory, "child.pid");

        var exception = await Assert.ThrowsAsync<TimeoutException>(() => service.RunInlineAsync(
            SpawnChildCode, TimeSpan.FromSeconds(3), CancellationToken.None, pidFile));

        Assert.Contains("超时", exception.Message);
        var childId = int.Parse(await File.ReadAllTextAsync(pidFile));
        try
        {
            await WaitUntilAsync(() => !IsProcessRunning(childId), TimeSpan.FromSeconds(3));
        }
        finally
        {
            TerminateProcess(childId);
        }
    }

    [Fact]
    public async Task RunInlineAsync_CancellationThrowsOperationCanceledException()
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CreateService().RunInlineAsync(
            "import time; time.sleep(30)", TimeSpan.FromSeconds(30), cancellation.Token));
    }

    [Fact]
    public async Task IsPythonAvailableAsync_ReturnsFalseWhenInterpreterCannotStart()
    {
        var service = CreateService(Path.Combine(_tempDirectory, "missing-python"));

        Assert.False(await service.IsPythonAvailableAsync());
    }

    [Fact]
    public async Task GetPythonVersionAsync_ReturnsActualInterpreterVersion()
    {
        var version = await CreateService().GetPythonVersionAsync();

        Assert.Matches(@"^\d+\.\d+", version);
    }

    [Fact]
    public async Task GetPythonVersionAsync_ThrowsClearErrorWhenInterpreterCannotStart()
    {
        var pythonPath = Path.Combine(_tempDirectory, "missing-python");
        var service = CreateService(pythonPath);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => service.GetPythonVersionAsync());

        Assert.Contains(pythonPath, exception.Message);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDirectory)) Directory.Delete(_tempDirectory, true);
    }

    private PythonBridgeService CreateService(string? pythonPath = null) =>
        new(pythonPath ?? PythonCommand, _scriptsDirectory);

    private static bool IsProcessRunning(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static void TerminateProcess(int processId)
    {
        try
        {
            using var process = Process.GetProcessById(processId);
            if (!process.HasExited) process.Kill(true);
        }
        catch (ArgumentException)
        {
            // 进程已退出，无需清理。
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition())
        {
            if (DateTime.UtcNow >= deadline) throw new TimeoutException("子进程未在执行器退出后清理。");
            await Task.Delay(50);
        }
    }
}
