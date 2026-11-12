using System.ComponentModel;
using System.Diagnostics;
using System.Security;

namespace SharedUpdater;

internal sealed record LauncherSignedArchive(string Zip, string Signature);
internal sealed record LauncherRestoreArchives(LauncherSignedArchive Current, LauncherSignedArchive Previous);

internal static class LauncherArchiveRestore
{
    internal const string JournalName = ".launcher-archive-restore.json";

    internal static bool CanRestore(LauncherUpdateReceipt receipt) =>
        receipt is { ActiveState: LauncherActiveState.MatchesReceipt, ArchiveHistory: not null } &&
        LauncherArchiveSignature.Available &&
        LauncherMaintenanceTrust.IsTrusted(receipt.Target, "ArchiveRecovery.ps1", "ArchiveRestoreJournal.ps1", "ArchiveSigner.cer");

    internal static bool HasInterruptedRestore(LauncherRegisteredTarget target) =>
        File.Exists(Path.Combine(target.Directory, JournalName));

    internal static bool RecoverInterrupted(LauncherRegisteredTarget target)
    {
        try
        {
            using var session = WindowsSettings.TryAcquire("launcher");
            using var gate = session is null ? null : WindowsSettings.TryAcquire("launcher-recovery");
            if (gate is null || LauncherUpdateReceiptReader.ReadRegisteredTarget(target.Scope) is not { } current ||
                !target.IsSameInstallation(current) || !LauncherMaintenanceTrust.IsTrustedForInterruptedRestore(current))
                return false;

            var command = LauncherRollback.MaintenanceCommand(current, "RecoverArchiveRestore");
            using var maintenance = Process.Start(command);
            if (maintenance is null)
                return false;
            maintenance.WaitForExit();
            return maintenance.ExitCode == 0 && !HasInterruptedRestore(current);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or
            Win32Exception or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return false;
        }
    }

    internal static async Task<(bool Restored, string Notice)> RunAsync(LauncherUpdateReceipt receipt,
        Artifact current, Artifact previous, UpdateTransport transport, CancellationToken cancellationToken,
        Action beforeMaintenance)
    {
        if (!CanRestore(receipt) || receipt.ArchiveHistory is not { } history ||
            !history.Current.Matches(current) || !history.Previous.Matches(previous))
            return (false, "The verified Launcher archives are unavailable for this update.");

        var work = Directory.CreateTempSubdirectory("Dlugosz-Updater-Revert-");
        try
        {
            var installed = await DownloadAsync(current, "current", work, transport, cancellationToken);
            var restored = await DownloadAsync(previous, "previous", work, transport, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            beforeMaintenance();
            return await Task.Run(() =>
            {
                bool success = LauncherRollback.TryRun(receipt, suiteLockHeld: true, new(installed, restored),
                    out string notice, out _);
                return (success, notice);
            });
        }
        finally { ProductInstaller.DeleteWorkDirectory(work); }
    }

    private static async Task<LauncherSignedArchive> DownloadAsync(Artifact artifact, string name, DirectoryInfo work,
        UpdateTransport transport, CancellationToken cancellationToken)
    {
        var files = new LauncherSignedArchive(Path.Combine(work.FullName, name + ".zip"),
            Path.Combine(work.FullName, name + ".sig"));
        await transport.DownloadAsync(artifact, files.Zip, cancellationToken).ConfigureAwait(false);
        using var zip = File.Open(files.Zip, FileMode.Open, FileAccess.Read, FileShare.Read);
        byte[] signature = await LauncherArchiveSignature.VerifyAsync(transport, artifact, zip, cancellationToken).ConfigureAwait(false);
        await File.WriteAllBytesAsync(files.Signature, signature, cancellationToken).ConfigureAwait(false);
        return files;
    }
}
