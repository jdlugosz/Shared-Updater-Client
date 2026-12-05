// Shared Updater Client (testing) - tests/Updater.Tests/LauncherRevertSelectionTests.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using SharedUpdater;

internal static class LauncherRevertSelectionTests
{
    internal static void CheckSelection()
    {
        const string current = "1.1.0.34";
        const string previous = "1.1.0.33";
        var installed = new SuiteRegistration("launcher", current, "launcher-development-1-1-0-34");
        var origin = new Uri("https://example.invalid/");
        var archived = new Artifact(new Uri(origin, "id/launcher-33"), "Launcher", "launcher", "installer",
            "launcher-development-1-1-0-33", previous, "windows-x64", origin, new Uri(origin, "Launcher.zip"),
            "application/zip", 128, new byte[32], [], []);
        var siblingArtifacts = new[]
        {
            archived with { Package = "launcher-examples" },
            archived with { Kind = "download" },
            archived with { Platform = "windows-arm64" },
            archived with { Platform = "any" },
            archived with { Version = "1.1.0.32" },
            archived with { Version = current }
        };

        AtomFeed Feed(params Artifact[] artifacts) => new("launcher", "test", artifacts);
        Check(PackageBrowser.FindRevertArtifact(Feed([archived, .. siblingArtifacts]), installed, previous) == (archived, false),
            "Select the exact previous version for the installed Launcher platform.");
        Check(PackageBrowser.FindRevertArtifact(Feed(siblingArtifacts), installed, previous) == (null, false),
            "Unrelated packages, another platform, and a nearby version cannot substitute.");
        var newer = archived with { Build = "launcher-development-1-1-0-34", Version = current, Sha256 = Enumerable.Repeat((byte)1, 32).ToArray() };
        Check(PackageBrowser.FindRevertArtifact(Feed(newer), installed, current) == (null, false),
            "The active version cannot be offered as the previous build.");
        Check(PackageBrowser.FindRevertArtifact(Feed(newer), installed with { Version = previous }, current) == (newer, false),
            "Reverting a downgrade can select the numerically newer previous build.");
        var duplicate = archived with { Build = "another-build", Version = "1.1.0.033" };
        Check(PackageBrowser.FindRevertArtifact(Feed(archived, duplicate), installed, previous) == (null, true),
            "Numerically equal versions with distinct build identities require a manual choice.");
        Check(PackageBrowser.FindRevertArtifact(Feed(archived), null, previous) == (null, false),
            "The selection requires an identified Launcher installation.");

        var target = new LauncherRegisteredTarget(InstallScope.Machine, @"C:\Program Files\Długosz\Launcher", "", current);
        var receipt = new LauncherUpdateReceipt(Guid.NewGuid(), DateTimeOffset.UtcNow, new(previous, ""), new(current, ""),
            target, LauncherActiveState.MatchesReceipt,
            new(LauncherArchiveIdentity.FromArtifact(newer), LauncherArchiveIdentity.FromArtifact(archived)));
        Check(LauncherArchiveRestore.FindPair(Feed(newer, archived, duplicate), receipt) == (newer, archived),
            "Match both exact signed archives despite a different build with the same version.");
        Check(LauncherArchiveRestore.FindPair(Feed(newer, duplicate), receipt) is null &&
            LauncherArchiveRestore.FindPair(Feed(archived), receipt) is null &&
            LauncherArchiveRestore.FindPair(Feed(newer, archived, archived), receipt) is null,
            "Missing or ambiguous archive evidence cannot authorize cleanup or archive restore.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
