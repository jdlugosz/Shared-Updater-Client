// Shared Updater Client (Launcher recovery) - src/Updater/LauncherRecovery.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.ComponentModel;
using System.Globalization;
using System.Security;

namespace SharedUpdater;

internal static class LauncherRecovery
{
    internal enum ReviewAction { NotPending, Finished, MoreOptions, Kept, StartAgain }

    internal sealed record Installation(InstallScope Scope, LauncherRegisteredTarget? Target, LauncherUpdateReceipt? Receipt,
        bool? Kept, bool CanQuickRollback = false, LauncherRollbackReceipt? LastRollback = null)
    {
        // Protect a receipt until the current account's Keep decision can be confirmed.
        internal bool IsPending => Receipt is not null && Kept != true;
    }

    private readonly record struct ReviewDialogResult(ReviewAction Action, LauncherRegisteredTarget? BrowseTarget = null);

    internal static LauncherRegisteredTarget? ShowStandalone(InstallScope? scope, Action<LauncherUpdateReceipt>? browsePrevious = null,
        Action<LauncherUpdateReceipt>? afterKeep = null) =>
        Show(scope is { } selected ? [selected] : [InstallScope.User, InstallScope.Machine],
            pendingOnly: false, browsePrevious: browsePrevious, afterKeep: afterKeep).BrowseTarget;

    internal static ReviewAction ShowPending(InstallScope scope, LauncherUpdateReceipt? setupReceipt = null,
        bool automatic = false, LauncherStartupIssue? startupIssue = null, Action<LauncherUpdateReceipt>? browsePrevious = null,
        Action<LauncherUpdateReceipt>? afterKeep = null) =>
        Show([scope], pendingOnly: true, setupReceipt, automatic, startupIssue, browsePrevious, afterKeep).Action;

    internal static bool HasPendingReview(InstallScope scope) => ReadInstallation(scope).IsPending;

    internal static LauncherUpdateReceipt? FindCommittedSetup(ProductInstaller.SetupAttempt? attempt)
    {
        if (attempt is null)
            return null;
        var receipt = FindCommittedSetup(attempt, LauncherUpdateReceiptReader.Read(InstallScope.User),
            LauncherUpdateReceiptReader.Read(InstallScope.Machine));
        if (receipt is not null && attempt.BuildId is { } build)
            LauncherInstalledBuild.Remember(receipt, build, attempt.Archive);
        return receipt;
    }

    internal static LauncherUpdateReceipt? FindCommittedSetup(ProductInstaller.SetupAttempt attempt,
        LauncherUpdateReceipt? personal, LauncherUpdateReceipt? machine)
    {
        if (attempt.TransactionId == Guid.Empty || !UpdatePolicy.TryReadNumericVersion(attempt.Version, out var version))
            return null;
        bool Matches(LauncherUpdateReceipt? receipt) =>
            receipt is { ActiveState: LauncherActiveState.MatchesReceipt } &&
            receipt.TransactionId == attempt.TransactionId && receipt.Current.Sha256 == attempt.Sha256 &&
            UpdatePolicy.TryReadNumericVersion(receipt.Current.PackageLabel, out var installed) && installed == version;

        bool matchesPersonal = Matches(personal);
        bool matchesMachine = Matches(machine);
        // Setup owns the selected scope. Only one registered copy can prove this commit.
        return matchesPersonal == matchesMachine ? null : matchesPersonal ? personal : machine;
    }

    private static ReviewDialogResult Show(InstallScope[] scopes, bool pendingOnly, LauncherUpdateReceipt? setupReceipt = null,
        bool automatic = false, LauncherStartupIssue? startupIssue = null, Action<LauncherUpdateReceipt>? browsePrevious = null,
        Action<LauncherUpdateReceipt>? afterKeep = null)
    {
        string? notice = null;
        while (true)
        {
            Installation[] installations = [.. scopes.Select(scope =>
                ReadInstallation(scope, LauncherUpdateReceiptReader.ReadRegisteredTarget, inspectRollback: true))];
            if (!pendingOnly && installations.Select(installation => installation.Target).OfType<LauncherRegisteredTarget>()
                .FirstOrDefault(LauncherArchiveRestore.HasInterruptedRestore) is { } interrupted)
            {
                if (ShowInterruptedRestore(interrupted))
                    continue;
                return new(ReviewAction.Finished);
            }
            bool pending = installations.Any(installation => installation.IsPending);
            bool justUpdated = setupReceipt is not null &&
                installations.Any(installation => installation.IsPending && installation.Receipt == setupReceipt);
            if (pendingOnly && (!pending || (setupReceipt is not null && !justUpdated)) && notice is null)
                return new(ReviewAction.NotPending);

            bool showReview = pendingOnly && pending;
            var issue = justUpdated ? startupIssue : null;
            bool settingsError = issue?.Kind == LauncherStartupKind.Settings;
            LauncherSettingsFile[] editFiles = issue?.SettingsFiles ?? [];
            bool canRestart = issue?.RetryArguments is { Length: > 0 };
            string text = string.Join("\n\n", installations.Select(Describe));
            if (justUpdated && automatic)
                text = $"An automatic check opened Launcher Setup.\n\n{text}";
            if (issue is not null)
            {
                string guidance = !settingsError ? "" : canRestart
                    ? "\n\nCorrect and save your settings, then choose Start again."
                    : "\n\nCorrect your settings, then open Launcher again.";
                string file = editFiles is [var source] && !issue.Detail.Contains(source.Path, StringComparison.OrdinalIgnoreCase)
                    ? $"\n\n{source.Path}" : "";
                text = $"{issue.Detail}{file}{guidance}\n\n{text}";
            }
            if (notice is not null)
                text = $"{notice}\n\n{text}";

            using var recoveryIcon = installations
                .Select(installation => LauncherRecoveryIcon.Load(installation.Target, installation.Receipt))
                .OfType<Icon>()
                .FirstOrDefault();
            var page = new TaskDialogPage
            {
                Caption = UpdaterWindowTitle.Launcher,
                Heading = issue?.Kind switch
                {
                    LauncherStartupKind.Settings => "Launcher could not load its settings",
                    LauncherStartupKind.Failed => "Launcher didn’t start",
                    LauncherStartupKind.Slow => "Launcher is taking longer to start",
                    LauncherStartupKind.Unverified => "Check Launcher startup",
                    _ => showReview ? "Is the update working?" : "Długosz Launcher recovery information"
                },
                Text = text,
                Icon = recoveryIcon is null ? TaskDialogIcon.Information : null,
                AllowCancel = true
            };
            if (!showReview && recoveryIcon is not null)
                page.Created += (_, _) => LauncherRecoveryIcon.SetWindowIcon(page.BoundDialog!.Handle, recoveryIcon);
            var edit = editFiles.Length == 0 ? null : new TaskDialogButton(editFiles.Length == 1 ? "&Edit" : "&Edit…");
            if (edit is not null)
                page.Buttons.Add(edit);
            var restart = canRestart ? new TaskDialogButton("&Start again") : null;
            if (restart is not null)
                page.Buttons.Add(restart);
            var choices = new Dictionary<TaskDialogButton, LauncherUpdateReceipt>();
            bool multipleReceipts = installations.Count(installation => installation.Receipt is not null) > 1;
            foreach (var installation in installations)
            {
                if (settingsError || installation is not { Kept: false, Receipt.ActiveState: LauncherActiveState.MatchesReceipt })
                    continue;
                string suffix = multipleReceipts ? $" ({ScopeName(installation.Scope)})" : "";
                var keep = new TaskDialogButton($"Keep this version{suffix}");
                page.Buttons.Add(keep);
                choices.Add(keep, installation.Receipt);
            }
            if (choices.Count != 0)
                page.Text += "\n\nKeeping a version saves the decision for this Windows account.";

            var rollbacks = new Dictionary<TaskDialogButton, LauncherUpdateReceipt>();
            var previousPackages = new Dictionary<TaskDialogButton, LauncherUpdateReceipt>();
            bool offerRollback = issue?.Kind is not (LauncherStartupKind.Settings or LauncherStartupKind.Unverified);
            foreach (var installation in installations)
            {
                if (!offerRollback || installation.Receipt is not { } eligible)
                    continue;
                string suffix = multipleReceipts ? $" ({ScopeName(installation.Scope)})" : "";
                var rollback = new TaskDialogButton($"Revert to {eligible.Previous.PackageLabel}…{suffix}");
                if (installation.CanQuickRollback)
                    rollbacks.Add(rollback, eligible);
                else if (browsePrevious is not null && (showReview || LauncherArchiveRestore.CanRestore(eligible)))
                    previousPackages.Add(rollback, eligible);
                else
                    continue;
                page.Buttons.Add(rollback);
            }
            if (previousPackages.Values.Any(LauncherArchiveRestore.CanRestore))
                page.Text += "\n\nRevert opens the catalog at the previously installed version.\nYou can restore its verified package there.";
            else if (previousPackages.Count != 0)
                page.Text += "\n\nRevert opens the catalog so you can reinstall the previous version.\nChoose the same installation scope in Setup.";
            else if (offerRollback && rollbacks.Count == 0 && installations.Any(installation => installation.Receipt is not null))
                page.Text += pendingOnly
                    ? "\n\nQuick rollback is unavailable. Use More options to install an older package."
                    : "\n\nQuick rollback is unavailable. Browse packages to install an older version.";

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
            var choice = showReview
                ? ShowPostSetupReview(page, close, automatic, recoveryIcon, issue is null, settingsError, edit, editFiles)
                : TaskDialog.ShowDialog(page);
            if (restart is not null && choice == restart)
                return new(ReviewAction.StartAgain);
            if (previousPackages.TryGetValue(choice, out var previous))
            {
                browsePrevious!(previous);
                return new(ReviewAction.MoreOptions, previous.Target);
            }
            if (more is not null && choice == more)
                return new(ReviewAction.MoreOptions);
            if (browse.TryGetValue(choice, out var targetChoice))
                return new(ReviewAction.Finished, targetChoice);
            if (rollbacks.TryGetValue(choice, out var rollbackReceipt))
            {
                if (!ConfirmRollback(rollbackReceipt))
                    continue;
                if (LauncherRollback.TryRun(rollbackReceipt, suiteLockHeld: pendingOnly, out string outcome, out bool offerCatalog))
                {
                    if (ShowRollbackResult(outcome, rollbackReceipt.Target, offerCatalog))
                        return pendingOnly
                            ? new(ReviewAction.MoreOptions)
                            : new(ReviewAction.Finished, rollbackReceipt.Target);
                    return new(ReviewAction.Finished);
                }
                notice = outcome;
                continue;
            }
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
                {
                    afterKeep?.Invoke(receipt);
                    return new(ReviewAction.Kept);
                }
                notice = "The installation changed during review. Verify the information below before choosing again.";
            }
            catch (Exception error) when (IsSettingsFailure(error))
            {
                notice = "Could not save the decision for this Windows account. You can try again or review later.";
            }
        }
    }

    private static bool ShowInterruptedRestore(LauncherRegisteredTarget target)
    {
        var recover = new TaskDialogButton("Recover installation");
        var close = TaskDialogButton.Close;
        var page = new TaskDialogPage
        {
            Caption = UpdaterWindowTitle.Launcher,
            Heading = "Launcher restore was interrupted",
            Text = $"{ScopeName(target.Scope)}\n{target.Directory}\n\n" +
                "Close any running Launcher drawers in this installation, then recover the last complete installation.",
            AllowCancel = true,
            DefaultButton = close
        };
        page.Buttons.Add(recover);
        page.Buttons.Add(close);
        if (TaskDialog.ShowDialog(page) != recover)
            return false;
        if (LauncherArchiveRestore.RecoverInterrupted(target))
            return true;
        MessageBox.Show("Launcher couldn’t finish recovery. Close its drawers and try again, or run Launcher Setup for this installation.",
            UpdaterWindowTitle.Launcher, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        return false;
    }

    private static bool ConfirmRollback(LauncherUpdateReceipt receipt)
    {
        var confirm = new TaskDialogButton("Revert");
        var cancel = TaskDialogButton.Cancel;
        var page = new TaskDialogPage
        {
            Caption = UpdaterWindowTitle.Launcher,
            Heading = $"Revert to Launcher {receipt.Previous.PackageLabel}?",
            Text = $"{ScopeName(receipt.Target.Scope)}\n{receipt.Target.Directory}\n\n" +
                "Setup will close any running copies in this installation and restore the previous executable. " +
                "Your profile and companion files will stay in place.",
            AllowCancel = true,
            DefaultButton = cancel
        };
        page.Buttons.Add(confirm);
        page.Buttons.Add(cancel);
        return TaskDialog.ShowDialog(page) == confirm;
    }

    private static bool ShowRollbackResult(string outcome, LauncherRegisteredTarget target, bool offerCatalog)
    {
        using var icon = LauncherRecoveryIcon.Load(target, receipt: null);
        var page = new TaskDialogPage
        {
            Caption = UpdaterWindowTitle.Launcher,
            Heading = "Rollback complete",
            Text = outcome,
            AllowCancel = true
        };
        if (icon is not null)
            page.Created += (_, _) => LauncherRecoveryIcon.SetWindowIcon(page.BoundDialog!.Handle, icon);
        var browse = new TaskDialogButton("Browse packages…");
        var close = TaskDialogButton.Close;
        if (offerCatalog)
            page.Buttons.Add(browse);
        page.Buttons.Add(close);
        page.DefaultButton = close;
        return TaskDialog.ShowDialog(page) == browse;
    }

    private static void DeferReminders(Installation[] installations)
    {
        foreach (var installation in installations)
        {
            if (installation.IsPending && installation.Receipt is { } receipt)
                LauncherReviewState.DeferReminder(receipt);
        }
    }

    private static TaskDialogButton ShowPostSetupReview(TaskDialogPage page, TaskDialogButton close, bool automatic,
        Icon? recoveryIcon, bool canEvaluate, bool settingsError, TaskDialogButton? edit, LauncherSettingsFile[] editFiles)
    {
        const int contentWidth = 470;
        // The topmost dialog is modal within the Updater process. Launcher can
        // still be used, and the dialog closes before browsing or opening Setup.
        Font messageFont = SystemFonts.MessageBoxFont ?? Control.DefaultFont;
        using var form = new PostSetupReviewForm(automatic)
        {
            Text = page.Caption,
            StartPosition = FormStartPosition.CenterScreen,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            AutoScaleMode = AutoScaleMode.Dpi,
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
        form.SuspendLayout();
        form.TopMost = true;
        using var emphasis = new Font(messageFont, FontStyle.Bold);
        using var errorHeading = new Font(messageFont.FontFamily, messageFont.Size * 1.25f, FontStyle.Bold, messageFont.Unit);
        using var fileMenu = new ContextMenuStrip();
        var layout = new TableLayoutPanel
        {
            ColumnCount = 1,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Padding = new Padding(14)
        };
        form.Controls.Add(layout);
        AddText(page.Heading, settingsError ? errorHeading : emphasis,
            settingsError && !SystemInformation.HighContrast ? Color.FromArgb(165, 28, 38) : SystemColors.WindowText);
        AddText(page.Text, messageFont, SystemColors.WindowText);
        if (canEvaluate)
            AddText("Feel free to keep this window open while you evaluate Długosz Launcher.", emphasis,
                SystemInformation.HighContrast ? SystemColors.WindowText : Color.FromArgb(0, 75, 145));

        var actions = new FlowLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MaximumSize = new Size(contentWidth, 0),
            Margin = Padding.Empty,
            Anchor = AnchorStyles.Left
        };
        layout.Controls.Add(actions);
        var selection = close;
        foreach (var choice in page.Buttons)
        {
            var button = new Button
            {
                Text = choice.Text,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = new Padding(0, 0, choice == close ? 0 : 6, 4),
                DialogResult = choice == edit ? DialogResult.None : choice == close ? DialogResult.Cancel : DialogResult.OK
            };
            if (choice == edit)
            {
                foreach (var file in editFiles)
                    fileMenu.Items.Add(file.Path.Replace("&", "&&"), null, (_, _) => OpenSettingsInEditor(form, file));
                button.Click += (_, _) =>
                {
                    if (editFiles.Length == 1)
                        OpenSettingsInEditor(form, editFiles[0]);
                    else
                        fileMenu.Show(button, new Point(0, button.Height));
                };
            }
            else
                button.Click += (_, _) => selection = choice;
            actions.Controls.Add(button);
            if (choice == close)
            {
                form.AcceptButton = form.CancelButton = button;
                form.ActiveControl = button;
            }
        }
        // The controls above use 96-DPI dimensions. Set the baseline after
        // adding them so the first layout scales the whole dialog together.
        form.AutoScaleDimensions = new SizeF(96, 96);
        form.ResumeLayout(performLayout: true);
        form.ShowDialog();
        return selection;

        void AddText(string? content, Font font, Color color) => layout.Controls.Add(new Label
        {
            Text = content,
            Font = font,
            ForeColor = color,
            AutoSize = true,
            UseMnemonic = false,
            MaximumSize = new Size(contentWidth, 0),
            Margin = new Padding(0, 0, 0, 12)
        });
    }

    private static void OpenSettingsInEditor(Form form, LauncherSettingsFile source)
    {
        try
        {
            if (LauncherStartupMonitor.GetEditableSettingsPath(source.Path) is not { } file)
                throw new IOException("The settings file is no longer available.");
            LauncherSettingsEditor.Open(source with { Path = file });
            // Give the editor room to open over the review window.
            form.TopMost = false;
        }
        catch (Exception error) when (IsSettingsFailure(error) || error is Win32Exception)
        {
            MessageBox.Show(form, $"Could not open the settings file.\n\n{source.Path}\n\n{error.Message}",
                UpdaterWindowTitle.Launcher, MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private sealed class PostSetupReviewForm(bool automatic) : Form
    {
        private bool inMoveLoop;

        public override bool AutoSize
        {
            get => !inMoveLoop && base.AutoSize;
            set => base.AutoSize = value;
        }

        protected override bool ShowWithoutActivation => automatic;

        protected override void OnResizeBegin(EventArgs e)
        {
            // Keep Windows' DPI-adjusted bounds during the drag. WinForms
            // auto-sizing can overwrite them and send the form back across
            // the boundary between monitors.
            inMoveLoop = true;
            base.OnResizeBegin(e);
        }

        protected override void OnResizeEnd(EventArgs e)
        {
            inMoveLoop = false;
            PerformLayout();
            base.OnResizeEnd(e);
        }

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
        Func<InstallScope, LauncherRegisteredTarget?> readTarget, bool inspectRollback = false)
    {
        LauncherRegisteredTarget? target;
        try { target = readTarget(scope); }
        catch (Exception error) when (IsSettingsFailure(error) || error is Win32Exception or ArgumentException or NotSupportedException)
        {
            return new(scope, null, null, null);
        }

        if (target is null || target.Scope != scope)
            return new(scope, null, null, null);
        var receipt = LauncherUpdateReceiptReader.Read(target, inspectRollback, out bool canRollback);
        if (receipt is null)
            return new(scope, target, null, null, LastRollback: inspectRollback ? LauncherUpdateReceiptReader.ReadLastRollback(target) : null);
        try { return new(scope, target, receipt, LauncherReviewState.IsKept(receipt), canRollback); }
        catch (Exception error) when (IsSettingsFailure(error)) { return new(scope, target, receipt, null, canRollback); }
    }

    private static string Describe(Installation installation)
    {
        string scopeName = ScopeName(installation.Scope);
        if (installation.Receipt is not { } receipt)
        {
            if (installation.Target is { } restored && installation.LastRollback is { } rollback)
                return $"{scopeName}\n{restored.Directory}\nLauncher {rollback.Restored.Version} was restored by rollback.";
            return installation.Target is { } target
                ? $"{scopeName}\n{target.Directory}\nRegistered version {target.DisplayVersion}.\nNo matching update receipt was found."
                : $"{scopeName}\nNo matching update receipt was found.";
        }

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
        return $"{scopeName}\n{receipt.Target.Directory}\nSetup recorded {receipt.Previous.PackageLabel} → {receipt.Current.PackageLabel} " +
            $"on {time} (local time).\n{active}\n{review}";
    }

    private static string ScopeName(InstallScope scope) => scope == InstallScope.User ? "Just me" : "All users";

    private static bool IsSettingsFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or SecurityException or InvalidDataException;
}
