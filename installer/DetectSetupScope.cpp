#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <commctrl.h>
#include <msi.h>
#include <msiquery.h>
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

ScopeOverride ReadScopeOverride(IBootstrapperEngine& engine)
{
    wchar_t value[16]{};
    SIZE_T length = ARRAYSIZE(value);
    if (FAILED(engine.GetVariableString(L"UpdaterUpgradeScope", value, &length))) {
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

HRESULT SetSetupScope(IBootstrapperEngine& engine, BOOTSTRAPPER_SCOPE scope)
{
    if (scope == BOOTSTRAPPER_SCOPE_DEFAULT) {
        return engine.SetVariableString(L"SetupUpgradeScope", L"", FALSE);
    }

    const auto* value = scope == BOOTSTRAPPER_SCOPE_PER_MACHINE ? L"PerMachine" : L"PerUser";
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
    const auto requested = ReadScopeOverride(engine);
    state.requestedScope = requested.scope;
    const auto installed = FindInstalledMsiScopes();

    if (requested.useDefault) {
        const auto scope = installed.machine ? BOOTSTRAPPER_SCOPE_PER_MACHINE :
            installed.user ? BOOTSTRAPPER_SCOPE_PER_USER : BOOTSTRAPPER_SCOPE_DEFAULT;
        return SetSetupScope(engine, scope);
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
    if (message == BA_FUNCTIONS_MESSAGE_ONTHEMELOADED) {
        if (state.attentionMessage) {
            state.setupWindow = static_cast<const BA_FUNCTIONS_ONTHEMELOADED_ARGS*>(args)->hWnd;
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
    const bool showAttention = command && command->display == BOOTSTRAPPER_DISPLAY_FULL &&
        command->action == BOOTSTRAPPER_ACTION_INSTALL &&
        ReadScopeOverride(*args->pEngine).scope != BOOTSTRAPPER_SCOPE_DEFAULT;
    const UINT attentionMessage = showAttention ? RegisterWindowMessageW(L"Dlugosz.Updater.SetupAttention.v1") : 0;
    detection = {args->pEngine, false, BOOTSTRAPPER_SCOPE_DEFAULT, attentionMessage, nullptr};
    results->pfnBAFunctionsProc = DetectScope;
    results->pvBAFunctionsProcContext = &detection;
    return S_OK;
}
