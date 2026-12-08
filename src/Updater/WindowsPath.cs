// Shared Updater Client (Windows filesystem) - src/Updater/WindowsPath.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

namespace SharedUpdater;

internal static class WindowsPath
{
    private static readonly char[] InvalidNameCharacters = Path.GetInvalidFileNameChars();

    internal static bool IsSafeComponent(string name)
    {
        if (name.Length == 0 || name[^1] is '.' or ' ' || name.IndexOfAny(InvalidNameCharacters) >= 0)
            return false;
        string device = name.Split('.', 2)[0].TrimEnd().ToUpperInvariant();
        return device is not ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" or "CLOCK$") &&
            !(device.Length == 4 && (device.StartsWith("COM", StringComparison.Ordinal) ||
                device.StartsWith("LPT", StringComparison.Ordinal)) && "0123456789¹²³".Contains(device[3]));
    }
}
