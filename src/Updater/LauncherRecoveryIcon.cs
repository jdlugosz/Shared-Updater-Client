// Shared Updater Client (Launcher recovery) - src/Updater/LauncherRecoveryIcon.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.Runtime.InteropServices;

namespace SharedUpdater;

internal static class LauncherRecoveryIcon
{
    // Product executables reserve this icon group for their recovery entry.
    private const int RecoveryIconGroup = 20000;

    internal static Icon? Load(LauncherRegisteredTarget? target, LauncherUpdateReceipt? receipt)
    {
        if (target is null)
            return null;

        Icon? icon = null;
        if (receipt is null || receipt.ActiveState == LauncherActiveState.MatchesReceipt)
            icon = LoadResource(LauncherUpdateReceiptReader.FindArtworkExecutable(target));
        if (icon is null && receipt is not null && target.IsSameInstallation(receipt.Target))
            icon = LoadResource(LauncherUpdateReceiptReader.FindArtworkExecutable(target, receipt.Previous));
        return icon;
    }

    private static Icon? LoadResource(string? path)
    {
        if (path is null)
            return null;

        const uint loadAsDataFile = 0x00000002, loadAsImageResource = 0x00000020;
        nint module = LoadLibraryExW(path, 0, loadAsDataFile | loadAsImageResource);
        if (module == 0)
            return null;
        try
        {
            const uint imageIcon = 1, defaultSize = 0x00000040;
            nint handle = LoadImageW(module, RecoveryIconGroup, imageIcon, 0, 0, defaultSize);
            if (handle == 0)
                return null;
            try
            {
                using var borrowed = Icon.FromHandle(handle);
                return (Icon)borrowed.Clone();
            }
            finally
            {
                DestroyIcon(handle);
            }
        }
        finally
        {
            FreeLibrary(module);
        }
    }

    internal static void SetWindowIcon(nint window, Icon icon)
    {
        const uint setIcon = 0x0080;
        const int smallIcon = 0, bigIcon = 1;
        SendMessageW(window, setIcon, smallIcon, icon.Handle);
        SendMessageW(window, setIcon, bigIcon, icon.Handle);
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern nint LoadLibraryExW(string path, nint file, uint flags);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FreeLibrary(nint module);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint LoadImageW(nint module, nint name, uint type, int width, int height, uint flags);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint icon);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SendMessageW(nint window, uint message, nint wParam, nint lParam);
}
