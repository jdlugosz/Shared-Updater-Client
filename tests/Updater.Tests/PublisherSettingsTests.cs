// Shared Updater Client (testing) - tests/Updater.Tests/PublisherSettingsTests.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using Microsoft.Win32;
using SharedUpdater;

internal static class PublisherSettingsTests
{
    internal static void VerifyMigration()
    {
        using var hive = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        string path = $@"Software\SharedUpdater.Tests.{Guid.NewGuid():N}";
        try
        {
            using var root = hive.CreateSubKey(path);
            using var user = root.CreateSubKey("User");
            using var machine = root.CreateSubKey("Machine");
            const string publisher = @"Publishers\dlugosz";
            user.SetValue("URLOverride", "https://mirror.invalid:30443", RegistryValueKind.String);
            user.SetValue("Track", "beta", RegistryValueKind.String);
            user.SetValue("CadenceDays", 7, RegistryValueKind.DWord);
            using var old = user.CreateSubKey("launcher");
            old.SetValue("AutomaticRetryAfterUtc", 180L, RegistryValueKind.QWord);
            old.SetValue("LastSuccessfulAutomaticCheckDay", 10, RegistryValueKind.DWord);
            old.SetValue("CadenceDays.62657461", 0, RegistryValueKind.DWord);
            old.SetValue("KnownTracks", new[] { "beta", "development" }, RegistryValueKind.MultiString);
            using var oldReview = old.CreateSubKey("Review");
            oldReview.SetValue("AllUsers", "receipt");
            old.CreateSubKey("BootstrapOffered.AllUsers").Dispose();
            using var newer = user.CreateSubKey(publisher + @"\launcher");
            newer.SetValue("LastSuccessfulAutomaticCheckDay", 12);

            WindowsSettings.MigrateProductState(user, SuiteIdentity.Launcher);
            using var inherited = user.OpenSubKey(publisher, writable: true)!;
            using var review = newer.OpenSubKey("Review");
            using var offered = newer.OpenSubKey("BootstrapOffered.AllUsers");
            Require(user.GetValue("URLOverride") is null && old.GetValue("LastSuccessfulAutomaticCheckDay") is 10,
                "Legacy product override was moved and old suite state is available for rollback.");
            Require(inherited.GetValue("LegacyProductURLOverride") as string == "https://mirror.invalid:30443" &&
                inherited.GetValue("Track") as string == "beta" && inherited.GetValue("CadenceDays") is 7,
                "Publisher defaults and the old URL are preserved.");
            Require(newer.GetValue("AutomaticRetryAfterUtc") is 180L && newer.GetValue("LastSuccessfulAutomaticCheckDay") is 12 &&
                newer.GetValue("CadenceDays.62657461") is 0 && newer.GetValueKind("KnownTracks") == RegistryValueKind.MultiString &&
                review?.GetValue("AllUsers") as string == "receipt" && offered is not null,
                "Migration preserves nested state and value types without replacing newer values.");
            newer.DeleteValue("AutomaticRetryAfterUtc");
            user.SetValue("URLOverride", "https://maintainer.invalid");
            WindowsSettings.MigrateProductState(user, SuiteIdentity.Launcher);
            WindowsSettings.MigrateProductState(user, new(SuiteIdentity.Dlugosz, "theater-clock"));
            Require(newer.GetValue("AutomaticRetryAfterUtc") is null && user.GetValue("URLOverride") as string == "https://maintainer.invalid",
                "Rerunning migration never revives cleared state or repurposes the new maintainer override.");
            Require(WindowsSettings.ReadProductEndpoint(newer, inherited).Port == 30443, "Publisher override permits a port.");
            newer.SetValue("URLOverride", "");
            Require(WindowsSettings.ReadProductEndpoint(newer, inherited).Host == "updates.dlugosz.enterprises",
                "An explicit empty suite override selects the built-in origin.");
            newer.SetValue("URLOverride", "https://mirror.invalid/catalog");
            try
            {
                WindowsSettings.ReadProductEndpoint(newer, inherited);
                throw new InvalidOperationException("A mirror with a path was accepted.");
            }
            catch (InvalidDataException) { }

            using var userOld = user.CreateSubKey(@"Suites\launcher");
            using var machineNew = machine.CreateSubKey(publisher + @"\Suites\launcher");
            userOld.SetValue("Version", "11");
            machineNew.SetValue("Version", "21");
            using var userResolved = WindowsSettings.OpenRegistration(user, SuiteIdentity.Launcher);
            using var machineResolved = WindowsSettings.OpenRegistration(machine, SuiteIdentity.Launcher);
            using var unknownResolved = WindowsSettings.OpenRegistration(user, new("sam", "launcher"));
            Require(userResolved?.GetValue("Version") as string == "11" &&
                machineResolved?.GetValue("Version") as string == "21" && unknownResolved is null,
                "Publisher registration keeps scope and limits the legacy fallback to Dlugosz.");

            var clock = new SuiteIdentity(SuiteIdentity.Dlugosz, "theater-clock");
            using var userClockEntry = user.CreateSubKey(publisher + @"\Suites\theater-clock");
            using var machineClockEntry = machine.CreateSubKey(publisher + @"\Suites\theater-clock");
            using var userClock = WindowsSettings.OpenRegistration(user, clock)!;
            using var machineClock = WindowsSettings.OpenRegistration(machine, clock)!;
            const string userExecutable = @"C:\Users\John\AppData\Local\Programs\Dlugosz\TheaterClock\TheaterClock.exe";
            const string machineExecutable = @"C:\Program Files\Dlugosz\TheaterClock\TheaterClock.exe";
            Require(WindowsSettings.ReadRegisteredArtwork(userClock) is null, "Older registrations may omit the artwork executable.");
            userClockEntry.SetValue("ExecutablePath", userExecutable, RegistryValueKind.String);
            machineClockEntry.SetValue("ExecutablePath", machineExecutable, RegistryValueKind.String);
            Require(WindowsSettings.ReadRegisteredArtwork(userClock) == userExecutable &&
                WindowsSettings.ReadRegisteredArtwork(machineClock) == machineExecutable,
                "Artwork follows the selected publisher, suite, and scope.");
            userClockEntry.SetValue("ExecutablePath", @"TheaterClock\TheaterClock.exe", RegistryValueKind.String);
            machineClockEntry.SetValue("ExecutablePath", 42, RegistryValueKind.DWord);
            Require(WindowsSettings.ReadRegisteredArtwork(userClock) is null && WindowsSettings.ReadRegisteredArtwork(machineClock) is null,
                "Invalid optional artwork metadata is ignored.");
        }
        finally { hive.DeleteSubKeyTree(path, throwOnMissingSubKey: false); }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
