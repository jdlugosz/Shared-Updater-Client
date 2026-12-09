// Shared Updater Client (testing) - tests/Updater.Tests/Program.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.Drawing;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Win32;
using SharedUpdater;

if (args is ["--update-ready", _, "--update-error", _, _])
    return LauncherStartupTests.RunChild(args);

var cases = new (string Name, Func<Task> Run)[]
{
    ("Launcher startup plans bind scope and preserve exact restart arguments", () => RunSync(LauncherStartupTests.VerifyPlan)),
    ("The startup watchdog distinguishes readiness, settings, early exit, and slow startup", () => RunSync(LauncherStartupTests.VerifyProcess)),
    ("Edit uses registered Notepad++ with the reported cursor position or opens Windows Notepad", () => RunSync(LauncherStartupTests.VerifyEditor)),
    ("Launcher Revert only selects a unique previous package", () => RunSync(LauncherRevertSelectionTests.CheckSelection)),
    ("Atom fixture and optional extensions", () => RunSync(ReadFeed)),
    ("Updater titles use the short product name when it is available", () => RunSync(CheckUpdaterWindowTitles)),
    ("Atom rejects malformed or ambiguous feeds", () => RunSync(RejectInvalidFeeds)),
    ("Upgrade selection uses package, track, platform, and numeric version", () => RunSync(ChooseUpgrade)),
    ("Launcher build skips affect automatic selection only", () => RunSync(() => LauncherSkipTests.ChooseUpgrade(Parse(FeedFixture()).Artifacts.Single()))),
    ("Launcher build skips persist for the exact registered installation", () => RunSync(() => LauncherSkipTests.CheckState(Parse(FeedFixture()).Artifacts.Single()))),
    ("Verified Launcher Setup binds its catalog build only to the exact receipt", () => RunSync(LauncherRollbackEvidenceTests.VerifyBuildBinding)),
    ("Elevated Launcher quick rollback requires protected maintenance paths", () => RunSync(LauncherRollbackEvidenceTests.VerifyMachineTrust)),
    ("Automatic Launcher upgrades go straight to Setup when supported", () => RunSync(ChooseUpdatePresentation)),
    ("Beta also follows newer releases without changing catalog labels", () => RunSync(ChooseBetaUpgrade)),
    ("Updater builds use the running version and prefer Development before Release", () => RunSync(ChooseUpdaterUpgrade)),
    ("All-users Updater Setup stays interactive before elevation", () => RunSync(CheckUpdaterSetupCommand)),
    ("Updater Setup recognizes either configured signer pin", () => RunSync(UpdaterSetupSignatureTests.CheckPublisherPins)),
    ("The browser toggles Updater Client entries and keeps application downloads", () => RunSync(FilterUpdaterArtifacts)),
    ("Installed rows honor the package, platform, and known build", () => RunSync(MatchInstalled)),
    ("Durable tracks are remembered and ephemeral tracks are only shown while offered", () => RunSync(CollectTracks)),
    ("Only manual checks can supply a browser anchor", () => RunSync(CheckArguments)),
    ("Recovery is an independent, optionally scoped Launcher command", () => RunSync(CheckRecoveryArguments)),
    ("Review status and reminder commands require an explicit Launcher scope", () => RunSync(CheckReviewArguments)),
    ("Launcher recovery checks the registration scope, directory, and owner", () => RunSync(CheckRecoveryRegistration)),
    ("Launcher recovery validates the installer receipt and active executable", () => RunSync(CheckRecoveryReceipt)),
    ("Launcher retains the current installer ZIP and its actual predecessor", () => RunSync(CheckLauncherArchiveCache)),
    ("Quick rollback requires exact companion and executable evidence before and after maintenance", () => RunSync(LauncherQuickRollbackTests.CheckEvidence)),
    ("Launcher recovery keeps only the verified transaction for this Windows account", () => RunSync(CheckRecoveryReview)),
    ("Review reminders follow the exact receipt and use a 24-hour deadline", () => RunSync(CheckReviewReminder)),
    ("Launcher review follows verified Setup, returns from the catalog, and yields to Updater Setup", () => RunSync(CheckRecoveryCatalogFlow)),
    ("Standalone Launcher recovery browses only by request and reopens offline diagnostics", () => RunSync(CheckStandaloneRecoveryCatalog)),
    ("Package browser fits beside About within the work area", () => RunSync(CheckPlacement)),
    ("Package browser restores wholly inside the current monitor work area", () => RunSync(CheckRestoredPlacement)),
    ("Cadence uses UTC days and recovers after clock rollback", () => RunSync(CheckCadence)),
    ("Publisher settings migrate once and preserve scope and mirror precedence", () => RunSync(PublisherSettingsTests.VerifyMigration)),
    ("Automatic retry waits at least one hour and honors a bounded server delay", () => RunSync(CheckRetryDelay)),
    ("HTTP check-in, no-store, and Retry-After", CheckTransportAsync),
    ("Maintainer catalog is isolated from application offers", CheckMaintainerCatalogAsync),
    ("Feed checks report communication failures and can recover", RetryFeedAsync),
    ("Installation IDs preserve tagged and externally assigned UUIDs", CheckInstallationIdsAsync),
    ("The machine installation ID takes precedence over the user ID", () => RunSync(CheckInstallationIdPrecedence)),
    ("HTTP response size and content type bounds", RejectInvalidHttpAsync),
    ("Verified download preserves Windows Internet origin", VerifyDownloadAsync),
    ("Verified download history matches the exact artifact bytes across sessions", () => RunSync(CheckDownloadHistory)),
    ("Install authenticates and extracts a Launcher ZIP", VerifyInstallerArchiveAsync),
    ("Launcher package identity selects the pinned executable independently of the catalog version", () => RunSync(CheckNumberedLauncherPackage)),
    ("Launcher archives accept either pinned signer regardless of track", VerifyArchiveSignersAsync),
    ("An opted-in product uses its own scoped installer and archive layout", VerifyScopedProductArchiveAsync),
    ("Product Setup passes scope and exit status without allocating a console", VerifyInstallerConsoleAsync),
    ("Installer extraction rejects unsafe entries", RejectUnsafeInstallerArchiveAsync),
    ("Unverified downloads leave no files", RejectInvalidDownloadsAsync),
    ("Canceled download removes the partial file", CancelDownloadAsync),
    ("Downloads preserve an existing file", PreserveExistingFileAsync)
};

var failures = 0;
foreach (var (name, run) in cases)
{
    try
    {
        await run();
        Console.WriteLine($"PASS {name}");
    }
    catch (Exception error)
    {
        failures++;
        Console.Error.WriteLine($"FAIL {name}\n{error}");
    }
}
Console.WriteLine($"{cases.Length - failures}/{cases.Length} passed");
return failures == 0 ? 0 : 1;

static Task RunSync(Action action)
{
    action();
    return Task.CompletedTask;
}

static void CheckUpdaterSetupCommand()
{
    const string setup = "SharedUpdaterClient-Setup.exe";
    foreach (bool manual in new[] { false, true })
    {
        var machine = UpdaterSelfInstall.SetupCommand(setup, InstallScope.Machine, manual);
        Require(machine.FileName == setup && machine.ArgumentList.SequenceEqual(["/norestart", "UpdaterUpgradeScope=PerMachine"]),
            "All-users Setup must show its interactive confirmation and retain machine scope.");
    }

    var automaticUser = UpdaterSelfInstall.SetupCommand(setup, InstallScope.User, manual: false);
    Require(automaticUser.ArgumentList.SequenceEqual(["/passive", "/norestart", "UpdaterUpgradeScope=PerUser"]),
        "Automatic per-user Setup must retain passive mode and user scope.");
    var manualUser = UpdaterSelfInstall.SetupCommand(setup, InstallScope.User, manual: true);
    Require(manualUser.ArgumentList.SequenceEqual(["/norestart", "UpdaterUpgradeScope=PerUser"]),
        "Manual per-user Setup must retain interactive mode and user scope.");

    const string nameVariable = "DLUGOSZ_UPDATER_SOURCE_NAME";
    const string executableVariable = "DLUGOSZ_UPDATER_SOURCE_EXE";
    const string launcherExecutable = @"C:\Program Files\Długosz\Launcher\Launcher.exe";
    var origin = new UpdaterSelfInstall.SetupOrigin(UpdaterSelfInstall.SetupOriginName(SuiteIdentity.Launcher, "Feed title"), launcherExecutable);
    var branded = UpdaterSelfInstall.SetupCommand(setup, InstallScope.Machine, manual: true, origin);
    Require(branded.ArgumentList.SequenceEqual(["/norestart", "UpdaterUpgradeScope=PerMachine"]) &&
        branded.Environment[nameVariable] == "Długosz Launcher" && branded.Environment[executableVariable] == launcherExecutable,
        "Origin branding is passed separately and cannot alter Setup's arguments.");
    Require(manualUser.Environment[nameVariable] is null && manualUser.Environment[executableVariable] is null,
        "The child process cannot inherit stale branding with no origin.");
    Require(UpdaterSelfInstall.SetupOriginName(new(SuiteIdentity.Dlugosz, "theater-clock"), " Theater Clock ") == "Theater Clock" &&
        UpdaterSelfInstall.SetupOriginName(new(SuiteIdentity.Dlugosz, "theater-clock"), "theater-clock") is null &&
        UpdaterSelfInstall.SetupOriginName(new(SuiteIdentity.Dlugosz, "theater-clock"), "[WixBundleName]") is null &&
        UpdaterSelfInstall.SetupOriginName(new(SuiteIdentity.Dlugosz, "theater-clock"), "Theater\u202e Clock") is null &&
        UpdaterSelfInstall.SetupOriginName(new(SuiteIdentity.Dlugosz, "theater-clock"), "Theater\nClock") is null &&
        UpdaterSelfInstall.SetupOriginName(new(SuiteIdentity.Dlugosz, "theater-clock"), new string('A', 81)) is null,
        "Generic source names require a short plain-text title.");
}

static string FeedFixture() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "launcher.atom"));

static AtomFeed Parse(string xml, string suite = "launcher")
{
    using var input = new MemoryStream(Encoding.UTF8.GetBytes(xml));
    return AtomFeed.Parse(input, suite);
}

static void ReadFeed()
{
    var xml = XDocument.Parse(FeedFixture());
    var root = xml.Root!;
    XNamespace atom = "http://www.w3.org/2005/Atom";
    XNamespace extension = "https://example.invalid/launcher/extension";
    root.Add(new XElement(extension + "notes", new XElement(extension + "suite", "unrelated")));
    var entry = root.Element(atom + "entry")!;
    entry.Add(new XElement(extension + "track", "beta"),
        new XElement(entry.GetNamespaceOfPrefix("upd")! + "track", "FredWIP*"));
    var feed = Parse(xml.ToString());
    var artifact = feed.Artifacts.Single();

    Require(feed.Suite == "launcher" && feed.Revision == "example-001", "Feed identity and revision.");
    Require(feed.Title == "Launcher" && artifact.DisplayTitle == "Launcher" &&
        (artifact with { Title = "Launcher for x64 users" }).DisplayTitle == "Launcher for x64 users",
        "Use the suite title and remove only the server's exact version and platform suffix.");
    Require(artifact is { Package: "launcher", Kind: "installer", Build: "example-build-001", Version: "1.0",
        Platform: "windows-x64", MediaType: "application/octet-stream", Size: 1234 }, "Artifact identity and size.");
    Require(artifact.InformationUri.AbsoluteUri == "https://example.invalid/launcher", "Information URL.");
    Require(artifact.DownloadUri.AbsoluteUri == "https://example.invalid/downloads/Launcher.exe", "Enclosure URL.");
    Require(artifact.Sha256.Length == 32 && artifact.Sha256.All(value => value == 0), "Decoded SHA-256 bytes.");
    Require(artifact.Tracks.SequenceEqual(["release", "FredWIP*"]) && artifact.Requirements.Count == 0,
        "Namespaced tracks preserve mixed case and a final ephemeral marker.");
}

static void CheckUpdaterWindowTitles()
{
    var launcher = Parse(FeedFixture()) with { Title = "Długosz Launcher" };
    var unnamed = new AtomFeed("theater-clock", "test", []);
    Require(UpdaterWindowTitle.ForFeed(launcher) == "Launcher Updater" &&
        UpdaterWindowTitle.ForSuite("launcher") == "Launcher Updater", "Launcher uses its short name with or without a feed.");
    Require(UpdaterWindowTitle.ForFeed(unnamed with { Title = "Theater Clock" }) == "Theater Clock Updater",
        "Use the display name supplied by another suite's feed.");
    Require(UpdaterWindowTitle.ForFeed(unnamed) == "Updater" &&
        UpdaterWindowTitle.ForFeed(unnamed with { Title = " " }) == "Updater" &&
        UpdaterWindowTitle.ForSuite(unnamed.Suite) == "Updater", "An absent display name uses the generic title.");
}

static void RejectInvalidFeeds()
{
    var xml = FeedFixture();
    Throws<InvalidDataException>(() => Parse(xml, "windowrecall"));
    Throws<InvalidDataException>(() => Parse(xml.Replace("http://www.w3.org/2005/Atom", "urn:incorrect-atom")));
    Throws<InvalidDataException>(() => Parse(xml.Replace("https://dlugosz.enterprises/ns/updater/1", "urn:incorrect-updater")));
    Throws<InvalidDataException>(() => Parse(xml.Replace("<feed ", "<!DOCTYPE feed [<!ENTITY test 'blocked'>]><feed ")));
    Throws<InvalidDataException>(() => Parse(xml.Replace(new string('0', 64), new string('x', 64))));
    Throws<InvalidDataException>(() => Parse(xml.Replace("https://example.invalid/downloads/", "http://example.invalid/downloads/")));
    foreach (var invalid in new[] { "*", "Fred*WIP", "FredWIP**", "-alpha", "Fred WIP", new string('a', 64) + "*" })
        Throws<InvalidDataException>(() => Parse(xml.Replace("<upd:track>release</upd:track>", $"<upd:track>{invalid}</upd:track>")));
    Throws<InvalidDataException>(() => Parse(xml.Replace("</entry>", "<upd:requires>FredWIP*</upd:requires></entry>")));

    var duplicate = XDocument.Parse(xml);
    var root = duplicate.Root!;
    root.Add(new XElement(root.Element(root.Name.Namespace + "entry")!));
    Throws<InvalidDataException>(() => Parse(duplicate.ToString()));
}

static void ChooseUpgrade()
{
    var entry = Parse(FeedFixture()).Artifacts.Single() with { Version = "1.10", Tracks = ["fix-theme"] };
    var portable = entry with { Platform = "any", Build = "portable", Version = "1.20" };
    var helper = entry with { Package = "helper", Build = "helper-new", Version = "99.0" };
    var beta = entry with { Build = "beta", Version = "100.0", Tracks = ["beta"] };
    var installed = new SuiteRegistration("launcher", "1.2", "installed");
    var feed = new AtomFeed("launcher", "test", [helper, portable, entry]);

    Require(UpdatePolicy.FindUpgrade(feed, installed, "windows-x64", "fix-theme") == entry,
        "An arbitrary publisher track supports normal upgrades and prefers the exact platform.");
    Require(UpdatePolicy.FindUpgrade(feed, installed, "windows-arm64", "fix-theme") == portable, "Any platform is the fallback.");
    Require(UpdatePolicy.FindUpgrade(feed with { Artifacts = [helper, beta] }, installed, "windows-x64", "fix-theme") is null,
        "Other packages and tracks do not qualify.");
    Require(UpdatePolicy.FindUpgrade(feed, installed with { Version = "1.10.0.0" }, "windows-x64", "fix-theme") is null,
        "Versions with omitted zero components compare equal.");
    Require(UpdatePolicy.FindUpgrade(feed, installed with { Version = "1.11" }, "windows-x64", "fix-theme") is null,
        "A lower version does not trigger an upgrade.");
    Require(UpdatePolicy.FindUpgrade(feed, installed with { Build = entry.Build }, "windows-x64", "fix-theme") is null,
        "An already installed build does not trigger an upgrade.");
    Require(UpdatePolicy.FindUpgrade(feed with { Artifacts = [entry with { Requirements = ["unknown-capability"] }] },
        installed, "windows-x64", "fix-theme") is null, "An unknown requirement prevents automatic selection.");
}

static void ChooseBetaUpgrade()
{
    var release = Parse(FeedFixture()).Artifacts.Single() with { Version = "1.10" };
    var beta = release with { Build = "beta", Version = "1.9", Tracks = ["beta"] };
    var development = release with { Build = "development", Version = "2.0", Tracks = ["development"] };
    var archive = release with { Build = "archive", Version = "9.0", Tracks = [] };
    var installed = new SuiteRegistration("launcher", "1.8", null);
    var feed = new AtomFeed("launcher", "test", [archive, development, release, beta]);

    Require(UpdatePolicy.FindUpgrade(feed, installed, "windows-x64", "beta") == release &&
        release.Tracks.SequenceEqual(["release"]), "A newer Release qualifies without adding a Beta label or considering Development.");
    Require(UpdatePolicy.FindUpgrade(feed, installed, "windows-x64", null) == release &&
        UpdatePolicy.FindUpgrade(feed with { Artifacts = [development, beta] }, installed, "windows-x64", null) is null,
        "Without a saved choice, only an offered Release can qualify.");
    Require(UpdatePolicy.FindUpgrade(feed, installed, "windows-x64", "development") == development,
        "Development remains a separate choice.");
    Require(UpdatePolicy.FindUpgrade(feed, installed with { Version = "1.10" }, "windows-x64", "beta") is null,
        "Beta does not downgrade when the Release is already installed.");
    Require(UpdatePolicy.FindUpgrade(feed with { Artifacts = [release, beta with { Version = "1.11" }] },
        installed, "windows-x64", "beta")?.Build == beta.Build, "A newer beta still wins.");
    Require(UpdatePolicy.FindUpgrade(feed with { Artifacts = [release with { Requirements = ["unknown"] }, beta] },
        installed, "windows-x64", "beta") == beta, "Ineligible releases do not hide an eligible Beta.");
    Require(UpdatePolicy.FindUpgrade(feed, installed, "windows-x64", "fix-theme") is null,
        "An unrelated track keeps its publisher assignments.");
}

static void ChooseUpdatePresentation()
{
    var upgrade = Parse(FeedFixture()).Artifacts.Single();
    Require(SharedUpdater.Program.ChooseUpdatePresentation(manual: false, upgrade, canOpenSetup: true) ==
        SharedUpdater.Program.UpdatePresentation.ProductSetup, "A supported automatic upgrade opens interactive Setup directly.");
    Require(SharedUpdater.Program.ChooseUpdatePresentation(manual: true, upgrade, canOpenSetup: true) ==
        SharedUpdater.Program.UpdatePresentation.PackageList, "Manual checks leave the choice in the package list.");
    Require(SharedUpdater.Program.ChooseUpdatePresentation(manual: false, upgrade, canOpenSetup: false) ==
        SharedUpdater.Program.UpdatePresentation.PackageList, "Ineligible automatic handoffs leave the package available for review.");
    Require(SharedUpdater.Program.ChooseUpdatePresentation(manual: false, upgrade: null, canOpenSetup: false) ==
        SharedUpdater.Program.UpdatePresentation.None, "An automatic check with no upgrade stays quiet.");
    Require(SharedUpdater.Program.ChooseUpdatePresentation(manual: true, upgrade: null, canOpenSetup: false) ==
        SharedUpdater.Program.UpdatePresentation.PackageList, "Manual checks always show available packages.");
    Require(SharedUpdater.Program.ChooseUpdatePresentation(manual: false, upgrade, canOpenSetup: true, pendingReview: true) ==
        SharedUpdater.Program.UpdatePresentation.None, "A pending review pauses automatic Launcher Setup.");
    Require(SharedUpdater.Program.ChooseUpdatePresentation(manual: false, upgrade, canOpenSetup: false, pendingReview: true) ==
        SharedUpdater.Program.UpdatePresentation.None, "A pending review also suppresses the automatic package prompt.");
    Require(SharedUpdater.Program.ChooseUpdatePresentation(manual: true, upgrade, canOpenSetup: true, pendingReview: true) ==
        SharedUpdater.Program.UpdatePresentation.PackageList, "More options can open the catalog during a pending review.");
}

static void MatchInstalled()
{
    var artifact = Parse(FeedFixture()).Artifacts.Single();
    var installed = new SuiteRegistration("launcher", "1.0.0.0", null);

    Require(UpdatePolicy.IsInstalled(artifact, installed, "windows-x64"),
        "When build is unknown, omitted zero components match.");
    Require(!UpdatePolicy.IsInstalled(artifact, installed with { Build = "other-build" }, "windows-x64"),
        "An explicit build ID takes precedence over equal version strings.");
    Require(!UpdatePolicy.IsInstalled(artifact, installed with { Package = "other-package" }, "windows-x64") &&
        !UpdatePolicy.IsInstalled(artifact, installed, "windows-arm64"), "Companions and foreign platforms do not match.");
    Require(UpdatePolicy.IsInstalled(artifact with { Platform = "any" }, installed, "windows-arm64"),
        "An any-platform artifact can match.");
    var newer = installed with { Version = "1.0.1" };
    Require(UpdatePolicy.IsOlder(artifact, newer, "windows-x64") &&
        !UpdatePolicy.IsOlder(artifact, newer, "windows-arm64") &&
        !UpdatePolicy.IsOlder(artifact, installed, "windows-x64") &&
        !UpdatePolicy.IsOlder(artifact, newer with { Package = UpdatePolicy.UpdaterPackage }, "windows-x64"),
        "Only an older version for the same package and applicable platform is marked older.");
}

static void ChooseUpdaterUpgrade()
{
    var launcher = Parse(FeedFixture()).Artifacts.Single() with { Build = "launcher-beta", Version = "2.0", Tracks = ["beta"] };
    var development = launcher with { Package = "shared-updater", Build = "updater-development", Version = "1.0.8", Tracks = ["development"] };
    var beta = development with { Build = "updater-beta", Version = "3.0", Tracks = ["beta"] };
    var archive = development with { Build = "updater-archive", Version = "4.0", Tracks = [] };
    var any = development with { Build = "updater-any", Version = "1.0.9", Platform = "any" };
    var feed = new AtomFeed("launcher", "test", [launcher, beta, archive, any, development]);
    var installed = new SuiteRegistration("launcher", "1.0", null);

    Require(Version.TryParse(UpdatePolicy.RunningUpdaterVersion, out _), "The executing assembly supplies a numeric file version.");
    Require(UpdatePolicy.FindUpdaterUpgrade(feed, "1.0.7.0", "windows-x64") == development &&
        UpdatePolicy.FindUpgrade(feed, installed, "windows-x64", "beta") == launcher,
        "Both updates qualify independently while Launcher follows beta.");
    Require(UpdatePolicy.FindUpdaterUpgrade(feed, "1.0.8.0", "windows-x64") is null,
        "The same installed version and the any-platform setup do not qualify.");
    Require(UpdatePolicy.FindUpdaterUpgrade(feed, "1.0.7.0", "windows-arm64") is null,
        "An x64 setup does not qualify on another platform.");
    Require(UpdatePolicy.FindUpdaterUpgrade(feed with { Artifacts = [development with { Requirements = ["unknown"] }] },
        "1.0.7.0", "windows-x64") is null, "An incompatible updater is not highlighted.");
    Require(UpdatePolicy.FindUpdaterUpgrade(feed, null, "windows-x64") is null,
        "Unknown running version does not qualify.");

    var scoped = development with { Version = "1.0.9", Requirements = [UpdatePolicy.ScopedUpdaterSetupCapability] };
    Require(UpdatePolicy.FindAutomaticUpdaterUpgrade(feed, "1.0.7.0", "windows-x64") is null,
        "The older unscoped Setup still appears manually but is never started automatically.");
    var scopedFeed = feed with { Artifacts = [launcher, beta, archive, any, scoped] };
    Require(UpdatePolicy.FindAutomaticUpdaterUpgrade(scopedFeed, "1.0.8.0", "windows-x64") == scoped &&
        UpdatePolicy.FindUpdaterUpgrade(scopedFeed, "1.0.8.0", "windows-x64") == scoped,
        "A compatible scoped Setup qualifies for automatic handoff and manual highlighting.");
    var release = scoped with { Build = "updater-release", Tracks = ["release"], Version = "1.0.10" };
    var bothTracks = scopedFeed with { Artifacts = [release, scoped] };
    Require(UpdatePolicy.FindAutomaticUpdaterUpgrade(bothTracks, "1.0.8.0", "windows-x64") == scoped &&
        UpdatePolicy.FindUpdaterUpgrade(bothTracks, "1.0.8.0", "windows-x64") == scoped,
        "An eligible Development Setup retains its precedence when Release is offered too.");
    Require(UpdatePolicy.FindAutomaticUpdaterUpgrade(bothTracks, "1.0.9.0", "windows-x64") == release &&
        UpdatePolicy.FindUpdaterUpgrade(bothTracks, "1.0.9.0", "windows-x64") == release &&
        UpdatePolicy.CanInstallUpdater(release, "1.0.8.0", "windows-x64"),
        "A newer Release Setup can be installed, and is selected when Development has no eligible upgrade.");
    var releasePatch = release with { Version = "1.2.1.0" };
    var patchFeed = feed with { Artifacts = [releasePatch] };
    Require(UpdatePolicy.FindUpdaterUpgrade(patchFeed, "1.2.0.0", "windows-x64") == releasePatch &&
        UpdatePolicy.FindAutomaticUpdaterUpgrade(patchFeed, "1.2.0.0", "windows-x64") == releasePatch &&
        UpdatePolicy.FindAutomaticUpdaterUpgrade(patchFeed, "1.2.1.0", "windows-x64") is null,
        "A four-part Release patch upgrades the preceding Release without offering itself again.");
    foreach (var unsupported in new[] {
        scoped with { Version = "1.0.8" },
        scoped with { Version = "1.0.9-preview" },
        scoped with { Platform = "any" },
        scoped with { Platform = "windows-arm64" },
        scoped with { Tracks = ["beta"] },
        scoped with { Kind = "documentation" },
        scoped with { Requirements = [UpdatePolicy.ScopedUpdaterSetupCapability, "unknown"] },
        scoped with { MediaType = "application/zip" },
        scoped with { DownloadUri = new Uri("https://example.invalid/setup.msi?name=setup.exe") },
        scoped with { DownloadUri = new Uri("http://example.invalid/setup.exe") },
        scoped with { Size = 0 },
        scoped with { Size = 64 * 1024 * 1024 + 1 },
    })
        Require(!UpdatePolicy.CanInstallUpdater(unsupported, "1.0.8.0", "windows-x64"),
            $"Automatic handoff rejects unsupported metadata: {unsupported}");
}

static void FilterUpdaterArtifacts()
{
    var app = Parse(FeedFixture()).Artifacts.Single() with { Tracks = [] };
    var updater = app with { Package = "shared-updater" };
    var examples = app with { Package = "launcher-examples", Kind = "examples", Platform = "any" };
    foreach (var artifact in new[] { app, examples })
        Require(UpdatePolicy.IsVisibleInBrowser(artifact, showUpdaterArtifacts: false) &&
            UpdatePolicy.IsVisibleInBrowser(artifact, showUpdaterArtifacts: true),
            "Application archives and supplemental downloads stay visible in both states.");

    foreach (var version in new[] { "1.0.7", "1.0.8", "1.0.9", "1.0.9-preview" })
    {
        var artifact = updater with { Version = version };
        Require(!UpdatePolicy.IsVisibleInBrowser(artifact, showUpdaterArtifacts: false) &&
            UpdatePolicy.IsVisibleInBrowser(artifact, showUpdaterArtifacts: true),
            "The Updater Client reveal toggles every published updater version.");
    }
}

static void CheckCadence()
{
    Require(UpdatePolicy.DefaultCadenceDays(null) == 30 && UpdatePolicy.DefaultCadenceDays("release") == 30 &&
        UpdatePolicy.DefaultCadenceDays("beta") == 7 && UpdatePolicy.DefaultCadenceDays("development") == 1 &&
        UpdatePolicy.DefaultCadenceDays("alpha") == 1 && UpdatePolicy.DefaultCadenceDays("FredWIP*") == 1,
        "Release, Beta, and other tracks get the documented defaults.");
    var epoch = new DateTimeOffset(1601, 1, 2, 1, 0, 0, TimeSpan.FromHours(2));
    Require(UpdatePolicy.CheckDay(epoch) == 0 && UpdatePolicy.CheckDay(epoch.AddHours(1)) == 1,
        "Cadence day changes at midnight UTC.");
    var now = new DateTimeOffset(2026, 11, 7, 12, 0, 0, TimeSpan.Zero);
    var today = UpdatePolicy.CheckDay(now);
    Require(!UpdatePolicy.IsDue(0, null, null, now), "Zero cadence disables automatic checks.");
    Require(UpdatePolicy.IsDue(30, null, null, now), "No prior success is due.");
    Require(!UpdatePolicy.IsDue(30, today - 29, null, now), "A recent success is not due.");
    Require(UpdatePolicy.IsDue(30, today - 30, null, now), "The cadence boundary is due.");
    Require(UpdatePolicy.IsDue(3, today - 5, null, now) && !UpdatePolicy.IsDue(7, today - 5, null, now),
        "Changing the interval changes when the same last automatic check becomes due.");
    Require(UpdatePolicy.IsDue(30, today + 1, null, now), "A future stored day can recover after clock rollback.");
    Require(!UpdatePolicy.IsDue(30, null, now.AddMinutes(5), now), "Retry backoff delays a due check.");
    Require(UpdatePolicy.IsDue(30, null, now.AddMinutes(-1), now), "An expired retry permits a due check.");
}

static void CheckRetryDelay()
{
    var now = new DateTimeOffset(2026, 11, 7, 12, 0, 0, TimeSpan.Zero);
    var retry = now.AddHours(1);
    Require(UpdatePolicy.AutomaticRetryTime(now, null) == retry, "A feed failure waits one hour.");
    Require(UpdatePolicy.AutomaticRetryTime(now, now.AddMinutes(30)) == retry, "An early Retry-After keeps the one-hour delay.");
    Require(UpdatePolicy.AutomaticRetryTime(now, now.AddHours(2)) == now.AddHours(2), "A later Retry-After delays the retry.");
    Require(UpdatePolicy.AutomaticRetryTime(now, now.AddDays(2)) == now.AddDays(1), "Retry-After is capped at one day.");
    Require(!UpdatePolicy.IsDue(30, null, retry, retry.AddTicks(-1)) && UpdatePolicy.IsDue(30, null, retry, retry),
        "An automatic check becomes due at the retry deadline.");
}

static void CollectTracks()
{
    var feed = Parse(FeedFixture());
    var primary = feed.Artifacts.Single();
    var beta = primary with { Platform = "windows-arm64", Tracks = ["release", "beta", "fix-theme", "OldWIP*"] };
    var ephemeral = primary with { Build = "fred-wip", Version = "2.0", Tracks = ["FredWIP*"] };
    var companion = primary with { Package = "helper", Tracks = ["helper-only"] };
    feed = feed with { Artifacts = [primary, beta, companion, ephemeral] };

    var known = UpdatePolicy.RememberTracks(feed, null, ["alpha", "Expired*"]);
    Require(known.SequenceEqual(["alpha", "beta", "fix-theme", "release"]),
        "The suite's same-name package supplies durable tracks and previous durable labels stay remembered.");
    Require(UpdatePolicy.RememberTracks(feed, new SuiteRegistration("helper", "1.0", "installed"), [])
        .SequenceEqual(["helper-only"]), "Suite registration takes precedence.");
    Require(UpdatePolicy.RememberTracks(feed with { Artifacts = [] }, null, known).SequenceEqual(known),
        "An empty feed preserves durable history.");
    Require(UpdatePolicy.SelectableTracks(feed, null, [.. known, "Expired*"], "FredWIP*")
        .SequenceEqual(["FredWIP*", "OldWIP*", "alpha", "beta", "fix-theme", "release"]),
        "The picker merges live labels and durable history without inventing defaults or injecting stale ephemeral labels.");
    var laterFeed = feed with { Artifacts = [primary, companion] };
    Require(UpdatePolicy.SelectableTracks(laterFeed, null, known, "FredWIP*").SequenceEqual(known),
        "An ephemeral selection disappears with its catalog assignment.");
    Require(UpdatePolicy.SelectableTracks(laterFeed, null, [], "alpha").SequenceEqual(["alpha", "release"]),
        "An unavailable durable preference remains visible.");
    var installed = new SuiteRegistration("launcher", "0.9", null);
    Require(UpdatePolicy.FindUpgrade(feed, installed, "windows-x64", "FredWIP*") == ephemeral &&
        UpdatePolicy.FindUpgrade(feed, installed, "windows-x64", "fredwip*") is null &&
        UpdatePolicy.FindUpgrade(laterFeed, installed, "windows-x64", "FredWIP*") is null,
        "A temporary choice matches verbatim while offered and does not switch to Release when it disappears.");
}

static void CheckArguments()
{
    var anchor = new BrowserAnchor(123, 456);
    Require(SharedUpdater.Program.TryReadArguments(["DlugoSz", "Launcher", "--check", "--scope", "machine", "--anchor", "123", "456"],
        out var request) && request == new SharedUpdater.Program.Invocation(SuiteIdentity.Launcher, true, InstallScope.Machine, anchor, false),
        "Manual anchor and scope.");
    Require(SharedUpdater.Program.TryReadArguments(["dlugosz", "Launcher", "--scope", "user"], out request) &&
        request == new SharedUpdater.Program.Invocation(SuiteIdentity.Launcher, false, InstallScope.User, null, false),
        "Automatic invocation keeps the suite and scope.");
    Require(SharedUpdater.Program.TryReadArguments(["Launcher", "--scope", "user"], out request) &&
        request == new SharedUpdater.Program.Invocation(SuiteIdentity.Launcher, false, InstallScope.User, null, false),
        "Existing Launcher builds can start automatic checks after a Client upgrade.");
    Require(SharedUpdater.Program.TryReadArguments(["Launcher", "--check", "--scope", "machine", "--anchor", "123", "456"], out request) &&
        request == new SharedUpdater.Program.Invocation(SuiteIdentity.Launcher, true, InstallScope.Machine, anchor, false),
        "Existing Launcher builds can still open and anchor the catalog.");
    Require(SharedUpdater.Program.TryReadArguments(["Launcher", "pulsedeck"], out request) &&
        request.Identity == new SuiteIdentity("launcher", "pulsedeck"), "An explicit publisher is preserved.");
    foreach (bool manual in new[] { false, true })
    {
        var about = manual ? (BrowserAnchor?)anchor : null;
        var sam = new SuiteIdentity("sam", "launcher");
        string[] resume = UpdaterSelfInstall.ResumeArguments(sam, InstallScope.Machine, manual, about);
        Require(resume[1..3].SequenceEqual(new[] { "sam", "launcher" }) &&
            SharedUpdater.Program.TryReadArguments(resume, out request) &&
            request == new SharedUpdater.Program.Invocation(sam, manual, InstallScope.Machine, about, true),
            "A Setup resume retains the original publisher, suite, scope and anchor.");
    }
    Require(SharedUpdater.Program.TryReadArguments(
        [UpdaterSelfInstall.ResumeManualArgument, "Launcher", "--scope", "machine", "--anchor", "123", "456"], out request) &&
        request == new SharedUpdater.Program.Invocation(SuiteIdentity.Launcher, true, InstallScope.Machine, anchor, true),
        "A detached Phase 1 worker can resume the original manual check.");
    Require(SharedUpdater.Program.Run(["Sam", "launcher"], () => throw new InvalidOperationException("Unexpected transport")) ==
        SharedUpdater.Program.UnsupportedPublisher, "A valid unknown publisher has its own process exit code.");

    foreach (var args in new string[][] {
        ["Dlugosz"], ["theater-clock", "--check"], ["Długosz", "launcher"], ["1sam", "launcher"],
        ["dlugosz", "Launcher", "--anchor", "123", "456"],
        ["dlugosz", "Launcher", "--check", "--anchor", "123"],
        ["dlugosz", "Launcher", "--check", "--anchor", "0", "456"],
        ["dlugosz", "Launcher", "--check", "--anchor", "123", "0"],
        ["dlugosz", "Launcher", "--check", "--anchor", "123", "456", "--anchor", "1", "2"],
        [UpdaterSelfInstall.ResumeArgument, "dlugosz", "Launcher", "--check"],
        [UpdaterSelfInstall.ResumeManualArgument, "dlugosz", "Launcher", "--check"],
        ["dlugosz", "Launcher", "--scope"],
    })
        Require(!SharedUpdater.Program.TryReadArguments(args, out _), "Invalid invocation arguments.");
}

static void CheckRecoveryArguments()
{
    Require(SharedUpdater.Program.TryReadArguments(["dlugosz", "Launcher", "--recovery"], out var request) &&
        request == new SharedUpdater.Program.Invocation(SuiteIdentity.Launcher, false, null, null, false, Recovery: true),
        "Unscoped recovery leaves both installation scopes available.");
    Require(SharedUpdater.Program.TryReadArguments(["dlugosz", "launcher", "--scope", "machine", "--recovery"], out request) &&
        request is { Recovery: true, Scope: InstallScope.Machine }, "Explicit recovery scope selects the machine installation.");

    foreach (var args in new string[][] {
        ["sam", "launcher", "--recovery"],
        ["dlugosz", "windowrecall", "--recovery"],
        ["dlugosz", "launcher", "--recovery", "--recovery"],
        ["dlugosz", "launcher", "--recovery", "--scope"],
        ["dlugosz", "launcher", "--recovery", "--check"],
        ["dlugosz", "launcher", "--check", "--recovery"],
        ["dlugosz", "launcher", "--recovery", "--anchor", "123", "456"],
        [UpdaterSelfInstall.ResumeArgument, "dlugosz", "launcher", "--recovery"],
        [UpdaterSelfInstall.ResumeManualArgument, "dlugosz", "launcher", "--recovery"]
    })
        Require(!SharedUpdater.Program.TryReadArguments(args, out _), "Recovery must be a separate Launcher invocation.");
}

static void CheckReviewArguments()
{
    Require(SharedUpdater.Program.TryReadArguments(["dlugosz", "Launcher", "--review-status", "--scope", "machine"], out var request) &&
        request == new SharedUpdater.Program.Invocation(SuiteIdentity.Launcher, false, InstallScope.Machine, null, false,
            Review: SharedUpdater.Program.LauncherReviewCommand.Status), "Review status is a separate scoped Launcher invocation.");
    Require(SharedUpdater.Program.TryReadArguments(["dlugosz", "launcher", "--scope", "user", "--review-reminder"], out request) &&
        request is { Scope: InstallScope.User, Review: SharedUpdater.Program.LauncherReviewCommand.Reminder },
        "A reminder can target the per-user installation.");

    foreach (var args in new string[][] {
        ["sam", "launcher", "--review-status", "--scope", "machine"],
        ["dlugosz", "windowrecall", "--review-status", "--scope", "machine"],
        ["dlugosz", "launcher", "--review-status"],
        ["dlugosz", "launcher", "--review-reminder", "--scope", "invalid"],
        ["dlugosz", "launcher", "--review-status", "--scope", "user", "--anchor", "123", "456"],
        ["dlugosz", "launcher", "--review-reminder", "--scope", "user", "--check"],
        ["dlugosz", "launcher", "--review-status", "--review-reminder", "--scope", "user"],
        ["dlugosz", "launcher", "--recovery", "--review-status", "--scope", "user"],
        [UpdaterSelfInstall.ResumeArgument, "dlugosz", "launcher", "--review-reminder", "--scope", "user"]
    })
        Require(!SharedUpdater.Program.TryReadArguments(args, out _), "Review commands require a scope and their own mode.");
}

static void CheckRecoveryRegistration()
{
    const string sid = "S-1-5-21-1-2-3-1001";
    const string version = "1.1.0.25";
    string directory = Path.Combine(Path.GetTempPath(), "Launcher");
    string testKey = $@"Software\SharedUpdater.Tests.{Guid.NewGuid():N}";
    using var registry = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
    try
    {
        using var registration = registry.CreateSubKey(testKey, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryOptions.Volatile);
        registration.SetValue("LauncherRegistrationSchema", 1, RegistryValueKind.DWord);
        registration.SetValue("DisplayName", "Długosz Launcher");
        registration.SetValue("DisplayVersion", version);
        registration.SetValue("InstallLocation", directory + Path.DirectorySeparatorChar);
        registration.SetValue("LauncherInstallScope", "CurrentUser");
        registration.SetValue("LauncherUserSid", sid);
        registration.SetValue("LauncherRegistrationIdentity", $"CurrentUser|{sid}|{directory}");
        Require(LauncherUpdateReceiptReader.ReadRegistration(registration, InstallScope.User, sid) ==
            new LauncherRegisteredTarget(InstallScope.User, directory, sid, version),
            "A registered personal installation is normalized and accepted for its owner.");
        Require(LauncherUpdateReceiptReader.ReadRegistration(registration, InstallScope.User, "S-1-5-21-1-2-3-1002") is null &&
            LauncherUpdateReceiptReader.ReadRegistration(registration, InstallScope.Machine, sid) is null,
            "An account or hive mismatch rejects the registration.");

        registration.SetValue("LauncherInstallScope", "AllUsers");
        registration.DeleteValue("LauncherUserSid");
        registration.SetValue("LauncherRegistrationIdentity", $"AllUsers||{directory}");
        Require(LauncherUpdateReceiptReader.ReadRegistration(registration, InstallScope.Machine, "") ==
            new LauncherRegisteredTarget(InstallScope.Machine, directory, "", version),
            "A registered all-users installation has no user owner.");
        registration.SetValue("LauncherRegistrationIdentity", $"AllUsers||{directory}.old");
        Require(LauncherUpdateReceiptReader.ReadRegistration(registration, InstallScope.Machine, "") is null,
            "The directory must agree with the installation identity.");
        registration.SetValue("InstallLocation", @"\\example.invalid\Launcher");
        registration.SetValue("LauncherRegistrationIdentity", @"AllUsers||\\example.invalid\Launcher");
        Require(LauncherUpdateReceiptReader.ReadRegistration(registration, InstallScope.Machine, "") is null,
            "A network path is outside the offline recovery reader.");
    }
    finally
    {
        registry.DeleteSubKeyTree(testKey, throwOnMissingSubKey: false);
    }
}

static void CheckRecoveryReceipt()
{
    var folder = Directory.CreateTempSubdirectory("Dlugosz-Updater-Recovery-");
    try
    {
        string manifest = Path.Combine(folder.FullName, "Launcher.install-manifest.json");
        string active = Path.Combine(folder.FullName, "Launcher.exe");
        byte[] currentBytes = [1, 2, 3, 4];
        byte[] previousBytes = [4, 3, 2, 1];
        string currentHash = Convert.ToHexString(SHA256.HashData(currentBytes));
        string previousHash = Convert.ToHexString(SHA256.HashData(previousBytes));
        const string transaction = "0987456812344b2d8811abfdc125478f";
        const string currentVersion = "1.1.0.25";
        const string previousVersion = "1.1.0.24";
        var target = new LauncherRegisteredTarget(InstallScope.Machine, folder.FullName, "", currentVersion);
        string valid = JsonSerializer.Serialize(new
        {
            SchemaVersion = 1,
            Files = new[]
            {
                new { RelativePath = $"Launcher-R{currentVersion}.exe", Sha256 = currentHash },
                new { RelativePath = "Launcher.exe", Sha256 = currentHash },
                new { RelativePath = @"docs\Launcher.html", Sha256 = currentHash }
            },
            ActiveVersionedExecutable = $"Launcher-R{currentVersion}.exe",
            AliasKind = "HardLink",
            InstallScope = "AllUsers",
            InstallUserSid = "",
            LastUpdate = new
            {
                SchemaVersion = 1,
                TransactionId = transaction,
                CommittedUtc = "2026-11-09T05:01:02.1234567Z",
                Previous = new { Version = previousVersion, Sha256 = previousHash },
                Current = new { Version = currentVersion, Sha256 = currentHash }
            }
        });

        Require(LauncherUpdateReceiptReader.Read(target) is null, "A missing manifest is an unavailable receipt.");
        File.WriteAllText(manifest, valid);
        File.WriteAllBytes(active, currentBytes);
        Require(LauncherUpdateReceiptReader.ReadInstalledPackage(folder.FullName) is null,
            "An old manifest provides no independent package version.");
        string packageRecord = valid[..^1] + ",\"PackageVersion\":\"1.2.0.3\",\"PackageBuild\":\"launcher-release-1-2-0-3\"}";
        File.WriteAllText(manifest, packageRecord);
        Require(LauncherUpdateReceiptReader.ReadInstalledPackage(folder.FullName) ==
            new SuiteRegistration("launcher", "1.2.0.3", "launcher-release-1-2-0-3", active),
            "Recover the package version and build even when the active executable keeps its original bytes.");
        File.WriteAllBytes(active, previousBytes);
        Require(LauncherUpdateReceiptReader.ReadInstalledPackage(folder.FullName) is null,
            "A package record with a different active executable is stale.");
        File.WriteAllBytes(active, currentBytes);
        File.WriteAllText(manifest, valid);
        var receipt = LauncherUpdateReceiptReader.Read(target);
        Require(receipt is { ActiveState: LauncherActiveState.MatchesReceipt, ArchiveHistory: null } &&
            receipt.TransactionId == Guid.ParseExact(transaction, "N") &&
            receipt.Previous == new LauncherReceiptBuild(previousVersion, previousHash) &&
            receipt.Current == new LauncherReceiptBuild(currentVersion, currentHash),
            "The receipt identifies both builds and agrees with the active executable.");
        Require(LauncherUpdateReceiptReader.Read(target with { DisplayVersion = "1.1.0.26" }) is null &&
            LauncherUpdateReceiptReader.Read(target with { Scope = InstallScope.User, UserSid = "S-1-5-21-1-2-3-1001" }) is null,
            "The receipt must belong to the registered scope and version.");

        var currentArchive = new LauncherArchiveIdentity("launcher-archive-25", "windows-x64", 1500, new string('A', 64));
        var previousArchive = new LauncherArchiveIdentity("launcher-archive-24", "windows-x64", 1400, new string('B', 64));
        string WithHistory(object history) => valid[..^1] + ",\"ArchiveHistory\":" + JsonSerializer.Serialize(history) + "}";
        string WithArchives(LauncherArchiveIdentity current, LauncherArchiveIdentity previous, string transactionId = transaction) =>
            WithHistory(new { SchemaVersion = 1, TransactionId = transactionId, Current = current, Previous = previous });

        var attempt = new ProductInstaller.SetupAttempt(Guid.ParseExact(transaction, "N"), currentVersion,
            currentHash, currentArchive.Build, Archive: currentArchive);
        File.WriteAllText(manifest, WithHistory(new { SchemaVersion = 1, Current = currentArchive })[..^1] +
            ",\"SetupTransaction\":\"" + transaction + "\"}");
        Require(LauncherUpdateReceiptReader.MatchesInstalledArchive(target, attempt) &&
            !LauncherUpdateReceiptReader.MatchesInstalledArchive(target, attempt with { TransactionId = Guid.NewGuid() }),
            "A successful fresh Setup can bind the downloaded archive, while a canceled or different transaction cannot.");

        File.WriteAllText(manifest, WithArchives(currentArchive, previousArchive));
        Require(LauncherUpdateReceiptReader.Read(target) ==
            (receipt! with { ArchiveHistory = new(currentArchive, previousArchive) }),
            "Archive history preserves both exact package identities for the current transaction.");

        foreach (var (reason, invalidHistory) in new[]
        {
            ("wrong transaction", WithArchives(currentArchive, previousArchive, Guid.NewGuid().ToString("N"))),
            ("invalid digest", WithArchives(currentArchive with { Sha256 = "invalid" }, previousArchive)),
            ("duplicate digest", WithArchives(currentArchive with { Sha256 = previousArchive.Sha256 }, previousArchive)),
            ("invalid build", WithArchives(currentArchive with { Build = "invalid build" }, previousArchive)),
            ("duplicate build", WithArchives(currentArchive with { Build = previousArchive.Build }, previousArchive)),
            ("missing previous archive", WithHistory(new { SchemaVersion = 1, TransactionId = transaction, Current = currentArchive }))
        })
        {
            File.WriteAllText(manifest, invalidHistory);
            Require(LauncherUpdateReceiptReader.Read(target) == receipt,
                $"Archive history with {reason} must leave the basic recovery receipt readable.");
        }
        File.WriteAllText(manifest, valid);

        File.Delete(active);
        Require(LauncherUpdateReceiptReader.Read(target)?.ActiveState == LauncherActiveState.Missing,
            "The recovery information is available with no executable.");
        File.WriteAllBytes(active, previousBytes);
        Require(LauncherUpdateReceiptReader.Read(target)?.ActiveState == LauncherActiveState.Mismatch,
            "The recovery information identifies unexpected executable bytes.");
        using (File.Open(active, FileMode.Open, FileAccess.Read, FileShare.None))
            Require(LauncherUpdateReceiptReader.Read(target)?.ActiveState == LauncherActiveState.Unreadable,
                "An exclusively opened executable cannot be verified.");
        using (File.Open(manifest, FileMode.Open, FileAccess.Read, FileShare.None))
            Require(LauncherUpdateReceiptReader.Read(target) is null, "An unreadable manifest is an unavailable receipt.");

        foreach (var invalid in new[]
        {
            valid.Replace("\"LastUpdate\"", "\"OldUpdate\"", StringComparison.Ordinal),
            valid.Replace("\"SchemaVersion\":1", "\"SchemaVersion\":2", StringComparison.Ordinal),
            valid.Replace("\"InstallScope\":\"AllUsers\"", "\"InstallScope\":\"AllUsers\",\"installscope\":\"CurrentUser\"",
                StringComparison.Ordinal),
            valid.Replace(previousHash, currentHash, StringComparison.Ordinal),
            valid.Replace(transaction, new string('0', 32), StringComparison.Ordinal),
            valid.Replace("\"TransactionId\"", "\"ExecutablePath\":\"other.exe\",\"TransactionId\"", StringComparison.Ordinal),
            valid.Replace("05:01:02.1234567Z", "05:01:02.1234567+02:00", StringComparison.Ordinal),
            valid.Replace($"\"ActiveVersionedExecutable\":\"Launcher-R{currentVersion}.exe\"",
                "\"ActiveVersionedExecutable\":\"../outside.exe\"", StringComparison.Ordinal),
            valid.Replace("\"RelativePath\":\"Launcher.exe\"", "\"RelativePath\":\"Other.exe\"", StringComparison.Ordinal),
            valid[..^2],
            new string(' ', 1024 * 1024) + valid
        })
        {
            File.WriteAllText(manifest, invalid);
            Require(LauncherUpdateReceiptReader.Read(target) is null, "Old, oversized, or inconsistent receipts are unavailable.");
        }

        const string sid = "S-1-5-21-1-2-3-1001";
        string personal = valid.Replace("\"InstallScope\":\"AllUsers\"", "\"InstallScope\":\"CurrentUser\"", StringComparison.Ordinal)
            .Replace("\"InstallUserSid\":\"\"", $"\"InstallUserSid\":\"{sid}\"", StringComparison.Ordinal)
            .Replace("\"AliasKind\":\"HardLink\"", "\"AliasKind\":\"Copy\"", StringComparison.Ordinal);
        File.WriteAllText(manifest, personal);
        File.WriteAllBytes(active, currentBytes);
        var userTarget = target with { Scope = InstallScope.User, UserSid = sid };
        Require(LauncherUpdateReceiptReader.Read(userTarget)?.ActiveState == LauncherActiveState.MatchesReceipt &&
            LauncherUpdateReceiptReader.Read(userTarget with { UserSid = "S-1-5-21-1-2-3-1002" }) is null,
            "A personal installation with a copied executable is verified only for its registered owner.");
    }
    finally
    {
        folder.Delete(recursive: true);
    }
}

static void CheckLauncherArchiveCache()
{
    string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    string? root = local.Length == 0 ? null : Path.Combine(local, "Długosz", "Updater", "Archives");
    Require(LauncherArchiveCache.DirectoryFor(SuiteIdentity.Launcher) == (root is null ? null :
        Path.Combine(root, "dlugosz", "launcher")),
        "Launcher has one cache under its publisher and suite in the Windows account.");
    Require(LauncherArchiveCache.DirectoryFor(new("Sam", "PulseDeck")) == (root is null ? null :
        Path.Combine(root, "sam", "pulsedeck")) &&
        LauncherArchiveCache.DirectoryFor(new("sam", "../launcher")) is null &&
        LauncherArchiveCache.DirectoryFor(new("sam", "nul")) is null,
        "Cache paths use canonical publisher and suite IDs and reject unsafe Windows directory names.");

    var folder = Directory.CreateTempSubdirectory("Dlugosz-Updater-ArchiveCache-");
    try
    {
        var source = new LauncherSignedArchive(Path.Combine(folder.FullName, "source.zip"), Path.Combine(folder.FullName, "source.sig"));
        string cache = Path.Combine(folder.FullName, "cache");
        LauncherArchiveIdentity Retain(byte payload, LauncherArchiveIdentity? previous = null)
        {
            byte[] archive = [payload];
            var identity = new LauncherArchiveIdentity($"launcher-test-{payload}", "windows-x64", archive.Length,
                Convert.ToHexString(SHA256.HashData(archive)));
            File.WriteAllBytes(source.Zip, archive);
            File.WriteAllBytes(source.Signature, [(byte)(payload + 10)]);
            LauncherArchiveCache.Remember(cache, identity, source, previous);
            return identity;
        }
        var first = Retain(1);
        var rejected = Retain(2, first);
        var current = Retain(3, first);
        Require(LauncherArchiveCache.Find(cache, rejected) is null &&
            LauncherArchiveCache.Find(cache, first) is not null &&
            LauncherArchiveCache.Find(cache, current) is { } saved &&
            File.ReadAllBytes(saved.Zip).SequenceEqual(new byte[] { 3 }) &&
            File.ReadAllBytes(saved.Signature).SequenceEqual(new byte[] { 13 }) &&
            Directory.GetDirectories(cache).Length == 2,
            "After a revert and another upgrade, retain the actual predecessor and the new ZIP and signature.");
    }
    finally { folder.Delete(recursive: true); }
}

static void CheckRecoveryReview()
{
    string directory = Path.Combine(Path.GetTempPath(), "Launcher");
    var target = new LauncherRegisteredTarget(InstallScope.Machine, directory, "", "1.1.0.25");
    var shown = new LauncherUpdateReceipt(Guid.NewGuid(), DateTimeOffset.UtcNow,
        new("1.1.0.24", new string('A', 64)), new("1.1.0.25", new string('B', 64)), target,
        LauncherActiveState.MatchesReceipt);
    var newer = shown with { TransactionId = Guid.NewGuid() };
    var recommitted = shown with { CommittedUtc = shown.CommittedUtc.AddSeconds(1) };
    var differentHash = shown with { Current = shown.Current with { Sha256 = new string('C', 64) } };
    var differentPath = shown with { Target = target with { Directory = directory + "-other" } };
    var personal = shown with { Target = target with { Scope = InstallScope.User, UserSid = "S-1-5-21-1-2-3-1001" } };
    var differentOwner = personal with { Target = personal.Target with { UserSid = "S-1-5-21-1-2-3-1002" } };
    string testKey = $@"Software\SharedUpdater.Tests.{Guid.NewGuid():N}";
    using var registry = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
    try
    {
        using var state = registry.CreateSubKey(testKey, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryOptions.Volatile);
        Require(!LauncherReviewState.IsKept(state, shown), "An untouched transaction is pending.");

        LauncherUpdateReceipt? latest = shown;
        int writes = 0;
        InstallScope requested = default;
        LauncherUpdateReceipt? Read(InstallScope scope)
        {
            requested = scope;
            return latest;
        }
        RegistryKey OpenState()
        {
            writes++;
            return registry.OpenSubKey(testKey, writable: true)!;
        }

        foreach (var invalid in new LauncherUpdateReceipt?[]
        {
            null, newer, recommitted, differentHash, differentPath, personal,
            shown with { ActiveState = LauncherActiveState.Missing },
            shown with { ActiveState = LauncherActiveState.Mismatch },
            shown with { ActiveState = LauncherActiveState.Unreadable }
        })
        {
            latest = invalid;
            Require(!LauncherReviewState.TryKeep(shown, Read, OpenState) && requested == InstallScope.Machine && writes == 0,
                "Keep re-reads the selected scope and leaves state untouched if the receipt or active bytes changed.");
        }

        latest = shown with { Target = target with { Directory = directory.ToUpperInvariant() } };
        Require(LauncherReviewState.TryKeep(shown, Read, OpenState) && writes == 1 &&
            state.GetValueNames().Length == 1 && state.GetValueKind("AllUsers") == RegistryValueKind.String,
            "A verified Keep writes one registry string for the selected scope.");
        using (var reopened = registry.OpenSubKey(testKey))
        {
            Require(LauncherReviewState.IsKept(reopened, shown) &&
                LauncherReviewState.IsKept(reopened, shown with { ActiveState = LauncherActiveState.Missing }),
                "Reopening the review retains the decision and can still report a missing active executable.");
            Require(!LauncherReviewState.IsKept(reopened, newer) && !LauncherReviewState.IsKept(reopened, recommitted) &&
                !LauncherReviewState.IsKept(reopened, differentHash) &&
                !LauncherReviewState.IsKept(reopened, differentPath) && !LauncherReviewState.IsKept(reopened, personal),
                "A different transaction, digest, path, or scope stays pending.");
        }

        latest = differentOwner;
        Require(!LauncherReviewState.TryKeep(personal, Read, OpenState) && requested == InstallScope.User && writes == 1,
            "A changed personal installation owner prevents acceptance.");
        latest = personal;
        Require(LauncherReviewState.TryKeep(personal, Read, OpenState) &&
            LauncherReviewState.IsKept(state, personal) && LauncherReviewState.IsKept(state, shown) &&
            !LauncherReviewState.IsKept(state, differentOwner),
            "The personal decision applies only to that owner and preserves the all-users decision.");

        latest = newer;
        Require(LauncherReviewState.TryKeep(newer, Read, OpenState) && LauncherReviewState.IsKept(state, newer) &&
            !LauncherReviewState.IsKept(state, shown) && !LauncherReviewState.TryKeep(shown, Read, OpenState) &&
            LauncherReviewState.IsKept(state, newer),
            "A stale window cannot replace the decision for a newer receipt.");

        state.SetValue("AllUsers", state.GetValue("AllUsers")!, RegistryValueKind.ExpandString);
        Require(!LauncherReviewState.IsKept(state, newer), "A value of the wrong registry type cannot count as a decision.");
    }
    finally
    {
        registry.DeleteSubKeyTree(testKey, throwOnMissingSubKey: false);
    }
}

static void CheckRecoveryCatalogFlow()
{
    const LauncherRecovery.ReviewAction pending = LauncherRecovery.ReviewAction.MoreOptions;
    const LauncherRecovery.ReviewAction done = LauncherRecovery.ReviewAction.Finished;
    const LauncherRecovery.ReviewAction absent = LauncherRecovery.ReviewAction.NotPending;
    const LauncherRecovery.ReviewAction kept = LauncherRecovery.ReviewAction.Kept;

    CheckFlow(false, [done], [], ["review"], 0);
    CheckFlow(false, [kept], [], ["review"], 0);
    CheckFlow(false, [absent], [new(0)], ["review", "catalog"], 0);
    CheckFlow(false, [pending, pending, done], [new(0), new(0)],
        ["review", "catalog", "review", "catalog", "review"], 0);
    CheckFlow(false, [pending, absent], [new(1)], ["review", "catalog", "review"], 1);
    CheckFlow(false, [pending], [new(0, UpdaterHandoffAccepted: true)], ["review", "catalog"], 0);
    CheckFlow(true, [pending, done], [new(0), new(0)], ["resumed catalog", "review", "catalog", "review"], 0);
    CheckFlow(true, [absent], [new(0)], ["resumed catalog", "review"], 0);
    CheckFlow(true, [], [new(0, UpdaterHandoffAccepted: true)], ["resumed catalog"], 0);

    var target = new LauncherRegisteredTarget(InstallScope.User, @"C:\Fixture\Launcher", "S-1-5-21-1-2-3-1001", "1.1.0.26");
    var setup = new LauncherUpdateReceipt(Guid.NewGuid(), DateTimeOffset.UtcNow,
        new("1.1.0.24", new string('A', 64)), new("1.1.0.26", new string('B', 64)), target,
        LauncherActiveState.MatchesReceipt);
    var attempt = new ProductInstaller.SetupAttempt(setup.TransactionId, setup.Current.Version, setup.Current.Sha256);
    Require(LauncherRecovery.FindCommittedSetup(attempt, setup, null) == setup, "Match the committed Setup's actual scope.");
    Require(LauncherRecovery.FindCommittedSetup(attempt, setup, setup with { Target = target with { Scope = InstallScope.Machine } }) is null,
        "Two matching registrations do not identify a unique completed installation.");
    foreach (var different in new[]
    {
        setup with { TransactionId = Guid.NewGuid() },
        setup with { Current = setup.Current with { Version = "1.1.0.27" } },
        setup with { Current = setup.Current with { Sha256 = new string('C', 64) } },
        setup with { ActiveState = LauncherActiveState.Missing },
        setup with { ActiveState = LauncherActiveState.Mismatch }
    })
        Require(LauncherRecovery.FindCommittedSetup(attempt, different, null) is null,
            "A previous receipt, different build, or unverified active file cannot trigger immediate review.");

    CheckFlow(false, [], [new(0)], ["automatic check"], 0, manual: false);
    CheckFlow(false, [], [], [], 0, manual: false, reminderOnly: true);
    CheckFlow(false, [done], [], ["automatic reminder"], 0, manual: false, automaticReminder: true);
    CheckFlow(false, [kept], [], ["automatic reminder"], 0, manual: false, automaticReminder: true, reminderOnly: true);
    CheckFlow(false, [absent], [], ["automatic reminder"], 0, manual: false, automaticReminder: true, reminderOnly: true);
    CheckFlow(false, [absent], [new(0)], ["automatic reminder", "automatic check"], 0,
        manual: false, automaticReminder: true);
    CheckFlow(false, [pending, done], [new(0)], ["automatic reminder", "catalog", "automatic reminder"], 0,
        manual: false, automaticReminder: true, reminderOnly: true);
    CheckFlow(false, [pending, done], [new(0, SetupReview: setup, AutomaticSetup: true), new(0)],
        ["automatic check", "automatic User setup review", "User catalog", "automatic User setup review"], 0, manual: false);
    CheckFlow(false, [pending, absent, done], [new(0, SetupReview: setup, AutomaticSetup: true), new(0)],
        ["automatic check", "automatic User setup review", "User catalog", "automatic User setup review", "review"], 0, manual: false);
    CheckFlow(false, [absent, done], [new(0, SetupReview: setup)],
        ["review", "catalog", "User setup review"], 0);
    CheckFlow(false, [done], [new(0, SetupReview: setup)],
        ["catalog", "User setup review"], 0, scope: null);
    CheckFlow(false, [], [new(1)], ["catalog"], 1, skipInitialReview: true);
    CheckFlow(false, [done], [new(0, SetupReview: setup)],
        ["catalog", "User setup review"], 0, skipInitialReview: true);
    CheckFlow(false, [kept], [new(0, SetupReview: setup)],
        ["catalog", "User setup review"], 0, skipInitialReview: true);
    CheckFlow(false, [], [new(0, UpdaterHandoffAccepted: true)], ["catalog"], 0, skipInitialReview: true);

    static void CheckFlow(bool resuming, LauncherRecovery.ReviewAction[] reviewActions, SharedUpdater.Program.CheckResult[] results,
        string[] expected, int exitCode, bool manual = true, InstallScope? scope = InstallScope.Machine,
        bool skipInitialReview = false, bool automaticReminder = false, bool reminderOnly = false)
    {
        var reviews = new Queue<LauncherRecovery.ReviewAction>(reviewActions);
        var checks = new Queue<SharedUpdater.Program.CheckResult>(results);
        var calls = new List<string>();
        var actual = SharedUpdater.Program.RunLauncherReview(manual, resuming, scope, (selected, receipt, automatic) =>
        {
            calls.Add(receipt is null ? (automatic ? "automatic reminder" : "review") :
                $"{(automatic ? "automatic " : "")}{selected} setup review");
            return reviews.Dequeue();
        }, (browseManually, afterSetup, selected) =>
        {
            calls.Add(!browseManually ? "automatic check" : afterSetup ? "resumed catalog" :
                selected == InstallScope.User ? "User catalog" : "catalog");
            return checks.Dequeue();
        }, skipInitialReview, automaticReminder, reminderOnly);
        Require(actual.ExitCode == exitCode && actual.UpdaterHandoffAccepted == results.LastOrDefault().UpdaterHandoffAccepted &&
            actual.ReviewKept == (reviewActions.LastOrDefault() == kept) &&
            calls.SequenceEqual(expected) && reviews.Count == 0 && checks.Count == 0,
            "Expected recovery flow " + string.Join(" → ", expected) + "; got " + string.Join(" → ", calls));
    }
}

static void CheckReviewReminder()
{
    var now = new DateTimeOffset(2026, 11, 11, 14, 0, 0, TimeSpan.Zero);
    var target = new LauncherRegisteredTarget(InstallScope.Machine, @"C:\Fixture\Launcher", "", "1.1.0.26");
    var receipt = new LauncherUpdateReceipt(Guid.NewGuid(), now.AddHours(-23.5),
        new("1.1.0.24", new string('A', 64)), new("1.1.0.26", new string('B', 64)), target,
        LauncherActiveState.MatchesReceipt);
    long first = now.AddMinutes(30).ToFileTime();
    Require(LauncherReviewState.NextReminderFileTime(receipt, null, now) == first,
        "An existing receipt gets its first reminder one day after commit.");
    Require(LauncherReviewState.NextReminderFileTime(receipt, null, now.AddHours(1)) == now.AddHours(1).ToFileTime(),
        "An older unreviewed receipt can be reminded immediately.");

    long tomorrow = now.AddDays(1).ToFileTime();
    string shown = LauncherReviewState.ReminderValue(receipt, tomorrow);
    Require(LauncherReviewState.NextReminderFileTime(receipt, shown, now) == tomorrow,
        "A shown review schedules another reminder 24 hours later.");
    Require(LauncherReviewState.NextReminderFileTime(receipt, shown, now.AddDays(2)) == tomorrow,
        "Passing a stored deadline makes the same receipt due.");
    Require(LauncherReviewState.NextReminderFileTime(receipt with { TransactionId = Guid.NewGuid() }, shown, now) == first &&
        LauncherReviewState.NextReminderFileTime(receipt with { Target = target with { Scope = InstallScope.User } }, shown, now) == first,
        "A different transaction or installation scope does not inherit the reminder delay.");
    Require(LauncherReviewState.NextReminderFileTime(receipt, "invalid|" + shown, now) == first &&
        LauncherReviewState.NextReminderFileTime(receipt, LauncherReviewState.ReminderValue(receipt, now.AddDays(2).ToFileTime()), now) == first,
        "Malformed or unexpectedly far-future deadlines fall back to the receipt time.");
    Require(LauncherReviewState.NextReminderFileTime(receipt with { CommittedUtc = now.AddDays(1) }, shown, now) == now.ToFileTime(),
        "A clock rollback does not make a pending review wait indefinitely.");
}

static void CheckStandaloneRecoveryCatalog()
{
    var folder = Directory.CreateTempSubdirectory("Dlugosz-Recovery-Catalog-Test-");
    string manifest = Path.Combine(folder.FullName, "Launcher.install-manifest.json");
    var machine = new LauncherRegisteredTarget(InstallScope.Machine, folder.FullName, "", "1.1.0.26");
    var personal = machine with { Scope = InstallScope.User, UserSid = "S-1-5-21-1-2-3-1001" };
    try
    {
        var missing = LauncherRecovery.ReadInstallation(InstallScope.Machine, _ => machine);
        Require(missing.Target == machine && missing.Receipt is null && !missing.IsPending,
            "A registered installation with no receipt still identifies a catalog target.");

        const string legacyManifest = """{"SchemaVersion":1,"Files":[]}""";
        File.WriteAllText(manifest, legacyManifest);
        var legacy = LauncherRecovery.ReadInstallation(InstallScope.User, _ => personal);
        Require(legacy.Target == personal && legacy.Receipt is null && File.ReadAllText(manifest) == legacyManifest,
            "A legacy manifest leaves a browsable target and is read without modifying it.");
        Require(LauncherRecovery.ReadInstallation(InstallScope.Machine, _ => personal).Target is null &&
            LauncherRecovery.ReadInstallation(InstallScope.User, _ => null).Target is null,
            "A missing or wrong-scope registration supplies no catalog target.");

        CheckFlow(null, [null], [], ["offline"], 0);
        CheckFlow(null, [machine, personal, null], [new(0), new(1)],
            ["offline", "Machine catalog", "offline", "User catalog", "offline"], 0);
        CheckFlow(InstallScope.User, [personal], [new(7, UpdaterHandoffAccepted: true)],
            ["User offline", "User catalog"], 7);
        CheckFlow(InstallScope.Machine, [machine], [new(0, ReviewKept: true)],
            ["Machine offline", "Machine catalog"], 0);
    }
    finally
    {
        File.Delete(manifest);
        folder.Delete();
    }

    static void CheckFlow(InstallScope? initialScope, LauncherRegisteredTarget?[] choices,
        SharedUpdater.Program.CheckResult[] results, string[] expected, int exitCode)
    {
        var offlineChoices = new Queue<LauncherRegisteredTarget?>(choices);
        var catalogResults = new Queue<SharedUpdater.Program.CheckResult>(results);
        var calls = new List<string>();
        int actual = SharedUpdater.Program.RunStandaloneRecovery(initialScope, scope =>
        {
            Require(scope == initialScope, "Return to the original offline scope after browsing.");
            calls.Add(scope is null ? "offline" : $"{scope} offline");
            return offlineChoices.Dequeue();
        }, target =>
        {
            calls.Add($"{target.Scope} catalog");
            return catalogResults.Dequeue();
        });
        Require(actual == exitCode && calls.SequenceEqual(expected) && offlineChoices.Count == 0 && catalogResults.Count == 0,
            "Expected standalone recovery flow " + string.Join(" → ", expected) + "; got " + string.Join(" → ", calls));
    }
}

static void CheckDownloadHistory()
{
    var artifact = Parse(FeedFixture()).Artifacts.Single();
    var folder = Directory.CreateTempSubdirectory("Dlugosz-Updater-History-");
    try
    {
        string journal = Path.Combine(folder.FullName, "Downloads.jsonl");
        string destination = Path.Combine(folder.FullName, "Example panels.zip");
        var history = DownloadHistory.Load(out var readFailed, journal);
        Require(!readFailed && history.Find(artifact) is null, "A missing journal is an empty history.");
        var time = new DateTimeOffset(2026, 11, 9, 12, 0, 0, TimeSpan.Zero);
        Require(history.TryRecord(artifact, destination, time), "Record a completed save.");
        File.AppendAllText(journal, "{unfinished");
        string newest = Path.Combine(folder.FullName, "Saved again.zip");
        Require(history.TryRecord(artifact, newest, time.AddMinutes(1)), "Append after a partial record.");
        history = DownloadHistory.Load(out readFailed, journal);
        Require(!readFailed && history.Find(artifact) is { } saved &&
            saved.Path == newest && saved.CompletedUtc == time.AddMinutes(1),
            "Recover valid records and remember the newest save even after a file moves.");
        Require(history.Find(artifact with { Title = "Renamed title" }) is not null &&
            history.Find(artifact with { Sha256 = SHA256.HashData([1]) }) is null &&
            history.Find(artifact with { Id = new Uri("https://example.invalid/other-artifact") }) is null,
            "History matches both immutable artifact ID and digest, independent of presentation metadata.");
    }
    finally
    {
        folder.Delete(recursive: true);
    }
}

static void CheckPlacement()
{
    var owner = new Rectangle(620, 260, 680, 450);
    var area = new Rectangle(0, 0, 1920, 1040);
    var preferred = new Size(860, 480);
    var minimum = new Size(360, 220);
    var right = BrowserPlacement.AdjacentBounds(owner, area, preferred, minimum, 8);
    Require(right == new Rectangle(1308, 260, 612, 480), "Shrink the browser to the adjacent right space.");

    var left = BrowserPlacement.AdjacentBounds(new Rectangle(1100, 260, 680, 450), area, preferred, minimum, 8);
    Require(left == new Rectangle(232, 260, 860, 480), "Use the left side when it fits better.");

    var upperScreen = new Rectangle(-1100, -1000, 1100, 1000);
    var upperOwner = new Rectangle(-950, -900, 800, 480);
    var below = BrowserPlacement.AdjacentBounds(upperOwner, upperScreen, preferred, minimum, 8);
    Require(below == new Rectangle(-950, -412, 860, 412), "Fit below About on a monitor with negative coordinates.");
    Require(BrowserPlacement.AdjacentBounds(new Rectangle(20, 10, 810, 460),
        new Rectangle(0, 0, 850, 500), preferred, minimum, 8) is null, "Report when a screen has no adjacent space.");
}

static void CheckRestoredPlacement()
{
    var area = new Rectangle(-1600, 60, 1600, 840);
    var minimum = new Size(360, 220);
    var visible = new Rectangle(-1450, 90, 870, 490);
    Require(BrowserPlacement.FitToWorkArea(visible, area, minimum) == visible,
        "Preserve a visible window on a monitor with negative desktop coordinates.");
    Require(BrowserPlacement.FitToWorkArea(new Rectangle(-120, 720, 900, 480), area, minimum) ==
        new Rectangle(-900, 420, 900, 480), "Move both edges back inside the work area.");
    Require(BrowserPlacement.FitToWorkArea(new Rectangle(2400, 2100, 2400, 1800), area, minimum) == area,
        "Shrink a window from a wider or taller display and make it visible.");
    var smallArea = new Rectangle(10, 20, 320, 180);
    Require(BrowserPlacement.FitToWorkArea(visible, smallArea, minimum) == smallArea,
        "A work area smaller than the compact window minimum still contains the entire window.");
}

static async Task CheckTransportAsync()
{
    var endpoint = new Uri("https://updates.example.invalid");
    var retryAt = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 120);
    var calls = 0;
    using var transport = new UpdateTransport(new FakeHttpHandler((request, _) =>
    {
        Require(request.Method == HttpMethod.Get, "Feed is requested with GET.");
        Require(request.RequestUri?.AbsoluteUri ==
            "https://updates.example.invalid/updchk/00000000-0000-0000-0000-000000000000/dlugosz/launcher", "Canonical nil check-in route.");
        Require(request.Headers.CacheControl is { NoCache: true, NoStore: true }, "Check-in bypasses caches.");
        Require(request.Headers.Accept.Single().MediaType == "application/atom+xml", "Atom is requested.");
        if (++calls == 1)
            return Response(new StringContent(FeedFixture(), Encoding.UTF8, "application/atom+xml"));
        var busy = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        busy.Headers.RetryAfter = new RetryConditionHeaderValue(retryAt);
        return busy;
    }));

    var feed = await transport.CheckAsync(endpoint, Guid.Empty, SuiteIdentity.Launcher, CancellationToken.None);
    Require(feed.Artifacts.Count == 1, "Transport parsed the fixture.");
    var error = await ThrowsAsync<UpdateException>(() =>
        transport.CheckAsync(endpoint, Guid.Empty, SuiteIdentity.Launcher, CancellationToken.None));
    Require(error.RetryAfter == retryAt, "Server retry deadline survives the check.");
}

static async Task CheckMaintainerCatalogAsync()
{
    var endpoint = new Uri("https://maintainer.example.invalid:8443/");
    var product = Parse(FeedFixture());
    var document = System.Xml.Linq.XDocument.Parse(FeedFixture());
    System.Xml.Linq.XNamespace fields = "https://dlugosz.enterprises/ns/updater/1";
    System.Xml.Linq.XNamespace atom = "http://www.w3.org/2005/Atom";
    document.Root!.Element(fields + "suite")!.Value = "shared-updater";
    var entry = document.Root.Element(atom + "entry")!;
    entry.Element(fields + "package")!.Value = "shared-updater";
    entry.Element(fields + "version")!.Value = "9.0.0";
    string withOffer = document.ToString();
    entry.Remove();
    string emptyFeed = document.ToString();

    var calls = 0;
    using var transport = new UpdateTransport(new FakeHttpHandler((request, _) =>
    {
        Require(request.RequestUri?.AbsoluteUri ==
            "https://maintainer.example.invalid:8443/updchk/00000000-0000-0000-0000-000000000000/dlugosz/shared-updater",
            "Use the maintainer origin and its anonymous route, independent of the requesting product.");
        return ++calls switch
        {
            1 => Response(new StringContent(withOffer, Encoding.UTF8, "application/atom+xml")),
            2 => Response(new StringContent(emptyFeed, Encoding.UTF8, "application/atom+xml")),
            3 => Response(new StringContent(FeedFixture(), Encoding.UTF8, "application/atom+xml")),
            _ => throw new HttpRequestException("offline")
        };
    }));
    var offered = await MaintainerCatalog.CheckAsync(transport, () => endpoint);
    Require(offered.Available && offered.Feed.Artifacts.Single().Version == "9.0.0", "Read the eligible maintainer feed.");
    var oldOffer = offered.Feed.Artifacts[0] with { Version = "1.0.0" };
    var combined = offered.MergeInto(product with { Artifacts = [.. product.Artifacts, oldOffer] });
    Require(combined.Suite == product.Suite && combined.Artifacts.Count == product.Artifacts.Count + 1 &&
        combined.Artifacts.Last().Version == "9.0.0", "Product-provided Updater offers are replaced by the maintainer catalog.");
    var empty = await MaintainerCatalog.CheckAsync(transport, () => endpoint);
    Require(empty.Available && empty.Feed.Artifacts.Count == 0, "A current service with an empty feed is valid.");
    var wrongSuite = await MaintainerCatalog.CheckAsync(transport, () => endpoint);
    var offline = await MaintainerCatalog.CheckAsync(transport, () => endpoint);
    var invalidSettings = await MaintainerCatalog.CheckAsync(transport, () => throw new InvalidDataException());
    Require(!wrongSuite.Available && !offline.Available && !invalidSettings.Available &&
        offline.MergeInto(product).Artifacts.SequenceEqual(product.Artifacts),
        "Invalid or unavailable maintainer feeds do not change the product result.");
}

static async Task CheckInstallationIdsAsync()
{
    const string tagged = "00000001-7e86-8c4a-9bda-2e77c8dba963";
    const string random = "00000001-7e86-4c4a-9bda-2e77c8dba963";
    Require(WindowsSettings.ParseInstallationId(null) == Guid.Empty &&
        WindowsSettings.ParseInstallationId(Guid.Empty.ToString("D")) == Guid.Empty, "Absent and Nil IDs are anonymous.");
    Require(WindowsSettings.ParseInstallationId(random).ToString("D") == random, "Accept UUIDv4.");
    var taggedId = WindowsSettings.ParseInstallationId(tagged.ToUpperInvariant());
    Require(taggedId.ToString("D") == tagged, "Accept UUIDv8 and preserve the entire ID.");
    const string external = "00000000-0000-0000-0000-000000000042";
    Require(WindowsSettings.ParseInstallationId(external).ToString("D") == external, "Accept externally assigned bits.");
    Throws<InvalidDataException>(() => WindowsSettings.ParseInstallationId("00000001-7e86-8c4a-9bda-2e77c8dba96x"));
    Throws<InvalidDataException>(() => WindowsSettings.ParseInstallationId("000000017e868c4a9bda2e77c8dba963"));

    using var transport = new UpdateTransport(new FakeHttpHandler((request, _) =>
    {
        Require(request.RequestUri?.AbsolutePath == $"/updchk/{tagged}/dlugosz/launcher", "Send the entire UUIDv8 in the check-in route.");
        return Response(new StringContent(FeedFixture(), Encoding.UTF8, "application/atom+xml"));
    }));
    await transport.CheckAsync(new Uri("https://updates.example.invalid"), taggedId, SuiteIdentity.Launcher, CancellationToken.None);
}

static async Task RetryFeedAsync()
{
    var endpoint = new Uri("https://updates.example.invalid");
    var calls = 0;
    using var transport = new UpdateTransport(new FakeHttpHandler((_, _) => ++calls switch
    {
        1 => throw new HttpRequestException("Connection refused"),
        2 => Response(new StringContent("<feed", Encoding.UTF8, "application/atom+xml")),
        _ => Response(new StringContent(FeedFixture(), Encoding.UTF8, "application/atom+xml"))
    }));

    var connection = await ThrowsAsync<UpdateException>(() =>
        transport.CheckAsync(endpoint, Guid.Empty, SuiteIdentity.Launcher, CancellationToken.None));
    Require(connection.Message == "Could not connect to the update server.", "Report a connection failure.");

    var invalidFeed = await ThrowsAsync<UpdateException>(() =>
        transport.CheckAsync(endpoint, Guid.Empty, SuiteIdentity.Launcher, CancellationToken.None));
    Require(invalidFeed.Message == "The update server returned an invalid feed.", "Report invalid Atom separately.");

    var feed = await transport.CheckAsync(endpoint, Guid.Empty, SuiteIdentity.Launcher, CancellationToken.None);
    Require(feed.Suite == "launcher" && feed.Artifacts.Count == 1, "A successful retry loads the feed.");
}

static void CheckInstallationIdPrecedence()
{
    var machineId = Guid.Parse("00000001-7e86-8c4a-9bda-2e77c8dba963");
    var userId = Guid.Parse("00000002-7e86-8c4a-9bda-2e77c8dba963");
    string testKey = $@"Software\SharedUpdater.Tests.{Guid.NewGuid():N}";
    using var registry = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
    try
    {
        using var fixture = registry.CreateSubKey(testKey, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryOptions.Volatile);
        using var machine = fixture.CreateSubKey("machine", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryOptions.Volatile);
        using var user = fixture.CreateSubKey("user", RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryOptions.Volatile);
        Require(WindowsSettings.ReadInstallationId(machine, user) == Guid.Empty, "Two absent IDs are anonymous.");
        user.SetValue("", userId.ToString("D"), RegistryValueKind.String);
        Require(WindowsSettings.ReadInstallationId(machine, user) == userId, "An absent machine ID uses the per-user ID.");
        machine.SetValue("", machineId.ToString("D"), RegistryValueKind.String);
        Require(WindowsSettings.ReadInstallationId(machine, user) == machineId, "A machine ID takes precedence over a user ID.");
        machine.SetValue("", Guid.Empty.ToString("D"), RegistryValueKind.String);
        Require(WindowsSettings.ReadInstallationId(machine, user) == Guid.Empty, "An explicit machine Nil ID is authoritative.");
        user.SetValue("", 42, RegistryValueKind.DWord);
        Require(WindowsSettings.ReadInstallationId(machine, user) == Guid.Empty, "A machine ID also bypasses a malformed user value.");
        user.SetValue("", userId.ToString("D"), RegistryValueKind.String);
        machine.SetValue("", "invalid", RegistryValueKind.String);
        Throws<InvalidDataException>(() => WindowsSettings.ReadInstallationId(machine, user));
    }
    finally
    {
        registry.DeleteSubKeyTree(testKey, throwOnMissingSubKey: false);
    }
}

static async Task RejectInvalidHttpAsync()
{
    var endpoint = new Uri("https://updates.example.invalid");
    var overLimit = new byte[Protocol.MaximumFeedBytes + 1];
    foreach (var content in new HttpContent[]
    {
        new ByteArrayContent(overLimit) { Headers = { ContentType = new MediaTypeHeaderValue("application/atom+xml") } },
        new ByteArrayContent(overLimit) { Headers = { ContentType = new MediaTypeHeaderValue("application/atom+xml"), ContentLength = 1 } },
        new StringContent(FeedFixture(), Encoding.UTF8, "text/html")
    })
    {
        using var transport = new UpdateTransport(new FakeHttpHandler((_, _) => Response(content)));
        await ThrowsAsync<UpdateException>(() => transport.CheckAsync(endpoint, Guid.Empty, SuiteIdentity.Launcher, CancellationToken.None));
    }
}

static async Task VerifyDownloadAsync()
{
    var payload = "Package bytes"u8.ToArray();
    var artifact = DownloadArtifact(payload);
    await WithDestinationAsync(async (directory, target) =>
    {
        using var transport = new UpdateTransport(new FakeHttpHandler((request, _) =>
        {
            Require(request.RequestUri == artifact.DownloadUri, "Request uses the enclosure URL.");
            return Response(new ByteArrayContent(payload));
        }));
        await transport.DownloadAsync(artifact, target, CancellationToken.None);
        Require(File.ReadAllBytes(target).SequenceEqual(payload), "Verified bytes reach the destination.");
        Require(File.ReadAllText(target + ":Zone.Identifier").Contains("ZoneId=3", StringComparison.Ordinal),
            "Windows Internet origin is preserved.");
        Require(Directory.GetFileSystemEntries(directory).SequenceEqual([target]), "No temporary file remains.");
    });
}

static async Task RejectInvalidDownloadsAsync()
{
    var payload = "Package bytes"u8.ToArray();
    var artifact = DownloadArtifact(payload);
    await WithDestinationAsync(async (directory, target) =>
    {
        using var wrongHash = new UpdateTransport(new FakeHttpHandler((_, _) =>
            Response(new ByteArrayContent(new byte[payload.Length]))));
        await ThrowsAsync<UpdateException>(() => wrongHash.DownloadAsync(artifact, target, CancellationToken.None));
        Require(!Directory.EnumerateFileSystemEntries(directory).Any(), "A mismatched digest leaves no file.");

        using var wrongLength = new UpdateTransport(new FakeHttpHandler((_, _) =>
            Response(new ByteArrayContent(payload[..^1]))));
        await ThrowsAsync<UpdateException>(() => wrongLength.DownloadAsync(artifact, target, CancellationToken.None));
        Require(!Directory.EnumerateFileSystemEntries(directory).Any(), "A mismatched length leaves no file.");
    });
}

static async Task VerifyInstallerArchiveAsync()
{
    const string prefix = "Launcher-R1.1.0.20-windows-x64/";
    const string setupScript = prefix + "Install.ps1";
    const string nativeSetup = prefix + "Launcher Setup.exe";
    const string nestedCopy = prefix + "extras/Launcher Setup.exe";
    const string launcher = prefix + "Launcher-R1.1.0.20.exe";
    var payload = InstallerZip("Install.cmd", "Portable.txt", setupScript, nativeSetup, nestedCopy, launcher);
    var artifact = LauncherZipArtifact(payload);
    Require(ProductInstaller.Supports("launcher", artifact) == (UpdatePolicy.NativePlatform == "windows-x64"),
        "Only a native Launcher installer is offered for installation.");
    Require(!ProductInstaller.Supports("other", artifact) &&
        !ProductInstaller.Supports("launcher", artifact with { Kind = "documentation" }),
        "Other suites and related material remain downloads.");

    using var key = RSA.Create(2048);
    byte[] signature = key.SignHash(artifact.Sha256, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    using var transport = new UpdateTransport(new FakeHttpHandler((request, _) =>
    {
        Require(request.RequestUri?.AbsolutePath == "/downloads/Launcher.zip.sig", "Fetch the signature beside the archive.");
        return Response(new ByteArrayContent(signature));
    }));
    using var input = new MemoryStream(payload);
    await LauncherArchiveSignature.VerifyAsync(transport, artifact, input, [key], CancellationToken.None);
    Require(input.Position == 0, "Successful signature verification rewinds the pinned ZIP.");

    var folder = Directory.CreateTempSubdirectory("updater-installer-test-");
    try
    {
        await ProductInstaller.ExtractAsync(input, artifact, folder.FullName, CancellationToken.None);
        foreach (string entryPoint in new[] { "Install.cmd", nativeSetup })
        {
            string path = Path.Combine(folder.FullName, entryPoint);
            Require(File.Exists(path), "The authenticated entry point was extracted.");
            Throws<FileNotFoundException>(() => File.ReadAllText(path + ":Zone.Identifier"));
        }
        foreach (string markedEntry in new[] { "Portable.txt", setupScript, nestedCopy, launcher })
        {
            string marker = File.ReadAllText(Path.Combine(folder.FullName, markedEntry + ":Zone.Identifier"));
            Require(marker.Contains("ZoneId=3", StringComparison.Ordinal),
                "Other extracted files retain Internet-origin metadata.");
        }
    }
    finally
    {
        folder.Delete(recursive: true);
    }

    var substitute = InstallerZip("Install.cmd", "Portable.txt", setupScript, prefix + "other.txt");
    using var substitutedArchive = new MemoryStream(substitute);
    await ThrowsAsync<UpdateException>(() => LauncherArchiveSignature.VerifyAsync(transport, LauncherZipArtifact(substitute),
        substitutedArchive, [key], CancellationToken.None));
}

static async Task VerifyArchiveSignersAsync()
{
    byte[] payload = InstallerZip("Install.cmd", "Portable.txt", "Launcher-R1.1.0.20-windows-x64/Install.ps1");
    var artifact = LauncherZipArtifact(payload);
    using var prerelease = RSA.Create(2048);
    using var release = RSA.Create(3072);
    using var unknown = RSA.Create(3072);
    RSA[] publishers = [prerelease, release];
    byte[] prereleaseSignature = Sign(prerelease);
    byte[] releaseSignature = Sign(release);

    await VerifyAsync(prereleaseSignature, "release", hasContentLength: true, accepted: true);
    await VerifyAsync(releaseSignature, "development", hasContentLength: false, accepted: true);
    await VerifyAsync(Sign(unknown), "release", hasContentLength: true, accepted: false);
    await VerifyAsync(prereleaseSignature[..^1], "development", hasContentLength: true, accepted: false);
    await VerifyAsync([.. prereleaseSignature, 0], "development", hasContentLength: false, accepted: false);
    await VerifyAsync([.. releaseSignature, 0], "release", hasContentLength: false, accepted: false);

    byte[] Sign(RSA key) => key.SignHash(artifact.Sha256, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

    async Task VerifyAsync(byte[] signature, string track, bool hasContentLength, bool accepted)
    {
        int requests = 0;
        using var transport = new UpdateTransport(new FakeHttpHandler((_, _) =>
        {
            requests++;
            return Response(hasContentLength
                ? new ByteArrayContent(signature)
                : new StreamContent(new NonSeekableMemoryStream(signature)));
        }));
        using var zip = new MemoryStream(payload);
        Task<byte[]> verification = LauncherArchiveSignature.VerifyAsync(transport, artifact with { Tracks = [track] },
            zip, publishers, CancellationToken.None);
        if (accepted)
        {
            Require((await verification).SequenceEqual(signature) && zip.Position == 0,
                "Successful verification returns the untouched signature and rewinds the archive.");
        }
        else
            await ThrowsAsync<UpdateException>(() => verification);
        Require(requests == 1, "Verification fetches the detached signature exactly once.");
    }
}

static void CheckNumberedLauncherPackage()
{
    var workspace = Directory.CreateTempSubdirectory("updater-numbered-package-");
    string folder = workspace.FullName;
    try
    {
        var artifact = LauncherZipArtifact([1]) with { Version = "1.2.0.3", Build = "launcher-release-1-2-0-3",
            Requirements = [ProductInstaller.LauncherPackageCapability] };
        string directory = Directory.CreateDirectory(Path.Combine(folder, "Launcher-R1.2.0.3-windows-x64")).FullName;
        string manifest = Path.Combine(directory, "Launcher.package.json");
        string main = Path.Combine(directory, "Launcher-R1.2.0.0.exe");
        File.WriteAllText(main, "unchanged Launcher fixture");
        const string identity = """
            {"SchemaVersion":1,"Package":"launcher","Version":"1.2.0.3","Build":"launcher-release-1-2-0-3",
             "Executable":"Launcher-R1.2.0.0.exe","Distribution":"Release"}
            """;
        File.WriteAllText(manifest, identity);
        Require(ProductInstaller.ReadLauncherPackageExecutable(artifact, folder) == main,
            "The verified package can reuse a Launcher executable whose File Version differs from its package version.");
        Require(ProductInstaller.Supports("launcher", artifact) == (UpdatePolicy.NativePlatform == "windows-x64") &&
            !ProductInstaller.Supports("launcher", artifact with { Requirements = ["unknown"] }),
            "The capability is recognized only by clients that support the new Launcher layout.");
        foreach (var invalid in new[]
        {
            identity.Replace("1.2.0.3", "1.2.0.4"), identity.Replace("launcher-release-1-2-0-3", "another-build"),
            identity.Replace("Launcher-R1.2.0.0.exe", "../Launcher-R1.2.0.0.exe"),
            identity.Replace("\"Distribution\":\"Release\"", "\"Version\":\"1.2.0.3\"")
        })
        {
            File.WriteAllText(manifest, invalid);
            Throws<InvalidDataException>(() => ProductInstaller.ReadLauncherPackageExecutable(artifact, folder));
        }
        File.Delete(manifest);
        Throws<InvalidDataException>(() => ProductInstaller.ReadLauncherPackageExecutable(artifact, folder));
        Require(ProductInstaller.ReadLauncherPackageExecutable(artifact with { Requirements = [] }, folder) ==
            Path.Combine(directory, "Launcher-R1.2.0.3.exe"), "Historical artifacts retain their original names and fallback.");
    }
    finally
    {
        workspace.Delete(recursive: true);
    }
}

static async Task VerifyScopedProductArchiveAsync()
{
    const string suite = "theater-clock";
    const string prefix = "theater-clock-R0.1.2-windows-x64/";
    const string script = prefix + "Install.ps1";
    const string unrelatedSetup = prefix + "Launcher Setup.exe";
    var payload = InstallerZip("Install.cmd", "Portable.txt", script, unrelatedSetup);
    var artifact = LauncherZipArtifact(payload) with
    {
        Package = suite, Version = "0.1.2", Build = "theater-clock-0-1-2",
        Tracks = ["development"], Requirements = [ProductInstaller.ScopedSetupCapability]
    };
    bool supported = UpdatePolicy.NativePlatform == "windows-x64";
    Require(ProductInstaller.Supports(suite, artifact) == supported && ProductInstaller.RequiresScope(artifact),
        "The product opts into the shared setup format and needs a scope.");
    Require(!ProductInstaller.CanInstall(suite, artifact, null) && !ProductInstaller.Supports("another", artifact) &&
        !ProductInstaller.Supports(suite, artifact with { Requirements = [] }) &&
        !ProductInstaller.Supports(suite, artifact with { Requirements = [ProductInstaller.ScopedSetupCapability, "unknown"] }),
        "Cross-product archives, unknown requirements and ambiguous launch scopes cannot start Setup.");
    var registration = new SuiteRegistration(suite, "0.1.1", "theater-clock-0-1-1");
    var feed = new AtomFeed(suite, "fixture", [artifact]);
    Require(UpdatePolicy.FindUpgrade(feed, registration, "windows-x64", "development") == (supported ? artifact : null),
        "Automatic selection recognizes the supported scoped installer capability.");
    Require(UpdatePolicy.FindUpgrade(feed with { Suite = "another" }, registration, "windows-x64", "development") is null,
        "A mismatched suite cannot recommend the scoped installer.");

    var folder = Directory.CreateTempSubdirectory("updater-scoped-product-test-");
    try
    {
        using var wrong = new MemoryStream(InstallerZip("Install.cmd", "Portable.txt", "TheaterClock-R0.1.2-windows-x64/Install.ps1"));
        await ThrowsAsync<InvalidDataException>(() => ProductInstaller.ExtractAsync(wrong, artifact, folder.FullName,
            CancellationToken.None));
        Require(!folder.EnumerateFileSystemInfos().Any(), "The setup directory must match the suite exactly.");
        using var archive = new MemoryStream(payload);
        await ProductInstaller.ExtractAsync(archive, artifact, folder.FullName, CancellationToken.None);
        Require(File.Exists(Path.Combine(folder.FullName, script)), "The suite's exact package directory was extracted.");
        string setupMarker = File.ReadAllText(Path.Combine(folder.FullName, unrelatedSetup + ":Zone.Identifier"));
        Require(setupMarker.Contains("ZoneId=3", StringComparison.Ordinal),
            "A scoped product's payload retains Internet-origin metadata.");

        using var prepared = new ProductInstaller.PreparedSetup(folder, folder, artifact.Version, null, requiresScope: true);
        await ThrowsAsync<UpdateException>(() => prepared.RunAsync(null));
    }
    finally
    {
        if (Directory.Exists(folder.FullName))
            folder.Delete(recursive: true);
    }
}

static async Task RejectUnsafeInstallerArchiveAsync()
{
    const string prefix = "Launcher-R1.1.0.20-windows-x64/";
    foreach (var entry in new[]
    {
        prefix + "../escape.cmd", prefix + "note.txt:stream", prefix + "install.ps1", ".launcher-updater-transaction"
    })
    {
        var payload = InstallerZip("Install.cmd", "Portable.txt", prefix + "Install.ps1", entry);
        using var archive = new MemoryStream(payload);
        var folder = Directory.CreateTempSubdirectory("updater-unsafe-archive-test-");
        try
        {
            await ThrowsAsync<InvalidDataException>(() => ProductInstaller.ExtractAsync(archive, LauncherZipArtifact(payload),
                folder.FullName, CancellationToken.None));
            Require(!folder.EnumerateFileSystemInfos().Any(), "Unsafe ZIP entries fail before writing files.");
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}

static async Task VerifyInstallerConsoleAsync()
{
    const string entry = """
        @echo off
        "%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "%~dp0Probe.ps1" %*
        exit /b %errorlevel%
        """;
    const string probe = """
        param([string] $Scope)
        $ErrorActionPreference = 'Stop'
        Add-Type @'
        using System;
        using System.Runtime.InteropServices;
        public static class SetupConsole {
            [DllImport("kernel32.dll")]
            public static extern IntPtr GetConsoleWindow();
        }
        '@
        $console = [SetupConsole]::GetConsoleWindow()
        [IO.File]::WriteAllLines((Join-Path $PSScriptRoot 'result.txt'), [string[]]@($Scope, $console.ToInt64()))
        if ($Scope -eq 'machine') { exit 53 }
        exit 0
        """;

    (InstallScope? Scope, string ExpectedScope)[] cases = [(null, ""), (InstallScope.User, "user"), (InstallScope.Machine, "machine")];
    foreach (var (scope, expectedScope) in cases)
    {
        var work = Directory.CreateTempSubdirectory("updater-setup-console-test-");
        var payload = work.CreateSubdirectory("setup (space & %TEMP% !TEMP!)");
        using var prepared = new ProductInstaller.PreparedSetup(work, payload, "1.0.0", null, requiresScope: scope is not null);
        await File.WriteAllTextAsync(Path.Combine(payload.FullName, "Install.cmd"), entry);
        await File.WriteAllTextAsync(Path.Combine(payload.FullName, "Probe.ps1"), probe);

        Task<ProductInstaller.SetupAttempt?> run = prepared.RunAsync(scope)
            .WaitAsync(TimeSpan.FromSeconds(30));
        if (scope == InstallScope.Machine)
        {
            var error = await ThrowsAsync<UpdateException>(() => run);
            Require(error.Message.Contains("53", StringComparison.Ordinal), "Setup preserves the batch file's nonzero exit code.");
        }
        else
        {
            await run;
        }

        var result = await File.ReadAllLinesAsync(Path.Combine(payload.FullName, "result.txt"));
        Require(result.SequenceEqual([expectedScope, "0"]), "Windows PowerShell receives the setup scope without an attached console.");
    }
}

static Artifact LauncherZipArtifact(byte[] payload) => DownloadArtifact(payload) with
{
    Version = "1.1.0.20",
    DownloadUri = new Uri("https://example.invalid/downloads/Launcher.zip")
};

static byte[] InstallerZip(params string[] entries)
{
    using var output = new MemoryStream();
    using (var archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
    {
        foreach (string entry in entries)
        {
            using var contents = archive.CreateEntry(entry).Open();
            contents.Write("Fixture only"u8);
        }
    }
    return output.ToArray();
}

static async Task CancelDownloadAsync()
{
    var payload = "Package bytes"u8.ToArray();
    var artifact = DownloadArtifact(payload);
    await WithDestinationAsync(async (directory, target) =>
    {
        using var cancellation = new CancellationTokenSource();
        using var transport = new UpdateTransport(new FakeHttpHandler((_, _) =>
            Response(new StreamContent(new CancelAfterFirstRead(payload, cancellation)))));
        await ThrowsAsync<OperationCanceledException>(() => transport.DownloadAsync(artifact, target, cancellation.Token));
        Require(!Directory.EnumerateFileSystemEntries(directory).Any(), "Cancellation removes the partial file.");
    });
}

static async Task PreserveExistingFileAsync()
{
    var payload = "Package bytes"u8.ToArray();
    var artifact = DownloadArtifact(payload);
    await WithDestinationAsync(async (directory, target) =>
    {
        await File.WriteAllTextAsync(target, "Keep these bytes.");
        using var noRequest = new UpdateTransport(new FakeHttpHandler((_, _) =>
            throw new InvalidOperationException("The destination already existed before the HTTP request.")));
        await ThrowsAsync<UpdateException>(() => noRequest.DownloadAsync(artifact, target, CancellationToken.None));
        Require(File.ReadAllText(target) == "Keep these bytes.", "An existing download was preserved.");

        File.Delete(target);
        using var concurrent = new UpdateTransport(new FakeHttpHandler((_, _) =>
        {
            File.WriteAllText(target, "Concurrent file.");
            return Response(new ByteArrayContent(payload));
        }));
        await ThrowsAsync<IOException>(() => concurrent.DownloadAsync(artifact, target, CancellationToken.None));
        Require(File.ReadAllText(target) == "Concurrent file.", "A concurrent destination was preserved.");
        Require(Directory.GetFileSystemEntries(directory).SequenceEqual([target]), "No temporary file remains.");
    });
}

static Artifact DownloadArtifact(byte[] payload) =>
    Parse(FeedFixture()).Artifacts.Single() with { Size = payload.Length, Sha256 = SHA256.HashData(payload) };

static HttpResponseMessage Response(HttpContent content) => new(HttpStatusCode.OK) { Content = content };

static async Task WithDestinationAsync(Func<string, string, Task> action)
{
    var directory = Directory.CreateTempSubdirectory("updater-tests-");
    try
    {
        await action(directory.FullName, Path.Combine(directory.FullName, "package.exe"));
    }
    finally
    {
        foreach (var file in directory.EnumerateFiles())
            file.Delete();
        directory.Delete();
    }
}

static void Require(bool condition, string description)
{
    if (!condition)
        throw new InvalidOperationException(description);
}

static void Throws<TException>(Action action) where TException : Exception
{
    try { action(); }
    catch (TException) { return; }
    throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
}

static async Task<TException> ThrowsAsync<TException>(Func<Task> action) where TException : Exception
{
    try { await action(); }
    catch (TException error) { return error; }
    throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
}

sealed class NonSeekableMemoryStream(byte[] buffer) : MemoryStream(buffer)
{
    public override bool CanSeek => false;
}

sealed class FakeHttpHandler(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> respond) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(respond(request, cancellationToken));
}

sealed class CancelAfterFirstRead(byte[] payload, CancellationTokenSource cancellation) : MemoryStream(payload)
{
    private bool read;

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (read)
            cancellation.Cancel();
        read = true;
        return base.ReadAsync(buffer, cancellationToken);
    }
}
