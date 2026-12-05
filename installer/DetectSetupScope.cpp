// Shared Updater Client (Setup) - installer/DetectSetupScope.cpp
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <commctrl.h>
#include <msi.h>
#include <msiquery.h>
#include <shlobj_core.h>
#include <unknwn.h>

#include <BootstrapperApplicationTypes.h>
#include <BAFunctions.h>

#include <cwchar>

namespace {

// Match the bundle and MSI upgrade codes in Build.ps1.
constexpr wchar_t BundleUpgradeCode[] = L"{BD0799C1-472D-423B-809A-914AC80BEC77}";
constexpr wchar_t MsiUpgradeCode[] = L"{BB8D5AD4-FD25-4BFB-8ECF-D206C779D928}";
constexpr wchar_t UninstallKey[] = L"SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\";

struct ScopeDetection {
    IBootstrapperEngine* engine;
    bool foundRelatedBundle;
    BOOTSTRAPPER_SCOPE requestedScope;
    UINT attentionMessage;
    HWND setupWindow;
    HICON sourceBodyIcon;
    HICON sourceLargeIcon;
    HICON sourceSmallIcon;
};

ScopeDetection detection;

struct InstalledScopes {
    bool machine;
    bool user;
};

struct ScopeOverride {
    bool useDefault = false;
    BOOTSTRAPPER_SCOPE scope = BOOTSTRAPPER_SCOPE_DEFAULT;
};

ScopeOverride ReadScopeOverride(IBootstrapperEngine& engine, const wchar_t* name)
{
    wchar_t value[16]{};
    SIZE_T length = ARRAYSIZE(value);
    if (FAILED(engine.GetVariableString(name, value, &length))) {
        return {};
    }

    if (wcscmp(value, L"Default") == 0) {
        return {true, BOOTSTRAPPER_SCOPE_DEFAULT};
    }
    if (wcscmp(value, L"PerMachine") == 0) {
        return {false, BOOTSTRAPPER_SCOPE_PER_MACHINE};
    }
    if (wcscmp(value, L"PerUser") == 0) {
        return {false, BOOTSTRAPPER_SCOPE_PER_USER};
    }
    return {};
}

bool CanReadSourceExecutable()
{
    HANDLE token = nullptr;
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token)) {
        return false;
    }
    TOKEN_ELEVATION elevation{};
    DWORD length = 0;
    const bool allowed = GetTokenInformation(token, TokenElevation, &elevation, sizeof(elevation), &length)
        && !elevation.TokenIsElevated;
    CloseHandle(token);
    return allowed;
}

bool SetSourceName(IBootstrapperEngine& engine)
{
    wchar_t name[81];
    const DWORD length = GetEnvironmentVariableW(L"DLUGOSZ_UPDATER_SOURCE_NAME", name, ARRAYSIZE(name));
    if (!length || length >= ARRAYSIZE(name) || name[0] == L' ' || name[length - 1] == L' ') {
        return false;
    }
    for (DWORD index = 0; index < length; ++index) {
        const wchar_t ch = name[index];
        if (ch < L' ' || (ch >= 0x7f && ch <= 0x9f) || ch == L'[' || ch == L']' ||
            (ch >= 0x2028 && ch <= 0x202e) || (ch >= 0x2066 && ch <= 0x2069)) {
            return false;
        }
    }
    return SUCCEEDED(engine.SetVariableString(L"SetupOriginName", name, FALSE));
}

void ExtractSourceIcons(ScopeDetection& state)
{
    wchar_t executable[MAX_PATH];
    const DWORD length = GetEnvironmentVariableW(L"DLUGOSZ_UPDATER_SOURCE_EXE", executable, ARRAYSIZE(executable));
    if (length <= 7 || length >= ARRAYSIZE(executable) || executable[1] != L':' || executable[2] != L'\\' ||
        CompareStringOrdinal(executable + length - 4, 4, L".exe", 4, TRUE) != CSTR_EQUAL) {
        return;
    }
    const wchar_t drive[] = {executable[0], L':', L'\\', L'\0'};
    if (GetDriveTypeW(drive) != DRIVE_FIXED) {
        return;
    }
    const HANDLE file = CreateFileW(executable, FILE_READ_ATTRIBUTES, FILE_SHARE_READ, nullptr, OPEN_EXISTING,
        FILE_FLAG_OPEN_REPARSE_POINT, nullptr);
    if (file == INVALID_HANDLE_VALUE) {
        return;
    }
    FILE_ATTRIBUTE_TAG_INFO attributes{};
    wchar_t finalPath[MAX_PATH + 4];
    const DWORD finalLength = GetFinalPathNameByHandleW(file, finalPath, ARRAYSIZE(finalPath), FILE_NAME_NORMALIZED);
    if (GetFileInformationByHandleEx(file, FileAttributeTagInfo, &attributes, sizeof(attributes)) &&
        !(attributes.FileAttributes & (FILE_ATTRIBUTE_DIRECTORY | FILE_ATTRIBUTE_REPARSE_POINT)) &&
        finalLength == length + 4 && finalLength < ARRAYSIZE(finalPath) &&
        std::wcsncmp(finalPath, L"\\\\?\\", 4) == 0 && CompareStringOrdinal(finalPath + 4, -1, executable, -1, TRUE) == CSTR_EQUAL) {
        // Read the primary icon resource without executing anything from the source program.
        const int headerSize = MulDiv(64, static_cast<int>(GetDpiForSystem()), 96);
        SHDefExtractIconW(executable, 0, 0, &state.sourceBodyIcon, nullptr, MAKELONG(headerSize, 0));
        if (state.sourceBodyIcon) {
            state.engine->SetVariableNumeric(L"SetupHasOriginIcon", 1);
            SHDefExtractIconW(executable, 0, 0, &state.sourceLargeIcon, &state.sourceSmallIcon,
                MAKELONG(GetSystemMetrics(SM_CXICON), GetSystemMetrics(SM_CXSMICON)));
        }
    }
    CloseHandle(file);
}

bool IsInstalledMsi(const wchar_t* productCode, MSIINSTALLCONTEXT context)
{
    wchar_t state[2]{};
    DWORD length = ARRAYSIZE(state);
    return MsiGetProductInfoExW(productCode, nullptr, context, L"State", state, &length) == ERROR_SUCCESS
        && state[0] == L'5';
}

InstalledScopes FindInstalledMsiScopes()
{
    // The Windows Installer upgrade family also covers installations made directly from the MSI.
    InstalledScopes scopes{};
    wchar_t productCode[39];
    for (DWORD index = 0; MsiEnumRelatedProductsW(MsiUpgradeCode, 0, index, productCode) == ERROR_SUCCESS; ++index) {
        scopes.machine |= IsInstalledMsi(productCode, MSIINSTALLCONTEXT_MACHINE);
        scopes.user |= IsInstalledMsi(productCode, MSIINSTALLCONTEXT_USERUNMANAGED)
            || IsInstalledMsi(productCode, MSIINSTALLCONTEXT_USERMANAGED);
    }

    return scopes;
}

BOOTSTRAPPER_SCOPE FindRelatedBundleScope(const BA_ONDETECTRELATEDBUNDLE_ARGS& bundle)
{
    if (bundle.relationType != BOOTSTRAPPER_RELATION_UPGRADE) {
        return BOOTSTRAPPER_SCOPE_DEFAULT;
    }

    wchar_t key[ARRAYSIZE(UninstallKey) + 38];
    wcscpy_s(key, UninstallKey);
    if (wcscat_s(key, bundle.wzBundleCode) != 0) {
        return BOOTSTRAPPER_SCOPE_DEFAULT;
    }

    const HKEY hive = bundle.fPerMachine ? HKEY_LOCAL_MACHINE : HKEY_CURRENT_USER;
    wchar_t upgradeCodes[512];
    DWORD length = sizeof(upgradeCodes);
    if (RegGetValueW(hive, key, L"BundleUpgradeCode", RRF_RT_REG_MULTI_SZ, nullptr, upgradeCodes, &length) != ERROR_SUCCESS) {
        return BOOTSTRAPPER_SCOPE_DEFAULT;
    }

    for (const wchar_t* code = upgradeCodes; *code; code += std::wcslen(code) + 1) {
        if (CompareStringOrdinal(code, -1, BundleUpgradeCode, -1, TRUE) == CSTR_EQUAL) {
            DWORD scope = 0;
            length = sizeof(scope);
            if (RegGetValueW(hive, key, L"BundleScope", RRF_RT_REG_DWORD, nullptr, &scope, &length) == ERROR_SUCCESS) {
                return static_cast<BOOTSTRAPPER_SCOPE>(scope);
            }

            // Pre-v7 bundles record their scope through the registry hive.
            return bundle.fPerMachine ? BOOTSTRAPPER_SCOPE_PER_MACHINE : BOOTSTRAPPER_SCOPE_PER_USER;
        }
    }

    return BOOTSTRAPPER_SCOPE_DEFAULT;
}

const wchar_t* SetupScopeName(BOOTSTRAPPER_SCOPE scope)
{
    return scope == BOOTSTRAPPER_SCOPE_PER_MACHINE ? L"PerMachine" : L"PerUser";
}

HRESULT SetSetupScope(IBootstrapperEngine& engine, BOOTSTRAPPER_SCOPE scope)
{
    if (scope == BOOTSTRAPPER_SCOPE_DEFAULT) {
        return engine.SetVariableString(L"SetupUpgradeScope", L"", FALSE);
    }

    const auto* value = SetupScopeName(scope);
    const HRESULT result = engine.SetVariableString(L"WixStdBAScope", value, FALSE);
    if (FAILED(result)) {
        return result;
    }

    return engine.SetVariableString(L"SetupUpgradeScope", value, FALSE);
}

HRESULT BeginScopeDetection(ScopeDetection& state, BA_ONDETECTBEGIN_RESULTS& results)
{
    auto& engine = *state.engine;
    state.foundRelatedBundle = false;
    const auto requested = ReadScopeOverride(engine, L"UpdaterUpgradeScope");
    state.requestedScope = requested.scope;
    const auto installed = FindInstalledMsiScopes();

    if (requested.useDefault) {
        const auto scope = installed.machine ? BOOTSTRAPPER_SCOPE_PER_MACHINE :
            installed.user ? BOOTSTRAPPER_SCOPE_PER_USER : BOOTSTRAPPER_SCOPE_DEFAULT;
        const HRESULT result = SetSetupScope(engine, scope);
        if (FAILED(result) || scope != BOOTSTRAPPER_SCOPE_DEFAULT) {
            return result;
        }

        // A fresh install keeps both choices available. Only seed the radio selection.
        const auto preferred = ReadScopeOverride(engine, L"UpdaterInstallScope").scope;
        return preferred == BOOTSTRAPPER_SCOPE_DEFAULT ? S_OK :
            engine.SetVariableString(L"WixStdBAScope", SetupScopeName(preferred), FALSE);
    }

    const auto installedScope = installed.machine == installed.user ? BOOTSTRAPPER_SCOPE_DEFAULT :
        installed.machine ? BOOTSTRAPPER_SCOPE_PER_MACHINE : BOOTSTRAPPER_SCOPE_PER_USER;
    if (state.requestedScope == BOOTSTRAPPER_SCOPE_DEFAULT) {
        engine.Log(BOOTSTRAPPER_LOG_LEVEL_ERROR, L"UpdaterUpgradeScope must be PerMachine or PerUser.");
    }
    else if (installedScope != state.requestedScope) {
        engine.Log(BOOTSTRAPPER_LOG_LEVEL_ERROR, L"Automatic upgrade requires one existing Updater installation in the requested scope.");
    }
    else if (SUCCEEDED(SetSetupScope(engine, state.requestedScope))) {
        return S_OK;
    }

    results.fCancel = TRUE;
    return S_OK;
}

HRESULT SetupWindowMessage(ScopeDetection& state, const BA_FUNCTIONS_WNDPROC_ARGS& args, BA_FUNCTIONS_WNDPROC_RESULTS& results)
{
    if (!state.attentionMessage || args.hWnd != state.setupWindow) {
        return E_NOTIMPL;
    }
    if (args.uMsg == WM_SHOWWINDOW && args.wParam) {
        // WixStdBA has not completed showing the window while this message is dispatched.
        PostMessageW(args.hWnd, state.attentionMessage, 0, 0);
    }
    if (args.uMsg != state.attentionMessage) {
        return E_NOTIMPL;
    }

    results.fProcessed = TRUE;
    results.lResult = 0;
    if (IsWindowVisible(args.hWnd)) {
        state.attentionMessage = 0;
        if (GetForegroundWindow() != args.hWnd && !SetForegroundWindow(args.hWnd)) {
            FLASHWINFO flash{sizeof(flash), args.hWnd, FLASHW_TRAY, 3, 0};
            FlashWindowEx(&flash);
            state.engine->Log(BOOTSTRAPPER_LOG_LEVEL_STANDARD, L"Windows did not activate Updater Setup. Requested taskbar attention.");
        }
    }
    return S_OK;
}

HRESULT WINAPI DetectScope(BA_FUNCTIONS_MESSAGE message, LPVOID args, LPVOID results, LPVOID context)
{
    auto& state = *static_cast<ScopeDetection*>(context);
    if (message == BA_FUNCTIONS_MESSAGE_ONTHEMECONTROLLOADED && state.sourceBodyIcon) {
        const auto& control = *static_cast<const BA_FUNCTIONS_ONTHEMECONTROLLOADED_ARGS*>(args);
        if (control.wzName && wcscmp(control.wzName, L"UpdaterOriginIcon") == 0) {
            SendMessageW(control.hWnd, STM_SETICON, reinterpret_cast<WPARAM>(state.sourceBodyIcon), 0);
        }
        return S_OK;
    }
    if (message == BA_FUNCTIONS_MESSAGE_ONTHEMELOADED) {
        state.setupWindow = static_cast<const BA_FUNCTIONS_ONTHEMELOADED_ARGS*>(args)->hWnd;
        if (state.sourceLargeIcon) {
            SendMessageW(state.setupWindow, WM_SETICON, ICON_BIG, reinterpret_cast<LPARAM>(state.sourceLargeIcon));
        }
        if (state.sourceSmallIcon) {
            SendMessageW(state.setupWindow, WM_SETICON, ICON_SMALL, reinterpret_cast<LPARAM>(state.sourceSmallIcon));
        }
        if (state.attentionMessage) {
            if (IsWindowVisible(state.setupWindow)) {
                PostMessageW(state.setupWindow, state.attentionMessage, 0, 0);
            }
        }
        return S_OK;
    }
    if (message == BA_FUNCTIONS_MESSAGE_WNDPROC) {
        return SetupWindowMessage(state, *static_cast<const BA_FUNCTIONS_WNDPROC_ARGS*>(args),
            *static_cast<BA_FUNCTIONS_WNDPROC_RESULTS*>(results));
    }

    if (message == BA_FUNCTIONS_MESSAGE_ONDETECTBEGIN) {
        return BeginScopeDetection(state, *static_cast<BA_ONDETECTBEGIN_RESULTS*>(results));
    }

    if (message == BA_FUNCTIONS_MESSAGE_ONDETECTRELATEDBUNDLE) {
        // Burn retains the first detected upgrade bundle with the matching primary upgrade code.
        const auto scope = FindRelatedBundleScope(*static_cast<const BA_ONDETECTRELATEDBUNDLE_ARGS*>(args));
        if (scope != BOOTSTRAPPER_SCOPE_DEFAULT) {
            if (state.requestedScope != BOOTSTRAPPER_SCOPE_DEFAULT && scope != state.requestedScope) {
                state.engine->Log(BOOTSTRAPPER_LOG_LEVEL_ERROR, L"A related Updater Setup is registered in a different scope.");
                static_cast<BA_ONDETECTRELATEDBUNDLE_RESULTS*>(results)->fCancel = TRUE;
            }
            else if (!state.foundRelatedBundle) {
                state.foundRelatedBundle = true;
                return SetSetupScope(*state.engine, scope);
            }
        }
    }

    if (message == BA_FUNCTIONS_MESSAGE_ONAPPLYBEGIN && state.requestedScope != BOOTSTRAPPER_SCOPE_DEFAULT) {
        // Burn can override the requested scope while planning a related bundle.
        LONGLONG scope = 0;
        LONGLONG action = 0;
        auto& engine = *state.engine;
        if (FAILED(engine.GetVariableNumeric(L"WixBundlePlannedScope", &scope)) || scope != state.requestedScope ||
            FAILED(engine.GetVariableNumeric(L"WixBundleAction", &action)) || action != BOOTSTRAPPER_ACTION_INSTALL) {
            engine.Log(BOOTSTRAPPER_LOG_LEVEL_ERROR, L"Setup did not plan an upgrade in the requested scope.");
            static_cast<BA_ONAPPLYBEGIN_RESULTS*>(results)->fCancel = TRUE;
        }
    }

    return E_NOTIMPL;
}

}

extern "C" __declspec(dllexport) HRESULT WINAPI BAFunctionsCreate(
    const BA_FUNCTIONS_CREATE_ARGS* args, BA_FUNCTIONS_CREATE_RESULTS* results)
{
    const auto* command = args->pCommand;
    const bool install = command && command->action == BOOTSTRAPPER_ACTION_INSTALL;
    const bool showAttention = install && command->display == BOOTSTRAPPER_DISPLAY_FULL &&
        ReadScopeOverride(*args->pEngine, L"UpdaterUpgradeScope").scope != BOOTSTRAPPER_SCOPE_DEFAULT;
    const UINT attentionMessage = showAttention ? RegisterWindowMessageW(L"Dlugosz.Updater.SetupAttention.v1") : 0;
    detection = {args->pEngine, false, BOOTSTRAPPER_SCOPE_DEFAULT, attentionMessage, nullptr, nullptr, nullptr, nullptr};
    const bool visibleInstall = install &&
        (command->display == BOOTSTRAPPER_DISPLAY_FULL || command->display == BOOTSTRAPPER_DISPLAY_PASSIVE);
    if (visibleInstall && CanReadSourceExecutable() && SetSourceName(*args->pEngine)) {
        ExtractSourceIcons(detection);
    }
    results->pfnBAFunctionsProc = DetectScope;
    results->pvBAFunctionsProcContext = &detection;
    return S_OK;
}

extern "C" __declspec(dllexport) void WINAPI BAFunctionsDestroy(
    const BA_FUNCTIONS_DESTROY_ARGS*, BA_FUNCTIONS_DESTROY_RESULTS*)
{
    if (detection.sourceBodyIcon) { DestroyIcon(detection.sourceBodyIcon); }
    if (detection.sourceLargeIcon) { DestroyIcon(detection.sourceLargeIcon); }
    if (detection.sourceSmallIcon) { DestroyIcon(detection.sourceSmallIcon); }
}
