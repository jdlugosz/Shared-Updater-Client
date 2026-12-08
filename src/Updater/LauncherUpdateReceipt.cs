// Shared Updater Client (Launcher recovery) - src/Updater/LauncherUpdateReceipt.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.ComponentModel;
using System.Globalization;
using System.Security;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using Microsoft.Win32;

namespace SharedUpdater;

internal enum LauncherActiveState { MatchesReceipt, Missing, Mismatch, Unreadable }

internal sealed record LauncherRegisteredTarget(InstallScope Scope, string Directory, string UserSid, string DisplayVersion)
{
    internal bool IsSameInstallation(LauncherRegisteredTarget other) =>
        Scope == other.Scope && UserSid == other.UserSid &&
        string.Equals(Directory, other.Directory, StringComparison.OrdinalIgnoreCase);
}

internal sealed record LauncherReceiptBuild(string Version, string Sha256, string? PackageVersion = null, string? ArchiveVersion = null)
{
    internal string PackageLabel => PackageVersion ?? Version;
    internal string ArchiveLabel => ArchiveVersion ?? PackageLabel;
}

internal sealed record LauncherUpdateReceipt(
    Guid TransactionId, DateTimeOffset CommittedUtc, LauncherReceiptBuild Previous, LauncherReceiptBuild Current,
    LauncherRegisteredTarget Target, LauncherActiveState ActiveState, LauncherArchiveTransition? ArchiveHistory = null);

internal sealed record LauncherRollbackReceipt(Guid TransactionId, LauncherReceiptBuild Restored);

// The installer receipt records a local transition. The reader compares it
// with the registered installation and the active Launcher.exe bytes.
internal static class LauncherUpdateReceiptReader
{
    private const string RegistrationKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Dlugosz.Launcher";
    private const string ManifestName = "Launcher.install-manifest.json";
    private const string ActiveName = "Launcher.exe";
    private const int MaximumManifestBytes = 1024 * 1024;
    private const int MaximumExecutableBytes = 256 * 1024 * 1024;
    private const int MaximumRollbackFiles = 1024;

    internal static LauncherUpdateReceipt? Read(InstallScope scope)
    {
        try
        {
            var target = ReadRegisteredTarget(scope);
            return target is null ? null : Read(target);
        }
        catch (Exception error) when (IsReadFailure(error))
        {
            return null;
        }
    }

    internal static LauncherRegisteredTarget? ReadRegisteredTarget(InstallScope scope)
    {
        var hive = scope switch
        {
            InstallScope.User => RegistryHive.CurrentUser,
            InstallScope.Machine => RegistryHive.LocalMachine,
            _ => throw new ArgumentOutOfRangeException(nameof(scope))
        };
        using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var registration = root.OpenSubKey(RegistrationKey);
        if (registration is null)
            return null;
        using var identity = scope == InstallScope.User ? WindowsIdentity.GetCurrent() : null;
        return ReadRegistration(registration, scope, identity?.User?.Value ?? "");
    }

    internal static LauncherRegisteredTarget? ReadRegistration(RegistryKey registration, InstallScope scope, string userSid)
    {
        string scopeName = ScopeName(scope);
        string sid = scope == InstallScope.User ? userSid : "";
        if (registration.GetValue("LauncherRegistrationSchema") is not 1 ||
            ReadString(registration, "DisplayName") != "Długosz Launcher" ||
            ReadString(registration, "LauncherInstallScope") != scopeName ||
            (scope == InstallScope.User && (sid.Length == 0 || ReadString(registration, "LauncherUserSid") != sid)) ||
            !TryNormalizeDirectory(ReadString(registration, "InstallLocation"), out var directory) ||
            !string.Equals(ReadString(registration, "LauncherRegistrationIdentity"), $"{scopeName}|{sid}|{directory}",
                StringComparison.OrdinalIgnoreCase) ||
            ReadString(registration, "DisplayVersion") is not string version || !TryReadVersion(version, out _))
            return null;
        return new LauncherRegisteredTarget(scope, directory, sid, version);
    }

    internal static LauncherUpdateReceipt? Read(LauncherRegisteredTarget target) => Read(target, false, out _);

    internal static LauncherUpdateReceipt? Read(LauncherRegisteredTarget target, bool inspectRollback, out bool canRollback)
    {
        canRollback = false;
        if ((target.Scope == InstallScope.User) != (target.UserSid.Length != 0) ||
            !TryNormalizeDirectory(target.Directory, out var directory) ||
            !TryReadVersion(target.DisplayVersion, out var registeredVersion))
            return null;

        try
        {
            using var doc = ReadManifest(directory);
            if (doc is null)
                return null;
            var root = doc.RootElement;
            if (!ManifestMatchesInstallation(root, target) ||
                !root.TryGetProperty("LastUpdate", out var update) || !UniqueProperties(update, count: 5) ||
                !IsSchemaOne(update) || !TryReadTransaction(update, out Guid transaction) ||
                !DateTimeOffset.TryParseExact(GetString(update, "CommittedUtc"), "O", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var committedUtc) || committedUtc.Offset != TimeSpan.Zero ||
                !ReadBuild(update, "Previous", out var previous, out var previousVersion) ||
                !ReadBuild(update, "Current", out var current, out var currentVersion) ||
                (previousVersion == currentVersion && previous.Sha256 != current.Sha256) ||
                (previousVersion != currentVersion && previous.Sha256 == current.Sha256) ||
                !TryReadVersion(previous.PackageLabel, out var previousPackage) || !TryReadVersion(current.PackageLabel, out var currentPackage) ||
                previousPackage == currentPackage || currentPackage != registeredVersion || !ManifestAgrees(root, current))
                return null;

            var receipt = new LauncherUpdateReceipt(transaction, committedUtc, previous, current, target with { Directory = directory },
                InspectExecutable(Path.Combine(directory, ActiveName), current.Sha256), ReadArchiveHistory(root, transaction));
            if (inspectRollback)
                canRollback = CanQuickRollback(root, receipt);
            return receipt;
        }
        catch (Exception error) when (IsReadFailure(error) || error is JsonException)
        {
            return null;
        }
    }

    private static LauncherArchiveTransition? ReadArchiveHistory(JsonElement root, Guid transaction) =>
        root.TryGetProperty("ArchiveHistory", out var history) && UniqueProperties(history, count: 4) && IsSchemaOne(history) &&
        TryReadTransaction(history, out var archiveTransaction) && archiveTransaction == transaction &&
        ReadArchiveIdentity(history, "Current") is { } current && ReadArchiveIdentity(history, "Previous") is { } previous &&
        current.Build != previous.Build && !current.Sha256.Equals(previous.Sha256, StringComparison.OrdinalIgnoreCase)
            ? new(current, previous) : null;

    private static LauncherArchiveIdentity? ReadArchiveIdentity(JsonElement history, string property)
    {
        if (!history.TryGetProperty(property, out var entry) || !UniqueProperties(entry, count: 4) ||
            GetString(entry, "Build") is not { } build || GetString(entry, "Platform") is not { } platform ||
            GetString(entry, "Sha256") is not { } digest || !entry.TryGetProperty("Size", out var length) ||
            length.ValueKind != JsonValueKind.Number || !length.TryGetInt64(out long size))
            return null;
        var identity = new LauncherArchiveIdentity(build, platform, size, digest);
        return identity.IsValid ? identity : null;
    }

    internal static LauncherRollbackReceipt? ReadLastRollback(LauncherRegisteredTarget target)
    {
        if ((target.Scope == InstallScope.User) != (target.UserSid.Length != 0) ||
            !TryNormalizeDirectory(target.Directory, out string directory) ||
            !TryReadVersion(target.DisplayVersion, out var registeredVersion))
            return null;
        try
        {
            using var doc = ReadManifest(directory);
            if (doc is null)
                return null;
            var root = doc.RootElement;
            if (!ManifestMatchesInstallation(root, target) || root.TryGetProperty("LastUpdate", out _) ||
                root.TryGetProperty("QuickRollback", out _) || !root.TryGetProperty("LastRollback", out var rollback) ||
                !UniqueProperties(rollback, count: 3) || !IsSchemaOne(rollback) ||
                !TryReadTransaction(rollback, out Guid transaction) ||
                !ReadBuild(rollback, "Restored", out var restored, out _) ||
                !TryReadVersion(restored.PackageLabel, out var package) || package != registeredVersion ||
                !ManifestAgrees(root, restored) ||
                InspectExecutable(Path.Combine(directory, ActiveName), restored.Sha256) != LauncherActiveState.MatchesReceipt ||
                InspectExecutable(Path.Combine(directory, $"Launcher-R{restored.Version}.exe"), restored.Sha256) != LauncherActiveState.MatchesReceipt)
                return null;
            return new(transaction, restored);
        }
        catch (Exception error) when (IsReadFailure(error) || error is JsonException)
        {
            return null;
        }
    }

    private static bool CanQuickRollback(JsonElement root, LauncherUpdateReceipt receipt)
    {
        try
        {
            string previousName = $"Launcher-R{receipt.Previous.Version}.exe";
            if (receipt.ActiveState != LauncherActiveState.MatchesReceipt || receipt.Current.Sha256 == receipt.Previous.Sha256 ||
                !root.TryGetProperty("QuickRollback", out var proof) || !UniqueProperties(proof, count: 2) ||
                !IsSchemaOne(proof) || !TryReadTransaction(proof, out Guid transaction) || transaction != receipt.TransactionId ||
                !LauncherMaintenanceTrust.IsTrusted(receipt.Target, ActiveName, previousName))
                return false;

            var files = root.GetProperty("Files");
            if (files.GetArrayLength() > MaximumRollbackFiles)
                return false;
            string directory = receipt.Target.Directory;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in files.EnumerateArray())
            {
                // ManifestAgrees already checked the entry shape and uniqueness.
                string name = file.GetProperty("RelativePath").GetString()!;
                if (name.Equals(previousName, StringComparison.OrdinalIgnoreCase) ||
                    GetManagedPath(directory, name) is not { } path)
                    return false;
                names.Add(name);
                if (!name.Equals(ActiveName, StringComparison.OrdinalIgnoreCase) &&
                    InspectExecutable(path, file.GetProperty("Sha256").GetString()!) != LauncherActiveState.MatchesReceipt)
                    return false;
            }
            return LauncherMaintenanceTrust.RequiredFiles.All(names.Contains) &&
                InspectExecutable(Path.Combine(directory, previousName), receipt.Previous.Sha256) == LauncherActiveState.MatchesReceipt;
        }
        catch (Exception error) when (IsReadFailure(error))
        {
            // An unavailable companion file limits quick rollback while keeping the receipt visible.
            return false;
        }
    }

    private static string? GetManagedPath(string directory, string relativePath)
    {
        var parts = relativePath.Split('\\');
        for (int index = 0; index < parts.Length; index++)
        {
            var part = parts[index];
            if (!WindowsPath.IsSafeComponent(part))
                return null;
            directory = Path.Combine(directory, part);
            if (index < parts.Length - 1 && !IsRegularDirectory(directory))
                return null;
        }
        return directory;
    }

    internal static bool MatchesInstalledArchive(LauncherRegisteredTarget target, ProductInstaller.SetupAttempt attempt)
    {
        if (attempt.Archive is not { IsValid: true } expected ||
            !TryNormalizeDirectory(target.Directory, out var directory))
            return false;
        try
        {
            using var document = ReadManifest(directory);
            if (document is null)
                return false;
            var manifest = document.RootElement;
            return ManifestMatchesInstallation(manifest, target) &&
                GetString(manifest, "SetupTransaction") == attempt.TransactionId.ToString("N") &&
                (!manifest.TryGetProperty("PackageVersion", out _) ||
                    (TryReadVersion(attempt.Version, out var offered) && GetString(manifest, "PackageVersion") == offered.ToString() &&
                        GetString(manifest, "PackageBuild") == expected.Build)) &&
                manifest.TryGetProperty("ArchiveHistory", out var history) && UniqueProperties(history) && IsSchemaOne(history) &&
                ReadArchiveIdentity(history, "Current") == expected &&
                InspectExecutable(Path.Combine(directory, ActiveName), attempt.Sha256) == LauncherActiveState.MatchesReceipt;
        }
        catch (Exception error) when (IsReadFailure(error) || error is JsonException) { return false; }
    }

    internal static SuiteRegistration? ReadInstalledPackage(string installDirectory)
    {
        if (!TryNormalizeDirectory(installDirectory, out var directory))
            return null;
        try
        {
            using var document = ReadManifest(directory);
            if (document is null)
                return null;
            var manifest = document.RootElement;
            if (!UniqueProperties(manifest) || !IsSchemaOne(manifest) ||
                GetString(manifest, "PackageVersion") is not string label ||
                !TryReadVersion(label, out var version) || version.ToString() != label ||
                !manifest.TryGetProperty("Files", out var files) || files.ValueKind != JsonValueKind.Array)
                return null;

            string executable = Path.Combine(directory, ActiveName);
            string? hash = null;
            foreach (var file in files.EnumerateArray())
            {
                if (!UniqueProperties(file) || GetString(file, "RelativePath") is not string path)
                    return null;
                if (!path.Equals(ActiveName, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (hash is not null || GetString(file, "Sha256") is not string sha256 || !IsSha256(sha256))
                    return null;
                hash = sha256;
            }
            if (hash is null || InspectExecutable(executable, hash) != LauncherActiveState.MatchesReceipt)
                return null;
            string? build = GetString(manifest, "PackageBuild");
            return new SuiteRegistration("launcher", label,
                build is not null && Protocol.IsIdentifier(build) ? build : null, executable);
        }
        catch (Exception error) when (IsReadFailure(error)) { return null; }
    }

    private static JsonDocument? ReadManifest(string directory)
    {
        if (!IsRegularDirectoryChain(directory))
            return null;
        string path = Path.Combine(directory, ManifestName);
        if (!IsRegularFile(path))
            return null;
        using var manifest = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        long length = manifest.Length;
        if (length is <= 0 or > MaximumManifestBytes)
            return null;
        var bytes = new byte[(int)length];
        manifest.ReadExactly(bytes);
        return manifest.ReadByte() == -1 ? JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 8 }) : null;
    }

    private static bool ManifestMatchesInstallation(JsonElement root, LauncherRegisteredTarget target) =>
        UniqueProperties(root) && IsSchemaOne(root) && GetString(root, "InstallScope") == ScopeName(target.Scope) &&
        GetString(root, "InstallUserSid") == target.UserSid && GetString(root, "AliasKind") is "HardLink" or "Copy";

    private static bool TryReadTransaction(JsonElement value, out Guid transaction)
    {
        transaction = Guid.Empty;
        return GetString(value, "TransactionId") is string text && Guid.TryParseExact(text, "N", out transaction) &&
            transaction != Guid.Empty && text == transaction.ToString("N");
    }

    internal static string? FindArtworkExecutable(LauncherRegisteredTarget target, LauncherReceiptBuild? retained = null)
    {
        if (!TryNormalizeDirectory(target.Directory, out string directory))
            return null;
        try
        {
            if (!IsRegularDirectoryChain(directory))
                return null;
            if (retained is not null)
            {
                if (!TryReadVersion(retained.Version, out _))
                    return null;
                string versioned = Path.Combine(directory, $"Launcher-R{retained.Version}.exe");
                return InspectExecutable(versioned, retained.Sha256) == LauncherActiveState.MatchesReceipt ? versioned : null;
            }
            string active = Path.Combine(directory, ActiveName);
            return IsRegularFile(active) ? active : null;
        }
        catch (Exception error) when (IsReadFailure(error))
        {
            return null;
        }
    }

    private static string ScopeName(InstallScope scope) => scope == InstallScope.User ? "CurrentUser" : "AllUsers";

    private static bool ManifestAgrees(JsonElement manifest, LauncherReceiptBuild current)
    {
        string versioned = $"Launcher-R{current.Version}.exe";
        if (GetString(manifest, "ActiveVersionedExecutable") != versioned ||
            !manifest.TryGetProperty("Files", out var files) || files.ValueKind != JsonValueKind.Array)
            return false;
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files.EnumerateArray())
        {
            if (!UniqueProperties(file, count: 2) || GetString(file, "RelativePath") is not { Length: > 0 } name ||
                GetString(file, "Sha256") is not string hash || !IsSha256(hash) || !hashes.TryAdd(name, hash))
                return false;
        }
        return hashes.GetValueOrDefault(ActiveName) == current.Sha256 &&
            hashes.GetValueOrDefault(versioned) == current.Sha256;
    }

    private static LauncherActiveState InspectExecutable(string path, string expectedHash)
    {
        try
        {
            if (!IsRegularFile(path))
                return LauncherActiveState.Mismatch;
            // A read handle without write sharing keeps the file length fixed while hashing.
            using var active = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (active.Length > MaximumExecutableBytes)
                return LauncherActiveState.Unreadable;
            return Convert.ToHexString(SHA256.HashData(active)) == expectedHash
                ? LauncherActiveState.MatchesReceipt : LauncherActiveState.Mismatch;
        }
        catch (FileNotFoundException) { return LauncherActiveState.Missing; }
        catch (DirectoryNotFoundException) { return LauncherActiveState.Missing; }
        catch (Exception error) when (IsReadFailure(error)) { return LauncherActiveState.Unreadable; }
    }

    private static bool ReadBuild(JsonElement update, string name, out LauncherReceiptBuild build, out Version version)
    {
        build = null!;
        version = null!;
        if (!update.TryGetProperty(name, out var data) || !UniqueProperties(data) ||
            GetString(data, "Version") is not string label || !TryReadVersion(label, out version) ||
            GetString(data, "Sha256") is not string hash || !IsSha256(hash))
            return false;
        int count = data.EnumerateObject().Count();
        string? package = GetString(data, "PackageVersion"), archive = GetString(data, "ArchiveVersion");
        if (count != 2 && (count != 4 || package is null || !TryReadVersion(package, out var normalized) ||
            package != normalized.ToString() || archive is null || !TryReadVersion(archive, out var archiveNumber) || archiveNumber != normalized))
            return false;
        build = new LauncherReceiptBuild(label, hash, package, archive);
        return true;
    }

    private static bool IsSha256(string hash) =>
        hash.Length == 64 && hash.All(c => char.IsAsciiDigit(c) || c is >= 'A' and <= 'F');

    private static bool UniqueProperties(JsonElement value, int? count = null)
    {
        if (value.ValueKind != JsonValueKind.Object)
            return false;
        var properties = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var property in value.EnumerateObject())
            if (!properties.Add(property.Name))
                return false;
        return count is null || properties.Count == count;
    }

    private static bool IsSchemaOne(JsonElement value) =>
        value.TryGetProperty("SchemaVersion", out var schema) &&
        schema.ValueKind == JsonValueKind.Number && schema.TryGetInt32(out int version) && version == 1;

    private static string? GetString(JsonElement value, string name) =>
        value.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString() : null;

    private static string? ReadString(RegistryKey key, string name) =>
        key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string value &&
        key.GetValueKind(name) == RegistryValueKind.String ? value : null;

    private static bool TryReadVersion(string text, out Version normalized)
    {
        normalized = null!;
        if (text.Length > 23 || !Version.TryParse(text, out var version) || text != version.ToString() ||
            version.Major > ushort.MaxValue || version.Minor > ushort.MaxValue ||
            version.Build > ushort.MaxValue || version.Revision > ushort.MaxValue)
            return false;
        normalized = new Version(version.Major, version.Minor, Math.Max(version.Build, 0), Math.Max(version.Revision, 0));
        return true;
    }

    private static bool TryNormalizeDirectory(string? text, out string directory)
    {
        directory = "";
        if (string.IsNullOrWhiteSpace(text) || !Path.IsPathFullyQualified(text) ||
            text.IndexOfAny(['"', '\0', '\r', '\n']) >= 0)
            return false;
        try
        {
            directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(text));
            if (directory.Length <= 3 || !char.IsAsciiLetter(directory[0]) || directory[1] != ':' ||
                directory[2] != '\\' || directory.AsSpan(2).Contains(':'))
                return false;
            return new DriveInfo(directory[..3]).DriveType is not (DriveType.Network or DriveType.Unknown or DriveType.NoRootDirectory);
        }
        catch (Exception error) when (IsReadFailure(error)) { return false; }
    }

    private static bool IsRegularDirectoryChain(string directory)
    {
        string current = directory[..3];
        if (!IsRegularDirectory(current))
            return false;
        foreach (string component in directory[3..].Split('\\'))
        {
            current = Path.Combine(current, component);
            if (!IsRegularDirectory(current))
                return false;
        }
        return true;
    }

    private static bool IsRegularDirectory(string path) =>
        (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory;

    private static bool IsRegularFile(string path) =>
        (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;

    private static bool IsReadFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or
            NotSupportedException or Win32Exception;
}
