// Shared Updater Client (Windows settings) - src/Updater/WindowsSettings.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.Diagnostics;
using System.Security;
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
    private static readonly Uri DefaultEndpoint = new("https://updates.dlugosz.enterprises/");

    public static SuiteSettings Read(string suite, InstallScope? explicitScope = null)
    {
        suite = CanonicalSuite(suite);
        var registration = ReadRegistration(explicitScope ?? InstallScope.User, suite);
        if (registration is null && explicitScope is null)
            registration = ReadRegistration(InstallScope.Machine, suite);

        using var user = OpenUpdaterKey(InstallScope.User);
        using var state = user?.OpenSubKey(suite);
        string? url = ReadText(state, "URLOverride") ?? ReadText(user, "URLOverride");
        string? track = ReadText(state, "Track") ?? ReadText(user, "Track");
        uint cadence = ReadCadenceDays(state, user, track);
        string[] knownTracks = state?.GetValue("KnownTracks") is string[] savedLabels
            ? [.. savedLabels.Where(Protocol.IsTrackLabel)] : [];
        return new SuiteSettings(ReadEndpoint(url), cadence, track, knownTracks,
            ReadDword(state, LastSuccessValue), ReadRetryAfter(state), registration);
    }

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

    public static void RecordAutomaticSuccess(string suite, uint day)
    {
        using var state = CreateStateKey(suite);
        state.SetValue(LastSuccessValue, unchecked((int)day), RegistryValueKind.DWord);
        state.DeleteValue(RetryAfterValue, throwOnMissingValue: false);
    }

    public static void RecordAutomaticRetry(string suite, DateTimeOffset when)
    {
        using var state = CreateStateKey(suite);
        state.SetValue(RetryAfterValue, when.ToFileTime(), RegistryValueKind.QWord);
    }

    public static void RecordKnownTracks(string suite, string[] tracks)
    {
        using var state = CreateStateKey(suite);
        state.SetValue("KnownTracks", tracks, RegistryValueKind.MultiString);
    }

    public static void RecordTrack(string suite, string track)
    {
        if (!Protocol.IsTrackLabel(track))
            throw new InvalidDataException("The Track setting must be a valid track label.");

        using var state = CreateStateKey(suite);
        state.SetValue("Track", track, RegistryValueKind.String);
    }

    internal static uint ReadCadenceDays(string suite, string? track)
    {
        suite = CanonicalSuite(suite);
        using var user = OpenUpdaterKey(InstallScope.User);
        using var state = user?.OpenSubKey(suite);
        return ReadCadenceDays(state, user, track);
    }

    internal static void RecordCadenceDays(string suite, string? track, uint days)
    {
        string value = TrackCadenceValue(track);
        using var state = CreateStateKey(suite);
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

    public static IDisposable? TryAcquire(string suite)
    {
        suite = CanonicalSuite(suite);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (local.Length == 0)
            throw new InvalidDataException("The current user has no local application data folder.");

        string directory = Path.Combine(local, "Długosz", "Updater", "Locks");
        Directory.CreateDirectory(directory);
        // Keep the file in place so every process coordinates through the same path.
        try
        {
            return new FileStream(Path.Combine(directory, $"suite-{suite}.lock"),
                FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException exception) when ((exception.HResult & 0xffff) is 32 or 33)
        {
            return null;
        }
    }

    private static string CanonicalSuite(string suite)
    {
        ArgumentNullException.ThrowIfNull(suite);
        string canonical = suite.ToLowerInvariant();
        if (suite.Any(c => !char.IsAscii(c)) || !Protocol.IsIdentifier(canonical, suite: true))
            throw new ArgumentException("The Application Suite name is invalid.", nameof(suite));
        return canonical;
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

    private static RegistryKey CreateStateKey(string suite)
    {
        suite = CanonicalSuite(suite);
        using var root = OpenBaseKey(InstallScope.User);
        return root.CreateSubKey($@"{UpdaterKey}\{suite}");
    }

    private static SuiteRegistration? ReadRegistration(InstallScope scope, string suite)
    {
        using var root = OpenBaseKey(scope);
        using var registration = root.OpenSubKey($@"{UpdaterKey}\Suites\{suite}");
        if (registration is null)
            return suite == "launcher" ? ReadLauncherRegistration(root, scope) : null;

        string? package = ReadText(registration, "Package");
        string? version = ReadText(registration, "Version");
        string? build = ReadText(registration, "Build");
        if (package is null || !Protocol.IsIdentifier(package) || string.IsNullOrWhiteSpace(version) ||
            build is null || !Protocol.IsIdentifier(build))
            throw new InvalidDataException("The suite registration requires valid Package and Build identifiers and a Version.");
        string? artwork = suite == "launcher" && ReadLauncherInstallationDirectory(root, scope) is { } directory
            ? Path.Combine(directory, "Launcher.exe") : null;
        return new SuiteRegistration(package, version, build, artwork);
    }

    private static SuiteRegistration? ReadLauncherRegistration(RegistryKey root, InstallScope scope)
    {
        string? directory = ReadLauncherInstallationDirectory(root, scope);
        if (directory is null)
            return null;

        // The active executable may have changed since Programs and Features was registered.
        try
        {
            string executable = Path.Combine(directory, "Launcher.exe");
            var version = FileVersionInfo.GetVersionInfo(executable);
            if (version.InternalName != "Launcher" || version.FileVersion is null)
                return null;
            string number = new Version(version.FileMajorPart, version.FileMinorPart,
                version.FileBuildPart, version.FilePrivatePart).ToString();
            return new SuiteRegistration("launcher", number, null, executable);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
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
