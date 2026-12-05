// Shared Updater Client (testing) - tests/Updater.Tests/LauncherQuickRollbackTests.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SharedUpdater;

internal static class LauncherQuickRollbackTests
{
    internal static void CheckEvidence()
    {
        var folder = Directory.CreateTempSubdirectory("Dlugosz-Updater-QuickRollback-");
        try
        {
            string directory = folder.FullName;
            const string transaction = "0987456812344b2d8811abfdc125478f";
            const string current = "1.1.0.35";
            const string previous = "1.1.0.34";
            const string sid = "S-1-5-21-1-2-3-1001";
            var target = new LauncherRegisteredTarget(InstallScope.User, directory, sid, current);
            var before = new Dictionary<string, string>();
            string active = Path.Combine(directory, "Launcher.exe");
            string manifest = Path.Combine(directory, "Launcher.install-manifest.json");
            string currentName = $"Launcher-R{current}.exe";
            string previousName = $"Launcher-R{previous}.exe";
            byte[] priorBytes = [4, 3, 2, 1];
            byte[] currentBytes = [1, 2, 3, 4];
            string priorHash = Write(previousName, priorBytes);
            before.Add("Launcher.exe", Write("Launcher.exe", currentBytes));
            before.Add(currentName, Write(currentName, currentBytes));
            foreach (var script in LauncherMaintenanceTrust.RequiredFiles)
                before.Add(script, Write(script, Encoding.UTF8.GetBytes(script)));
            const string companion = @"docs\Launcher.html";
            byte[] companionBytes = "original guide"u8.ToArray();
            before.Add(companion, Write(companion, companionBytes));

            string currentHash = before["Launcher.exe"];
            object Update() => new
            {
                SchemaVersion = 1,
                TransactionId = transaction,
                CommittedUtc = "2026-11-09T05:01:02.1234567Z",
                Previous = new { Version = previous, Sha256 = priorHash },
                Current = new { Version = current, Sha256 = currentHash }
            };

            WriteManifest(before, currentName, Update());
            var receipt = LauncherUpdateReceiptReader.Read(target, inspectRollback: true, out bool eligible);
            Require(receipt is { ActiveState: LauncherActiveState.MatchesReceipt } && !eligible,
                "Older receipts remain visible without offering quick rollback.");
            WriteManifest(before, currentName, Update(), new { SchemaVersion = 1, TransactionId = transaction });
            Require(LauncherUpdateReceiptReader.Read(target, inspectRollback: true, out eligible) == receipt && eligible,
                "A matching proof and exact executable and companion bytes make quick rollback available.");

            Write(companion, "edited guide"u8.ToArray());
            Require(LauncherUpdateReceiptReader.Read(target, inspectRollback: true, out eligible) == receipt && !eligible,
                "An edited companion file leaves the receipt available and removes quick rollback.");
            Write(companion, companionBytes);
            Write(previousName, currentBytes);
            Require(LauncherUpdateReceiptReader.Read(target, inspectRollback: true, out eligible) == receipt && !eligible,
                "A retained executable must match the exact previous digest.");
            Write(previousName, priorBytes);

            var unsafeInventory = new Dictionary<string, string>(before) { [@"..\outside.ps1"] = currentHash };
            WriteManifest(unsafeInventory, currentName, Update(), new { SchemaVersion = 1, TransactionId = transaction });
            Require(LauncherUpdateReceiptReader.Read(target, inspectRollback: true, out eligible) == receipt && !eligible,
                "Managed paths must remain below the registered installation.");
            var missingDependency = new Dictionary<string, string>(before);
            missingDependency.Remove("Lifecycle.ps1");
            WriteManifest(missingDependency, currentName, Update(), new { SchemaVersion = 1, TransactionId = transaction });
            Require(LauncherUpdateReceiptReader.Read(target, inspectRollback: true, out eligible) == receipt && !eligible,
                "Installed maintenance dependencies must all belong to the managed inventory.");
            WriteManifest(before, currentName, Update(), new { SchemaVersion = 1, TransactionId = Guid.NewGuid().ToString("N") });
            Require(LauncherUpdateReceiptReader.Read(target, inspectRollback: true, out eligible) == receipt && !eligible,
                "A quick-rollback marker only applies to its own update.");

            var restoredInventory = new Dictionary<string, string>(before)
            {
                ["Launcher.exe"] = priorHash,
                [previousName] = priorHash
            };
            restoredInventory.Remove(currentName);
            Write("Launcher.exe", priorBytes);
            object Restore(string id) => new { SchemaVersion = 1, TransactionId = id, Restored = new { Version = previous, Sha256 = priorHash } };
            WriteManifest(restoredInventory, previousName, lastRollback: Restore(transaction));
            var restoredTarget = target with { DisplayVersion = previous };
            Require(LauncherUpdateReceiptReader.Read(restoredTarget) is null &&
                LauncherRollback.MatchesRestoration(receipt!, LauncherUpdateReceiptReader.ReadLastRollback(restoredTarget)),
                "A rollback clears the pending receipt and must verify the exact restoration before any skip or relaunch.");
            Require(LauncherUpdateReceiptReader.ReadLastRollback(target) is null &&
                LauncherUpdateReceiptReader.ReadLastRollback(restoredTarget with { UserSid = sid + "0" }) is null,
                "The result must agree with the registered version and personal installation owner.");
            File.WriteAllBytes(active, currentBytes);
            Require(LauncherUpdateReceiptReader.ReadLastRollback(restoredTarget) is null,
                "A result with different active bytes is unverified.");
            File.WriteAllBytes(active, priorBytes);
            WriteManifest(restoredInventory, previousName, lastRollback: Restore(Guid.NewGuid().ToString("N")));
            Require(!LauncherRollback.MatchesRestoration(receipt!, LauncherUpdateReceiptReader.ReadLastRollback(restoredTarget)),
                "An earlier restoration of the same executable cannot certify this rollback.");

            string[] launchArguments = ["""--config "D:\Local Data\Żółw.toml" """, ""];
            Require(LauncherRollback.ReadRestartArguments(JsonSerializer.Serialize(new { RestartArguments = launchArguments }))
                ?.SequenceEqual(launchArguments) == true, "Maintenance returns the exact Windows argument line for each stopped instance.");
            Require(LauncherRollback.ReadRestartArguments("""{"RestartArguments":[]}""") is { Length: 0 } &&
                LauncherRollback.ReadRestartArguments("""{"RestartArguments":["a\u0000b"]}""") is null &&
                LauncherRollback.ReadRestartArguments("""{"RestartArguments":[false]}""") is null,
                "A clean default launch is distinct from malformed process arguments.");

            string Write(string relativePath, byte[] data)
            {
                string path = Path.Combine(directory, relativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, data);
                return Convert.ToHexString(SHA256.HashData(data));
            }

            void WriteManifest(Dictionary<string, string> files, string versioned, object? update = null,
                object? proof = null, object? lastRollback = null)
            {
                var data = new Dictionary<string, object>
                {
                    ["SchemaVersion"] = 1,
                    ["Files"] = files.Select(file => new { RelativePath = file.Key, Sha256 = file.Value }).ToArray(),
                    ["ActiveVersionedExecutable"] = versioned,
                    ["AliasKind"] = "Copy",
                    ["InstallScope"] = "CurrentUser",
                    ["InstallUserSid"] = sid
                };
                if (update is not null) data["LastUpdate"] = update;
                if (proof is not null) data["QuickRollback"] = proof;
                if (lastRollback is not null) data["LastRollback"] = lastRollback;
                File.WriteAllText(manifest, JsonSerializer.Serialize(data));
            }
        }
        finally { folder.Delete(recursive: true); }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
