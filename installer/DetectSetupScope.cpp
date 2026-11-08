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
};

ScopeDetection detection;

bool IsInstalledMsi(const wchar_t* productCode, MSIINSTALLCONTEXT context)
{
    wchar_t state[2]{};
    DWORD length = ARRAYSIZE(state);
    return MsiGetProductInfoExW(productCode, nullptr, context, L"State", state, &length) == ERROR_SUCCESS
        && state[0] == L'5';
}

BOOTSTRAPPER_SCOPE FindStandaloneMsiScope()
{
    // The Windows Installer upgrade family also covers installations made directly from the MSI.
    bool foundPerUser = false;
    wchar_t productCode[39];
    for (DWORD index = 0; MsiEnumRelatedProductsW(MsiUpgradeCode, 0, index, productCode) == ERROR_SUCCESS; ++index) {
        if (IsInstalledMsi(productCode, MSIINSTALLCONTEXT_MACHINE)) {
            return BOOTSTRAPPER_SCOPE_PER_MACHINE;
        }

        foundPerUser |= IsInstalledMsi(productCode, MSIINSTALLCONTEXT_USERUNMANAGED)
            || IsInstalledMsi(productCode, MSIINSTALLCONTEXT_USERMANAGED);
    }

    return foundPerUser ? BOOTSTRAPPER_SCOPE_PER_USER : BOOTSTRAPPER_SCOPE_DEFAULT;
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

HRESULT WINAPI DetectScope(BA_FUNCTIONS_MESSAGE message, LPVOID args, LPVOID, LPVOID context)
{
    if (message == BA_FUNCTIONS_MESSAGE_ONTHEMELOADED) {
        return S_OK;
    }

    auto& state = *static_cast<ScopeDetection*>(context);
    if (message == BA_FUNCTIONS_MESSAGE_ONDETECTBEGIN) {
        state.foundRelatedBundle = false;
        return SetSetupScope(*state.engine, FindStandaloneMsiScope());
    }

    if (message == BA_FUNCTIONS_MESSAGE_ONDETECTRELATEDBUNDLE && !state.foundRelatedBundle) {
        // Burn retains the first detected upgrade bundle with the matching primary upgrade code.
        const auto scope = FindRelatedBundleScope(*static_cast<const BA_ONDETECTRELATEDBUNDLE_ARGS*>(args));
        if (scope != BOOTSTRAPPER_SCOPE_DEFAULT) {
            state.foundRelatedBundle = true;
            return SetSetupScope(*state.engine, scope);
        }
    }

    return E_NOTIMPL;
}

}

extern "C" __declspec(dllexport) HRESULT WINAPI BAFunctionsCreate(
    const BA_FUNCTIONS_CREATE_ARGS* args, BA_FUNCTIONS_CREATE_RESULTS* results)
{
    detection = {args->pEngine, false};
    results->pfnBAFunctionsProc = DetectScope;
    results->pvBAFunctionsProcContext = &detection;
    return S_OK;
}
