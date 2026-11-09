using System.Globalization;
using System.Security;

namespace SharedUpdater;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.FirstOrDefault() == UpdaterSelfInstall.WorkerArgument)
            return UpdaterSelfInstall.RunWorker(args);
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        if (!TryReadArguments(args, out var suite, out var manual, out var scope, out var anchor, out var resuming))
        {
            if (!resuming)
                MessageBox.Show("Usage: Updater.exe <suite> [--check [--anchor <window> <pid>]] [--scope user|machine]",
                    "Shared Updater");
            return 2;
        }
        if (!resuming && UpdaterSelfInstall.IsInstallationUpdating())
            return 0;

        try
        {
            if (resuming)
                UpdaterSelfInstall.CleanAfterResume();
            return Run(suite, manual, scope, anchor, resuming);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or InvalidDataException)
        {
            if (manual)
                ShowError("Could not read or save the Windows updater settings.");
            return 1;
        }
    }

    private static int Run(string suite, bool manual, InstallScope? scope, BrowserAnchor? anchor, bool resuming)
    {
        using var session = WindowsSettings.TryAcquire(suite);
        if (session is null)
        {
            if (manual)
                MessageBox.Show("This application suite already has an updater session open.", "Shared Updater");
            return 0;
        }

        var settings = WindowsSettings.Read(suite, scope);
        if (!manual && !resuming && !UpdatePolicy.IsDue(settings.CadenceDays, settings.LastSuccessfulAutomaticCheckDay,
                settings.AutomaticRetryAfterUtc, DateTimeOffset.UtcNow))
            return 0;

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
                if (manual && RetryManualCheck(failure))
                    continue;
                if (!manual)
                    WindowsSettings.RecordAutomaticRetry(suite, RetryTime(failure, DateTimeOffset.UtcNow));
                return 1;
            }
        }

        if (manual)
            WindowsSettings.RecordKnownTracks(suite, UpdatePolicy.KnownTracks(feed, settings.Registration));
        else
        {
            if (!resuming && UpdatePolicy.FindAutomaticUpdaterUpgrade(feed, UpdatePolicy.RunningUpdaterVersion,
                    UpdatePolicy.NativePlatform) is { } updater && UpdaterSelfInstall.TryStart(updater, transport, suite, scope))
                return 0;
            WindowsSettings.RecordAutomaticSuccess(suite, UpdatePolicy.CheckDay(DateTimeOffset.UtcNow));
        }
        var upgrade = UpdatePolicy.FindUpgrade(feed, settings.Registration, UpdatePolicy.NativePlatform, settings.Track);
        if (manual || upgrade is not null)
            PackageBrowser.Show(feed, transport, settings, anchor);
        return 0;
    }

    private static bool RetryManualCheck(UpdateException failure)
    {
        var retry = new TaskDialogButton("&Retry");
        var dismiss = new TaskDialogButton("&Dismiss");
        return TaskDialog.ShowDialog(new TaskDialogPage
        {
            Caption = "Shared Updater",
            Heading = "Could not check for updates",
            Text = $"{failure.Message}\n\nChoose Retry to check again, or Dismiss to check later.",
            Icon = TaskDialogIcon.Warning,
            AllowCancel = true,
            Buttons = { retry, dismiss },
            DefaultButton = retry
        }) == retry;
    }

    private static DateTimeOffset RetryTime(UpdateException failure, DateTimeOffset now)
    {
        var retry = now.AddMinutes(Random.Shared.Next(15, 31));
        if (failure.RetryAfter is not DateTimeOffset requested || requested <= retry)
            return retry;
        var latest = now.AddDays(1);
        return requested < latest ? requested : latest;
    }

    internal static bool TryReadArguments(string[] args, out string suite, out bool manual, out InstallScope? scope,
        out BrowserAnchor? anchor, out bool resuming)
    {
        resuming = args.FirstOrDefault() == UpdaterSelfInstall.ResumeArgument;
        if (resuming)
            args = args[1..];
        suite = args.Length == 0 ? "" : args[0].ToLowerInvariant();
        manual = false;
        scope = null;
        anchor = null;
        if (!Protocol.IsIdentifier(suite, suite: true) ||
            args[0].Any(character => character > 127))
            return false;

        for (var index = 1; index < args.Length; index++)
        {
            if (args[index] == "--check" && !manual)
            {
                manual = true;
            }
            else if (args[index] == "--scope" && scope is null && ++index < args.Length)
            {
                scope = args[index] switch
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

        return (anchor is null || manual) && (!resuming || !manual);
    }

    private static void ShowError(string message) =>
        MessageBox.Show(message, "Shared Updater", MessageBoxButtons.OK, MessageBoxIcon.Warning);
}
