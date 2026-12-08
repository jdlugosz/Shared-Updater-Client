// Shared Updater Client (Launcher recovery) - src/Updater/LauncherRollback.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using System.Text;
using System.Text.Json;

namespace SharedUpdater;

internal static class LauncherRollback
{
    internal static bool TryRun(LauncherUpdateReceipt expected, bool suiteLockHeld, out string notice, out bool offerCatalog)
        => TryRun(expected, suiteLockHeld, null, out notice, out offerCatalog);

    internal static bool TryRun(LauncherUpdateReceipt expected, bool suiteLockHeld, LauncherRestoreArchives? archives,
        out string notice, out bool offerCatalog)
    {
        var target = expected.Target;
        offerCatalog = false;
        notice = "The installation changed during review. Reopen recovery to check the available rollback options.";
        try
        {
            // Pending review runs inside the suite session. Standalone recovery
            // acquires it here before the receipt gate and before changing files.
            using var session = suiteLockHeld ? null : WindowsSettings.TryAcquire(SuiteIdentity.Launcher);
            if (!suiteLockHeld && session is null)
            {
                notice = "A Launcher update session is open. Close it before rolling back.";
                return false;
            }
            using var gate = WindowsSettings.TryAcquireMaintenance("launcher-recovery");
            if (gate is null)
            {
                notice = "Another Launcher recovery action is in progress. Try again when it finishes.";
                return false;
            }
            var current = LauncherUpdateReceiptReader.ReadRegisteredTarget(target.Scope);
            if (current is null || LauncherUpdateReceiptReader.Read(current, inspectRollback: archives is null, out bool quickEligible) != expected ||
                !(archives is null ? quickEligible : LauncherArchiveRestore.CanRestore(expected)))
                return false;

            string? rejectedBuild = expected.ArchiveHistory?.Current.Build ?? LauncherInstalledBuild.Read(expected);
            var start = MaintenanceCommand(target, archives is null ? "QuickRollback" : "ArchiveRollback");
            start.RedirectStandardOutput = true;
            start.StandardOutputEncoding = Encoding.UTF8;
            AddArchiveArguments(start, expected.TransactionId, archives);
            using var maintenance = Process.Start(start) ?? throw new IOException("Windows did not start Launcher maintenance.");
            Task<string> report = maintenance.StandardOutput.ReadToEndAsync();
            maintenance.WaitForExit();
            if (maintenance.ExitCode != 0)
            {
                notice = maintenance.ExitCode == 2 ? "Rollback was canceled." :
                    "Launcher maintenance could not complete the rollback. Review the current installation or browse older packages.";
                return false;
            }

            if (ReadVerifiedRestoration(expected) is not { } restored)
            {
                notice = "Launcher maintenance exited, but Updater could not verify the restored installation.";
                return false;
            }

            // Never update the user's catalog choices or launch code until the
            // scoped registration, committed receipt and restored bytes agree.
            LauncherReviewState.ClearReminderAfterRollback(expected);
            notice = $"Launcher {expected.Previous.PackageLabel} was restored.";
            if (rejectedBuild is null)
            {
                notice += "\n\nThe rejected update has no verified catalog build identity. Use Skip build in the catalog, then start Launcher.";
                offerCatalog = true;
                return true;
            }
            if (!TrySkip(restored, rejectedBuild))
            {
                notice += "\n\nThe rejected build could not be marked skipped. Use Skip build in the catalog, then start Launcher.";
                offerCatalog = true;
                return true;
            }
            notice += "\n\nThe rejected build will be skipped in automatic Launcher updates.";

            string[]? restart = ReadRestartArguments(report.GetAwaiter().GetResult());
            if (restart is null)
                notice += "\n\nThe previous launch arguments could not be read. Start Launcher using your saved launch options.";
            else if (ReadVerifiedRestoration(expected) is not { } launchTarget)
                notice += "\n\nThe installation changed after rollback. Review it before starting Launcher.";
            else if (!StartRestored(launchTarget, restart))
                notice += "\n\nOne or more Launcher instances could not be started. Open Launcher from Start to try again.";
            return true;
        }
        catch (Exception error) when (IsMaintenanceFailure(error))
        {
            notice = "Could not complete Launcher rollback. Review the current installation or browse older packages.";
            return false;
        }
    }

    internal static ProcessStartInfo MaintenanceCommand(LauncherRegisteredTarget target, string action)
    {
        var command = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = target.Directory
        };
        foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-STA", "-ExecutionPolicy", "Bypass", "-File",
            Path.Combine(target.Directory, "Maintenance.ps1"), "-Action", action, "-InstallDirectory", target.Directory,
            "-Scope", target.Scope == InstallScope.Machine ? "AllUsers" : "CurrentUser" })
            command.ArgumentList.Add(argument);
        if (target.Scope == InstallScope.User)
        {
            command.ArgumentList.Add("-UserSid");
            command.ArgumentList.Add(target.UserSid);
        }
        return command;
    }

    internal static void AddArchiveArguments(ProcessStartInfo command, Guid transactionId, LauncherRestoreArchives? archives)
    {
        command.ArgumentList.Add("-ExpectedTransactionId");
        command.ArgumentList.Add(transactionId.ToString("N"));
        if (archives is not null)
        {
            foreach (string argument in new[] { "-SourceArchive", archives.Previous.Zip, "-SourceSignature", archives.Previous.Signature,
                "-CurrentArchive", archives.Current.Zip, "-CurrentSignature", archives.Current.Signature })
                command.ArgumentList.Add(argument);
        }
    }

    internal static bool MatchesRestoration(LauncherUpdateReceipt expected, LauncherRollbackReceipt? restored) =>
        restored is not null && restored.TransactionId == expected.TransactionId && restored.Restored == expected.Previous;

    private static LauncherRegisteredTarget? ReadVerifiedRestoration(LauncherUpdateReceipt expected)
    {
        try
        {
            var target = LauncherUpdateReceiptReader.ReadRegisteredTarget(expected.Target.Scope);
            return target is not null && expected.Target.IsSameInstallation(target) &&
                MatchesRestoration(expected, LauncherUpdateReceiptReader.ReadLastRollback(target)) ? target : null;
        }
        catch (Exception error) when (IsMaintenanceFailure(error)) { return null; }
    }

    internal static string[]? ReadRestartArguments(string output)
    {
        try
        {
            using var document = JsonDocument.Parse(output, new JsonDocumentOptions { MaxDepth = 2 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 1 ||
                !root.TryGetProperty("RestartArguments", out var arguments) || arguments.ValueKind != JsonValueKind.Array ||
                arguments.GetArrayLength() > 128)
                return null;
            var result = new string[arguments.GetArrayLength()];
            int index = 0;
            foreach (var item in arguments.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || item.GetString() is not { } value ||
                    value.Length > 30_000 || value.Contains('\0'))
                    return null;
                result[index++] = value;
            }
            return result;
        }
        catch (JsonException) { return null; }
    }

    private static bool TrySkip(LauncherRegisteredTarget target, string build)
    {
        try { return LauncherSkipState.TrySetBuild(target, build, skipped: true); }
        catch (Exception error) when (IsMaintenanceFailure(error)) { return false; }
    }

    private static bool StartRestored(LauncherRegisteredTarget target, string[] argumentLines)
    {
        bool started = true;
        foreach (string arguments in argumentLines.DefaultIfEmpty(""))
        {
            try
            {
                using var launcher = Process.Start(new ProcessStartInfo(Path.Combine(target.Directory, "Launcher.exe"), arguments)
                {
                    UseShellExecute = false,
                    WorkingDirectory = target.Directory
                });
                started &= launcher is not null;
            }
            catch (Exception error) when (IsMaintenanceFailure(error)) { started = false; }
        }
        return started;
    }

    private static bool IsMaintenanceFailure(Exception error) => error is IOException or UnauthorizedAccessException or
        SecurityException or Win32Exception or ArgumentException or InvalidOperationException or NotSupportedException;
}
