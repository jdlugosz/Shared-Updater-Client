using Microsoft.Win32;

namespace SharedUpdater;

internal enum InstallScope { User, Machine }

internal sealed record SuiteRegistration(string Package, string Version, string Build);

internal sealed record SuiteSettings(
    InstallScope Scope,
    Uri Endpoint,
    uint CadenceDays,
    string Track,
    uint? LastSuccessfulAutomaticCheckDay,
    DateTimeOffset? AutomaticRetryAfterUtc,
    SuiteRegistration? Registration);

internal static class WindowsSettings
{
    private const string UpdaterKey = @"Software\Długosz\Updater";
    private const string LastSuccessValue = "LastSuccessfulAutomaticCheckDay";
    private const string RetryAfterValue = "AutomaticRetryAfterUtc";
    private static readonly Uri DefaultEndpoint = new("https://updates.dlugosz.enterprises/");

    public static SuiteSettings Read(string suite, InstallScope? explicitScope = null)
    {
        suite = CanonicalSuite(suite);
        var scope = explicitScope ?? InstallScope.User;
        var registration = ReadRegistration(scope, suite);
        if (registration is null && explicitScope is null)
        {
            registration = ReadRegistration(InstallScope.Machine, suite);
            if (registration is not null)
                scope = InstallScope.Machine;
        }

        using var user = OpenUpdaterKey(InstallScope.User);
        using var state = user?.OpenSubKey(suite);
        string? url = ReadText(state, "URLOverride") ?? ReadText(user, "URLOverride");
        uint cadence = ReadDword(state, "CadenceDays") ?? ReadDword(user, "CadenceDays") ?? 30;
        string track = ReadText(state, "Track") ?? ReadText(user, "Track") ?? "current";
        if (!Protocol.IsIdentifier(track))
            throw new InvalidDataException("The Track setting must be a canonical track identifier.");
        return new SuiteSettings(scope, ReadEndpoint(url), cadence, track,
            ReadDword(state, LastSuccessValue), ReadRetryAfter(state), registration);
    }

    public static Guid GetInstallationId(InstallScope scope)
    {
        using var user = OpenUpdaterKey(InstallScope.User);
        uint anonymous = ReadDword(user, "Anonymous") ?? 0;
        if (anonymous == 1)
            return Guid.Empty;
        if (anonymous != 0)
            throw new InvalidDataException("The Anonymous setting must be 0 or 1.");

        using var machine = scope == InstallScope.Machine ? OpenUpdaterKey(InstallScope.Machine) : null;
        string? text = ReadText(scope == InstallScope.Machine ? machine : user, null);
        if (text is null)
            return Guid.Empty;
        if (Guid.TryParseExact(text, "D", out Guid id))
        {
            // The wire protocol accepts the Nil ID and RFC variant UUIDv4 values.
            if (id == Guid.Empty || (id.Version == 4 && (id.ToByteArray()[8] & 0xc0) == 0x80))
                return id;
        }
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
            return null;

        string? package = ReadText(registration, "Package");
        string? version = ReadText(registration, "Version");
        string? build = ReadText(registration, "Build");
        if (package is null || !Protocol.IsIdentifier(package) || string.IsNullOrWhiteSpace(version) ||
            build is null || !Protocol.IsIdentifier(build))
            throw new InvalidDataException("The suite registration requires valid Package and Build identifiers and a Version.");
        return new SuiteRegistration(package, version, build);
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
