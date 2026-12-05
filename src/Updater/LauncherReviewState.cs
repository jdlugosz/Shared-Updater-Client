// Shared Updater Client (Launcher recovery) - src/Updater/LauncherReviewState.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.Globalization;
using System.Security;
using Microsoft.Win32;

namespace SharedUpdater;

internal static class LauncherReviewState
{
    private const string LauncherKey = @"Software\Długosz\Updater\launcher";
    private const string ReviewKey = LauncherKey + @"\Review";
    private static readonly TimeSpan ReminderInterval = TimeSpan.FromDays(1);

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

        bool kept = TryKeep(expected, LauncherUpdateReceiptReader.Read, () =>
        {
            using var user = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            return user.CreateSubKey(ReviewKey);
        });
        if (kept)
        {
            try
            {
                using var user = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
                using var state = user.OpenSubKey(LauncherKey, writable: true);
                state?.DeleteValue(ReminderName(expected.Target.Scope), throwOnMissingValue: false);
            }
            catch (Exception error) when (IsReminderStateFailure(error))
            {
                // The acknowledgement is already saved.
            }
        }
        return kept;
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

    internal static bool ObserveReminder(InstallScope scope, DateTimeOffset now)
    {
        try
        {
            using var gate = WindowsSettings.TryAcquire("launcher-recovery");
            if (gate is null)
                return false;
            var installation = LauncherRecovery.ReadInstallation(scope);
            using var user = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            string name = ReminderName(scope);
            if (!installation.IsPending || installation.Receipt is not { } receipt)
            {
                using var state = user.OpenSubKey(LauncherKey, writable: true);
                state?.DeleteValue(name, throwOnMissingValue: false);
                return false;
            }
            using var launcher = user.CreateSubKey(LauncherKey);
            string? saved = ReadReminder(launcher, name);
            long deadline = NextReminderFileTime(receipt, saved, now);
            string value = ReminderValue(receipt, deadline);
            if (!string.Equals(saved, value, StringComparison.Ordinal))
                launcher.SetValue(name, value, RegistryValueKind.String);
            return deadline <= now.ToFileTime();
        }
        catch (Exception error) when (IsReminderStateFailure(error))
        {
            // Reminder state is advisory. An unreadable value need not stop a catalog check.
            return false;
        }
    }

    internal static void DeferReminder(LauncherUpdateReceipt expected)
    {
        try
        {
            using var gate = WindowsSettings.TryAcquire("launcher-recovery");
            if (gate is null)
                return;
            var current = LauncherRecovery.ReadInstallation(expected.Target.Scope);
            if (!current.IsPending || current.Receipt is not { } receipt || !SameToken(Token(receipt), Token(expected)))
                return;
            using var user = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            using var launcher = user.CreateSubKey(LauncherKey);
            launcher.SetValue(ReminderName(receipt.Target.Scope),
                ReminderValue(receipt, DateTimeOffset.UtcNow.Add(ReminderInterval).ToFileTime()), RegistryValueKind.String);
        }
        catch (Exception error) when (IsReminderStateFailure(error))
        {
            // A reminder write failure leaves the review available.
        }
    }

    // The rollback coordinator owns the same gate as Keep and DeferReminder.
    internal static void ClearReminderAfterRollback(LauncherUpdateReceipt receipt)
    {
        try
        {
            using var user = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            using var launcher = user.OpenSubKey(LauncherKey, writable: true);
            string name = ReminderName(receipt.Target.Scope);
            if (launcher is null || ReadReminder(launcher, name) is not string saved)
                return;
            int separator = saved.IndexOf('|');
            if (separator > 0 && SameToken(saved[(separator + 1)..], Token(receipt)))
                launcher.DeleteValue(name, throwOnMissingValue: false);
        }
        catch (Exception error) when (IsReminderStateFailure(error))
        {
            // The restored installation no longer has a pending receipt.
        }
    }

    internal static long NextReminderFileTime(LauncherUpdateReceipt receipt, string? saved, DateTimeOffset now)
    {
        int separator = saved?.IndexOf('|') ?? -1;
        if (separator > 0 && long.TryParse(saved.AsSpan(0, separator), NumberStyles.None,
                CultureInfo.InvariantCulture, out long deadline) &&
            deadline > 0 && deadline <= now.Add(ReminderInterval).ToFileTime() &&
            SameToken(saved![(separator + 1)..], Token(receipt)))
            return deadline;

        // A legacy receipt can be reminded a day after commit. A clock moved
        // backwards or a receipt with a future timestamp can be reviewed now.
        if (receipt.CommittedUtc <= now && now - receipt.CommittedUtc < ReminderInterval)
            return receipt.CommittedUtc.Add(ReminderInterval).ToFileTime();
        return now.ToFileTime();
    }

    internal static string ReminderValue(LauncherUpdateReceipt receipt, long deadline) =>
        $"{deadline.ToString(CultureInfo.InvariantCulture)}|{Token(receipt)}";

    private static string? ReadReminder(RegistryKey state, string name) =>
        state.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string value &&
        state.GetValueKind(name) == RegistryValueKind.String ? value : null;

    private static string ReminderName(InstallScope scope) => $"ReviewReminder.{ValueName(scope)}";

    private static bool IsReminderStateFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or SecurityException or InvalidDataException;

    private static string ValueName(InstallScope scope) => scope == InstallScope.User ? "JustMe" : "AllUsers";

    internal static string Token(LauncherUpdateReceipt receipt) =>
        $"2|{ValueName(receipt.Target.Scope)}|{receipt.TransactionId:N}|{receipt.CommittedUtc.UtcTicks}|" +
        $"{receipt.Previous.Sha256}|{receipt.Current.Sha256}|" +
        $"{receipt.Target.UserSid}|{receipt.Target.Directory}";

    private static bool SameToken(string first, string second) =>
        string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
}
