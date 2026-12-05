// Shared Updater Client (testing) - tests/Updater.Tests/LauncherRollbackEvidenceTests.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.Security.AccessControl;
using Microsoft.Win32;
using SharedUpdater;

internal static class LauncherRollbackEvidenceTests
{
    internal static void VerifyBuildBinding()
    {
        var target = new LauncherRegisteredTarget(InstallScope.User, @"C:\Users\Fixture\Launcher",
            "S-1-5-21-101-102-103-1001", "1.1.0.34");
        var receipt = new LauncherUpdateReceipt(Guid.NewGuid(), DateTimeOffset.UtcNow,
            new("1.1.0.33", new string('A', 64)), new("1.1.0.34", new string('B', 64)),
            target, LauncherActiveState.MatchesReceipt);
        using var user = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        string key = @"Software\Dlugosz-Updater-Build-Test-" + Guid.NewGuid().ToString("N");
        try
        {
            RegistryKey Open() => user.CreateSubKey(key);
            Require(LauncherInstalledBuild.TryRemember(receipt, "verified-build-34", _ => receipt, Open),
                "A verified install records the exact build ID.");
            using var state = user.OpenSubKey(key, writable: true);
            Require(LauncherInstalledBuild.Read(state, receipt) == "verified-build-34",
                "The matching receipt returns the verified catalog build.");
            foreach (var changed in new[]
            {
                receipt with { TransactionId = Guid.NewGuid() },
                receipt with { CommittedUtc = receipt.CommittedUtc.AddTicks(1) },
                receipt with { Current = receipt.Current with { Sha256 = new string('C', 64) } },
                receipt with { Previous = receipt.Previous with { Sha256 = new string('D', 64) } },
                receipt with { Target = target with { Directory = @"C:\Users\Fixture\Other" } },
                receipt with { Target = target with { UserSid = "S-1-5-21-101-102-103-1002" } },
                receipt with { Target = target with { Scope = InstallScope.Machine } }
            })
            {
                Require(LauncherInstalledBuild.Read(state, changed) is null,
                    "The build never transfers to a different receipt or installation.");
            }
            Require(!LauncherInstalledBuild.TryRemember(receipt, "invalid/build", _ => receipt, Open) &&
                !LauncherInstalledBuild.TryRemember(receipt, "other-build", _ => null, Open) &&
                !LauncherInstalledBuild.TryRemember(receipt, "other-build",
                    _ => receipt with { ActiveState = LauncherActiveState.Mismatch }, Open),
                "An invalid ID or a stale Setup cannot overwrite the binding.");
            Require(LauncherInstalledBuild.Read(state, receipt) == "verified-build-34",
                "Unverified attempts leave the last verified identity intact.");
            var archive = new LauncherArchiveIdentity("verified-build-34", "windows-x64", 123, new string('E', 64));
            Require(LauncherInstalledBuild.TryRemember(receipt, archive.Build, _ => receipt, Open, archive) &&
                LauncherInstalledBuild.ReadPreviousArchive(state, receipt) is null,
                "The first confirmed archive does not infer a previous archive by version.");
            var next = new LauncherUpdateReceipt(Guid.NewGuid(), receipt.CommittedUtc.AddSeconds(1),
                receipt.Current, new("1.1.0.35", new string('F', 64)), target with { DisplayVersion = "1.1.0.35" },
                LauncherActiveState.MatchesReceipt);
            var nextArchive = archive with { Build = "verified-build-35", Sha256 = new string('A', 64) };
            Require(LauncherInstalledBuild.TryRemember(next, nextArchive.Build, _ => next, Open, nextArchive),
                "A verified transition records its own archive.");
            var previous = LauncherInstalledBuild.ReadPreviousArchive(state, next);
            Require(previous == archive && LauncherInstalledBuild.ReadPreviousArchive(state, receipt) is null &&
                LauncherInstalledBuild.ReadPreviousArchive(state, next with { TransactionId = Guid.NewGuid() }) is null,
                "Only the matching new receipt can retrieve the previous archive.");
            var url = new Uri("https://example.invalid/Launcher.zip");
            var offered = new Artifact(url, "Launcher", "launcher", "installer", archive.Build, "1.1.0.34",
                archive.Platform, url, url, "application/zip", archive.Size, Convert.FromHexString(archive.Sha256), [], []);
            var substitute = offered with { Build = "other-build", Sha256 = new byte[32] };
            var installed = new SuiteRegistration("launcher", next.Current.Version, nextArchive.Build);
            Require(PackageBrowser.FindRevertArtifact(new("launcher", "test", [offered, substitute]),
                    installed, next.Previous.Version, previous) == (offered, false) &&
                PackageBrowser.FindRevertArtifact(new("launcher", "test", [substitute]),
                    installed, next.Previous.Version, previous) == (null, false),
                "Known provenance selects the exact archive and disallows a version-only substitute.");
            state!.SetValue("JustMe", new[] { "verified-build-34" }, RegistryValueKind.MultiString);
            Require(LauncherInstalledBuild.Read(state, next) is null, "The binding must be a single string.");
        }
        finally
        {
            user.DeleteSubKeyTree(key, throwOnMissingSubKey: false);
        }
    }

    internal static void VerifyMachineTrust()
    {
        const string protectedAcl = "O:BAG:BUD:(A;OICI;FA;;;BA)(A;OICI;FA;;;SY)(A;OICI;FRFX;;;BU)(A;OICIIO;GA;;;CO)";
        static bool IsProtected(string sddl, bool abovePrograms = false) =>
            LauncherMaintenanceTrust.IsProtected(new RawSecurityDescriptor(sddl), abovePrograms);

        Require(IsProtected(protectedAcl), "Read and execute rights and inherited creator-owner entries permit protected code.");
        Require(!IsProtected(protectedAcl + "(A;;FW;;;AU)"), "An ordinary account with write access can change code.");
        Require(!IsProtected(protectedAcl + "(A;OICIIO;GW;;;AU)"), "New files inside the install must inherit protection.");
        Require(IsProtected(protectedAcl + "(A;OICIIO;SDGXGWGR;;;AU)", abovePrograms: true),
            "Inheritance by unrelated siblings above Program Files is safe.");
        Require(!IsProtected(protectedAcl + "(A;;0x40;;;AU)", abovePrograms: true),
            "An ancestor must prevent ordinary accounts from deleting the trusted child directory.");
        Require(!IsProtected(protectedAcl.Replace("O:BA", "O:BU", StringComparison.Ordinal)),
            "An ordinary owner can change the ACL.");
        Require(!LauncherMaintenanceTrust.IsTrusted(new(InstallScope.Machine, Path.GetTempPath(), "", "1.1.0.34")),
            "A custom registered location does not authorize elevated scripts.");
    }

    private static void Require(bool condition, string description)
    {
        if (!condition)
            throw new InvalidOperationException(description);
    }
}
