using System.ComponentModel;
using System.Security;
using Microsoft.Win32;

namespace SharedUpdater;

// A verified Updater install can bind a catalog build to the installer receipt.
// This user-local record is used only for skip preferences after a verified revert.
internal static class LauncherInstalledBuild
{
    private const string StateKey = @"Software\Długosz\Updater\launcher\InstalledBuild";

    internal static void Remember(LauncherUpdateReceipt receipt, string buildId)
    {
        try
        {
            using var gate = WindowsSettings.TryAcquire("launcher-recovery");
            if (gate is null)
                return;
            TryRemember(receipt, buildId, LauncherUpdateReceiptReader.Read, () =>
            {
                using var user = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
                return user.CreateSubKey(StateKey);
            });
        }
        catch (Exception error) when (IsStateFailure(error))
        {
            // Setup and its review remain usable without a catalog skip binding.
        }
    }

    internal static bool TryRemember(LauncherUpdateReceipt receipt, string buildId,
        Func<InstallScope, LauncherUpdateReceipt?> readReceipt, Func<RegistryKey> openState)
    {
        if (!Protocol.IsIdentifier(buildId) || receipt.ActiveState != LauncherActiveState.MatchesReceipt ||
            readReceipt(receipt.Target.Scope) is not { ActiveState: LauncherActiveState.MatchesReceipt } current ||
            !SameReceipt(LauncherReviewState.Token(receipt), LauncherReviewState.Token(current)))
            return false;

        using var state = openState();
        state.SetValue(ValueName(receipt.Target.Scope), $"{buildId}|{LauncherReviewState.Token(receipt)}",
            RegistryValueKind.String);
        return true;
    }

    internal static string? Read(LauncherUpdateReceipt receipt)
    {
        try
        {
            using var user = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            using var state = user.OpenSubKey(StateKey);
            return Read(state, receipt);
        }
        catch (Exception error) when (IsStateFailure(error))
        {
            return null;
        }
    }

    internal static string? Read(RegistryKey? state, LauncherUpdateReceipt receipt)
    {
        string name = ValueName(receipt.Target.Scope);
        if (state?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string value ||
            state.GetValueKind(name) != RegistryValueKind.String)
            return null;

        int separator = value.IndexOf('|');
        if (separator is < 1 or > 64 || !SameReceipt(value[(separator + 1)..], LauncherReviewState.Token(receipt)))
            return null;
        string buildId = value[..separator];
        return Protocol.IsIdentifier(buildId) ? buildId : null;
    }

    private static string ValueName(InstallScope scope) => scope == InstallScope.User ? "JustMe" : "AllUsers";

    private static bool SameReceipt(string first, string second) =>
        string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    private static bool IsStateFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or Win32Exception;
}
