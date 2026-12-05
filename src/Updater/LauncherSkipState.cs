// Shared Updater Client (Launcher recovery) - src/Updater/LauncherSkipState.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.Collections.Frozen;
using System.ComponentModel;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace SharedUpdater;

internal enum LauncherSkipReadStatus { Ready, NoRegistration, Unreadable }

internal sealed record LauncherSkipSnapshot(
    LauncherSkipReadStatus Status, LauncherRegisteredTarget? Target, IReadOnlySet<string> Builds);

internal static class LauncherSkipState
{
    private const string StateKey = @"Software\Długosz\Updater\launcher\SkippedBuilds";

    internal static LauncherSkipSnapshot Read(InstallScope scope) =>
        Read(scope, LauncherUpdateReceiptReader.ReadRegisteredTarget, () =>
        {
            using var user = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            return user.OpenSubKey(StateKey);
        });

    internal static LauncherSkipSnapshot Read(InstallScope scope,
        Func<InstallScope, LauncherRegisteredTarget?> readTarget, Func<RegistryKey?> openState)
    {
        LauncherRegisteredTarget? target = null;
        try
        {
            target = readTarget(scope);
            if (target is null || target.Scope != scope)
                return new(LauncherSkipReadStatus.NoRegistration, null, FrozenSet<string>.Empty);

            using var state = openState();
            return new(LauncherSkipReadStatus.Ready, target, ReadBuilds(state, ValueName(target)));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or
            InvalidDataException or Win32Exception or ArgumentException or NotSupportedException)
        {
            return new(LauncherSkipReadStatus.Unreadable, target, FrozenSet<string>.Empty);
        }
    }

    internal static bool TrySet(LauncherRegisteredTarget expected, Artifact artifact, bool skipped) =>
        artifact.Package == "launcher" && TrySetBuild(expected, artifact.Build, skipped);

    internal static bool TrySetBuild(LauncherRegisteredTarget expected, string build, bool skipped)
    {
        using var gate = WindowsSettings.TryAcquire("launcher-skips");
        if (gate is null)
            throw new IOException("Another Launcher update window is saving its skip preference.");

        return TrySetBuild(expected, build, skipped, LauncherUpdateReceiptReader.ReadRegisteredTarget, create =>
        {
            using var user = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            return create ? user.CreateSubKey(StateKey) : user.OpenSubKey(StateKey, writable: true);
        });
    }

    internal static bool TrySet(LauncherRegisteredTarget expected, Artifact artifact, bool skipped,
        Func<InstallScope, LauncherRegisteredTarget?> readTarget, Func<bool, RegistryKey?> openStateForWrite) =>
        artifact.Package == "launcher" && TrySetBuild(expected, artifact.Build, skipped, readTarget, openStateForWrite);

    internal static bool TrySetBuild(LauncherRegisteredTarget expected, string build, bool skipped,
        Func<InstallScope, LauncherRegisteredTarget?> readTarget, Func<bool, RegistryKey?> openStateForWrite)
    {
        if (!Protocol.IsIdentifier(build) ||
            readTarget(expected.Scope) is not { } current || !expected.IsSameInstallation(current))
            return false;

        using var state = openStateForWrite(skipped);
        if (state is null)
            return !skipped;

        // One value is the entire set for this target. A concurrent Setup can
        // only leave a decision under the old identity if the target changed.
        string name = ValueName(current);
        var builds = ReadBuilds(state, name);
        if (skipped ? builds.Add(build) : builds.Remove(build))
        {
            if (builds.Count == 0)
                state.DeleteValue(name, throwOnMissingValue: false);
            else
                state.SetValue(name, builds.Order(StringComparer.Ordinal).ToArray(), RegistryValueKind.MultiString);
        }
        return true;
    }

    private static HashSet<string> ReadBuilds(RegistryKey? state, string name)
    {
        if (state is null)
            return new(StringComparer.Ordinal);

        var value = state.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (value is null && !state.GetValueNames().Contains(name, StringComparer.OrdinalIgnoreCase))
            return new(StringComparer.Ordinal);

        if (value is not string[] builds || state.GetValueKind(name) != RegistryValueKind.MultiString ||
            builds.Any(build => !Protocol.IsIdentifier(build)))
            throw new InvalidDataException("Saved Launcher skips must contain valid build IDs.");

        var result = new HashSet<string>(builds, StringComparer.Ordinal);
        if (result.Count != builds.Length)
            throw new InvalidDataException("Saved Launcher skips contain a duplicate build ID.");
        return result;
    }

    private static string ValueName(LauncherRegisteredTarget target)
    {
        // Registration already normalized this local path. Hash its identity
        // to keep registry value names short, even for long installation paths.
        string scope = target.Scope == InstallScope.User ? "JustMe" : "AllUsers";
        string identity = $"{scope}\0{target.UserSid}\0{target.Directory.ToUpperInvariant()}";
        return $"{scope}.{Convert.ToHexString(SHA256.HashData(Encoding.Unicode.GetBytes(identity)))}";
    }
}
