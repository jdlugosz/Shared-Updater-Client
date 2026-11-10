using System.ComponentModel;
using System.Globalization;
using System.Security;
using System.Security.Cryptography;

namespace SharedUpdater;

internal static class Program
{
    internal enum UpdatePresentation { None, PackageList, LauncherSetup }
    internal readonly record struct CheckResult(int ExitCode, bool UpdaterHandoffAccepted = false);

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.FirstOrDefault() == UpdaterSelfInstall.WorkerArgument)
            return UpdaterSelfInstall.RunWorker(args);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (!TryReadArguments(args, out var suite, out var manual, out var scope, out var anchor, out var resuming,
                out var recovery))
        {
            if (!resuming)
                MessageBox.Show("Usage: Updater.exe <suite> [--check [--anchor <window> <pid>]] [--scope user|machine]\n" +
                    "       Updater.exe launcher --recovery [--scope user|machine]",
                    "Shared Updater");
            return 2;
        }
        if (!resuming && UpdaterSelfInstall.IsInstallationUpdating())
            return 0;
        if (recovery)
            return LauncherRecovery.Show(scope);

        try
        {
            if (resuming)
                UpdaterSelfInstall.CleanAfterResume();
            string? resumeNotice = resuming && manual ? UpdaterSelfInstall.ReadResumeNotice() : null;
            return Run(suite, manual, scope, anchor, resuming, resumeNotice);
        }
        catch (Exception ex) when (IsSettingsFailure(ex))
        {
            return ReportSettingsFailure(manual);
        }
    }

    private static int Run(string suite, bool manual, InstallScope? scope, BrowserAnchor? anchor, bool resuming, string? resumeNotice)
    {
        using var session = WindowsSettings.TryAcquire(suite);
        if (session is null)
        {
            if (manual)
                MessageBox.Show("This application suite already has an updater session open.", "Shared Updater");
            return 0;
        }

        if (manual && suite == "launcher" && scope is { } selectedScope)
            return RunLauncherReview(resuming, () => LauncherRecovery.ShowPending(selectedScope),
                afterSetup => Check(suite, manual, scope, anchor, afterSetup, afterSetup ? resumeNotice : null));

        return Check(suite, manual, scope, anchor, resuming, resumeNotice).ExitCode;
    }

    internal static int RunLauncherReview(bool resuming, Func<LauncherRecovery.ReviewAction> review,
        Func<bool, CheckResult> check)
    {
        if (!resuming)
        {
            var first = review();
            if (first == LauncherRecovery.ReviewAction.NotPending)
                return check(false).ExitCode;
            if (first == LauncherRecovery.ReviewAction.Finished)
                return 0;
        }

        // A resumed self-update first restores the browser and its Setup notice.
        // Return to review only after the catalog window has closed normally.
        while (true)
        {
            var result = check(resuming);
            if (result.UpdaterHandoffAccepted || review() != LauncherRecovery.ReviewAction.MoreOptions)
                return result.ExitCode;
            resuming = false;
        }
    }

    private static CheckResult Check(string suite, bool manual, InstallScope? scope, BrowserAnchor? anchor,
        bool resuming, string? resumeNotice)
    {
        try { return CheckCatalog(suite, manual, scope, anchor, resuming, resumeNotice); }
        catch (Exception ex) when (IsSettingsFailure(ex)) { return new(ReportSettingsFailure(manual)); }
    }

    private static CheckResult CheckCatalog(string suite, bool manual, InstallScope? scope, BrowserAnchor? anchor,
        bool resuming, string? resumeNotice)
    {
        var settings = WindowsSettings.Read(suite, scope);
        if (!manual && !resuming && !UpdatePolicy.IsDue(settings.CadenceDays, settings.LastSuccessfulAutomaticCheckDay,
                settings.AutomaticRetryAfterUtc, DateTimeOffset.UtcNow))
            return new(0);

        using var transport = new UpdateTransport();
        var installationId = WindowsSettings.GetInstallationId();
        AtomFeed feed;
        while (true)
        {
            try
            {
                feed = transport.CheckAsync(settings.Endpoint, installationId, suite, CancellationToken.None)
                    .GetAwaiter().GetResult();
                break;
            }
            catch (UpdateException failure)
            {
                if (manual && RetryManualCheck(failure, resumeNotice))
                    continue;
                if (!manual)
                    WindowsSettings.RecordAutomaticRetry(suite,
                        UpdatePolicy.AutomaticRetryTime(DateTimeOffset.UtcNow, failure.RetryAfter));
                return new(1);
            }
        }

        if (manual)
        {
            var knownTracks = UpdatePolicy.RememberTracks(feed, settings.Registration, settings.KnownTracks);
            if (!knownTracks.SequenceEqual(settings.KnownTracks, StringComparer.Ordinal))
                WindowsSettings.RecordKnownTracks(suite, knownTracks);
        }
        else
        {
            if (!resuming && UpdatePolicy.FindAutomaticUpdaterUpgrade(feed, UpdatePolicy.RunningUpdaterVersion,
                    UpdatePolicy.NativePlatform) is { } updater && UpdaterSelfInstall.TryStart(updater, transport, suite, scope))
                return new(0, UpdaterHandoffAccepted: true);
            WindowsSettings.RecordAutomaticSuccess(suite, UpdatePolicy.CheckDay(DateTimeOffset.UtcNow));
        }
        var upgrade = UpdatePolicy.FindUpgrade(feed, settings.Registration, UpdatePolicy.NativePlatform, settings.Track);
        bool pendingReview = !manual && upgrade is not null && suite == "launcher" &&
            scope is { } selectedScope && LauncherRecovery.HasPendingReview(selectedScope);
        bool canOpenSetup = !manual && upgrade is not null && !pendingReview && LauncherInstaller.CanInstall(suite, upgrade) &&
            WindowsSettings.CanOpenLauncherSetupAutomatically(scope);
        var presentation = ChooseUpdatePresentation(manual, upgrade, canOpenSetup, pendingReview);
        if (presentation == UpdatePresentation.LauncherSetup)
            return new(OpenLauncherSetup(transport, upgrade!));
        bool handoff = presentation == UpdatePresentation.PackageList &&
            PackageBrowser.Show(feed, transport, settings, anchor, scope,
                showUpdaterArtifacts: resuming && manual, resumeNotice: resumeNotice);
        return new(0, handoff);
    }

    internal static UpdatePresentation ChooseUpdatePresentation(bool manual, Artifact? upgrade, bool canOpenSetup,
        bool pendingReview = false)
    {
        if (manual)
            return UpdatePresentation.PackageList;
        if (upgrade is null || pendingReview)
            return UpdatePresentation.None;
        return canOpenSetup ? UpdatePresentation.LauncherSetup : UpdatePresentation.PackageList;
    }

    private static int OpenLauncherSetup(UpdateTransport transport, Artifact upgrade)
    {
        try
        {
            using var setup = LauncherInstaller.PrepareAsync(transport, upgrade, CancellationToken.None)
                .GetAwaiter().GetResult();
            // Start the interactive installer on the Updater's STA thread.
            setup.RunAsync(IntPtr.Zero).GetAwaiter().GetResult();
            return 0;
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223)
        {
            return 0;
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
            ShowError($"Could not open Launcher Setup automatically.\n\n{detail}\n\n" +
                "Open Launcher’s About window and choose Check now to try again.");
            return 1;
        }
    }

    private static bool RetryManualCheck(UpdateException failure, string? resumeNotice)
    {
        var retry = new TaskDialogButton("&Retry");
        var dismiss = new TaskDialogButton("&Dismiss");
        string setupResult = resumeNotice is null ? "" : $"{resumeNotice}\n\n";
        return TaskDialog.ShowDialog(new TaskDialogPage
        {
            Caption = "Shared Updater",
            Heading = "Could not check for updates",
            Text = $"{setupResult}{failure.Message}\n\nChoose Retry to check again, or Dismiss to check later.",
            Icon = TaskDialogIcon.Warning,
            AllowCancel = true,
            Buttons = { retry, dismiss },
            DefaultButton = retry
        }) == retry;
    }

    internal static bool TryReadArguments(string[] args, out string suite, out bool manual, out InstallScope? scope,
        out BrowserAnchor? anchor, out bool resuming) =>
        TryReadArguments(args, out suite, out manual, out scope, out anchor, out resuming, out var recovery) && !recovery;

    internal static bool TryReadArguments(string[] args, out string suite, out bool manual, out InstallScope? scope,
        out BrowserAnchor? anchor, out bool resuming, out bool recovery)
    {
        string? mode = args.FirstOrDefault();
        resuming = mode is UpdaterSelfInstall.ResumeArgument or UpdaterSelfInstall.ResumeManualArgument;
        manual = mode == UpdaterSelfInstall.ResumeManualArgument;
        recovery = false;
        if (resuming)
            args = args[1..];
        suite = args.Length == 0 ? "" : args[0].ToLowerInvariant();
        scope = null;
        anchor = null;
        if (!Protocol.IsIdentifier(suite, suite: true) ||
            args[0].Any(character => character > 127))
            return false;

        for (var index = 1; index < args.Length; index++)
        {
            if (args[index] == "--check" && !manual && !resuming && !recovery)
            {
                manual = true;
            }
            else if (args[index] == "--recovery" && !manual && !resuming && !recovery)
            {
                recovery = true;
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

        return recovery ? suite == "launcher" && anchor is null : anchor is null || manual;
    }

    private static void ShowError(string message) =>
        MessageBox.Show(message, "Shared Updater", MessageBoxButtons.OK, MessageBoxIcon.Warning);

    private static bool IsSettingsFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or SecurityException or InvalidDataException;

    private static int ReportSettingsFailure(bool manual)
    {
        if (manual)
            ShowError("Could not read or save the Windows updater settings.");
        return 1;
    }
}
