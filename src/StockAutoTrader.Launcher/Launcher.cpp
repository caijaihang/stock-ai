#include <windows.h>

#include <string>
#include <vector>

namespace
{
constexpr SIZE_T kProcessMemoryLimitBytes = 2ULL * 1024ULL * 1024ULL * 1024ULL;
constexpr wchar_t kAppFileName[] = L"StockAutoTrader.App.exe";
constexpr wchar_t kErrorTitle[] = L"StockAutoTrader 启动失败";

/// <summary>仅负责关闭非空 Win32 句柄，避免失败路径泄漏。</summary>
class ScopedHandle
{
public:
    explicit ScopedHandle(HANDLE handle = nullptr) : handle_(handle) {}
    ~ScopedHandle() { Reset(); }

    ScopedHandle(const ScopedHandle&) = delete;
    ScopedHandle& operator=(const ScopedHandle&) = delete;

    HANDLE Get() const { return handle_; }

    void Reset(HANDLE handle = nullptr)
    {
        if (handle_ != nullptr)
        {
            CloseHandle(handle_);
        }
        handle_ = handle;
    }

private:
    HANDLE handle_;
};

/// <summary>显示启动错误，并返回可供调用方观察的 Win32 错误码。</summary>
DWORD ReportError(const std::wstring& operation, DWORD error)
{
    wchar_t* systemMessage = nullptr;
    const DWORD flags = FORMAT_MESSAGE_ALLOCATE_BUFFER |
                        FORMAT_MESSAGE_FROM_SYSTEM |
                        FORMAT_MESSAGE_IGNORE_INSERTS;
    const DWORD length = FormatMessageW(
        flags, nullptr, error, 0, reinterpret_cast<wchar_t*>(&systemMessage), 0, nullptr);

    std::wstring message = operation + L"\n\n";
    if (length > 0 && systemMessage != nullptr)
    {
        message.append(systemMessage, length);
    }
    else
    {
        message += L"Windows 错误码：" + std::to_wstring(error);
    }
    if (systemMessage != nullptr)
    {
        LocalFree(systemMessage);
    }

    OutputDebugStringW(message.c_str());
    MessageBoxW(nullptr, message.c_str(), kErrorTitle, MB_OK | MB_ICONERROR);
    return error == ERROR_SUCCESS ? ERROR_GEN_FAILURE : error;
}

/// <summary>获取启动器完整路径；缓冲区不足时扩容以支持长路径。</summary>
std::wstring GetLauncherPath(DWORD& error)
{
    DWORD capacity = MAX_PATH;
    while (capacity <= 32768)
    {
        std::wstring path(capacity, L'\0');
        SetLastError(ERROR_SUCCESS);
        const DWORD length = GetModuleFileNameW(nullptr, path.data(), capacity);
        if (length == 0)
        {
            error = GetLastError();
            return {};
        }
        if (length < capacity - 1 ||
            (length == capacity - 1 && GetLastError() != ERROR_INSUFFICIENT_BUFFER))
        {
            path.resize(length);
            return path;
        }
        capacity *= 2;
    }

    error = ERROR_INSUFFICIENT_BUFFER;
    return {};
}

/// <summary>跳过原始命令行中的启动器路径，原样保留其余参数。</summary>
const wchar_t* SkipExecutableName(const wchar_t* commandLine)
{
    const wchar_t* cursor = commandLine;
    while (*cursor == L' ' || *cursor == L'\t')
    {
        ++cursor;
    }

    if (*cursor == L'"')
    {
        ++cursor;
        while (*cursor != L'\0' && *cursor != L'"')
        {
            ++cursor;
        }
        if (*cursor == L'"')
        {
            ++cursor;
        }
    }
    else
    {
        while (*cursor != L'\0' && *cursor != L' ' && *cursor != L'\t')
        {
            ++cursor;
        }
    }
    return cursor;
}

/// <summary>以挂起状态启动同目录应用，确保其运行前即可关联 Job。</summary>
bool CreateSuspendedApp(
    const std::wstring& appPath,
    PROCESS_INFORMATION& processInfo,
    ScopedHandle& process,
    ScopedHandle& thread,
    DWORD& error)
{
    std::wstring commandLine = L"\"" + appPath + L"\"";
    commandLine += SkipExecutableName(GetCommandLineW());
    std::vector<wchar_t> mutableCommandLine(commandLine.begin(), commandLine.end());
    mutableCommandLine.push_back(L'\0');

    const size_t separator = appPath.find_last_of(L"\\/");
    const std::wstring workingDirectory = appPath.substr(0, separator + 1);
    STARTUPINFOW startupInfo{};
    startupInfo.cb = static_cast<DWORD>(sizeof(startupInfo));
    const BOOL created = CreateProcessW(
        appPath.c_str(), mutableCommandLine.data(), nullptr, nullptr, FALSE,
        CREATE_SUSPENDED | CREATE_UNICODE_ENVIRONMENT, nullptr,
        workingDirectory.c_str(), &startupInfo, &processInfo);
    if (!created)
    {
        error = GetLastError();
        return false;
    }

    process.Reset(processInfo.hProcess);
    thread.Reset(processInfo.hThread);
    return true;
}

/// <summary>为应用设置 2 GiB 私有提交上限，并在恢复线程前完成关联。</summary>
bool ApplyProcessMemoryLimit(HANDLE process, ScopedHandle& job, DWORD& error)
{
    job.Reset(CreateJobObjectW(nullptr, nullptr));
    if (job.Get() == nullptr)
    {
        error = GetLastError();
        return false;
    }

    JOBOBJECT_EXTENDED_LIMIT_INFORMATION limits{};
    limits.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_PROCESS_MEMORY;
    limits.ProcessMemoryLimit = kProcessMemoryLimitBytes;
    if (!SetInformationJobObject(
            job.Get(), JobObjectExtendedLimitInformation, &limits,
            static_cast<DWORD>(sizeof(limits))))
    {
        error = GetLastError();
        return false;
    }
    if (!AssignProcessToJobObject(job.Get(), process))
    {
        error = GetLastError();
        return false;
    }
    return true;
}

/// <summary>等待应用退出并读取其原始退出码。</summary>
bool WaitForApp(HANDLE process, DWORD& exitCode, DWORD& error)
{
    if (WaitForSingleObject(process, INFINITE) != WAIT_OBJECT_0)
    {
        error = GetLastError();
        return false;
    }
    if (!GetExitCodeProcess(process, &exitCode))
    {
        error = GetLastError();
        return false;
    }
    return true;
}

/// <summary>执行启动、限制、恢复和退出码转发流程。</summary>
DWORD RunLauncher()
{
    DWORD error = ERROR_SUCCESS;
    const std::wstring launcherPath = GetLauncherPath(error);
    if (launcherPath.empty())
    {
        return ReportError(L"无法获取启动器路径。", error);
    }

    const size_t separator = launcherPath.find_last_of(L"\\/");
    if (separator == std::wstring::npos)
    {
        return ReportError(L"无法定位应用目录。", ERROR_PATH_NOT_FOUND);
    }
    const std::wstring appPath = launcherPath.substr(0, separator + 1) + kAppFileName;

    PROCESS_INFORMATION processInfo{};
    ScopedHandle process;
    ScopedHandle thread;
    if (!CreateSuspendedApp(appPath, processInfo, process, thread, error))
    {
        return ReportError(L"无法启动 " + appPath, error);
    }

    ScopedHandle job;
    if (!ApplyProcessMemoryLimit(process.Get(), job, error))
    {
        TerminateProcess(process.Get(), error);
        return ReportError(L"无法为应用设置 2 GiB 进程私有提交上限。", error);
    }
    if (ResumeThread(thread.Get()) == static_cast<DWORD>(-1))
    {
        error = GetLastError();
        TerminateProcess(process.Get(), error);
        return ReportError(L"无法恢复应用主线程。", error);
    }
    thread.Reset();

    DWORD exitCode = ERROR_GEN_FAILURE;
    if (!WaitForApp(process.Get(), exitCode, error))
    {
        return ReportError(L"无法获取应用退出状态。", error);
    }
    return exitCode;
}
} // namespace

/// <summary>Win32 GUI 入口；启动失败返回 Win32 错误，否则原样返回应用退出码。</summary>
int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int)
{
    return static_cast<int>(RunLauncher());
}
