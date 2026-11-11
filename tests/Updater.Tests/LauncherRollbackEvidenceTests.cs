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
            state!.SetValue("JustMe", new[] { "verified-build-34" }, RegistryValueKind.MultiString);
            Require(LauncherInstalledBuild.Read(state, receipt) is null, "The binding must be a single string.");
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
