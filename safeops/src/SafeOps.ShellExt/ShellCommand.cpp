#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shlobj.h>
#include <shobjidl.h>
#include <shellapi.h>
#include <shlwapi.h>

#include <atomic>
#include <fstream>
#include <new>
#include <string>

namespace
{
constexpr CLSID SafeOpsCommandClsid{
    0x0b0cda3e,
    0x7a87,
    0x4f7d,
    {0x9c, 0x36, 0xdf, 0x42, 0xa7, 0x17, 0xb6, 0xe5}};

std::atomic<long> g_objectCount{0};
HMODULE g_module = nullptr;

HRESULT CopyCoTaskString(const wchar_t* value, PWSTR* output)
{
    if (output == nullptr)
    {
        return E_POINTER;
    }

    const size_t length = wcslen(value) + 1;
    auto* buffer = static_cast<PWSTR>(CoTaskMemAlloc(length * sizeof(wchar_t)));
    if (buffer == nullptr)
    {
        return E_OUTOFMEMORY;
    }

    wcscpy_s(buffer, length, value);
    *output = buffer;
    return S_OK;
}

HRESULT ReturnIfFailed(HRESULT hr)
{
    return hr;
}

std::wstring GetLocalAppDataPath()
{
    wchar_t buffer[MAX_PATH]{};
    DWORD length = GetEnvironmentVariableW(L"LOCALAPPDATA", buffer, ARRAYSIZE(buffer));
    if (length == 0 || length >= ARRAYSIZE(buffer))
    {
        return L"";
    }

    return std::wstring(buffer, length);
}

std::wstring CreateManifestPath()
{
    GUID id{};
    if (FAILED(CoCreateGuid(&id)))
    {
        return L"";
    }

    wchar_t guidText[64]{};
    if (StringFromGUID2(id, guidText, ARRAYSIZE(guidText)) == 0)
    {
        return L"";
    }

    std::wstring directory = GetLocalAppDataPath();
    if (directory.empty())
    {
        return L"";
    }

    directory += L"\\Safe File Undo\\ExplorerManifests";
    if (!CreateDirectoryW((GetLocalAppDataPath() + L"\\Safe File Undo").c_str(), nullptr) && GetLastError() != ERROR_ALREADY_EXISTS)
    {
        return L"";
    }

    if (!CreateDirectoryW(directory.c_str(), nullptr) && GetLastError() != ERROR_ALREADY_EXISTS)
    {
        return L"";
    }

    return directory + L"\\" + guidText + L".txt";
}

std::wstring ToOperationName(UINT operation)
{
    switch (operation)
    {
    case FO_COPY:
        return L"Copy";
    case FO_MOVE:
        return L"Move";
    case FO_DELETE:
        return L"Delete";
    case FO_RENAME:
        return L"Rename";
    default:
        return L"";
    }
}

void WriteManifestValue(std::wofstream& manifest, const wchar_t* key, const std::wstring& value)
{
    manifest << key << L"=";
    for (wchar_t ch : value)
    {
        if (ch == L'\r' || ch == L'\n')
        {
            manifest << L' ';
        }
        else
        {
            manifest << ch;
        }
    }

    manifest << L"\n";
}

std::wstring QuoteArgument(const std::wstring& value)
{
    std::wstring quoted = L"\"";
    for (wchar_t ch : value)
    {
        if (ch == L'"')
        {
            quoted += L'\\';
        }

        quoted += ch;
    }

    quoted += L'"';
    return quoted;
}

HRESULT FailManifestWrite(const std::wstring& manifestPath, HRESULT hr)
{
    if (!manifestPath.empty())
    {
        DeleteFileW(manifestPath.c_str());
    }

    return hr;
}

HRESULT WriteSelectionManifest(IShellItemArray* items, std::wstring& manifestPath)
{
    if (items == nullptr)
    {
        return E_INVALIDARG;
    }

    DWORD count = 0;
    HRESULT countResult = items->GetCount(&count);
    if (FAILED(countResult))
    {
        return countResult;
    }
    if (count == 0)
    {
        return E_INVALIDARG;
    }

    manifestPath = CreateManifestPath();
    if (manifestPath.empty())
    {
        return HRESULT_FROM_WIN32(ERROR_PATH_NOT_FOUND);
    }

    std::wofstream manifest(manifestPath, std::ios::out | std::ios::trunc);
    if (!manifest.is_open())
    {
        return HRESULT_FROM_WIN32(ERROR_CANNOT_MAKE);
    }

    for (DWORD index = 0; index < count; ++index)
    {
        IShellItem* item = nullptr;
        HRESULT hr = items->GetItemAt(index, &item);
        if (FAILED(hr))
        {
            manifest.close();
            return FailManifestWrite(manifestPath, hr);
        }

        PWSTR path = nullptr;
        hr = item->GetDisplayName(SIGDN_FILESYSPATH, &path);
        item->Release();
        if (FAILED(hr))
        {
            manifest.close();
            return FailManifestWrite(manifestPath, hr);
        }

        manifest << path << L"\n";
        CoTaskMemFree(path);
        if (!manifest.good())
        {
            manifest.close();
            return FailManifestWrite(manifestPath, HRESULT_FROM_WIN32(ERROR_WRITE_FAULT));
        }
    }

    return S_OK;
}

std::wstring ResolveSafeOpsExecutable()
{
    wchar_t modulePath[MAX_PATH]{};
    DWORD moduleLength = GetModuleFileNameW(g_module, modulePath, ARRAYSIZE(modulePath));
    if (moduleLength > 0 && moduleLength < ARRAYSIZE(modulePath))
    {
        PathRemoveFileSpecW(modulePath);
        std::wstring adjacentExe = std::wstring(modulePath) + L"\\Safe File Undo.exe";
        if (PathFileExistsW(adjacentExe.c_str()))
        {
            return adjacentExe;
        }
    }

    wchar_t pathExe[MAX_PATH]{};
    DWORD pathLength = SearchPathW(nullptr, L"Safe File Undo.exe", nullptr, ARRAYSIZE(pathExe), pathExe, nullptr);
    if (pathLength > 0 && pathLength < ARRAYSIZE(pathExe))
    {
        return std::wstring(pathExe, pathLength);
    }

    return L"";
}

HRESULT LaunchSafeOps(const std::wstring& manifestPath)
{
    std::wstring executablePath = ResolveSafeOpsExecutable();
    if (executablePath.empty())
    {
        DeleteFileW(manifestPath.c_str());
        return HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND);
    }

    std::wstring parameters = L"--ui --from-explorer --manifest " + QuoteArgument(manifestPath);
    HINSTANCE result = ShellExecuteW(nullptr, L"open", executablePath.c_str(), parameters.c_str(), nullptr, SW_SHOWNORMAL);
    if (reinterpret_cast<INT_PTR>(result) <= 32)
    {
        DeleteFileW(manifestPath.c_str());
        return HRESULT_FROM_WIN32(static_cast<DWORD>(reinterpret_cast<INT_PTR>(result)));
    }

    return S_OK;
}

HRESULT RunSafeOpsOperation(const std::wstring& manifestPath, DWORD& exitCode)
{
    exitCode = 1;
    std::wstring executablePath = ResolveSafeOpsExecutable();
    if (executablePath.empty())
    {
        DeleteFileW(manifestPath.c_str());
        return HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND);
    }

    std::wstring parameters = L"--own-explorer-operation --manifest " + QuoteArgument(manifestPath);
    SHELLEXECUTEINFOW executeInfo{};
    executeInfo.cbSize = sizeof(executeInfo);
    executeInfo.fMask = SEE_MASK_NOCLOSEPROCESS;
    executeInfo.lpVerb = L"open";
    executeInfo.lpFile = executablePath.c_str();
    executeInfo.lpParameters = parameters.c_str();
    executeInfo.nShow = SW_HIDE;

    if (!ShellExecuteExW(&executeInfo))
    {
        DWORD error = GetLastError();
        DeleteFileW(manifestPath.c_str());
        return HRESULT_FROM_WIN32(error);
    }

    if (executeInfo.hProcess == nullptr)
    {
        return E_FAIL;
    }

    DWORD waitResult = WaitForSingleObject(executeInfo.hProcess, 30000);
    if (waitResult != WAIT_OBJECT_0)
    {
        CloseHandle(executeInfo.hProcess);
        return HRESULT_FROM_WIN32(waitResult == WAIT_TIMEOUT ? ERROR_TIMEOUT : GetLastError());
    }

    if (!GetExitCodeProcess(executeInfo.hProcess, &exitCode))
    {
        DWORD error = GetLastError();
        CloseHandle(executeInfo.hProcess);
        return HRESULT_FROM_WIN32(error);
    }

    CloseHandle(executeInfo.hProcess);
    return exitCode == 0 ? S_OK : E_FAIL;
}

HRESULT WriteOperationManifest(UINT operation, LPCWSTR source, LPCWSTR destination, std::wstring& manifestPath)
{
    std::wstring operationName = ToOperationName(operation);
    if (operationName.empty() || source == nullptr || source[0] == L'\0')
    {
        return E_NOTIMPL;
    }

    manifestPath = CreateManifestPath();
    if (manifestPath.empty())
    {
        return HRESULT_FROM_WIN32(ERROR_PATH_NOT_FOUND);
    }

    std::wofstream manifest(manifestPath, std::ios::out | std::ios::trunc);
    if (!manifest.is_open())
    {
        return HRESULT_FROM_WIN32(ERROR_CANNOT_MAKE);
    }

    WriteManifestValue(manifest, L"Kind", L"ExplorerOperation");
    WriteManifestValue(manifest, L"Operation", operationName);
    WriteManifestValue(manifest, L"Source", source);
    if (destination != nullptr && destination[0] != L'\0')
    {
        WriteManifestValue(manifest, L"Destination", destination);
    }

    if (!manifest.good())
    {
        manifest.close();
        return FailManifestWrite(manifestPath, HRESULT_FROM_WIN32(ERROR_WRITE_FAULT));
    }

    return S_OK;
}

class SafeOpsExplorerCommand final : public IExplorerCommand, public ICopyHookW
{
public:
    SafeOpsExplorerCommand()
    {
        g_objectCount.fetch_add(1);
    }

    ~SafeOpsExplorerCommand()
    {
        g_objectCount.fetch_sub(1);
    }

    IFACEMETHODIMP QueryInterface(REFIID riid, void** object) override
    {
        if (object == nullptr)
        {
            return E_POINTER;
        }

        *object = nullptr;
        if (riid == IID_IUnknown || riid == IID_IExplorerCommand)
        {
            *object = static_cast<IExplorerCommand*>(this);
            AddRef();
            return S_OK;
        }

        if (riid == IID_ICopyHookW)
        {
            *object = static_cast<ICopyHookW*>(this);
            AddRef();
            return S_OK;
        }

        return E_NOINTERFACE;
    }

    IFACEMETHODIMP_(ULONG) AddRef() override
    {
        return InterlockedIncrement(&_refCount);
    }

    IFACEMETHODIMP_(ULONG) Release() override
    {
        ULONG ref = InterlockedDecrement(&_refCount);
        if (ref == 0)
        {
            delete this;
        }

        return ref;
    }

    IFACEMETHODIMP GetTitle(IShellItemArray*, PWSTR* name) override
    {
        return CopyCoTaskString(L"Safe File Undo...", name);
    }

    IFACEMETHODIMP GetIcon(IShellItemArray*, PWSTR* icon) override
    {
        if (icon == nullptr)
        {
            return E_POINTER;
        }

        *icon = nullptr;
        return E_NOTIMPL;
    }

    IFACEMETHODIMP GetToolTip(IShellItemArray*, PWSTR* tooltip) override
    {
        return CopyCoTaskString(L"Open Safe File Undo for exact file operations", tooltip);
    }

    IFACEMETHODIMP GetCanonicalName(GUID* guidCommandName) override
    {
        if (guidCommandName == nullptr)
        {
            return E_POINTER;
        }

        *guidCommandName = SafeOpsCommandClsid;
        return S_OK;
    }

    IFACEMETHODIMP GetState(IShellItemArray*, BOOL, EXPCMDSTATE* state) override
    {
        if (state == nullptr)
        {
            return E_POINTER;
        }

        *state = ECS_ENABLED;
        return S_OK;
    }

    IFACEMETHODIMP Invoke(IShellItemArray* items, IBindCtx*) override
    {
        std::wstring manifestPath;
        HRESULT manifestResult = WriteSelectionManifest(items, manifestPath);
        if (FAILED(manifestResult))
        {
            return manifestResult;
        }

        return LaunchSafeOps(manifestPath);
    }

    IFACEMETHODIMP GetFlags(EXPCMDFLAGS* flags) override
    {
        if (flags == nullptr)
        {
            return E_POINTER;
        }

        *flags = ECF_DEFAULT;
        return S_OK;
    }

    IFACEMETHODIMP EnumSubCommands(IEnumExplorerCommand** enumCommands) override
    {
        if (enumCommands == nullptr)
        {
            return E_POINTER;
        }

        *enumCommands = nullptr;
        return E_NOTIMPL;
    }

    IFACEMETHODIMP_(UINT) CopyCallback(
        HWND,
        UINT operation,
        UINT,
        LPCWSTR source,
        DWORD,
        LPCWSTR destination,
        DWORD) override
    {
        std::wstring manifestPath;
        HRESULT manifestResult = WriteOperationManifest(operation, source, destination, manifestPath);
        if (FAILED(manifestResult))
        {
            return IDYES;
        }

        DWORD exitCode = 1;
        HRESULT launchResult = RunSafeOpsOperation(manifestPath, exitCode);
        if (FAILED(launchResult) || exitCode != 0)
        {
            return IDYES;
        }

        return IDCANCEL;
    }

private:
    long _refCount = 1;
};

class SafeOpsClassFactory final : public IClassFactory
{
public:
    IFACEMETHODIMP QueryInterface(REFIID riid, void** object) override
    {
        if (object == nullptr)
        {
            return E_POINTER;
        }

        *object = nullptr;
        if (riid == IID_IUnknown || riid == IID_IClassFactory)
        {
            *object = static_cast<IClassFactory*>(this);
            AddRef();
            return S_OK;
        }

        return E_NOINTERFACE;
    }

    IFACEMETHODIMP_(ULONG) AddRef() override
    {
        return InterlockedIncrement(&_refCount);
    }

    IFACEMETHODIMP_(ULONG) Release() override
    {
        ULONG ref = InterlockedDecrement(&_refCount);
        if (ref == 0)
        {
            delete this;
        }

        return ref;
    }

    IFACEMETHODIMP CreateInstance(IUnknown* outer, REFIID riid, void** object) override
    {
        if (outer != nullptr)
        {
            return CLASS_E_NOAGGREGATION;
        }

        auto* command = new (std::nothrow) SafeOpsExplorerCommand();
        if (command == nullptr)
        {
            return E_OUTOFMEMORY;
        }

        HRESULT hr = command->QueryInterface(riid, object);
        command->Release();
        return hr;
    }

    IFACEMETHODIMP LockServer(BOOL lock) override
    {
        if (lock)
        {
            g_objectCount.fetch_add(1);
        }
        else
        {
            g_objectCount.fetch_sub(1);
        }

        return S_OK;
    }

private:
    long _refCount = 1;
};
}

BOOL APIENTRY DllMain(HMODULE module, DWORD reason, LPVOID)
{
    if (reason == DLL_PROCESS_ATTACH)
    {
        g_module = module;
        DisableThreadLibraryCalls(module);
    }

    return TRUE;
}

STDAPI DllGetClassObject(REFCLSID clsid, REFIID riid, void** object)
{
    if (clsid != SafeOpsCommandClsid)
    {
        return CLASS_E_CLASSNOTAVAILABLE;
    }

    auto* factory = new (std::nothrow) SafeOpsClassFactory();
    if (factory == nullptr)
    {
        return E_OUTOFMEMORY;
    }

    HRESULT hr = factory->QueryInterface(riid, object);
    factory->Release();
    return hr;
}

STDAPI DllCanUnloadNow()
{
    return g_objectCount.load() == 0 ? S_OK : S_FALSE;
}
