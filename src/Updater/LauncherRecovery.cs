using System.ComponentModel;
using System.Globalization;
using System.Security;

namespace SharedUpdater;

internal static class LauncherRecovery
{
    internal enum ReviewAction { NotPending, Finished, MoreOptions, Kept }

    internal sealed record Installation(InstallScope Scope, LauncherRegisteredTarget? Target, LauncherUpdateReceipt? Receipt,
        bool? Kept)
    {
        // Protect a receipt until the current account's Keep decision can be confirmed.
        internal bool IsPending => Receipt is not null && Kept != true;
    }

    private readonly record struct ReviewDialogResult(ReviewAction Action, LauncherRegisteredTarget? BrowseTarget = null);

    internal static LauncherRegisteredTarget? ShowStandalone(InstallScope? scope) =>
        Show(scope is { } selected ? [selected] : [InstallScope.User, InstallScope.Machine], pendingOnly: false).BrowseTarget;

    internal static ReviewAction ShowPending(InstallScope scope, LauncherUpdateReceipt? setupReceipt = null,
        bool automatic = false) => Show([scope], pendingOnly: true, setupReceipt, automatic).Action;

    internal static bool HasPendingReview(InstallScope scope) => ReadInstallation(scope).IsPending;

    internal static LauncherUpdateReceipt? FindCommittedSetup(ProductInstaller.SetupAttempt? attempt) => attempt is null
        ? null
        : FindCommittedSetup(attempt, LauncherUpdateReceiptReader.Read(InstallScope.User),
            LauncherUpdateReceiptReader.Read(InstallScope.Machine));

    internal static LauncherUpdateReceipt? FindCommittedSetup(ProductInstaller.SetupAttempt attempt,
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

    private static ReviewDialogResult Show(InstallScope[] scopes, bool pendingOnly, LauncherUpdateReceipt? setupReceipt = null,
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

            bool showReview = pendingOnly && pending;
            string text = string.Join("\n\n", installations.Select(Describe));
            if (justUpdated && automatic)
                text = $"An automatic check opened Launcher Setup.\n\n{text}";
            if (notice is not null)
                text = $"{notice}\n\n{text}";

            using var recoveryIcon = installations
                .Select(installation => LauncherRecoveryIcon.Load(installation.Target, installation.Receipt))
                .OfType<Icon>()
                .FirstOrDefault();
            var page = new TaskDialogPage
            {
                Caption = showReview ? "Długosz Launcher" : "Shared Updater",
                Heading = showReview ? "Is the update working?" : "Długosz Launcher recovery information",
                Text = text,
                Icon = recoveryIcon is null ? TaskDialogIcon.Information : null,
                AllowCancel = true
            };
            if (!showReview && recoveryIcon is not null)
                page.Created += (_, _) => LauncherRecoveryIcon.SetWindowIcon(page.BoundDialog!.Handle, recoveryIcon);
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
            DeferReminders(installations);
            var choice = showReview ? ShowPostSetupReview(page, close, automatic, recoveryIcon) : TaskDialog.ShowDialog(page);
            if (more is not null && choice == more)
                return new(ReviewAction.MoreOptions);
            if (browse.TryGetValue(choice, out var targetChoice))
                return new(ReviewAction.Finished, targetChoice);
            if (!choices.TryGetValue(choice, out var receipt))
            {
                // A user may leave the review open while evaluating Launcher.
                // Give them a fresh day when they dismiss it.
                DeferReminders(installations);
                return new(ReviewAction.Finished);
            }

            try
            {
                if (LauncherReviewState.TryKeep(receipt))
                    return new(ReviewAction.Kept);
                notice = "The installation changed during review. Verify the information below before choosing again.";
            }
            catch (Exception error) when (IsSettingsFailure(error))
            {
                notice = "Could not save the decision for this Windows account. You can try again or review later.";
            }
        }
    }

    private static void DeferReminders(Installation[] installations)
    {
        foreach (var installation in installations)
        {
            if (installation.IsPending && installation.Receipt is { } receipt)
                LauncherReviewState.DeferReminder(receipt);
        }
    }

    private static TaskDialogButton ShowPostSetupReview(TaskDialogPage page, TaskDialogButton close, bool automatic, Icon? recoveryIcon)
    {
        // The topmost dialog is modal within the Updater process. Launcher can
        // still be used, and the dialog closes before browsing or opening Setup.
        Font messageFont = SystemFonts.MessageBoxFont ?? Control.DefaultFont;
        using var form = new PostSetupReviewForm(automatic)
        {
            Text = page.Caption,
            StartPosition = FormStartPosition.CenterScreen,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            AutoScaleMode = AutoScaleMode.Font,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            BackColor = SystemColors.Window,
            ForeColor = SystemColors.WindowText,
            Font = messageFont,
            MinimizeBox = false,
            MaximizeBox = false,
            Icon = recoveryIcon,
            ShowIcon = recoveryIcon is not null
        };
        using var emphasis = new Font(messageFont, FontStyle.Bold);
        var layout = new TableLayoutPanel
        {
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(18)
        };
        form.Controls.Add(layout);
        AddText(page.Heading, emphasis, SystemColors.WindowText);
        AddText(page.Text, messageFont, SystemColors.WindowText);
        AddText("Feel free to keep this window open while you evaluate Długosz Launcher.", emphasis,
            SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(0, 75, 145));

        var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Anchor = AnchorStyles.Right };
        layout.Controls.Add(actions);
        var selection = close;
        foreach (var choice in page.Buttons)
        {
            var button = new Button
            {
                Text = choice.Text,
                AutoSize = true,
                DialogResult = choice == close ? DialogResult.Cancel : DialogResult.OK
            };
            button.Click += (_, _) => selection = choice;
            actions.Controls.Add(button);
            if (choice == close)
            {
                form.AcceptButton = form.CancelButton = button;
                form.ActiveControl = button;
            }
        }
        form.ShowDialog();
        return selection;

        void AddText(string? content, Font font, Color color) => layout.Controls.Add(new Label
        {
            Text = content,
            Font = font,
            ForeColor = color,
            AutoSize = true,
            UseMnemonic = false,
            MaximumSize = new Size(520, 0),
            Margin = new Padding(0, 0, 0, 12)
        });
    }

    private sealed class PostSetupReviewForm(bool automatic) : Form
    {
        protected override bool ShowWithoutActivation => automatic;

        protected override CreateParams CreateParams
        {
            get
            {
                // Create the window as topmost so an automatic review can
                // appear even when Windows denies foreground activation.
                const int wsExTopmost = 0x0008;
                var parameters = base.CreateParams;
                parameters.ExStyle |= wsExTopmost;
                return parameters;
            }
        }
    }

    internal static Installation ReadInstallation(InstallScope scope) =>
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

        string time = receipt.CommittedUtc.ToLocalTime().ToString("G", CultureInfo.CurrentCulture);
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
            $"on {time} (local time).\n{active}\n{review}";
    }

    private static string ScopeName(InstallScope scope) => scope == InstallScope.User ? "Just me" : "All users";

    private static bool IsSettingsFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or SecurityException or InvalidDataException;
}
