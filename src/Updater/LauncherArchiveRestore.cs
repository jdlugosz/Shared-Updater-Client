// Shared Updater Client (Launcher recovery) - src/Updater/LauncherArchiveRestore.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using System.Security.Cryptography;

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

    internal static (Artifact Current, Artifact Previous)? FindPair(AtomFeed feed, LauncherUpdateReceipt receipt)
    {
        if (feed.Suite != "launcher" || receipt.ArchiveHistory is not { } history)
            return null;

        Artifact[] current = Find(history.Current, receipt.Current.ArchiveLabel);
        Artifact[] previous = Find(history.Previous, receipt.Previous.ArchiveLabel);
        return current.Length == 1 && previous.Length == 1 ? (current[0], previous[0]) : null;

        Artifact[] Find(LauncherArchiveIdentity identity, string version) => feed.Artifacts.Where(artifact =>
            identity.Matches(artifact) && ProductInstaller.Supports(feed.Suite, artifact) && artifact.Version == version)
            .Take(2).ToArray();
    }

    internal static void CleanupAfterKeep(LauncherUpdateReceipt receipt, Func<UpdateTransport> createTransport, bool suiteLockHeld)
    {
        try
        {
            if (receipt.ArchiveHistory is null || receipt.ActiveState != LauncherActiveState.MatchesReceipt ||
                !UpdatePolicy.TryReadNumericVersion(receipt.Current.PackageLabel, out var currentVersion) ||
                !UpdatePolicy.TryReadNumericVersion(receipt.Previous.PackageLabel, out var previousVersion) || previousVersion >= currentVersion ||
                FileVersionInfo.GetVersionInfo(Path.Combine(receipt.Target.Directory, "Launcher.exe")).Comments != "Launcher distribution: Release" ||
                !CanRestore(receipt) || HasInterruptedRestore(receipt.Target))
                return;

            using var session = suiteLockHeld ? null : WindowsSettings.TryAcquire(SuiteIdentity.Launcher);
            if (!suiteLockHeld && session is null)
                return;
            using var gate = WindowsSettings.TryAcquireMaintenance("launcher-recovery");
            var scope = receipt.Target.Scope;
            if (gate is null || LauncherUpdateReceiptReader.Read(scope) != receipt || !LauncherReviewState.IsKept(receipt))
                return;

            var skips = LauncherSkipState.Read(scope);
            if (skips.Status != LauncherSkipReadStatus.Ready || skips.Target != receipt.Target ||
                skips.Builds.Contains(receipt.ArchiveHistory.Previous.Build))
                return;

            var settings = WindowsSettings.Read(SuiteIdentity.Launcher, scope);
            using var transport = createTransport();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var feed = transport.CheckAsync(settings.Endpoint, WindowsSettings.GetInstallationId(), SuiteIdentity.Launcher, deadline.Token)
                .GetAwaiter().GetResult();
            if (FindPair(feed, receipt) is not { } pair)
                return;

            var work = Directory.CreateTempSubdirectory("Dlugosz-Updater-ReleaseCleanup-");
            try
            {
                var current = PrepareArchiveAsync(pair.Current, "current", work, transport, deadline.Token).GetAwaiter().GetResult();
                var previous = PrepareArchiveAsync(pair.Previous, "previous", work, transport, deadline.Token).GetAwaiter().GetResult();
                var command = LauncherRollback.MaintenanceCommand(receipt.Target, "CleanupAcceptedRelease");
                LauncherRollback.AddArchiveArguments(command, receipt.TransactionId, new(current, previous));
                using var maintenance = Process.Start(command);
                maintenance?.WaitForExit();
            }
            finally { ProductInstaller.DeleteWorkDirectory(work); }
        }
        catch (Exception error) when (error is UpdateException or OperationCanceledException or CryptographicException or
            IOException or InvalidDataException or UnauthorizedAccessException or SecurityException or Win32Exception or ArgumentException or
            InvalidOperationException or NotSupportedException)
        {
            // Keep is already saved. Cleanup is optional and the retained copy
            // stays available if the catalog or maintenance cannot be verified.
        }
    }

    internal static bool HasInterruptedRestore(LauncherRegisteredTarget target) =>
        File.Exists(Path.Combine(target.Directory, JournalName));

    internal static bool RecoverInterrupted(LauncherRegisteredTarget target)
    {
        try
        {
            using var session = WindowsSettings.TryAcquire(SuiteIdentity.Launcher);
            using var gate = session is null ? null : WindowsSettings.TryAcquireMaintenance("launcher-recovery");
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
            var installed = await PrepareArchiveAsync(current, "current", work, transport, cancellationToken);
            var restored = await PrepareArchiveAsync(previous, "previous", work, transport, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            beforeMaintenance();
            return await Task.Run(() =>
            {
                bool success = LauncherRollback.TryRun(receipt, suiteLockHeld: true, new(installed, restored),
                    out string notice, out _);
                if (success)
                    LauncherArchiveCache.Remember(LauncherArchiveCache.DirectoryFor(SuiteIdentity.Launcher),
                        history.Previous, restored, history.Current);
                return (success, notice);
            });
        }
        finally { ProductInstaller.DeleteWorkDirectory(work); }
    }

    private static async Task<LauncherSignedArchive> PrepareArchiveAsync(Artifact artifact, string name, DirectoryInfo work,
        UpdateTransport transport, CancellationToken cancellationToken)
    {
        var files = new LauncherSignedArchive(Path.Combine(work.FullName, name + ".zip"),
            Path.Combine(work.FullName, name + ".sig"));
        string? cache = LauncherArchiveCache.DirectoryFor(SuiteIdentity.Launcher);
        if (LauncherArchiveCache.Find(cache, LauncherArchiveIdentity.FromArtifact(artifact)) is { } cached)
        {
            try
            {
                using var source = File.OpenRead(cached.Zip);
                byte[] cachedSignature = await LauncherArchiveSignature.VerifyCachedAsync(artifact, source, cached.Signature,
                    cancellationToken).ConfigureAwait(false);
                using (var copy = File.Create(files.Zip))
                    await source.CopyToAsync(copy, cancellationToken).ConfigureAwait(false);
                await File.WriteAllBytesAsync(files.Signature, cachedSignature, cancellationToken).ConfigureAwait(false);
                return files;
            }
            catch (Exception error) when (LauncherArchiveCache.IsCacheFailure(error) || error is UpdateException or CryptographicException)
            {
                File.Delete(files.Zip);
                File.Delete(files.Signature);
            }
        }
        await transport.DownloadAsync(artifact, files.Zip, cancellationToken).ConfigureAwait(false);
        using var zip = File.Open(files.Zip, FileMode.Open, FileAccess.Read, FileShare.Read);
        byte[] signature = await LauncherArchiveSignature.VerifyAsync(transport, artifact, zip, cancellationToken).ConfigureAwait(false);
        await File.WriteAllBytesAsync(files.Signature, signature, cancellationToken).ConfigureAwait(false);
        return files;
    }
}
