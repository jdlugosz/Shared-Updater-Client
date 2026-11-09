using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace SharedUpdater;

internal static class UpdaterSelfInstall
{
    internal const string WorkerArgument = "--install-updater-worker";
    internal const string ResumeArgument = "--after-updater-setup";
    private const string CleanupVariable = "DLUGOSZ_UPDATER_COMPLETED_STAGE";
    private const string SetupName = "UpdaterSetup.exe";
    private const string LeaseName = "worker.lock";
    private const long MaximumSetupBytes = 64 * 1024 * 1024;
    private static readonly Version MinimumScopedSetup = new(1, 0, 9, 0);
    private static readonly string[] WorkerFiles = ["Updater.dll", "Updater.deps.json", "Updater.runtimeconfig.json"];
    private static readonly string[] StagingFiles = [SetupName, .. WorkerFiles, LeaseName];

    internal static bool TryStart(Artifact artifact, UpdateTransport transport, string suite, InstallScope? applicationScope)
    {
        if (!UpdaterSetupSignature.Available ||
            !UpdatePolicy.CanInstallUpdater(artifact, UpdatePolicy.RunningUpdaterVersion, UpdatePolicy.NativePlatform) ||
            !UpdatePolicy.TryReadNumericVersion(artifact.Version, out var targetVersion) || targetVersion < MinimumScopedSetup)
            return false;

        string? stage = null;
        bool started = false;
        try
        {
            if (!CanRunPrivateWorker())
                return false;
            var installed = ReadInstallation(InstallScope.User) ?? ReadInstallation(InstallScope.Machine);
            if (installed is null || !PathsMatch(installed.Path, Environment.ProcessPath) ||
                !UpdatePolicy.TryReadNumericVersion(UpdatePolicy.RunningUpdaterVersion, out var runningVersion) ||
                installed.Version != runningVersion || AnotherScopeRegistered(installed.Scope) ||
                AnotherUpdaterRunning(installed.Path, Environment.ProcessId))
                return false;

            // Use the muxer from the runtime hosting this framework-dependent application.
            // A detached worker must not hold an executable in the directory MSI replaces.
            string dotnet = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", "dotnet.exe"));
            if (!File.Exists(dotnet))
                return false;

            string root = StagingRoot();
            Directory.CreateDirectory(root);
            if (IsReparsePoint(root))
                return false;
            foreach (var folder in new DirectoryInfo(root).EnumerateDirectories())
                if (folder.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1))
                    TryRemoveStage(folder.FullName);

            stage = Path.Combine(root, Guid.NewGuid().ToString("N"));
            CreatePrivateStage(stage);
            if (IsReparsePoint(stage))
                return false;
            using var lease = new FileStream(Path.Combine(stage, LeaseName), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            string setup = Path.Combine(stage, SetupName);
            using (var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5)))
                transport.DownloadAsync(artifact, setup, deadline.Token).GetAwaiter().GetResult();

            // Never start a worker for a payload the parent could not authenticate.
            using (var verified = File.Open(setup, FileMode.Open, FileAccess.Read, FileShare.Read))
                if (!IsApprovedSetup(verified, artifact.Size, artifact.Sha256, targetVersion))
                    return false;

            foreach (string file in WorkerFiles)
                File.Copy(Path.Combine(AppContext.BaseDirectory, file), Path.Combine(stage, file));

            using var parent = Process.GetCurrentProcess();
            var worker = ProcessCommand(dotnet, "exec", Path.Combine(stage, WorkerFiles[0]), WorkerArgument,
                parent.Id.ToString(CultureInfo.InvariantCulture), parent.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture),
                ScopeArgument(installed.Scope), runningVersion.ToString(), targetVersion.ToString(), Convert.ToHexString(artifact.Sha256),
                artifact.Size.ToString(CultureInfo.InvariantCulture), suite, applicationScope is { } appScope ? ScopeArgument(appScope) : "-",
                installed.Path);
            using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, WorkerEvent(stage, "Ready"));
            using var accepted = new EventWaitHandle(false, EventResetMode.ManualReset, WorkerEvent(stage, "Accepted"));
            using var process = Process.Start(worker);
            started = process is not null && ready.WaitOne(TimeSpan.FromSeconds(5)) && !process.HasExited && accepted.Set();
            return started;
        }
        catch (Exception error) when (IsHandoffError(error))
        {
            return false;
        }
        finally
        {
            if (!started && stage is not null)
                TryRemoveStage(stage);
        }
    }

    internal static int RunWorker(string[] args)
    {
        string stage = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        if (args.Length != 11 ||
            !int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out int parentId) || parentId <= 0 ||
            !long.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out long parentStart) || parentStart <= 0 ||
            ParseScope(args[3]) is not { } scope ||
            !UpdatePolicy.TryReadNumericVersion(args[4], out var previous) ||
            !UpdatePolicy.TryReadNumericVersion(args[5], out var target) || target <= previous || target < MinimumScopedSetup ||
            !long.TryParse(args[7], NumberStyles.None, CultureInfo.InvariantCulture, out long size) || size is <= 0 or > MaximumSetupBytes ||
            !Protocol.IsIdentifier(args[8], suite: true) || (args[9] != "-" && ParseScope(args[9]) is null) ||
            !Path.IsPathFullyQualified(args[10]))
            return 2;

        string originalPath = args[10];
        bool privateStage = false;
        try
        {
            if (!CanRunPrivateWorker() || !IsWorkerStage(stage))
                return 1;
            privateStage = true;
            if (!AcceptHandoff(stage) || !ParentExited(parentId, parentStart))
                return 1;

            // Serialize setup attempts even when more than one suite has a check in flight.
            using var gate = new Mutex(false, GateName(originalPath));
            if (!AcquireGate(gate, TimeSpan.FromMinutes(5)))
                return 1;
            try
            {
                var installation = ReadInstallation(scope);
                if (installation is null || installation.Version < previous || !PathsMatch(installation.Path, originalPath))
                    return 1;
                bool updated;
                try
                {
                    using var lease = File.Open(Path.Combine(stage, LeaseName), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                    updated = Install(stage, installation, previous, target, size, Convert.FromHexString(args[6]));
                }
                catch (Exception error) when (IsHandoffError(error) || error is FormatException) { updated = false; }

                var active = ReadInstallation(scope);
                if (active is null || active.Version < previous || !PathsMatch(active.Path, originalPath))
                    return 1;
                var resume = ProcessCommand(active.Path, ResumeArgument, args[8]);
                if (args[9] != "-")
                {
                    resume.ArgumentList.Add("--scope");
                    resume.ArgumentList.Add(args[9]);
                }
                resume.Environment[CleanupVariable] = Path.GetFileName(stage);
                using var process = Process.Start(resume);
                return updated && process is not null ? 0 : 1;
            }
            finally { gate.ReleaseMutex(); }
        }
        catch (Exception error) when (IsHandoffError(error)) { return 1; }
        finally
        {
            // The framework keeps the worker DLL mapped until exit. The resumed check
            // reclaims whatever is still locked after the worker deletes the setup.
            if (privateStage)
                TryRemoveStage(stage);
        }
    }

    internal static bool IsInstallationUpdating()
    {
        if (Environment.ProcessPath is not string path)
            return false;
        try
        {
            if (!Mutex.TryOpenExisting(GateName(path), out var gate))
                return false;
            using (gate)
            {
                if (!AcquireGate(gate, TimeSpan.Zero))
                    return true;
                gate.ReleaseMutex();
                return false;
            }
        }
        catch (UnauthorizedAccessException) { return true; } // Another user's installer may own the gate.
    }

    internal static void CleanAfterResume()
    {
        string? token = Environment.GetEnvironmentVariable(CleanupVariable);
        Environment.SetEnvironmentVariable(CleanupVariable, null);
        if (!Guid.TryParseExact(token, "N", out _) || !CanRunPrivateWorker())
            return;

        string stage = Path.Combine(StagingRoot(), token!);
        // The parent may still be unwinding WinForms/.NET startup state as this process starts.
        for (int attempt = 0; attempt < 20 && !TryRemoveStage(stage); attempt++)
            Thread.Sleep(50);
    }

    private static bool Install(string stage, Installation installed, Version previous, Version target, long size, byte[] digest)
    {
        var active = ReadInstallation(installed.Scope);
        if (active is null || !PathsMatch(active.Path, installed.Path) || active.Version != previous ||
            AnotherScopeRegistered(installed.Scope) || AnotherUpdaterRunning(installed.Path, 0))
            return false;

        string setup = Path.Combine(stage, SetupName);
        using var file = File.Open(setup, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!IsApprovedSetup(file, size, digest, target))
            return false;

        // Only this private, still-locked copy has passed both the digest and signer checks.
        File.Delete(setup + ":Zone.Identifier");
        string scope = installed.Scope == InstallScope.Machine ? "PerMachine" : "PerUser";
        var command = ProcessCommand(setup, "/passive", "/norestart", $"UpdaterUpgradeScope={scope}");
        using var process = Process.Start(command);
        if (process is null)
            return false;
        process.WaitForExit();

        var replacement = ReadInstallation(installed.Scope);
        return process.ExitCode == 0 && replacement is not null &&
            PathsMatch(replacement.Path, installed.Path) && replacement.Version == target && replacement.Version > previous;
    }

    private static bool IsApprovedSetup(FileStream file, long size, byte[] digest, Version target)
    {
        if (file.Length != size || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(file), digest))
            return false;
        file.Position = 0;
        if (!UpdaterSetupSignature.IsTrusted(file))
            return false;
        var metadata = FileVersionInfo.GetVersionInfo(file.Name);
        return metadata.ProductName == "Shared Updater Client Setup" &&
            new Version(metadata.ProductMajorPart, metadata.ProductMinorPart, metadata.ProductBuildPart, metadata.ProductPrivatePart) == target;
    }

    private static ProcessStartInfo ProcessCommand(string executable, params string[] arguments)
    {
        var command = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(executable),
        };
        foreach (string argument in arguments)
            command.ArgumentList.Add(argument);
        return command;
    }

    private static bool ParentExited(int id, long startTime)
    {
        Process process;
        try { process = Process.GetProcessById(id); }
        catch (ArgumentException) { return true; }
        using (process)
        {
            try { return process.StartTime.ToUniversalTime().Ticks != startTime || process.WaitForExit(30000); }
            catch (InvalidOperationException) { return true; }
        }
    }

    private static bool AnotherUpdaterRunning(string path, int exclude)
    {
        var processes = Process.GetProcessesByName("Updater");
        try
        {
            foreach (var process in processes)
            {
                if (process.Id == exclude || process.HasExited)
                    continue;
                try
                {
                    if (PathsMatch(process.MainModule?.FileName, path))
                        return true;
                }
                catch (InvalidOperationException) { } // The process exited between inspection calls.
                catch (Win32Exception) { return true; } // An inaccessible Updater might be the same machine copy.
            }
            return false;
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    private sealed record Installation(InstallScope Scope, string Path, Version Version);

    private static Installation? ReadInstallation(InstallScope scope)
    {
        using var key = OpenRegistration(scope);
        if (key?.GetValue("ExecutablePath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string path ||
            !Path.IsPathFullyQualified(path) || !string.Equals(Path.GetFileName(path), "Updater.exe", StringComparison.OrdinalIgnoreCase) ||
            !UpdatePolicy.TryReadNumericVersion(key.GetValue("Version") as string, out var version) ||
            ReadFileVersion(path) != version || ReadFileVersion(Path.ChangeExtension(path, ".dll")) != version)
            return null;
        return new Installation(scope, Path.GetFullPath(path), version);
    }

    private static Version? ReadFileVersion(string path)
    {
        if (!File.Exists(path))
            return null;
        var metadata = FileVersionInfo.GetVersionInfo(path);
        return new Version(metadata.FileMajorPart, metadata.FileMinorPart, metadata.FileBuildPart, metadata.FilePrivatePart);
    }

    private static bool AnotherScopeRegistered(InstallScope scope)
    {
        using var key = OpenRegistration(scope == InstallScope.User ? InstallScope.Machine : InstallScope.User);
        return key is not null;
    }

    private static RegistryKey? OpenRegistration(InstallScope scope)
    {
        using var hive = RegistryKey.OpenBaseKey(scope == InstallScope.User ? RegistryHive.CurrentUser : RegistryHive.LocalMachine,
            RegistryView.Registry64);
        return hive.OpenSubKey(@"Software\Długosz\Updater\Client");
    }

    private static bool PathsMatch(string? path, string? other) => path is not null && other is not null &&
        string.Equals(Path.GetFullPath(path), Path.GetFullPath(other), StringComparison.OrdinalIgnoreCase);

    private static string GateName(string path)
    {
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));
        return $@"Global\Dlugosz.SharedUpdater.Setup.{key}";
    }

    private static bool AcquireGate(Mutex gate, TimeSpan timeout)
    {
        try { return gate.WaitOne(timeout); }
        catch (AbandonedMutexException) { return true; }
    }

    private static string WorkerEvent(string stage, string phase) =>
        $@"Local\Dlugosz.SharedUpdater.Worker.{Path.GetFileName(stage)}.{phase}";

    private static bool AcceptHandoff(string stage)
    {
        // Don't let the check exit until its replacement worker has reached managed code.
        // The second event prevents a slow worker from taking over after the check times out.
        using var ready = EventWaitHandle.OpenExisting(WorkerEvent(stage, "Ready"));
        using var accepted = EventWaitHandle.OpenExisting(WorkerEvent(stage, "Accepted"));
        return ready.Set() && accepted.WaitOne(TimeSpan.FromSeconds(10));
    }

    private static bool CanRunPrivateWorker()
    {
        const int tokenElevation = 20;
        using var identity = WindowsIdentity.GetCurrent();
        // A helper in a user-writable location must not inherit an elevated token.
        return !identity.IsSystem && GetTokenInformation(identity.AccessToken, tokenElevation, out int elevated, sizeof(int), out _) && elevated == 0;
    }

    [DllImport("advapi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int infoClass,
        out int value, int size, out int actual);

    private static string ScopeArgument(InstallScope scope) => scope == InstallScope.Machine ? "machine" : "user";

    private static InstallScope? ParseScope(string scope) => scope switch
    {
        "machine" => InstallScope.Machine,
        "user" => InstallScope.User,
        _ => null,
    };

    private static string StagingRoot() => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Długosz", "Updater", "SelfInstall");

    private static bool IsReparsePoint(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;

    private static bool IsWorkerStage(string path) => Guid.TryParseExact(Path.GetFileName(path), "N", out _) &&
        PathsMatch(Path.GetDirectoryName(path), StagingRoot()) && !IsReparsePoint(StagingRoot()) && !IsReparsePoint(path);

    private static void CreatePrivateStage(string path)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sid in new[] { identity.User!, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                     new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null) })
            security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        new DirectoryInfo(path).Create(security);
    }

    private static bool TryRemoveStage(string path)
    {
        try
        {
            if (!Directory.Exists(path))
                return true;
            if (!IsWorkerStage(path))
                return false;
            using (File.Open(Path.Combine(path, LeaseName), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                // Do not follow nested directories or delete unrelated contents.
                foreach (string file in StagingFiles)
                {
                    if (file == LeaseName)
                        continue;
                    try { File.Delete(Path.Combine(path, file)); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            File.Delete(Path.Combine(path, LeaseName));
            Directory.Delete(path);
            return true;
        }
        catch (Exception error) when (IsHandoffError(error)) { return false; }
    }

    private static bool IsHandoffError(Exception error) => error is IOException or UnauthorizedAccessException or
        SecurityException or InvalidOperationException or ArgumentException or Win32Exception or UpdateException or
        OperationCanceledException or CryptographicException or EntryPointNotFoundException or DllNotFoundException or
        WaitHandleCannotBeOpenedException;
}
