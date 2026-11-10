using System.Globalization;
using System.Security;

namespace SharedUpdater;

internal static class LauncherRecovery
{
    internal enum ReviewAction { NotPending, Finished, MoreOptions }

    private sealed record Installation(InstallScope Scope, LauncherUpdateReceipt? Receipt, bool? Kept);

    internal static int Show(InstallScope? scope)
    {
        Show(scope is { } selected ? [selected] : [InstallScope.User, InstallScope.Machine], pendingOnly: false);
        return 0;
    }

    internal static ReviewAction ShowPending(InstallScope scope) => Show([scope], pendingOnly: true);

    internal static bool HasPendingReview(InstallScope scope) => ReadInstallation(scope).Kept == false;

    private static ReviewAction Show(InstallScope[] scopes, bool pendingOnly)
    {
        string? notice = null;
        while (true)
        {
            Installation[] installations = [.. scopes.Select(ReadInstallation)];
            bool pending = installations.Any(installation => installation.Kept == false);
            if (pendingOnly && !pending && notice is null)
                return ReviewAction.NotPending;

            string text = string.Join("\n\n", installations.Select(Describe));
            if (notice is not null)
                text = $"{notice}\n\n{text}";

            var page = new TaskDialogPage
            {
                Caption = "Shared Updater",
                Heading = "Długosz Launcher recovery information",
                Text = text,
                Icon = TaskDialogIcon.Information,
                AllowCancel = true
            };
            var choices = new Dictionary<TaskDialogButton, LauncherUpdateReceipt>();
            bool multipleReceipts = installations.Count(installation => installation.Receipt is not null) > 1;
            foreach (var installation in installations)
            {
                if (installation is not { Kept: false, Receipt.ActiveState: LauncherActiveState.MatchesReceipt })
                    continue;
                string suffix = multipleReceipts ? $" ({ScopeName(installation.Scope)})" : "";
                var keep = new TaskDialogButton($"Keep this version{suffix}");
                page.Buttons.Add(keep);
                choices.Add(keep, installation.Receipt);
            }
            if (choices.Count != 0)
                page.Text += "\n\nKeeping a version saves the decision for this Windows account.";

            var more = pendingOnly && pending ? new TaskDialogButton("&More options") : null;
            if (more is not null)
                page.Buttons.Add(more);
            var close = pending ? new TaskDialogButton("Review &later") : TaskDialogButton.Close;
            page.Buttons.Add(close);
            page.DefaultButton = close;
            var choice = TaskDialog.ShowDialog(page);
            if (more is not null && choice == more)
                return ReviewAction.MoreOptions;
            if (!choices.TryGetValue(choice, out var receipt))
                return ReviewAction.Finished;

            try
            {
                if (LauncherReviewState.TryKeep(receipt))
                {
                    if (pendingOnly)
                        return ReviewAction.Finished;
                    notice = null;
                }
                else
                {
                    notice = "The installation changed during review. Verify the information below before choosing again.";
                }
            }
            catch (Exception error) when (IsSettingsFailure(error))
            {
                notice = "Could not save the decision for this Windows account. You can try again or review later.";
            }
        }
    }

    private static Installation ReadInstallation(InstallScope scope)
    {
        var receipt = LauncherUpdateReceiptReader.Read(scope);
        if (receipt is null)
            return new(scope, null, null);
        try { return new(scope, receipt, LauncherReviewState.IsKept(receipt)); }
        catch (Exception error) when (IsSettingsFailure(error)) { return new(scope, receipt, null); }
    }

    private static string Describe(Installation installation)
    {
        string scopeName = ScopeName(installation.Scope);
        if (installation.Receipt is not { } receipt)
            return $"{scopeName}\nNo matching update receipt was found.";

        string time = receipt.CommittedUtc.UtcDateTime.ToString("u", CultureInfo.InvariantCulture);
        string active = receipt.ActiveState switch
        {
            LauncherActiveState.MatchesReceipt => "Launcher.exe matches the installed version in the receipt.",
            LauncherActiveState.Missing => "Launcher.exe is missing.",
            LauncherActiveState.Mismatch => "Launcher.exe differs from the installed version in the receipt.",
            _ => "Could not verify Launcher.exe."
        };
        string review = installation.Kept switch
        {
            true => "This version was kept for this Windows account.",
            false => "Update review pending.",
            null => "Could not read the review decision for this Windows account."
        };
        return $"{scopeName}\n{receipt.Target.Directory}\nSetup recorded {receipt.Previous.Version} → {receipt.Current.Version} " +
            $"on {time}.\n{active}\n{review}";
    }

    private static string ScopeName(InstallScope scope) => scope == InstallScope.User ? "Just me" : "All users";

    private static bool IsSettingsFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or SecurityException or InvalidDataException;
}
