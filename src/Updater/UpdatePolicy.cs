// Shared Updater Client (Update checks) - src/Updater/UpdatePolicy.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;

namespace SharedUpdater;

internal static class UpdatePolicy
{
    internal const string ReleaseTrack = "release";
    internal const string ScopedUpdaterSetupCapability = "scoped-updater-setup";
    private const string BetaTrack = "beta";
    private const string DevelopmentTrack = "development";
    internal const string UpdaterPackage = "shared-updater";
    private const int MaximumUpdaterSetupBytes = 64 * 1024 * 1024;

    internal static uint DefaultCadenceDays(string? track) => (track ?? ReleaseTrack) switch
    {
        ReleaseTrack => 30,
        BetaTrack => 7,
        _ => 1,
    };

    internal static uint CheckDay(DateTimeOffset now) =>
        (uint)(now.ToFileTime() / TimeSpan.TicksPerDay);

    internal static DateTimeOffset AutomaticRetryTime(DateTimeOffset now, DateTimeOffset? retryAfter)
    {
        var earliest = now.AddHours(1);
        if (retryAfter is not DateTimeOffset requested || requested <= earliest)
            return earliest;

        var latest = now.AddDays(1);
        return requested < latest ? requested : latest;
    }

    internal static bool IsDue(uint cadence, uint? lastSuccessDay, DateTimeOffset? retryAfter, DateTimeOffset now)
    {
        if (cadence == 0 || (retryAfter > now && retryAfter <= now.AddDays(1)))
            return false;

        var today = CheckDay(now);
        return lastSuccessDay is not uint day || day > today || today - day >= cadence;
    }

    internal static string NativePlatform => RuntimeInformation.OSArchitecture switch
    {
        Architecture.X86 => "windows-x86",
        Architecture.X64 => "windows-x64",
        Architecture.Arm64 => "windows-arm64",
        _ => "any",
    };

    internal static string? RunningUpdaterVersion =>
        typeof(UpdatePolicy).Assembly.GetCustomAttribute<AssemblyFileVersionAttribute>()?.Version;

    internal static Artifact? FindUpdaterUpgrade(AtomFeed feed, string? runningVersion, string platform) =>
        FindPreferredUpdaterSetup(feed, artifact => SupportsUpdaterSetup(artifact, runningVersion, platform) &&
            (artifact.Requirements.Count == 0 || RequiresScopedUpdaterSetup(artifact)));

    internal static Artifact? FindAutomaticUpdaterUpgrade(AtomFeed feed, string? runningVersion, string platform) =>
        FindPreferredUpdaterSetup(feed, artifact => CanInstallUpdater(artifact, runningVersion, platform));

    private static Artifact? FindPreferredUpdaterSetup(AtomFeed feed, Func<Artifact, bool> eligible) =>
        feed.Artifacts.Where(eligible)
            .OrderByDescending(artifact => artifact.Tracks.Contains(DevelopmentTrack, StringComparer.Ordinal))
            .FirstOrDefault();

    internal static bool CanInstallUpdater(Artifact artifact, string? runningVersion, string platform) =>
        RequiresScopedUpdaterSetup(artifact) && SupportsUpdaterSetup(artifact, runningVersion, platform);

    internal static bool IsVisibleInBrowser(Artifact artifact, bool showUpdaterArtifacts) =>
        showUpdaterArtifacts || artifact.Package != UpdaterPackage;

    private static bool RequiresScopedUpdaterSetup(Artifact artifact) =>
        artifact.Requirements.Count == 1 && artifact.Requirements[0] == ScopedUpdaterSetupCapability;

    private static bool SupportsUpdaterSetup(Artifact artifact, string? runningVersion, string platform) =>
        artifact.Package == UpdaterPackage && artifact.Kind == "installer" &&
        platform == "windows-x64" && artifact.Platform == platform &&
        (artifact.Tracks.Contains(DevelopmentTrack, StringComparer.Ordinal) || artifact.Tracks.Contains(ReleaseTrack, StringComparer.Ordinal)) &&
        artifact.Size is > 0 and <= MaximumUpdaterSetupBytes &&
        artifact.MediaType is "application/octet-stream" or "application/vnd.microsoft.portable-executable" &&
        Protocol.IsHttpsUri(artifact.DownloadUri) &&
        artifact.DownloadUri.AbsolutePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
        TryReadNumericVersion(artifact.Version, out var availableVersion) &&
        TryReadNumericVersion(runningVersion, out var installedVersion) && availableVersion > installedVersion;

    private static IEnumerable<string> TracksInFeed(AtomFeed feed, SuiteRegistration? installed)
    {
        var package = installed?.Package ?? feed.Suite;
        return feed.Artifacts.Where(artifact => artifact.Package == package)
            .SelectMany(artifact => artifact.Tracks);
    }

    internal static string[] RememberTracks(AtomFeed feed, SuiteRegistration? installed, string[] knownTracks) =>
        [.. TracksInFeed(feed, installed).Concat(knownTracks).Where(IsPersistentTrack)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    internal static string[] SelectableTracks(AtomFeed feed, SuiteRegistration? installed, string[] knownTracks, string? savedTrack)
    {
        var choices = TracksInFeed(feed, installed).Concat(knownTracks.Where(IsPersistentTrack));
        if (savedTrack is not null && IsPersistentTrack(savedTrack))
            choices = choices.Append(savedTrack);
        return [.. choices.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    private static bool IsPersistentTrack(string label) => !label.EndsWith('*');

    internal static bool IsInstalled(Artifact artifact, SuiteRegistration? installed, string platform)
    {
        if (installed is null || artifact.Package != installed.Package ||
            (artifact.Platform != platform && artifact.Platform != "any"))
            return false;

        if (installed.Build is string build)
            return artifact.Build == build;

        return artifact.Version == installed.Version ||
            (TryReadNumericVersion(artifact.Version, out var artifactVersion) &&
             TryReadNumericVersion(installed.Version, out var installedVersion) && artifactVersion == installedVersion);
    }

    internal static bool IsOlder(Artifact artifact, SuiteRegistration? installed, string platform) =>
        installed is not null && artifact.Package == installed.Package &&
        (artifact.Platform == platform || artifact.Platform == "any") &&
        TryReadNumericVersion(artifact.Version, out var offered) &&
        TryReadNumericVersion(installed.Version, out var current) && offered < current;

    internal static Artifact? FindUpgrade(AtomFeed feed, SuiteRegistration? installed, string platform, string? track,
        IReadOnlySet<string>? skippedLauncherBuilds = null)
    {
        if (installed is null || !TryReadNumericVersion(installed.Version, out var installedVersion))
            return null;

        var onPackage = feed.Artifacts.Where(artifact => artifact.Package == installed.Package);
        if (installed.Package == "launcher" && skippedLauncherBuilds is not null)
            onPackage = onPackage.Where(artifact => !skippedLauncherBuilds.Contains(artifact.Build));
        var candidate = FindOnTrack(track ?? ReleaseTrack, out var candidateVersion);
        if (track == BetaTrack && FindOnTrack(ReleaseTrack, out var releaseVersion) is { } release &&
            (candidate is null || releaseVersion > candidateVersion))
            return release;

        return candidate;

        Artifact? FindOnTrack(string label, out Version? availableVersion)
        {
            availableVersion = null;
            var onTrack = onPackage.Where(artifact => artifact.Tracks.Contains(label, StringComparer.Ordinal));
            var artifact = onTrack.FirstOrDefault(artifact => artifact.Platform == platform) ??
                onTrack.FirstOrDefault(artifact => artifact.Platform == "any");
            if (artifact is null || artifact.Build == installed.Build ||
                (artifact.Requirements.Count != 0 && !ProductInstaller.Supports(feed.Suite, artifact)) ||
                !TryReadNumericVersion(artifact.Version, out availableVersion) || availableVersion <= installedVersion)
                return null;

            return artifact;
        }
    }

    internal static bool TryReadNumericVersion(string? text, [NotNullWhen(true)] out Version? version)
    {
        version = null;
        if (text is null)
            return false;

        var parts = text.Split('.');
        if (parts.Length > 4)
            return false;

        Span<int> components = stackalloc int[4];
        components.Clear();
        for (var index = 0; index < parts.Length; index++)
        {
            if (!int.TryParse(parts[index], NumberStyles.None, CultureInfo.InvariantCulture, out components[index]))
                return false;
        }

        version = new Version(components[0], components[1], components[2], components[3]);
        return true;
    }
}
