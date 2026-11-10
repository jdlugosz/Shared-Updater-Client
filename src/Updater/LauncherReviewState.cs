using Microsoft.Win32;

namespace SharedUpdater;

internal static class LauncherReviewState
{
    private const string ReviewKey = @"Software\Długosz\Updater\launcher\Review";

    internal static bool IsKept(LauncherUpdateReceipt receipt)
    {
        using var user = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        using var state = user.OpenSubKey(ReviewKey);
        return IsKept(state, receipt);
    }

    internal static bool IsKept(RegistryKey? state, LauncherUpdateReceipt receipt)
    {
        string name = ValueName(receipt.Target.Scope);
        return state?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string value &&
            state.GetValueKind(name) == RegistryValueKind.String && SameToken(value, Token(receipt));
    }

    internal static bool TryKeep(LauncherUpdateReceipt expected)
    {
        // Serialize Keep writes for this Windows user so an older review window
        // cannot overwrite an acknowledgement written by a newer one.
        using var gate = WindowsSettings.TryAcquire("launcher-recovery");
        if (gate is null)
            throw new IOException("Another Launcher recovery window is saving its decision.");

        return TryKeep(expected, LauncherUpdateReceiptReader.Read, () =>
        {
            using var user = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            return user.CreateSubKey(ReviewKey);
        });
    }

    internal static bool TryKeep(LauncherUpdateReceipt expected, Func<InstallScope, LauncherUpdateReceipt?> readReceipt,
        Func<RegistryKey> openStateForWrite)
    {
        if (expected.ActiveState != LauncherActiveState.MatchesReceipt ||
            readReceipt(expected.Target.Scope) is not { ActiveState: LauncherActiveState.MatchesReceipt } current ||
            !SameToken(Token(expected), Token(current)))
            return false;

        // One value is the whole decision. If Setup commits concurrently, a
        // subsequent read of its new receipt won't match this acknowledgement.
        using var state = openStateForWrite();
        state.SetValue(ValueName(current.Target.Scope), Token(current), RegistryValueKind.String);
        return true;
    }

    private static string ValueName(InstallScope scope) => scope == InstallScope.User ? "JustMe" : "AllUsers";

    private static string Token(LauncherUpdateReceipt receipt) =>
        $"2|{ValueName(receipt.Target.Scope)}|{receipt.TransactionId:N}|{receipt.CommittedUtc.UtcTicks}|" +
        $"{receipt.Previous.Sha256}|{receipt.Current.Sha256}|" +
        $"{receipt.Target.UserSid}|{receipt.Target.Directory}";

    private static bool SameToken(string first, string second) =>
        string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
}
