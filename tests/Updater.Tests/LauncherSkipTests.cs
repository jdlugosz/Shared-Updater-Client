// Shared Updater Client (testing) - tests/Updater.Tests/LauncherSkipTests.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using Microsoft.Win32;
using SharedUpdater;

internal static class LauncherSkipTests
{
    internal static void ChooseUpgrade(Artifact sample)
    {
        var release = sample with { Build = "release-new", Version = "1.4", Tracks = ["release", "development"] };
        var otherBuild = release with { Build = "release-rebuilt" };
        var beta = sample with { Build = "beta-new", Version = "1.3", Tracks = ["beta"] };
        var helper = release with { Package = "launcher-examples" };
        var installed = new SuiteRegistration("launcher", "1.2", null);
        var feed = new AtomFeed("launcher", "test", [release, otherBuild, beta, helper]);
        var skips = new HashSet<string>(StringComparer.Ordinal) { release.Build };

        Require(UpdatePolicy.FindUpgrade(feed, installed, release.Platform, "release", skips) == otherBuild &&
            UpdatePolicy.FindUpgrade(feed, installed, release.Platform, "development", skips) == otherBuild,
            "A skip follows the exact build across tracks and allows a different build of the same version.");
        Require(UpdatePolicy.FindUpgrade(feed, installed, release.Platform, "release") == release &&
            feed.Artifacts.Contains(release), "Callers without skip preferences still see the original candidate.");
        Require(UpdatePolicy.FindUpgrade(feed, installed with { Package = helper.Package }, release.Platform, "release", skips) == helper,
            "A Launcher skip does not affect a different package with the same build ID.");

        skips.Add(otherBuild.Build);
        Require(UpdatePolicy.FindUpgrade(feed, installed, release.Platform, "beta", skips) == beta &&
            UpdatePolicy.FindUpgrade(feed, installed, release.Platform, "release", skips) is null,
            "Beta can fall back to its eligible build and Release can have no eligible upgrade.");
        Require(UpdatePolicy.FindUpgrade(feed, installed with { Version = "1.3" }, release.Platform, "beta", skips) is null,
            "Skipping newer builds cannot trigger reinstall or downgrade.");
    }

    internal static void CheckState(Artifact sample)
    {
        string directory = Path.Combine(Path.GetTempPath(), "Launcher");
        var machine = new LauncherRegisteredTarget(InstallScope.Machine, directory, "", "1.1.0.26");
        var moved = machine with { Directory = directory + "-other" };
        var personal = machine with { Scope = InstallScope.User, UserSid = "S-1-5-21-1-2-3-1001" };
        var otherOwner = personal with { UserSid = "S-1-5-21-1-2-3-1002" };
        var second = sample with { Build = "other-build" };
        string testKey = $@"Software\SharedUpdater.Tests.{Guid.NewGuid():N}";
        using var registry = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        try
        {
            using var state = registry.CreateSubKey(testKey, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryOptions.Volatile);
            LauncherRegisteredTarget? latest = machine;
            InstallScope requested = default;
            int writeOpens = 0;
            LauncherRegisteredTarget? ReadTarget(InstallScope scope)
            {
                requested = scope;
                return latest;
            }
            RegistryKey? OpenState() => registry.OpenSubKey(testKey);
            RegistryKey? OpenForWrite(bool create)
            {
                writeOpens++;
                return registry.OpenSubKey(testKey, writable: true);
            }
            LauncherSkipSnapshot Read(InstallScope scope) => LauncherSkipState.Read(scope, ReadTarget, OpenState);
            bool Set(LauncherRegisteredTarget target, Artifact artifact, bool skip) =>
                LauncherSkipState.TrySet(target, artifact, skip, ReadTarget, OpenForWrite);

            var empty = LauncherSkipState.Read(InstallScope.Machine, ReadTarget, () => null);
            Require(empty.Status == LauncherSkipReadStatus.Ready && empty.Target == machine && empty.Builds.Count == 0,
                "No preferences is a readable empty state.");
            Require(LauncherSkipState.TrySet(machine, sample, false, ReadTarget, create =>
            {
                Require(!create, "Clearing an absent skip does not create state.");
                return null;
            }), "Clearing an absent skip succeeds.");
            var inaccessible = LauncherSkipState.Read(InstallScope.Machine, ReadTarget, () => throw new IOException());
            Require(inaccessible.Status == LauncherSkipReadStatus.Unreadable && inaccessible.Target == machine,
                "Automatic checking can distinguish a settings read failure from no skips.");
            Require(LauncherSkipState.Read(InstallScope.Machine, _ => throw new UnauthorizedAccessException(), OpenState)
                .Status == LauncherSkipReadStatus.Unreadable, "An unreadable registration is different from an absent registration.");
            latest = null;
            Require(Read(InstallScope.Machine).Status == LauncherSkipReadStatus.NoRegistration && !Set(machine, sample, true),
                "A missing registration disables scoped decisions.");
            latest = moved;
            Require(!Set(machine, sample, true) && requested == InstallScope.Machine, "A stale target is re-read in its exact scope.");
            latest = otherOwner;
            Require(!Set(personal, sample, true) && requested == InstallScope.User, "A stale personal owner cannot write.");
            Require(Read(InstallScope.Machine).Status == LauncherSkipReadStatus.NoRegistration && !Set(machine, sample, true),
                "The registration must be from the requested scope.");
            latest = machine;
            Require(!Set(machine, sample with { Package = "launcher-examples" }, true) &&
                !Set(machine, sample with { Build = "invalid build" }, true) && writeOpens == 0,
                "Only validated Launcher build IDs reach writable storage.");

            Require(Set(machine, sample, true), "A valid scoped skip is saved.");
            string machineValue = state.GetValueNames().Single();
            Require(state.GetValueKind(machineValue) == RegistryValueKind.MultiString &&
                Read(InstallScope.Machine).Builds.SetEquals([sample.Build]), "A fresh read loads the exact skipped build.");
            latest = machine with { Directory = directory.ToUpperInvariant(), DisplayVersion = "1.1.0.27" };
            Require(Read(InstallScope.Machine).Builds.Contains(sample.Build) && Set(machine, second, true) &&
                Read(InstallScope.Machine).Builds.SetEquals([sample.Build, second.Build]),
                "Path case and an installed version change preserve the installation's skips.");

            latest = moved;
            Require(Read(InstallScope.Machine).Builds.Count == 0 && Set(moved, second, true),
                "A different path has its own preferences.");
            latest = personal;
            Require(Read(InstallScope.User).Builds.Count == 0 && Set(personal, second, true),
                "Personal and all-users installations are independent.");
            latest = otherOwner;
            Require(Read(InstallScope.User).Builds.Count == 0, "Another registration owner cannot inherit a skip.");
            latest = machine;
            Require(Read(InstallScope.Machine).Builds.SetEquals([sample.Build, second.Build]) &&
                LauncherSkipState.Read(InstallScope.Machine, ReadTarget, () => null).Builds.Count == 0,
                "Other installations and accounts leave the existing account's values intact.");
            Require(Set(machine, sample with { Tracks = ["beta"] }, false) && Set(machine, second, false) &&
                Read(InstallScope.Machine).Builds.Count == 0 && !state.GetValueNames().Contains(machineValue),
                "Clearing by build ID works across tracks and removes the empty stored set.");

            state.SetValue(machineValue, sample.Build, RegistryValueKind.String);
            Require(Read(InstallScope.Machine).Status == LauncherSkipReadStatus.Unreadable,
                "The wrong registry type fails closed.");
            state.SetValue(machineValue, new[] { "invalid build" }, RegistryValueKind.MultiString);
            Require(Read(InstallScope.Machine).Status == LauncherSkipReadStatus.Unreadable,
                "Invalid stored IDs fail closed.");
            state.SetValue(machineValue, new[] { sample.Build, sample.Build }, RegistryValueKind.MultiString);
            Require(Read(InstallScope.Machine).Status == LauncherSkipReadStatus.Unreadable,
                "Duplicate stored IDs are reported as unreadable.");
        }
        finally
        {
            registry.DeleteSubKeyTree(testKey, throwOnMissingSubKey: false);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
