using System.Globalization;

namespace SharedUpdater;

internal static class LauncherRecovery
{
    internal static int Show(InstallScope? scope)
    {
        InstallScope[] scopes = scope is { } selected ? [selected] : [InstallScope.User, InstallScope.Machine];
        string text = string.Join("\n\n", scopes.Select(Describe));
        TaskDialog.ShowDialog(new TaskDialogPage
        {
            Caption = "Shared Updater",
            Heading = "Długosz Launcher recovery information",
            Text = text,
            Icon = TaskDialogIcon.Information,
            Buttons = { TaskDialogButton.Close },
            AllowCancel = true
        });
        return 0;
    }

    private static string Describe(InstallScope scope)
    {
        string scopeName = scope == InstallScope.User ? "Just me" : "All users";
        if (LauncherUpdateReceiptReader.Read(scope) is not { } receipt)
            return $"{scopeName}\nNo matching update receipt was found.";

        string time = receipt.CommittedUtc.UtcDateTime.ToString("u", CultureInfo.InvariantCulture);
        string active = receipt.ActiveState switch
        {
            LauncherActiveState.MatchesReceipt => "Launcher.exe matches the installed version in the receipt.",
            LauncherActiveState.Missing => "Launcher.exe is missing.",
            LauncherActiveState.Mismatch => "Launcher.exe differs from the installed version in the receipt.",
            _ => "Could not verify Launcher.exe."
        };
        return $"{scopeName}\n{receipt.Target.Directory}\nSetup recorded {receipt.Previous.Version} → {receipt.Current.Version} " +
            $"on {time}.\n{active}";
    }
}
