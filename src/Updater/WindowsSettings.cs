// Shared Updater Client (Windows settings) - src/Updater/WindowsSettings.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.Diagnostics;
using System.Security;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace SharedUpdater;

internal enum InstallScope { User, Machine }

internal sealed record SuiteRegistration(string Package, string Version, string? Build, string? ArtworkExecutable = null);

internal sealed record SuiteSettings(
    Uri Endpoint,
    uint CadenceDays,
    string? Track,
    string[] KnownTracks,
    uint? LastSuccessfulAutomaticCheckDay,
    DateTimeOffset? AutomaticRetryAfterUtc,
    SuiteRegistration? Registration);

internal static class WindowsSettings
{
    private const string UpdaterKey = @"Software\Długosz\Updater";
    private const string LauncherUninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\Dlugosz.Launcher";
    private const string LastSuccessValue = "LastSuccessfulAutomaticCheckDay";
    private const string RetryAfterValue = "AutomaticRetryAfterUtc";
    private const string CadenceValue = "CadenceDays";
    private const string MigrationValue = "PublisherStateMigrated";
    private static readonly Uri DefaultEndpoint = new("https://updates.dlugosz.enterprises/");

    public static SuiteSettings Read(SuiteIdentity identity, InstallScope? explicitScope = null)
    {
        using var state = OpenProductState(identity);
        var registration = ReadSuiteRegistration(identity, explicitScope);

        using var user = OpenUpdaterKey(InstallScope.User);
        using var publisher = user?.OpenSubKey(PublisherPath(identity));
        string? track = ReadText(state, "Track") ?? ReadText(publisher, "Track");
        uint cadence = ReadCadenceDays(state, publisher, track);
        string[] knownTracks = state?.GetValue("KnownTracks") is string[] savedLabels
            ? [.. savedLabels.Where(Protocol.IsTrackLabel)] : [];
        return new SuiteSettings(ReadProductEndpoint(state, publisher), cadence, track, knownTracks,
            ReadDword(state, LastSuccessValue), ReadRetryAfter(state), registration);
    }

    internal static SuiteRegistration? ReadSuiteRegistration(SuiteIdentity identity, InstallScope? scope) =>
        ReadRegistration(scope ?? InstallScope.User, identity) ??
        (scope is null ? ReadRegistration(InstallScope.Machine, identity) : null);

    internal static bool CanOpenLauncherSetupAutomatically(InstallScope? scope)
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        if (local.Length == 0 || programs.Length == 0)
            return false;

        string userDirectory = Path.Combine(local, "Programs", "Długosz", "Launcher");
        string machineDirectory = Path.Combine(programs, "Długosz", "Launcher");
        try
        {
            var selectedScope = scope ?? (File.Exists(Path.Combine(userDirectory, "Launcher.exe"))
                ? InstallScope.User : InstallScope.Machine);
            string selected = selectedScope == InstallScope.User ? userDirectory : machineDirectory;
            string competing = selectedScope == InstallScope.User ? machineDirectory : userDirectory;
            using var root = OpenBaseKey(selectedScope);
            string? registered = ReadLauncherInstallationDirectory(root, selectedScope);
            if (registered is null || !string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(registered)),
                    selected, StringComparison.OrdinalIgnoreCase) ||
                (File.GetAttributes(selected) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory ||
                !File.Exists(Path.Combine(selected, "Launcher.exe")))
                return false;

            // Setup can treat a retained versioned executable as an installation,
            // even when its active alias and uninstall entry are absent.
            try { _ = File.GetAttributes(competing); }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return true; }
            return false;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException)
        {
            return false;
        }
    }

    public static Guid GetInstallationId()
    {
        using var user = OpenUpdaterKey(InstallScope.User);
        uint anonymous = ReadDword(user, "Anonymous") ?? 0;
        if (anonymous == 1)
            return Guid.Empty;
        if (anonymous != 0)
            throw new InvalidDataException("The Anonymous setting must be 0 or 1.");

        using var machine = OpenUpdaterKey(InstallScope.Machine);
        return ReadInstallationId(machine, user);
    }

    internal static Guid ReadInstallationId(RegistryKey? machine, RegistryKey? user) =>
        ParseInstallationId(ReadText(machine, null) ?? ReadText(user, null));

    internal static Guid ParseInstallationId(string? text)
    {
        if (text is null)
            return Guid.Empty;
        if (Guid.TryParseExact(text, "D", out Guid id))
            return id;
        throw new InvalidDataException("The configured installation ID is invalid.");
    }

    public static void RecordAutomaticSuccess(SuiteIdentity identity, uint day)
    {
        using var state = CreateStateKey(identity);
        state.SetValue(LastSuccessValue, unchecked((int)day), RegistryValueKind.DWord);
        state.DeleteValue(RetryAfterValue, throwOnMissingValue: false);
    }

    public static void RecordAutomaticRetry(SuiteIdentity identity, DateTimeOffset when)
    {
        using var state = CreateStateKey(identity);
        state.SetValue(RetryAfterValue, when.ToFileTime(), RegistryValueKind.QWord);
    }

    public static void RecordKnownTracks(SuiteIdentity identity, string[] tracks)
    {
        using var state = CreateStateKey(identity);
        state.SetValue("KnownTracks", tracks, RegistryValueKind.MultiString);
    }

    public static void RecordTrack(SuiteIdentity identity, string track)
    {
        if (!Protocol.IsTrackLabel(track))
            throw new InvalidDataException("The Track setting must be a valid track label.");

        using var state = CreateStateKey(identity);
        state.SetValue("Track", track, RegistryValueKind.String);
    }

    internal static uint ReadCadenceDays(SuiteIdentity identity, string? track)
    {
        using var state = OpenProductState(identity);
        using var user = OpenUpdaterKey(InstallScope.User);
        using var publisher = user?.OpenSubKey(PublisherPath(identity));
        return ReadCadenceDays(state, publisher, track);
    }

    internal static void RecordCadenceDays(SuiteIdentity identity, string? track, uint days)
    {
        string value = TrackCadenceValue(track);
        using var state = CreateStateKey(identity);
        state.SetValue(value, unchecked((int)days), RegistryValueKind.DWord);
    }

    private static uint ReadCadenceDays(RegistryKey? state, RegistryKey? user, string? track) =>
        ReadDword(state, TrackCadenceValue(track)) ?? ReadDword(state, CadenceValue) ??
        ReadDword(user, CadenceValue) ?? UpdatePolicy.DefaultCadenceDays(track);

    private static string TrackCadenceValue(string? track)
    {
        string label = track ?? UpdatePolicy.ReleaseTrack;
        if (!Protocol.IsTrackLabel(label))
            throw new InvalidDataException("The Track setting must be a valid track label.");

        // Registry value names ignore case, but track labels do not.
        return $"{CadenceValue}.{Convert.ToHexString(Encoding.ASCII.GetBytes(label))}";
    }

    public static IDisposable? TryAcquire(SuiteIdentity identity)
    {
        ValidateIdentity(identity);
        return TryAcquireFile($"suite-{identity.Publisher}.{identity.Suite}.lock");
    }

    internal static IDisposable? TryAcquireMaintenance(string operation) => TryAcquireFile($"suite-{operation}.lock");

    private static IDisposable? TryAcquireFile(string file)
    {
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (local.Length == 0)
            throw new InvalidDataException("The current user has no local application data folder.");

        string directory = Path.Combine(local, "Długosz", "Updater", "Locks");
        Directory.CreateDirectory(directory);
        // Keep the file in place so every process coordinates through the same path.
        try
        {
            return new FileStream(Path.Combine(directory, file),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException exception) when ((exception.HResult & 0xffff) is 32 or 33)
        {
            return null;
        }
    }

    private static void ValidateIdentity(SuiteIdentity identity)
    {
        if (!identity.IsSupported || !Protocol.IsIdentifier(identity.Suite, suite: true))
            throw new ArgumentException("A supported publisher and canonical application suite are required.", nameof(identity));
    }

    private static RegistryKey OpenBaseKey(InstallScope scope)
    {
        var hive = scope switch
        {
            InstallScope.User => RegistryHive.CurrentUser,
            InstallScope.Machine => RegistryHive.LocalMachine,
            _ => throw new ArgumentOutOfRangeException(nameof(scope))
        };
        return RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
    }

    private static RegistryKey? OpenUpdaterKey(InstallScope scope)
    {
        using var root = OpenBaseKey(scope);
        return root.OpenSubKey(UpdaterKey);
    }

    private static string PublisherPath(SuiteIdentity identity) => $@"Publishers\{identity.Publisher}";
    private static string ProductStatePath(SuiteIdentity identity) => $@"{PublisherPath(identity)}\{identity.Suite}";

    internal static RegistryKey? OpenLauncherState(string? section = null, bool writable = false) =>
        OpenProductState(SuiteIdentity.Launcher, section, writable);

    internal static RegistryKey CreateLauncherState(string? section = null) => CreateStateKey(SuiteIdentity.Launcher, section);

    private static RegistryKey CreateStateKey(SuiteIdentity identity, string? section = null) =>
        OpenProductState(identity, section, writable: true, create: true)!;

    private static RegistryKey? OpenProductState(SuiteIdentity identity, string? section = null, bool writable = false, bool create = false)
    {
        ValidateIdentity(identity);
        using var root = OpenBaseKey(InstallScope.User);
        using var updater = root.CreateSubKey(UpdaterKey);
        string path = ProductStatePath(identity);
        using (var state = updater.OpenSubKey(path))
            if (state?.GetValue(MigrationValue) is not 1)
                MigrateWithLock(updater, identity);
        if (section is not null)
            path += $@"\{section}";
        return create ? updater.CreateSubKey(path) : updater.OpenSubKey(path, writable);
    }

    private static void MigrateWithLock(RegistryKey updater, SuiteIdentity identity)
    {
        using var user = WindowsIdentity.GetCurrent();
        using var gate = new Mutex(false, @$"Local\Dlugosz.Updater.PublisherState.{user.User?.Value}");
        try
        {
            if (!gate.WaitOne(TimeSpan.FromSeconds(5)))
                throw new IOException("Another Updater is migrating publisher settings.");
        }
        catch (AbandonedMutexException) { }
        try { MigrateProductState(updater, identity); }
        finally { gate.ReleaseMutex(); }
    }

    internal static void MigrateProductState(RegistryKey updater, SuiteIdentity identity)
    {
        ValidateIdentity(identity);
        using var publisher = updater.CreateSubKey(PublisherPath(identity));
        if (publisher.GetValue(MigrationValue) is not 1)
        {
            CopyMissingValue(updater, publisher, "Track");
            CopyMissingValue(updater, publisher, CadenceValue);
            if (updater.GetValue("URLOverride", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is { } legacyUrl)
            {
                var kind = updater.GetValueKind("URLOverride");
                CopyMissingValue(updater, publisher, "URLOverride");
                publisher.SetValue("LegacyProductURLOverride", legacyUrl, kind);
                updater.DeleteValue("URLOverride", throwOnMissingValue: false);
            }
            publisher.SetValue(MigrationValue, 1, RegistryValueKind.DWord);
        }

        using var state = updater.CreateSubKey(ProductStatePath(identity));
        if (state.GetValue(MigrationValue) is 1)
            return;
        using var legacy = updater.OpenSubKey(identity.Suite);
        if (legacy is not null)
        {
            foreach (string name in legacy.GetValueNames())
                CopyMissingValue(legacy, state, name);
            if (identity.IsLauncher)
            {
                foreach (string name in new[] { "Review", "InstalledBuild", "SkippedBuilds", "BootstrapOffered.AllUsers", "BootstrapOffered.JustMe" })
                {
                    using var oldSection = legacy.OpenSubKey(name);
                    if (oldSection is null)
                        continue;
                    using var newSection = state.CreateSubKey(name);
                    foreach (string value in oldSection.GetValueNames())
                        CopyMissingValue(oldSection, newSection, value);
                }
            }
        }
        state.SetValue(MigrationValue, 1, RegistryValueKind.DWord);
    }

    private static void CopyMissingValue(RegistryKey source, RegistryKey destination, string name)
    {
        const RegistryValueOptions raw = RegistryValueOptions.DoNotExpandEnvironmentNames;
        if (destination.GetValue(name, null, raw) is null && source.GetValue(name, null, raw) is { } value)
            destination.SetValue(name, value, source.GetValueKind(name));
    }

    internal static Uri ReadProductEndpoint(RegistryKey? state, RegistryKey? publisher) =>
        ReadEndpoint(ReadText(state, "URLOverride") ?? ReadText(publisher, "URLOverride"));

    internal static Uri ReadMaintainerEndpoint()
    {
        using var state = OpenProductState(SuiteIdentity.Maintainer);
        using var updater = OpenUpdaterKey(InstallScope.User);
        return ReadEndpoint(ReadText(updater, "URLOverride"));
    }

    private static SuiteRegistration? ReadRegistration(InstallScope scope, SuiteIdentity identity)
    {
        using var root = OpenBaseKey(scope);
        using var updater = root.OpenSubKey(UpdaterKey);
        using var registration = OpenRegistration(updater, identity);
        if (registration is null)
            return identity.IsLauncher ? ReadLauncherRegistration(root, scope) : null;

        string? package = ReadText(registration, "Package");
        string? version = ReadText(registration, "Version");
        string? build = ReadText(registration, "Build");
        if (package is null || !Protocol.IsIdentifier(package) || string.IsNullOrWhiteSpace(version) ||
            build is null || !Protocol.IsIdentifier(build))
            throw new InvalidDataException("The suite registration requires valid Package and Build identifiers and a Version.");
        string? artwork = ReadRegisteredArtwork(registration);
        if (artwork is null && identity.IsLauncher && ReadLauncherInstallationDirectory(root, scope) is { } directory)
            artwork = Path.Combine(directory, "Launcher.exe");
        if (identity.IsLauncher && ReadText(registration, "ExecutableFileVersion") is { } recordedFileVersion)
        {
            var active = artwork is null ? null : ReadLauncherVersionInfo(artwork, "Launcher");
            if (active is null)
                return null;
            if (ReadFileVersion(active).ToString() != recordedFileVersion)
                return RecoverLauncherRegistration(artwork!, active);
            if (UpdatePolicy.TryReadNumericVersion(version, out var registered) &&
                ReadNewestLauncherOrigin(artwork!, active) > registered)
                return RecoverLauncherRegistration(artwork!, active);
        }
        return new SuiteRegistration(package, version, build, artwork);
    }

    internal static string? ReadRegisteredArtwork(RegistryKey registration)
    {
        try
        {
            string? path = ReadText(registration, "ExecutablePath");
            return path is not null && Path.IsPathFullyQualified(path) &&
                string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase) ? path : null;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or SecurityException)
        {
            return null;
        }
    }

    internal static RegistryKey? OpenRegistration(RegistryKey? updater, SuiteIdentity identity) =>
        updater?.OpenSubKey($@"{PublisherPath(identity)}\Suites\{identity.Suite}") ??
        (identity.IsSupported ? updater?.OpenSubKey($@"Suites\{identity.Suite}") : null);

    private static SuiteRegistration? ReadLauncherRegistration(RegistryKey root, InstallScope scope)
    {
        string? directory = ReadLauncherInstallationDirectory(root, scope);
        if (directory is null)
            return null;

        string executable = Path.Combine(directory, "Launcher.exe");
        var version = ReadLauncherVersionInfo(executable, "Launcher");
        return version is null ? null : RecoverLauncherRegistration(executable, version);
    }

    private static SuiteRegistration RecoverLauncherRegistration(string executable, FileVersionInfo active)
    {
        string directory = Path.GetDirectoryName(executable)!;
        // Older Launcher builds only stamped the product series. Their active
        // Launcher.exe file version was the package version.
        Version newest = ReadOriginPackageVersion(active) ?? ReadFileVersion(active);
        Version origin = ReadNewestLauncherOrigin(executable, active);
        if (origin > newest)
            newest = origin;
        if (LauncherUpdateReceiptReader.ReadInstalledPackage(directory) is { } recovered &&
            UpdatePolicy.TryReadNumericVersion(recovered.Version, out var installed) && installed >= newest)
            return recovered;
        return new SuiteRegistration("launcher", newest.ToString(), null, executable);
    }

    private static Version ReadNewestLauncherOrigin(string executable, FileVersionInfo active)
    {
        string directory = Path.GetDirectoryName(executable)!;
        Version newest = ReadOriginPackageVersion(active) ?? new Version(0, 0, 0, 0);
        foreach (var (file, component) in new[]
        {
            ("LauncherDrop.exe", "LauncherDrop"),
            ("LauncherSvgExtractor.exe", "LauncherSvgExtractor.exe"),
            ("LauncherIconBrowser.exe", "LauncherIconBrowser"),
            ("Launcher Setup.exe", "LauncherSetup")
        })
        {
            var metadata = ReadLauncherVersionInfo(Path.Combine(directory, file), component);
            if (metadata is not null && ReadOriginPackageVersion(metadata) is { } origin && origin > newest)
                newest = origin;
        }
        return newest;
    }

    private static FileVersionInfo? ReadLauncherVersionInfo(string file, string component)
    {
        try
        {
            if ((File.GetAttributes(file) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                return null;
            var metadata = FileVersionInfo.GetVersionInfo(file);
            return metadata.InternalName == component && metadata.FileVersion is not null ? metadata : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    private static Version ReadFileVersion(FileVersionInfo metadata) =>
        new(metadata.FileMajorPart, metadata.FileMinorPart, metadata.FileBuildPart, metadata.FilePrivatePart);

    private static Version? ReadOriginPackageVersion(FileVersionInfo metadata)
    {
        var fixedVersion = new Version(metadata.ProductMajorPart, metadata.ProductMinorPart,
            metadata.ProductBuildPart, metadata.ProductPrivatePart);
        return Version.TryParse(metadata.ProductVersion, out var textVersion) && textVersion == fixedVersion ? fixedVersion : null;
    }

    private static string? ReadLauncherInstallationDirectory(RegistryKey root, InstallScope scope)
    {
        using var registration = root.OpenSubKey(LauncherUninstallKey);
        string scopeName = scope == InstallScope.Machine ? "AllUsers" : "CurrentUser";
        if (registration?.GetValue("LauncherRegistrationSchema") is not 1 ||
            registration.GetValue("LauncherInstallScope") as string != scopeName ||
            registration.GetValue("InstallLocation", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string directory ||
            !Path.IsPathFullyQualified(directory))
            return null;

        return directory;
    }

    private static string? ReadText(RegistryKey? key, string? name)
    {
        object? value = key?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return value switch
        {
            null => null,
            string text when key!.GetValueKind(name) == RegistryValueKind.String => text,
            _ => throw new InvalidDataException($"The {name ?? "installation ID"} setting must be REG_SZ.")
        };
    }

    private static uint? ReadDword(RegistryKey? key, string name)
    {
        return key?.GetValue(name) switch
        {
            null => null,
            int number => unchecked((uint)number),
            _ => throw new InvalidDataException($"The {name} setting must be a DWORD.")
        };
    }

    private static DateTimeOffset? ReadRetryAfter(RegistryKey? key)
    {
        return key?.GetValue(RetryAfterValue) switch
        {
            null => null,
            long ticks when ticks >= 0 && ticks <= DateTimeOffset.MaxValue.ToFileTime() =>
                new DateTimeOffset(DateTime.FromFileTimeUtc(ticks)),
            _ => throw new InvalidDataException("The stored retry time must be a valid UTC FILETIME.")
        };
    }

    private static Uri ReadEndpoint(string? url)
    {
        if (string.IsNullOrEmpty(url))
            return DefaultEndpoint;

        const string scheme = "https://";
        if (url.Length > scheme.Length && url.EndsWith('/'))
            url = url[..^1];
        if (!url.StartsWith(scheme, StringComparison.OrdinalIgnoreCase) ||
            !Uri.TryCreate(url, UriKind.Absolute, out Uri? endpoint) || !Protocol.IsHttpsUri(endpoint) ||
            url.AsSpan(scheme.Length).IndexOfAny("/?#@") >= 0)
            throw new InvalidDataException("URLOverride must be an HTTPS origin without credentials, a path, a query, or a fragment.");
        return endpoint;
    }
}
