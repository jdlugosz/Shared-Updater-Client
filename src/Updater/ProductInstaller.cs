// Shared Updater Client (Package installation) - src/Updater/ProductInstaller.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace SharedUpdater;

internal static class ProductInstaller
{
    internal const string ScopedSetupCapability = "scoped-product-setup";
    internal const string LauncherPackageCapability = "launcher-package-version";
    private const string EntryPoint = "Install.cmd";
    private const string TransactionMarker = ".launcher-updater-transaction";
    private const string ArchiveMarker = ".launcher-updater-archive.json";
    internal const int MaximumArchiveBytes = 64 * 1024 * 1024;
    private const int MaximumExpandedBytes = 256 * 1024 * 1024;
    private const int MaximumEntries = 1024;

    internal sealed record SetupAttempt(Guid TransactionId, string Version, string Sha256, string? BuildId = null,
        LauncherStartupPlan? Startup = null, LauncherArchiveIdentity? Archive = null);

    internal static bool RequiresScope(Artifact artifact) =>
        artifact.Requirements.Count == 1 && artifact.Requirements[0] == ScopedSetupCapability;

    private static bool HasNumberedLauncherPackage(Artifact artifact) =>
        artifact.Requirements is [LauncherPackageCapability];

    private static bool UsesLauncherLayout(Artifact artifact) =>
        artifact.Package == "launcher" && (artifact.Requirements.Count == 0 || HasNumberedLauncherPackage(artifact));

    internal static bool Supports(string suite, Artifact artifact) =>
        Protocol.IsIdentifier(suite, suite: true) && suite != UpdatePolicy.UpdaterPackage &&
        artifact.Package == suite && artifact.Kind == "installer" &&
        artifact.Platform == "windows-x64" && UpdatePolicy.NativePlatform == "windows-x64" &&
        (UsesLauncherLayout(artifact) || RequiresScope(artifact)) &&
        artifact.Size is > 0 and <= MaximumArchiveBytes &&
        Protocol.IsHttpsUri(artifact.DownloadUri) &&
        artifact.DownloadUri.AbsolutePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
        SafeVersion(artifact.Version);

    internal static bool CanInstall(string suite, Artifact artifact, InstallScope? scope) =>
        LauncherArchiveSignature.Available && Supports(suite, artifact) && (!RequiresScope(artifact) || scope is not null);

    internal static async Task<PreparedSetup> PrepareAsync(UpdateTransport transport, Artifact artifact,
        CancellationToken cancellationToken, Action? beforeVerification = null)
    {
        var work = Directory.CreateTempSubdirectory("Dlugosz-Updater-Install-");
        try
        {
            var archivePath = Path.Combine(work.FullName, "package.zip");
            // The package browser's progress callback runs on its UI context.
            await transport.DownloadAsync(artifact, archivePath, cancellationToken)
                .ConfigureAwait(beforeVerification is not null);
            beforeVerification?.Invoke();
            var payload = work.CreateSubdirectory("payload");
            using (var archive = File.Open(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                byte[] signature = await LauncherArchiveSignature.VerifyAsync(transport, artifact, archive, cancellationToken).ConfigureAwait(false);
                if (UsesLauncherLayout(artifact))
                    await File.WriteAllBytesAsync(Path.Combine(work.FullName, "package.sig"), signature, cancellationToken).ConfigureAwait(false);
                await ExtractAsync(archive, artifact, payload.FullName, cancellationToken).ConfigureAwait(false);
            }
            string? executableHash = null;
            if (UsesLauncherLayout(artifact))
            {
                string versionedExecutable = ReadLauncherPackageExecutable(artifact, payload.FullName);
                if (File.Exists(versionedExecutable))
                {
                    await using var executable = File.OpenRead(versionedExecutable);
                    executableHash = Convert.ToHexString(await SHA256.HashDataAsync(executable, cancellationToken).ConfigureAwait(false));
                }
            }
            cancellationToken.ThrowIfCancellationRequested();
            var identity = executableHash is not null ? LauncherArchiveIdentity.FromArtifact(artifact) : null;
            return new PreparedSetup(work, payload, artifact.Version, executableHash, RequiresScope(artifact), identity);
        }
        catch
        {
            DeleteWorkDirectory(work);
            throw;
        }
    }

    // The caller has authenticated the ZIP and extracted it in a private
    // directory. The catalog names the package, and the manifest names its EXE.
    internal static string ReadLauncherPackageExecutable(Artifact artifact, string payload)
    {
        string directory = Path.Combine(payload, PackageDirectoryName(artifact));
        string manifest = Path.Combine(directory, "Launcher.package.json");
        if (!File.Exists(manifest) && !HasNumberedLauncherPackage(artifact))
            return Path.Combine(directory, $"Launcher-R{artifact.Version}.exe");

        try
        {
            using var source = File.OpenRead(manifest);
            if (source.Length is <= 0 or > 4096)
                throw new InvalidDataException("The Launcher package identity has an invalid size.");
            using var document = JsonDocument.Parse(source, new JsonDocumentOptions { MaxDepth = 2 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 6 ||
                !root.TryGetProperty("SchemaVersion", out var schema) || schema.ValueKind != JsonValueKind.Number ||
                !schema.TryGetInt32(out int revision) || revision != 1 || Text("Package") != "launcher" ||
                Text("Build") != artifact.Build || Text("Distribution") is not ("Release" or "Beta" or "Prerelease" or "Special") ||
                Text("Version") is not { } package || !UpdatePolicy.TryReadNumericVersion(package, out var packageVersion) ||
                package != packageVersion.ToString() || !UpdatePolicy.TryReadNumericVersion(artifact.Version, out var catalogVersion) ||
                packageVersion != catalogVersion || Text("Executable") is not { } name ||
                !name.StartsWith("Launcher-R", StringComparison.Ordinal) || !name.EndsWith(".exe", StringComparison.Ordinal) ||
                !SafeVersion(name[10..^4]) || !File.Exists(Path.Combine(directory, name)))
                throw new InvalidDataException("The Launcher package identity disagrees with the signed catalog or payload.");
            return Path.Combine(directory, name);

            string? Text(string key) => root.TryGetProperty(key, out var member) && member.ValueKind == JsonValueKind.String
                ? member.GetString() : null;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException or JsonException)
        {
            throw new InvalidDataException("The numbered Launcher package requires a valid identity manifest.", error);
        }
    }

    internal static void DeleteWorkDirectory(DirectoryInfo work)
    {
        try { work.Delete(recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal sealed class PreparedSetup(DirectoryInfo work, DirectoryInfo payload, string version, string? executableHash,
        bool requiresScope, LauncherArchiveIdentity? archive = null) : IDisposable
    {
        internal async Task<SetupAttempt?> RunAsync(InstallScope? scope)
        {
            string scopeArgument = requiresScope ? scope switch
            {
                InstallScope.User => " user",
                InstallScope.Machine => " machine",
                _ => throw new UpdateException("Setup requires an explicit installation scope.")
            } : "";
            SetupAttempt? attempt = null;
            if (executableHash is not null)
            {
                // Only our private outer staging folder can contain this file.
                // Older Setup scripts ignore it and still run normally.
                attempt = new(Guid.NewGuid(), version, executableHash, archive?.Build, Archive: archive);
                byte[] transaction = Encoding.ASCII.GetBytes(attempt.TransactionId.ToString("N"));
                foreach (string name in new[] { TransactionMarker, LauncherStartupPlan.RequestName })
                {
                    using var marker = File.Open(Path.Combine(payload.FullName, name), FileMode.CreateNew, FileAccess.Write);
                    marker.Write(transaction);
                }
                if (archive is { IsValid: true })
                {
                    using var marker = File.Open(Path.Combine(payload.FullName, ArchiveMarker), FileMode.CreateNew, FileAccess.Write);
                    JsonSerializer.Serialize(marker, new
                    {
                        SchemaVersion = 1,
                        TransactionId = attempt.TransactionId.ToString("N"),
                        archive.Build,
                        archive.Platform,
                        archive.Size,
                        archive.Sha256
                    });
                }
            }
            var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = payload.FullName,
                // /s strips the outer quotes. The inner pair protects the expanded batch path.
                Arguments = "/d /e:on /v:off /s /c \"\"%DLUGOSZ_UPDATER_SETUP_ENTRY%\"" + scopeArgument + "\""
            };
            start.Environment["DLUGOSZ_UPDATER_SETUP_ENTRY"] = Path.Combine(payload.FullName, EntryPoint);
            using var setup = Process.Start(start) ?? throw new UpdateException("Windows did not start Setup.");
            await setup.WaitForExitAsync().ConfigureAwait(false);
            if (setup.ExitCode != 0)
                throw new UpdateException($"Setup exited with code {setup.ExitCode}.");
            return attempt is null ? null : attempt with
            {
                Startup = LauncherStartupPlan.Read(payload.FullName, attempt.TransactionId)
            };
        }

        public void Dispose() => DeleteWorkDirectory(work);

        internal LauncherUpdateReceipt? CompleteLauncherSetup(SuiteIdentity suite, SetupAttempt? attempt)
        {
            var receipt = LauncherRecovery.FindCommittedSetup(attempt);
            if (attempt?.Archive is not { IsValid: true } identity)
                return receipt;

            bool committed = receipt is not null;
            if (!committed)
            {
                try
                {
                    committed = Enum.GetValues<InstallScope>().Count(candidate =>
                        LauncherUpdateReceiptReader.ReadRegisteredTarget(candidate) is { } target &&
                        LauncherUpdateReceiptReader.MatchesInstalledArchive(target, attempt)) == 1;
                }
                catch (Exception error) when (LauncherArchiveCache.IsCacheFailure(error)) { }
            }
            if (committed)
                LauncherArchiveCache.Remember(LauncherArchiveCache.DirectoryFor(suite), identity,
                    new(Path.Combine(work.FullName, "package.zip"), Path.Combine(work.FullName, "package.sig")),
                    receipt?.ArchiveHistory?.Previous);
            return receipt;
        }
    }

    internal static async Task ExtractAsync(Stream verifiedArchive, Artifact artifact, string stagingDirectory,
        CancellationToken cancellationToken)
    {
        if ((!UsesLauncherLayout(artifact) && !RequiresScope(artifact)) ||
            !Protocol.IsIdentifier(artifact.Package, suite: true) || !SafeVersion(artifact.Version) || !verifiedArchive.CanSeek ||
            verifiedArchive.Length is <= 0 or > MaximumArchiveBytes)
            throw new InvalidDataException("The package is not a supported installer ZIP archive.");

        var staging = new DirectoryInfo(stagingDirectory);
        if (!staging.Exists || (staging.Attributes & FileAttributes.ReparsePoint) != 0 ||
            staging.EnumerateFileSystemInfos().Any())
            throw new IOException("Setup requires an empty staging folder.");

        using var archive = new ZipArchive(verifiedArchive, ZipArchiveMode.Read, leaveOpen: true);
        if (archive.Entries.Count > MaximumEntries)
            throw new InvalidDataException("The package contains too many entries.");

        string package = PackageDirectoryName(artifact);
        string prefix = package + "/";
        string? nativeLauncherSetup = UsesLauncherLayout(artifact) ? prefix + "Launcher Setup.exe" : null;
        var files = new Dictionary<string, (ZipArchiveEntry Entry, bool Directory)>(StringComparer.OrdinalIgnoreCase);
        long remaining = MaximumExpandedBytes;
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool directory = entry.FullName.EndsWith('/');
            string name = directory ? entry.FullName[..^1] : entry.FullName;
            bool expected = name.StartsWith(prefix, StringComparison.Ordinal) ||
                (directory ? name == package : name is EntryPoint or "Portable.txt");
            if (!expected || name.Split('/').Any(part => !WindowsPath.IsSafeComponent(part)) ||
                !RegularEntry(entry, directory) || !files.TryAdd(name, (entry, directory)))
                throw new InvalidDataException("The package contains an invalid or duplicate entry.");

            if (entry.Length < 0 || entry.Length > remaining)
                throw new InvalidDataException("The expanded package exceeds its size limit.");
            remaining -= entry.Length;
        }

        if (!files.ContainsKey(EntryPoint) || !files.ContainsKey("Portable.txt") ||
            !files.TryGetValue(prefix + "Install.ps1", out var setup) || setup.Directory ||
            setup.Entry.FullName != prefix + "Install.ps1")
            throw new InvalidDataException("The package is missing its setup files.");

        var buffer = new byte[64 * 1024];
        foreach (var (name, (entry, directory)) in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string destination = Path.Combine(staging.FullName, name.Replace('/', Path.DirectorySeparatorChar));
            if (directory)
            {
                Directory.CreateDirectory(destination);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            await ExtractFileAsync(entry, destination, buffer, cancellationToken).ConfigureAwait(false);
            // The caller has authenticated the whole ZIP before staging these private setup entry points.
            if (name != EntryPoint && name != nativeLauncherSetup)
            {
                await File.WriteAllTextAsync(destination + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n",
                    cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static string PackageDirectoryName(Artifact artifact) =>
        $"{(UsesLauncherLayout(artifact) ? "Launcher" : artifact.Package)}-R{artifact.Version}-windows-x64";

    private static async Task ExtractFileAsync(ZipArchiveEntry entry, string destination, byte[] buffer,
        CancellationToken cancellationToken)
    {
        using var input = entry.Open();
        await using var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            buffer.Length, FileOptions.Asynchronous);
        long remaining = entry.Length;
        while (true)
        {
            int count = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (count == 0)
                break;
            if (count > remaining)
                throw new InvalidDataException("A package file exceeds its declared size.");
            remaining -= count;
            await output.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
        }
        if (remaining != 0)
            throw new InvalidDataException("A package file is incomplete.");
    }

    private static bool SafeVersion(string text) =>
        text.Length <= 23 && text.All(character => char.IsAsciiDigit(character) || character == '.') &&
        Version.TryParse(text, out var version) && version.Major <= ushort.MaxValue &&
        version.Minor <= ushort.MaxValue && version.Build <= ushort.MaxValue && version.Revision <= ushort.MaxValue;

    private static bool RegularEntry(ZipArchiveEntry entry, bool directory)
    {
        if ((entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
            return false;
        // Unix ZIP producers encode the entry type in the high bits.
        int type = (entry.ExternalAttributes >> 16) & 0xf000;
        return directory ? entry.Length == 0 && type is 0 or 0x4000 : type is 0 or 0x8000;
    }
}
