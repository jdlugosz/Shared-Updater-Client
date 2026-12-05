// Shared Updater Client (Bootstrap prototype) - prototype/BootstrapDownload/BootstrapDownload.cpp
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

#define WIN32_LEAN_AND_MEAN
#include <windows.h>

#include <string>
#include <string_view>

namespace
{
constexpr int succeeded = 0;
constexpr int failed = 1;
constexpr int blockedByPolicy = 2;
constexpr DWORD scriptBlockedByPolicy = 12;
constexpr DWORD pathCapacity = 32768;

bool FindSiblingScript(std::wstring& path)
{
    path.resize(pathCapacity);
    const DWORD length = GetModuleFileNameW(nullptr, path.data(), pathCapacity);
    if (length == 0 || length >= pathCapacity)
        return false;

    path.resize(length);
    const auto directoryEnd = path.find_last_of(L'\\');
    if (directoryEnd == std::wstring::npos)
        return false;

    path.resize(directoryEnd + 1);
    path += L"Download.ps1";
    return true;
}
}

int wmain(int argc, wchar_t* argv[])
{
    const bool restricted = argc > 1 && std::wstring_view(argv[1]) == L"--restricted";
    const int firstArgument = restricted ? 2 : 1;
    const int argumentCount = argc - firstArgument;
    if (argumentCount != 2 && argumentCount != 3)
        return failed;

    std::wstring script;
    if (!FindSiblingScript(script))
        return failed;

    // Keep the input out of the PowerShell command text.
    if (!SetEnvironmentVariableW(L"DLUGOSZ_BOOTSTRAP_SCRIPT", script.c_str()) ||
        !SetEnvironmentVariableW(L"DLUGOSZ_BOOTSTRAP_URI", argv[firstArgument]) ||
        !SetEnvironmentVariableW(L"DLUGOSZ_BOOTSTRAP_DESTINATION", argv[firstArgument + 1]) ||
        !SetEnvironmentVariableW(L"DLUGOSZ_BOOTSTRAP_SHA256", argumentCount == 3 ? argv[firstArgument + 2] : L""))
        return failed;

    std::wstring powershell(pathCapacity, L'\0');
    const UINT length = GetSystemDirectoryW(powershell.data(), pathCapacity);
    if (length == 0 || length >= pathCapacity)
        return failed;

    powershell.resize(length);
    powershell += L"\\WindowsPowerShell\\v1.0";
    const auto inboxModules = powershell + L"\\Modules";
    // A caller running PowerShell 7 can otherwise pass incompatible modules to 5.1.
    if (!SetEnvironmentVariableW(L"PSModulePath", inboxModules.c_str()))
        return failed;
    powershell += L"\\powershell.exe";
    auto command = L"\"" + powershell + L"\" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy ";
    command += restricted ? L"Restricted" : L"RemoteSigned";
    command += L" -Command \"$ErrorActionPreference = 'Stop'; "
               L"try { & $env:DLUGOSZ_BOOTSTRAP_SCRIPT -Uri $env:DLUGOSZ_BOOTSTRAP_URI "
               L"-Destination $env:DLUGOSZ_BOOTSTRAP_DESTINATION -ExpectedSha256 $env:DLUGOSZ_BOOTSTRAP_SHA256; "
               L"exit $LASTEXITCODE } catch [System.Management.Automation.PSSecurityException] { exit 12 } "
               L"catch { exit 1 }\"";

    STARTUPINFOW startup{};
    startup.cb = sizeof(startup);
    PROCESS_INFORMATION child{};
    if (!CreateProcessW(powershell.c_str(), command.data(), nullptr, nullptr, FALSE, CREATE_NO_WINDOW,
                        nullptr, nullptr, &startup, &child))
        return GetLastError() == ERROR_ACCESS_DISABLED_BY_POLICY ? blockedByPolicy : failed;

    CloseHandle(child.hThread);
    DWORD result = failed;
    if (WaitForSingleObject(child.hProcess, INFINITE) == WAIT_OBJECT_0 &&
        GetExitCodeProcess(child.hProcess, &result))
    {
        CloseHandle(child.hProcess);
        if (result == scriptBlockedByPolicy)
            return blockedByPolicy;
        return result == succeeded ? succeeded : failed;
    }

    CloseHandle(child.hProcess);
    return failed;
}
