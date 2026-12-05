// Shared Updater Client (Setup) - installer/GenerateInstallationId.cpp
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <bcrypt.h>
#include <msi.h>
#include <msiquery.h>

#include <cstddef>

namespace {

LSTATUS InstallationIdStatus(HKEY hive)
{
    DWORD size = 0;
    return RegGetValueW(hive, L"Software\\D\u0142ugosz\\Updater", nullptr,
                        RRF_RT_ANY | RRF_SUBKEY_WOW6464KEY, nullptr, nullptr, &size);
}

bool MissingInstallationId(LSTATUS status)
{
    return status == ERROR_FILE_NOT_FOUND || status == ERROR_PATH_NOT_FOUND;
}

}

extern "C" __declspec(dllexport) UINT __stdcall SuppressUserInstallationId(MSIHANDLE install)
{
    const auto machine = InstallationIdStatus(HKEY_LOCAL_MACHINE);
    if (MissingInstallationId(machine)) {
        return ERROR_SUCCESS;
    }
    if (machine != ERROR_SUCCESS) {
        return ERROR_INSTALL_FAILURE;
    }

    // A repair can keep a previously installed component enabled after costing.
    // Suppress a new user value and leave any existing user value untouched.
    const auto user = InstallationIdStatus(HKEY_CURRENT_USER);
    if (MissingInstallationId(user)) {
        return MsiSetComponentStateW(install, L"UserInstallationId", INSTALLSTATE_ABSENT);
    }
    return user == ERROR_SUCCESS ? ERROR_SUCCESS : ERROR_INSTALL_FAILURE;
}

extern "C" __declspec(dllexport) UINT __stdcall GenerateInstallationId(MSIHANDLE install)
{
    unsigned char bytes[16];
    if (!BCRYPT_SUCCESS(BCryptGenRandom(nullptr, bytes, static_cast<ULONG>(sizeof(bytes)),
                                        BCRYPT_USE_SYSTEM_PREFERRED_RNG))) {
        return ERROR_INSTALL_FAILURE;
    }

    // Set the version and variant bits in UUID wire order.
    bytes[6] = (bytes[6] & 0x0f) | 0x40;
    bytes[8] = (bytes[8] & 0x3f) | 0x80;

    constexpr wchar_t hex[] = L"0123456789abcdef";
    wchar_t id[37];
    std::size_t position = 0;
    for (std::size_t index = 0; index < sizeof(bytes); ++index) {
        if (index == 4 || index == 6 || index == 8 || index == 10) {
            id[position++] = L'-';
        }
        id[position++] = hex[bytes[index] >> 4];
        id[position++] = hex[bytes[index] & 0x0f];
    }
    id[position] = L'\0';

    if (MsiSetPropertyW(install, L"InstallationId", id) != ERROR_SUCCESS) {
        return ERROR_INSTALL_FAILURE;
    }
    return ERROR_SUCCESS;
}
