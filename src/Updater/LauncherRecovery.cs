using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security;

namespace SharedUpdater;

internal static class LauncherRecovery
{
    internal enum ReviewAction { NotPending, Finished, MoreOptions }

    internal sealed record Installation(InstallScope Scope, LauncherRegisteredTarget? Target, LauncherUpdateReceipt? Receipt,
        bool? Kept)
    {
        // Protect a receipt until the current account's Keep decision can be confirmed.
        internal bool IsPending => Receipt is not null && Kept != true;
    }

    private readonly record struct DialogResult(ReviewAction Action, LauncherRegisteredTarget? BrowseTarget = null);

    internal static LauncherRegisteredTarget? ShowStandalone(InstallScope? scope) =>
        Show(scope is { } selected ? [selected] : [InstallScope.User, InstallScope.Machine], pendingOnly: false).BrowseTarget;

    internal static ReviewAction ShowPending(InstallScope scope, LauncherUpdateReceipt? setupReceipt = null,
        bool automatic = false) => Show([scope], pendingOnly: true, setupReceipt, automatic).Action;

    internal static bool HasPendingReview(InstallScope scope) => ReadInstallation(scope).IsPending;

    internal static LauncherUpdateReceipt? FindCommittedSetup(LauncherInstaller.SetupAttempt? attempt) => attempt is null
        ? null
        : FindCommittedSetup(attempt, LauncherUpdateReceiptReader.Read(InstallScope.User),
            LauncherUpdateReceiptReader.Read(InstallScope.Machine));

    internal static LauncherUpdateReceipt? FindCommittedSetup(LauncherInstaller.SetupAttempt attempt,
        LauncherUpdateReceipt? personal, LauncherUpdateReceipt? machine)
    {
        if (attempt.TransactionId == Guid.Empty || !UpdatePolicy.TryReadNumericVersion(attempt.Version, out var version))
            return null;
        bool Matches(LauncherUpdateReceipt? receipt) =>
            receipt is { ActiveState: LauncherActiveState.MatchesReceipt } &&
            receipt.TransactionId == attempt.TransactionId && receipt.Current.Sha256 == attempt.Sha256 &&
            UpdatePolicy.TryReadNumericVersion(receipt.Current.Version, out var installed) && installed == version;

        bool matchesPersonal = Matches(personal);
        bool matchesMachine = Matches(machine);
        // Setup owns the selected scope. Only one registered copy can prove this commit.
        return matchesPersonal == matchesMachine ? null : matchesPersonal ? personal : machine;
    }

    private static DialogResult Show(InstallScope[] scopes, bool pendingOnly, LauncherUpdateReceipt? setupReceipt = null,
        bool automatic = false)
    {
        string? notice = null;
        while (true)
        {
            Installation[] installations = [.. scopes.Select(ReadInstallation)];
            bool pending = installations.Any(installation => installation.IsPending);
            bool justUpdated = setupReceipt is not null &&
                installations.Any(installation => installation.IsPending && installation.Receipt == setupReceipt);
            if (pendingOnly && (!pending || (setupReceipt is not null && !justUpdated)) && notice is null)
                return new(ReviewAction.NotPending);

            string text = string.Join("\n\n", installations.Select(Describe));
            if (justUpdated && automatic)
                text = $"An automatic check opened Launcher Setup.\n\n{text}";
            if (notice is not null)
                text = $"{notice}\n\n{text}";

            var page = new TaskDialogPage
            {
                Caption = justUpdated ? "Długosz Launcher" : "Shared Updater",
                Heading = justUpdated ? "Is the update working?" : "Długosz Launcher recovery information",
                Text = text,
                Icon = TaskDialogIcon.Information,
                AllowCancel = true
            };
            if (justUpdated)
            {
                // The review is modal only within the Updater process. It closes
                // before the catalog or any other installer can open.
                page.Created += (_, _) => SetWindowPos(page.BoundDialog!.Handle, new IntPtr(-1),
                    0, 0, 0, 0, NoSize | NoMove | NoActivate);
            }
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

            var browse = new Dictionary<TaskDialogButton, LauncherRegisteredTarget>();
            if (!pendingOnly)
            {
                var targets = installations.Select(installation => installation.Target).OfType<LauncherRegisteredTarget>().ToArray();
                foreach (var target in targets)
                {
                    var button = new TaskDialogButton(targets.Length > 1
                        ? $"Browse packages… ({ScopeName(target.Scope)})" : "&Browse packages…");
                    page.Buttons.Add(button);
                    browse.Add(button, target);
                }
                if (browse.Count != 0)
                    page.Text += "\n\nBrowse packages to check the update server for the selected installation.";
            }
            var more = pendingOnly && pending ? new TaskDialogButton("&More options") : null;
            if (more is not null)
                page.Buttons.Add(more);
            var close = pending ? new TaskDialogButton("Review &later") : TaskDialogButton.Close;
            page.Buttons.Add(close);
            page.DefaultButton = close;
            var choice = TaskDialog.ShowDialog(page);
            if (more is not null && choice == more)
                return new(ReviewAction.MoreOptions);
            if (browse.TryGetValue(choice, out var targetChoice))
                return new(ReviewAction.Finished, targetChoice);
            if (!choices.TryGetValue(choice, out var receipt))
                return new(ReviewAction.Finished);

            try
            {
                if (LauncherReviewState.TryKeep(receipt))
                {
                    if (pendingOnly)
                        return new(ReviewAction.Finished);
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

    private static Installation ReadInstallation(InstallScope scope) =>
        ReadInstallation(scope, LauncherUpdateReceiptReader.ReadRegisteredTarget);

    internal static Installation ReadInstallation(InstallScope scope,
        Func<InstallScope, LauncherRegisteredTarget?> readTarget)
    {
        LauncherRegisteredTarget? target;
        try { target = readTarget(scope); }
        catch (Exception error) when (IsSettingsFailure(error) || error is Win32Exception or ArgumentException or NotSupportedException)
        {
            return new(scope, null, null, null);
        }

        if (target is null || target.Scope != scope)
            return new(scope, null, null, null);
        var receipt = LauncherUpdateReceiptReader.Read(target);
        if (receipt is null)
            return new(scope, target, null, null);
        try { return new(scope, target, receipt, LauncherReviewState.IsKept(receipt)); }
        catch (Exception error) when (IsSettingsFailure(error)) { return new(scope, target, receipt, null); }
    }

    private static string Describe(Installation installation)
    {
        string scopeName = ScopeName(installation.Scope);
        if (installation.Receipt is not { } receipt)
            return installation.Target is { } target
                ? $"{scopeName}\n{target.Directory}\nRegistered version {target.DisplayVersion}.\nNo matching update receipt was found."
                : $"{scopeName}\nNo matching update receipt was found.";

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

    private const uint NoSize = 0x0001, NoMove = 0x0002, NoActivate = 0x0010;

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);
}
