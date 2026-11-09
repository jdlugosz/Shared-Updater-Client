using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;

namespace SharedUpdater;

internal static class UpdatePolicy
{
    internal const string CurrentTrack = "current";
    private const string BetaTrack = "beta";
    private const string UpdaterPackage = "shared-updater";

    internal static uint CheckDay(DateTimeOffset now) =>
        (uint)(now.ToFileTime() / TimeSpan.TicksPerDay);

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
        runningVersion is null ? null :
            FindUpgrade(feed, new SuiteRegistration(UpdaterPackage, runningVersion, null), platform, CurrentTrack);

    internal static string[] KnownTracks(AtomFeed feed, SuiteRegistration? installed)
    {
        var package = installed?.Package ?? feed.Suite;
        return feed.Artifacts.Where(artifact => artifact.Package == package)
            .SelectMany(artifact => artifact.Tracks)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    internal static string[] SelectableTracks(AtomFeed feed, SuiteRegistration? installed, string selectedTrack) =>
        [.. KnownTracks(feed, installed).Append(CurrentTrack).Append(selectedTrack)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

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

    internal static Artifact? FindUpgrade(AtomFeed feed, SuiteRegistration? installed, string platform, string track)
    {
        if (installed is null || !TryReadNumericVersion(installed.Version, out var installedVersion))
            return null;

        var onPackage = feed.Artifacts.Where(artifact => artifact.Package == installed.Package);
        var candidate = FindOnTrack(track, out var candidateVersion);
        if (track == BetaTrack && FindOnTrack(CurrentTrack, out var releaseVersion) is { } release &&
            (candidate is null || releaseVersion > candidateVersion))
            return release;

        return candidate;

        Artifact? FindOnTrack(string label, out Version? availableVersion)
        {
            availableVersion = null;
            var onTrack = onPackage.Where(artifact => artifact.Tracks.Contains(label, StringComparer.Ordinal));
            var artifact = onTrack.FirstOrDefault(artifact => artifact.Platform == platform) ??
                onTrack.FirstOrDefault(artifact => artifact.Platform == "any");
            if (artifact is null || artifact.Build == installed.Build || artifact.Requirements.Count != 0 ||
                !TryReadNumericVersion(artifact.Version, out availableVersion) || availableVersion <= installedVersion)
                return null;

            return artifact;
        }
    }

    private static bool TryReadNumericVersion(string text, out Version? version)
    {
        version = null;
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
