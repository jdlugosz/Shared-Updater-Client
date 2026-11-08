using System.Globalization;
using System.Runtime.InteropServices;

namespace SharedUpdater;

internal static class UpdatePolicy
{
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

    internal static string[] KnownTracks(AtomFeed feed, SuiteRegistration? installed)
    {
        var package = installed?.Package ?? feed.Suite;
        return feed.Artifacts.Where(artifact => artifact.Package == package)
            .SelectMany(artifact => artifact.Tracks)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    internal static Artifact? FindUpgrade(AtomFeed feed, SuiteRegistration? installed, string platform, string track)
    {
        if (installed is null || !TryReadNumericVersion(installed.Version, out var installedVersion))
            return null;

        var onTrack = feed.Artifacts.Where(artifact => artifact.Package == installed.Package &&
            artifact.Tracks.Contains(track, StringComparer.Ordinal));
        var candidate = onTrack.FirstOrDefault(artifact => artifact.Platform == platform) ??
            onTrack.FirstOrDefault(artifact => artifact.Platform == "any");

        if (candidate is null || candidate.Build == installed.Build || candidate.Requirements.Count != 0 ||
            !TryReadNumericVersion(candidate.Version, out var availableVersion) || availableVersion <= installedVersion)
            return null;

        return candidate;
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
