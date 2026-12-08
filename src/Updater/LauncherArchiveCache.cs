// Shared Updater Client (Launcher recovery) - src/Updater/LauncherArchiveCache.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.Security;

namespace SharedUpdater;

internal static class LauncherArchiveCache
{
    internal static string? DirectoryFor(SuiteIdentity identity)
    {
        if (identity is not { Publisher: string publisher, Suite: string suite } ||
            !SuiteIdentity.TryRead(publisher, suite, out var canonical) ||
            !WindowsPath.IsSafeComponent(canonical.Publisher) || !WindowsPath.IsSafeComponent(canonical.Suite))
            return null;

        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return local.Length == 0 ? null : Path.Combine(local, "Długosz", "Updater", "Archives",
            canonical.Publisher, canonical.Suite);
    }

    internal static LauncherSignedArchive? Find(string? directory, LauncherArchiveIdentity identity)
    {
        if (directory is null || !identity.IsValid)
            return null;
        try
        {
            var entry = new DirectoryInfo(Path.Combine(directory, identity.Sha256.ToUpperInvariant()));
            if (!IsDirectory(entry))
                return null;
            var files = Paths(entry.FullName);
            return IsRegularFile(files.Zip) && IsRegularFile(files.Signature) ? files : null;
        }
        catch (Exception error) when (IsCacheFailure(error)) { return null; }
    }

    internal static void Remember(string? directory, LauncherArchiveIdentity identity, LauncherSignedArchive source,
        LauncherArchiveIdentity? previous = null)
    {
        if (directory is null || !identity.IsValid)
            return;
        string? staging = null;
        try
        {
            var root = Directory.CreateDirectory(directory);
            if (!IsDirectory(root))
                return;
            using var gate = File.Open(Path.Combine(directory, "cache.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            string digest = identity.Sha256.ToUpperInvariant();
            string destination = Path.Combine(directory, digest);
            if (!Directory.Exists(destination))
            {
                staging = Path.Combine(directory, ".stage-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(staging);
                var files = Paths(staging);
                File.Copy(source.Zip, files.Zip);
                File.Copy(source.Signature, files.Signature);
                Directory.Move(staging, destination);
                staging = null;
            }
            if (Find(directory, identity) is null)
                return;
            Directory.SetLastWriteTimeUtc(destination, DateTime.UtcNow);
            // Setup and Updater use the same lock while rotating the cache.
            var olderEntries = root.EnumerateDirectories()
                .Where(entry => entry.Name != digest && IsDigest(entry.Name) && IsDirectory(entry)).ToArray();
            string? keep = previous?.Sha256 ?? olderEntries.MaxBy(entry => entry.LastWriteTimeUtc)?.Name;
            foreach (var older in olderEntries.Where(entry => !entry.Name.Equals(keep, StringComparison.OrdinalIgnoreCase)))
                RemoveEntry(older.FullName);
        }
        catch (Exception error) when (IsCacheFailure(error)) { }
        finally { if (staging is not null) RemoveEntry(staging); }
    }

    private static LauncherSignedArchive Paths(string directory) =>
        new(Path.Combine(directory, "package.zip"), Path.Combine(directory, "package.sig"));

    private static bool IsDirectory(DirectoryInfo entry) =>
        entry.Exists && (entry.Attributes & FileAttributes.ReparsePoint) == 0;

    private static bool IsRegularFile(string path) =>
        (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;

    private static bool IsDigest(string name) => name.Length == 64 && name.All(Uri.IsHexDigit);

    private static void RemoveEntry(string directory)
    {
        try
        {
            var files = Paths(directory);
            File.Delete(files.Zip);
            File.Delete(files.Signature);
            Directory.Delete(directory);
        }
        catch (Exception error) when (IsCacheFailure(error)) { }
    }

    internal static bool IsCacheFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or SecurityException;
}
