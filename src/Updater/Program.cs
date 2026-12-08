// Shared Updater Client - src/Updater/Program.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.ComponentModel;
using System.Globalization;
using System.Security;
using System.Security.Cryptography;

namespace SharedUpdater;

internal static class Program
{
    internal enum UpdatePresentation { None, PackageList, ProductSetup }
    internal enum LauncherReviewCommand { None, Status, Reminder }
    internal const int UnsupportedPublisher = 4;
    internal readonly record struct Invocation(SuiteIdentity Identity, bool Manual, InstallScope? Scope,
        BrowserAnchor? Anchor, bool Resuming, bool Recovery = false, LauncherReviewCommand Review = LauncherReviewCommand.None);
    internal readonly record struct CheckResult(int ExitCode, bool UpdaterHandoffAccepted = false,
        LauncherUpdateReceipt? SetupReview = null, bool AutomaticSetup = false, bool ReviewKept = false,
        LauncherStartupPlan? StartupPlan = null);

    [STAThread]
    private static int Main(string[] args) => Run(args, static () => new UpdateTransport());

    // Each catalog check owns its transport, including checks after returning from review.
    internal static int Run(string[] args, Func<UpdateTransport> createTransport)
    {
        if (args.FirstOrDefault() == UpdaterSelfInstall.WorkerArgument)
            return UpdaterSelfInstall.RunWorker(args);
        bool valid = TryReadArguments(args, out var invocation);
        var (identity, manual, scope, anchor, resuming, recovery, reviewCommand) = invocation;
        if (valid && !identity.IsSupported && !manual)
            return UnsupportedPublisher;
        if (valid && reviewCommand == LauncherReviewCommand.Status && scope is { } statusScope)
            return ReadReviewStatus(statusScope);
        if (!valid && args.Any(argument => argument is "--review-status" or "--review-reminder"))
            return 2;

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (!valid)
        {
            if (!resuming)
            {
                using var dialog = CreateUsageDialog();
                dialog.ShowDialog();
            }
            return 2;
        }
        if (!identity.IsSupported || identity == SuiteIdentity.Maintainer)
        {
            if (resuming)
                UpdaterSelfInstall.CleanAfterResume();
            using var transport = createTransport();
            var maintainer = ReadMaintainerCatalog(transport);
            if (manual)
            {
                string message = identity.IsSupported
                    ? "Shared Updater Client updates"
                    : $"Couldn’t check updates for {identity.Suite}. A newer Updater Client may be required.";
                if (!maintainer.Available)
                    message += " The Updater Client catalog is unavailable.";
                PackageBrowser.ShowMaintainer(identity, maintainer.Feed, transport, message, anchor, scope,
                    resuming ? UpdaterSelfInstall.ReadResumeNotice() : null);
            }
            return !identity.IsSupported ? UnsupportedPublisher : maintainer.Available ? 0 : 1;
        }
        if (!resuming && UpdaterSelfInstall.IsInstallationUpdating())
            return 0;
        if (recovery)
        {
            LauncherRevertTarget? requested = null;
            return RunStandaloneRecovery(scope,
                selected => LauncherRecovery.ShowStandalone(selected, receipt => requested = LauncherRevertTarget.FromReceipt(receipt),
                    receipt => LauncherArchiveRestore.CleanupAfterKeep(receipt, createTransport, suiteLockHeld: false)),
                target =>
                {
                    var revert = requested;
                    requested = null;
                    return BrowseRecoveryCatalog(target, revert, createTransport);
                });
        }

        try
        {
            if (resuming)
                UpdaterSelfInstall.CleanAfterResume();
            PackageStatus? resumeNotice = resuming && manual ? UpdaterSelfInstall.ReadResumeNotice() : null;
            return Run(identity, manual, scope, anchor, resuming, resumeNotice, createTransport,
                reminderOnly: reviewCommand == LauncherReviewCommand.Reminder).ExitCode;
        }
        catch (Exception ex) when (IsSettingsFailure(ex))
        {
            return ReportSettingsFailure(manual, identity.Suite);
        }
    }

    private static MaintainerCatalog ReadMaintainerCatalog(UpdateTransport transport) =>
        MaintainerCatalog.CheckAsync(transport, WindowsSettings.ReadMaintainerEndpoint).GetAwaiter().GetResult();

    private static Form CreateUsageDialog()
    {
        var dialog = new Form
        {
            Text = UpdaterWindowTitle.Default,
            AutoScaleDimensions = new SizeF(96, 96),
            AutoScaleMode = AutoScaleMode.Dpi,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterScreen,
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false
        };
        var commands = new Label
        {
            Text = "Usage\n\nUpdater.exe <publisher> <suite> [--check [--anchor <window> <pid>]] [--scope user|machine]\n" +
                "Updater.exe Dlugosz launcher --recovery [--scope user|machine]",
            AutoSize = true,
            UseMnemonic = false,
            Margin = new Padding(0, 0, 0, 16)
        };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Anchor = AnchorStyles.Right, Margin = Padding.Empty };
        var layout = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = 1,
            RowCount = 2,
            Dock = DockStyle.Fill,
            Padding = new Padding(16)
        };
        layout.Controls.Add(commands, 0, 0);
        layout.Controls.Add(ok, 0, 1);
        dialog.Controls.Add(layout);
        dialog.AcceptButton = ok;
        dialog.CancelButton = ok;
        dialog.Load += (_, _) =>
        {
            int widthLimit = Math.Max(1, Screen.FromControl(dialog).WorkingArea.Width - dialog.LogicalToDeviceUnits(64));
            commands.MinimumSize = new Size(Math.Min(dialog.LogicalToDeviceUnits(560), widthLimit), 0);
            commands.MaximumSize = new Size(widthLimit, 0);
        };
        return dialog;
    }

    // Native callers use this read-only probe to label the About button.
    // Keep this protocol silent, including when settings cannot be read.
    private static int ReadReviewStatus(InstallScope scope)
    {
        try
        {
            var target = LauncherUpdateReceiptReader.ReadRegisteredTarget(scope);
            var receipt = target is null ? null : LauncherUpdateReceiptReader.Read(target);
            return receipt is not null && !LauncherReviewState.IsKept(receipt) ? 3 : 0;
        }
        catch (Exception error) when (IsSettingsFailure(error) || error is Win32Exception or ArgumentException or NotSupportedException)
        {
            return 2;
        }
    }

    internal static int RunStandaloneRecovery(InstallScope? scope,
        Func<InstallScope?, LauncherRegisteredTarget?> show, Func<LauncherRegisteredTarget, CheckResult> browse)
    {
        while (show(scope) is { } target)
        {
            var result = browse(target);
            if (result.UpdaterHandoffAccepted || result.ReviewKept)
                return result.ExitCode;
        }
        return 0;
    }

    private static CheckResult BrowseRecoveryCatalog(LauncherRegisteredTarget target, LauncherRevertTarget? revert,
        Func<UpdateTransport> createTransport)
    {
        try
        {
            return Run(SuiteIdentity.Launcher, manual: true, target.Scope, anchor: null, resuming: false, resumeNotice: null,
                createTransport, recoveryTarget: target, recoveryRevert: revert);
        }
        catch (Exception error) when (IsSettingsFailure(error) || error is Win32Exception)
        {
            return new(ReportSettingsFailure(manual: true, suite: "launcher"));
        }
    }

    private static CheckResult Run(SuiteIdentity identity, bool manual, InstallScope? scope, BrowserAnchor? anchor, bool resuming,
        PackageStatus? resumeNotice, Func<UpdateTransport> createTransport, LauncherRegisteredTarget? recoveryTarget = null, bool reminderOnly = false,
        LauncherRevertTarget? recoveryRevert = null)
    {
        string suite = identity.Suite;
        using var session = WindowsSettings.TryAcquire(identity);
        if (session is null)
        {
            if (manual)
                MessageBox.Show("This application suite already has an updater session open.", UpdaterWindowTitle.ForSuite(suite));
            return new(0);
        }

        if (recoveryTarget is not null &&
            (LauncherUpdateReceiptReader.ReadRegisteredTarget(recoveryTarget.Scope) is not { } current ||
                !recoveryTarget.IsSameInstallation(current)))
        {
            ShowError("The registered Launcher installation changed. Review its current information before browsing packages.",
                UpdaterWindowTitle.Launcher);
            return new(1);
        }

        if (identity.IsLauncher)
        {
            bool automaticReminder = !manual && !resuming && scope is { } selected &&
                LauncherReviewState.ObserveReminder(selected, DateTimeOffset.UtcNow);
            LauncherStartupIssue? startupIssue = null;
            LauncherRevertTarget? revert = recoveryRevert;
            return RunLauncherReview(manual, resuming, scope, Review,
                (browseManually, afterSetup, selectedScope) =>
                {
                    var result = Check(identity, browseManually, selectedScope, anchor, afterSetup, afterSetup ? resumeNotice : null,
                        createTransport, revert);
                    revert = null;
                    if (result.SetupReview is { } receipt)
                        startupIssue = result.StartupPlan is { } plan ? LauncherStartupMonitor.Watch(receipt, plan) : null;
                    else if (result.StartupPlan is { } startup && (startup.Scope is null || startup.Arguments.Length != 0))
                        ShowError("Setup closed, but Updater couldn’t verify the installed Launcher. Open Launcher from Start to try it.",
                            UpdaterWindowTitle.Launcher);
                    return result;
                },
                skipInitialReview: recoveryTarget is not null, automaticReminder: automaticReminder, reminderOnly: reminderOnly);

            LauncherRecovery.ReviewAction Review(InstallScope selectedScope, LauncherUpdateReceipt? receipt, bool automatic)
            {
                while (true)
                {
                    var action = LauncherRecovery.ShowPending(selectedScope, receipt, automatic, receipt is null ? null : startupIssue,
                        previous => revert = LauncherRevertTarget.FromReceipt(previous),
                        kept => LauncherArchiveRestore.CleanupAfterKeep(kept, createTransport, suiteLockHeld: true));
                    if (action != LauncherRecovery.ReviewAction.StartAgain || receipt is null ||
                        startupIssue?.RetryArguments is not { Length: > 0 } arguments)
                        return action;
                    startupIssue = LauncherStartupMonitor.Watch(receipt, new(selectedScope, arguments));
                    automatic = false;
                }
            }
        }

        return Check(identity, manual, scope, anchor, resuming, resumeNotice, createTransport);
    }

    internal static CheckResult RunLauncherReview(bool manual, bool resuming, InstallScope? scope,
        Func<InstallScope, LauncherUpdateReceipt?, bool, LauncherRecovery.ReviewAction> review,
        Func<bool, bool, InstallScope?, CheckResult> check, bool skipInitialReview = false,
        bool automaticReminder = false, bool reminderOnly = false)
    {
        if (reminderOnly && !automaticReminder)
            return new(0);
        // A resumed manual self-update restores its catalog and Setup notice first.
        bool returnToReview = manual && resuming;
        LauncherUpdateReceipt? setupReceipt = null;
        bool automaticReview = automaticReminder;
        if ((automaticReminder || (manual && !resuming && !skipInitialReview)) && scope is { } initialScope)
        {
            var first = review(initialScope, null, automaticReminder);
            if (first is LauncherRecovery.ReviewAction.Finished or LauncherRecovery.ReviewAction.Kept)
                return new(0, ReviewKept: first == LauncherRecovery.ReviewAction.Kept);
            returnToReview = first == LauncherRecovery.ReviewAction.MoreOptions;
            if (returnToReview)
                manual = true;
            else if (reminderOnly)
                return new(0);
        }

        while (true)
        {
            var result = check(manual, resuming, scope);
            if (result.UpdaterHandoffAccepted)
                return result;
            if (result.SetupReview is { } committed)
            {
                scope = committed.Target.Scope;
                setupReceipt = committed;
                automaticReview = result.AutomaticSetup;
                returnToReview = true;
            }
            if (!returnToReview || scope is not { } selected)
                return result;
            var action = review(selected, setupReceipt, automaticReview);
            if (action == LauncherRecovery.ReviewAction.NotPending && setupReceipt is not null && result.SetupReview is null)
            {
                // The installation may have changed while the catalog was open.
                setupReceipt = null;
                automaticReview = false;
                action = review(selected, null, false);
            }
            if (action != LauncherRecovery.ReviewAction.MoreOptions)
                return result with { ReviewKept = action == LauncherRecovery.ReviewAction.Kept };
            manual = true;
            resuming = false;
        }
    }

    private static CheckResult Check(SuiteIdentity identity, bool manual, InstallScope? scope, BrowserAnchor? anchor,
        bool resuming, PackageStatus? resumeNotice, Func<UpdateTransport> createTransport, LauncherRevertTarget? revert = null)
    {
        try { return CheckCatalog(identity, manual, scope, anchor, resuming, resumeNotice, createTransport, revert); }
        catch (Exception ex) when (IsSettingsFailure(ex)) { return new(ReportSettingsFailure(manual, identity.Suite)); }
    }

    private static CheckResult CheckCatalog(SuiteIdentity identity, bool manual, InstallScope? scope, BrowserAnchor? anchor,
        bool resuming, PackageStatus? resumeNotice, Func<UpdateTransport> createTransport, LauncherRevertTarget? revert)
    {
        string suite = identity.Suite;
        var settings = WindowsSettings.Read(identity, scope);
        if (!manual && !resuming && !UpdatePolicy.IsDue(settings.CadenceDays, settings.LastSuccessfulAutomaticCheckDay,
                settings.AutomaticRetryAfterUtc, DateTimeOffset.UtcNow))
            return new(0);

        using var transport = createTransport();
        var installationId = WindowsSettings.GetInstallationId();
        AtomFeed feed;
        while (true)
        {
            try
            {
                feed = transport.CheckAsync(settings.Endpoint, installationId, identity, CancellationToken.None)
                    .GetAwaiter().GetResult();
                break;
            }
            catch (UpdateException failure)
            {
                if (manual && RetryManualCheck(failure, resumeNotice, UpdaterWindowTitle.ForSuite(suite)))
                    continue;
                if (!manual)
                    WindowsSettings.RecordAutomaticRetry(identity,
                        UpdatePolicy.AutomaticRetryTime(DateTimeOffset.UtcNow, failure.RetryAfter));
                return new(1);
            }
        }

        var maintainer = ReadMaintainerCatalog(transport);
        feed = maintainer.MergeInto(feed);
        if (manual)
        {
            var knownTracks = UpdatePolicy.RememberTracks(feed, settings.Registration, settings.KnownTracks);
            if (!knownTracks.SequenceEqual(settings.KnownTracks, StringComparer.Ordinal))
                WindowsSettings.RecordKnownTracks(identity, knownTracks);
        }
        else
        {
            if (!resuming && UpdatePolicy.FindAutomaticUpdaterUpgrade(maintainer.Feed, UpdatePolicy.RunningUpdaterVersion,
                    UpdatePolicy.NativePlatform) is { } updater && UpdaterSelfInstall.TryStart(updater, transport, identity, feed.Title, scope))
                return new(0, UpdaterHandoffAccepted: true);
            WindowsSettings.RecordAutomaticSuccess(identity, UpdatePolicy.CheckDay(DateTimeOffset.UtcNow));
        }
        var skips = suite == "launcher" && scope is { } skipScope ? LauncherSkipState.Read(skipScope) : null;
        var upgrade = skips?.Status == LauncherSkipReadStatus.Unreadable ? null :
            UpdatePolicy.FindUpgrade(feed, settings.Registration, UpdatePolicy.NativePlatform, settings.Track, skips?.Builds);
        bool pendingReview = !manual && upgrade is not null && suite == "launcher" &&
            scope is { } selectedScope && LauncherRecovery.HasPendingReview(selectedScope);
        bool canOpenSetup = !manual && upgrade is not null && !pendingReview &&
            ProductInstaller.CanInstall(suite, upgrade, scope) &&
            (ProductInstaller.RequiresScope(upgrade) || WindowsSettings.CanOpenLauncherSetupAutomatically(scope));
        var presentation = ChooseUpdatePresentation(manual, upgrade, canOpenSetup, pendingReview);
        if (presentation == UpdatePresentation.ProductSetup)
            return OpenProductSetup(identity, transport, upgrade!, scope, UpdaterWindowTitle.ForFeed(feed));
        if (presentation == UpdatePresentation.PackageList)
        {
            var browser = PackageBrowser.Show(identity, feed, transport, settings, anchor, scope,
                showUpdaterArtifacts: resuming && manual, resumeNotice: resumeNotice, skips: skips, revertTarget: revert);
            return new(0, browser.UpdaterHandoffAccepted, browser.SetupReview, StartupPlan: browser.StartupPlan);
        }
        return new(0);
    }

    internal static UpdatePresentation ChooseUpdatePresentation(bool manual, Artifact? upgrade, bool canOpenSetup,
        bool pendingReview = false)
    {
        if (manual)
            return UpdatePresentation.PackageList;
        if (upgrade is null || pendingReview)
            return UpdatePresentation.None;
        return canOpenSetup ? UpdatePresentation.ProductSetup : UpdatePresentation.PackageList;
    }

    private static CheckResult OpenProductSetup(SuiteIdentity identity, UpdateTransport transport, Artifact upgrade,
        InstallScope? scope, string caption)
    {
        try
        {
            using var setup = ProductInstaller.PrepareAsync(transport, upgrade, CancellationToken.None)
                .GetAwaiter().GetResult();
            // Start the interactive installer on the Updater's STA thread.
            var attempt = setup.RunAsync(scope).GetAwaiter().GetResult();
            return new(0, SetupReview: setup.CompleteLauncherSetup(identity, attempt), AutomaticSetup: true, StartupPlan: attempt?.Startup);
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223)
        {
            return new(0);
        }
        catch (Exception error) when (error is UpdateException or InvalidDataException or Win32Exception or
            IOException or UnauthorizedAccessException or CryptographicException)
        {
            var detail = error switch
            {
                UpdateException failure => failure.Message,
                InvalidDataException => "The installer archive couldn’t be opened safely.",
                CryptographicException => "The installer’s publisher signature couldn’t be verified.",
                Win32Exception => "Windows couldn’t start Setup.",
                _ => "Couldn’t prepare Setup in the temporary folder."
            };
            ShowError($"Could not open Setup automatically.\n\n{detail}\n\n" +
                "Open the application’s About window and choose Check now to try again.", caption);
            return new(1);
        }
    }

    private static bool RetryManualCheck(UpdateException failure, PackageStatus? resumeNotice, string caption)
    {
        var retry = new TaskDialogButton("&Retry");
        var dismiss = new TaskDialogButton("&Dismiss");
        string setupResult = resumeNotice is null ? "" : $"{resumeNotice.Text}\n\n";
        return TaskDialog.ShowDialog(new TaskDialogPage
        {
            Caption = caption,
            Heading = "Could not check for updates",
            Text = $"{setupResult}{failure.Message}\n\nChoose Retry to check again, or Dismiss to check later.",
            Icon = TaskDialogIcon.Warning,
            AllowCancel = true,
            Buttons = { retry, dismiss },
            DefaultButton = retry
        }) == retry;
    }

    internal static bool TryReadArguments(string[] args, out Invocation invocation)
    {
        string? mode = args.FirstOrDefault();
        bool resuming = mode is UpdaterSelfInstall.ResumeArgument or UpdaterSelfInstall.ResumeManualArgument;
        bool manual = mode == UpdaterSelfInstall.ResumeManualArgument;
        bool recovery = false;
        var reviewCommand = LauncherReviewCommand.None;
        invocation = new(default, manual, null, null, resuming);
        if (resuming)
            args = args[1..];
        // Existing Launcher builds and workers from older Clients still send a suite-only command.
        bool legacy = args.Length > 0 && (resuming || args[0].Equals("launcher", StringComparison.OrdinalIgnoreCase)) &&
            (args.Length == 1 || args[1].StartsWith("--", StringComparison.Ordinal));
        int identityLength = legacy ? 1 : 2;
        if (args.Length < identityLength ||
            !SuiteIdentity.TryRead(legacy ? SuiteIdentity.Dlugosz : args[0], args[identityLength - 1], out var identity))
            return false;
        InstallScope? scope = null;
        BrowserAnchor? anchor = null;

        for (var index = identityLength; index < args.Length; index++)
        {
            if (args[index] == "--check" && !manual && !resuming && !recovery && reviewCommand == LauncherReviewCommand.None)
            {
                manual = true;
            }
            else if (args[index] == "--recovery" && !manual && !resuming && !recovery && reviewCommand == LauncherReviewCommand.None)
            {
                recovery = true;
            }
            else if (args[index] is "--review-status" or "--review-reminder" && !manual && !resuming && !recovery &&
                reviewCommand == LauncherReviewCommand.None)
            {
                reviewCommand = args[index] == "--review-status" ? LauncherReviewCommand.Status : LauncherReviewCommand.Reminder;
            }
            else if (args[index] == "--scope" && scope is null && index + 1 < args.Length)
            {
                scope = args[++index] switch
                {
                    "user" => InstallScope.User,
                    "machine" => InstallScope.Machine,
                    _ => null,
                };
                if (scope is null)
                    return false;
            }
            else if (args[index] == "--anchor" && anchor is null && args.Length - index >= 3)
            {
                if (!nuint.TryParse(args[index + 1], NumberStyles.None, CultureInfo.InvariantCulture, out var window) ||
                    window == 0 ||
                    !uint.TryParse(args[index + 2], NumberStyles.None, CultureInfo.InvariantCulture, out var pid) ||
                    pid == 0)
                    return false;
                anchor = new BrowserAnchor(unchecked((nint)window), pid);
                index += 2;
            }
            else
            {
                return false;
            }
        }

        invocation = new(identity, manual, scope, anchor, resuming, recovery, reviewCommand);
        if (reviewCommand != LauncherReviewCommand.None)
            return identity.IsLauncher && scope is not null && anchor is null;
        return recovery ? identity.IsLauncher && anchor is null : anchor is null || manual;
    }

    private static void ShowError(string message, string caption) =>
        MessageBox.Show(message, caption, MessageBoxButtons.OK, MessageBoxIcon.Warning);

    private static bool IsSettingsFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or SecurityException or InvalidDataException;

    private static int ReportSettingsFailure(bool manual, string suite)
    {
        if (manual)
            ShowError("Could not read or save the Windows updater settings.", UpdaterWindowTitle.ForSuite(suite));
        return 1;
    }
}
