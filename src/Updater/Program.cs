using System.Security;

namespace SharedUpdater;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (!TryReadArguments(args, out var suite, out var manual, out var scope))
        {
            MessageBox.Show("Usage: Updater.exe <suite> [--check] [--scope user|machine]", "Shared Updater");
            return 2;
        }

        try
        {
            return Run(suite, manual, scope);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or InvalidDataException)
        {
            if (manual)
                ShowError("Could not read or save the Windows updater settings.");
            return 1;
        }
    }

    private static int Run(string suite, bool manual, InstallScope? scope)
    {
        using var session = WindowsSettings.TryAcquire(suite);
        if (session is null)
        {
            if (manual)
                MessageBox.Show("This application suite already has an updater session open.", "Shared Updater");
            return 0;
        }

        var settings = WindowsSettings.Read(suite, scope);
        if (!manual && !UpdatePolicy.IsDue(settings.CadenceDays, settings.LastSuccessfulCheckDay,
                settings.RetryAfterUtc, DateTimeOffset.UtcNow))
            return 0;

        using var transport = new UpdateTransport();
        AtomFeed feed;
        try
        {
            var installationId = WindowsSettings.GetInstallationId(settings.Scope);
            feed = transport.CheckAsync(settings.Endpoint, installationId, suite, CancellationToken.None)
                .GetAwaiter().GetResult();
        }
        catch (UpdateException failure)
        {
            var now = DateTimeOffset.UtcNow;
            var retry = now.AddMinutes(Random.Shared.Next(15, 31));
            if (failure.RetryAfter is DateTimeOffset requested && requested > retry)
            {
                var latest = now.AddDays(1);
                retry = requested < latest ? requested : latest;
            }
            WindowsSettings.RecordRetry(suite, retry);
            if (manual)
                ShowError(failure.Message);
            return 1;
        }

        WindowsSettings.RecordSuccess(suite, UpdatePolicy.CheckDay(DateTimeOffset.UtcNow));
        var upgrade = UpdatePolicy.FindUpgrade(feed, settings.Registration, UpdatePolicy.NativePlatform, settings.Track);
        if (manual || upgrade is not null)
            PackageBrowser.Show(feed, upgrade, transport);
        return 0;
    }

    private static bool TryReadArguments(string[] args, out string suite, out bool manual, out InstallScope? scope)
    {
        suite = args.Length == 0 ? "" : args[0].ToLowerInvariant();
        manual = false;
        scope = null;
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
            else
            {
                return false;
            }
        }

        return true;
    }

    private static void ShowError(string message) =>
        MessageBox.Show(message, "Shared Updater", MessageBoxButtons.OK, MessageBoxIcon.Warning);
}
