// Shared Updater Client (Self-update) - src/Updater/UpdaterSelfInstall.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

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
    internal const string ResumeManualArgument = "--after-manual-updater-setup";
    private const string CleanupVariable = "DLUGOSZ_UPDATER_COMPLETED_STAGE";
    private const string ResultVariable = "DLUGOSZ_UPDATER_SETUP_RESULT";
    private const string ResultDetailVariable = "DLUGOSZ_UPDATER_SETUP_DETAIL";
    private const string SourceNameVariable = "DLUGOSZ_UPDATER_SOURCE_NAME";
    private const string SourceExecutableVariable = "DLUGOSZ_UPDATER_SOURCE_EXE";
    private const string SetupProductName = "Shared Updater Client Setup";
    private const string SetupName = "UpdaterSetup.exe";
    private const string LeaseName = "worker.lock";
    private const long MaximumSetupBytes = 64 * 1024 * 1024;
    private static readonly Version MinimumScopedSetup = new(1, 0, 9, 0);
    private static readonly string[] WorkerFiles = ["Updater.dll", "Updater.deps.json", "Updater.runtimeconfig.json"];
    private static readonly string[] StagingFiles = [SetupName, .. WorkerFiles, LeaseName];

    private enum SetupResult { Updated, Canceled, Failed }
    internal sealed record SetupOrigin(string? Name, string? Executable);

    internal static bool CanStart(Artifact artifact) => EligibleTargetVersion(artifact) is not null;

    internal static bool TryStart(Artifact artifact, UpdateTransport transport, SuiteIdentity requestingSuite,
        string? requestingTitle, InstallScope? applicationScope)
    {
        try
        {
            PrepareAndStartAsync(artifact, transport, requestingSuite, requestingTitle, applicationScope, manual: false, anchor: null,
                CancellationToken.None, progress: null).GetAwaiter().GetResult();
            return true;
        }
        catch (Exception error) when (IsHandoffError(error))
        {
            return false;
        }
    }

    internal static Task StartManualAsync(Artifact artifact, UpdateTransport transport, SuiteIdentity requestingSuite,
        string? requestingTitle, InstallScope? applicationScope,
        BrowserAnchor? anchor, CancellationToken cancellationToken, IProgress<string>? progress = null) =>
        Task.Run(() => PrepareAndStartAsync(artifact, transport, requestingSuite, requestingTitle, applicationScope, manual: true, anchor,
            cancellationToken, progress), cancellationToken);

    private static Version? EligibleTargetVersion(Artifact artifact) =>
        UpdaterSetupSignature.Available &&
        UpdatePolicy.CanInstallUpdater(artifact, UpdatePolicy.RunningUpdaterVersion, UpdatePolicy.NativePlatform) &&
        UpdatePolicy.TryReadNumericVersion(artifact.Version, out var version) && version >= MinimumScopedSetup ? version : null;

    private static async Task PrepareAndStartAsync(Artifact artifact, UpdateTransport transport, SuiteIdentity requestingSuite,
        string? requestingTitle,
        InstallScope? applicationScope, bool manual, BrowserAnchor? anchor, CancellationToken cancellationToken,
        IProgress<string>? progress)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (EligibleTargetVersion(artifact) is not Version targetVersion)
            throw new UpdateException("This package isn’t eligible for an in-place Updater upgrade.");

        string? stage = null;
        bool started = false;
        try
        {
            if (!CanRunUserExecutable())
                throw new UpdateException("Open the Updater without administrator privileges to start Setup.");
            var installed = ReadInstallation(InstallScope.User) ?? ReadInstallation(InstallScope.Machine);
            if (installed is null || !PathsMatch(installed.Path, Environment.ProcessPath) ||
                !UpdatePolicy.TryReadNumericVersion(UpdatePolicy.RunningUpdaterVersion, out var runningVersion) ||
                installed.Version != runningVersion || AnotherScopeRegistered(installed.Scope))
                throw new UpdateException("Couldn’t identify a single installed Updater to upgrade. Use Download… to save Setup.");
            if (AnotherUpdaterRunning(installed.Path, Environment.ProcessId))
                throw new UpdateException("Close the other Updater windows and try again.");

            // Use the muxer from the runtime hosting this framework-dependent application.
            // A detached worker must not hold an executable in the directory MSI replaces.
            string dotnet = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", "..", "dotnet.exe"));
            if (!File.Exists(dotnet))
                throw new UpdateException("Couldn’t find the .NET launcher for Updater Setup. Use Download… to save Setup.");

            string root = StagingRoot();
            Directory.CreateDirectory(root);
            if (IsReparsePoint(root))
                throw new IOException("The Updater staging directory is a reparse point.");
            foreach (var folder in new DirectoryInfo(root).EnumerateDirectories())
                if (folder.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-1))
                    TryRemoveStage(folder.FullName);

            stage = Path.Combine(root, Guid.NewGuid().ToString("N"));
            CreatePrivateStage(stage);
            if (IsReparsePoint(stage))
                throw new IOException("The Updater staging directory is a reparse point.");
            using var lease = new FileStream(Path.Combine(stage, LeaseName), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
            string setup = Path.Combine(stage, SetupName);
            progress?.Report($"Downloading Updater Client {artifact.Version}…");
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                deadline.CancelAfter(TimeSpan.FromMinutes(5));
                await transport.DownloadAsync(artifact, setup, deadline.Token).ConfigureAwait(false);
            }

            // Never start a worker for a payload the parent could not authenticate.
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report("Verifying the Updater Setup publisher…");
            using (var verified = File.Open(setup, FileMode.Open, FileAccess.Read, FileShare.Read))
                if (!IsApprovedSetup(verified, artifact.Size, artifact.Sha256, targetVersion))
                    throw new UpdateException("Couldn’t verify the Updater Setup publisher or version. Use Download… to save Setup for review.");

            foreach (string file in WorkerFiles)
                File.Copy(Path.Combine(AppContext.BaseDirectory, file), Path.Combine(stage, file));

            using var parent = Process.GetCurrentProcess();
            var worker = ProcessCommand(dotnet, "exec", Path.Combine(stage, WorkerFiles[0]), WorkerArgument,
                parent.Id.ToString(CultureInfo.InvariantCulture), parent.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture),
                ScopeArgument(installed.Scope), runningVersion.ToString(), targetVersion.ToString(), Convert.ToHexString(artifact.Sha256),
                artifact.Size.ToString(CultureInfo.InvariantCulture), installed.Path);
            foreach (string argument in ResumeArguments(requestingSuite, applicationScope, manual, anchor))
                worker.ArgumentList.Add(argument);
            worker.Environment[SourceNameVariable] = SetupOriginName(requestingSuite, requestingTitle);
            using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, WorkerEvent(stage, "Ready"));
            using var accepted = new EventWaitHandle(false, EventResetMode.ManualReset, WorkerEvent(stage, "Accepted"));
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report($"Starting {SetupProductName}…");
            using var process = Process.Start(worker);
            var waitTime = TimeSpan.FromSeconds(5);
            bool workerReady = process is not null && (cancellationToken.CanBeCanceled
                ? WaitHandle.WaitAny([ready, cancellationToken.WaitHandle], waitTime) == 0
                : ready.WaitOne(waitTime));
            cancellationToken.ThrowIfCancellationRequested();
            if (workerReady && !process!.HasExited)
            {
                // The Updater window can still pass its foreground permission before exiting.
                if (manual)
                    AllowSetForegroundWindow((uint)process.Id);
                started = accepted.Set();
            }
            if (!started)
                throw new UpdateException("Couldn’t start Updater Setup. Use Download… to save Setup.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new UpdateException("The Updater Setup download timed out.");
        }
        catch (Exception error) when (IsHandoffError(error) && error is not (UpdateException or OperationCanceledException))
        {
            throw new UpdateException("Couldn’t prepare Updater Setup. Use Download… to save Setup.");
        }
        finally
        {
            if (!started && stage is not null)
                TryRemoveStage(stage);
        }
    }

    internal static string[] ResumeArguments(SuiteIdentity identity, InstallScope? scope, bool manual, BrowserAnchor? anchor)
    {
        List<string> arguments = [manual ? ResumeManualArgument : ResumeArgument, identity.Publisher, identity.Suite];
        if (scope is { } selected)
            arguments.AddRange(["--scope", ScopeArgument(selected)]);
        if (manual && anchor is BrowserAnchor about)
            arguments.AddRange(["--anchor", unchecked((nuint)about.Window).ToString(CultureInfo.InvariantCulture),
                about.ProcessId.ToString(CultureInfo.InvariantCulture)]);
        return [.. arguments];
    }

    internal static int RunWorker(string[] args)
    {
        string stage = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        if (args.Length < 12 ||
            !int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out int parentId) || parentId <= 0 ||
            !long.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out long parentStart) || parentStart <= 0 ||
            ParseScope(args[3]) is not { } scope ||
            !UpdatePolicy.TryReadNumericVersion(args[4], out var previous) ||
            !UpdatePolicy.TryReadNumericVersion(args[5], out var target) || target <= previous || target < MinimumScopedSetup ||
            !long.TryParse(args[7], NumberStyles.None, CultureInfo.InvariantCulture, out long size) || size is <= 0 or > MaximumSetupBytes ||
            !Path.IsPathFullyQualified(args[8]) ||
            !Program.TryReadArguments(args[9..], out var invocation) || !invocation.Resuming)
            return 2;

        var (requestingSuite, manual, applicationScope, anchor, _, _, _) = invocation;
        var resumeArguments = ResumeArguments(requestingSuite, applicationScope, manual, anchor);
        string originalPath = args[8];
        bool privateStage = false;
        bool accepted = false;
        try
        {
            if (!CanRunUserExecutable() || !IsWorkerStage(stage))
                return 1;
            privateStage = true;
            accepted = AcceptHandoff(stage);
            if (!accepted)
                return 1;
            if (!ParentExited(parentId, parentStart))
                throw new UpdateException("Close the Updater window before trying Setup again.");

            // Serialize setup attempts even when more than one suite has a check in flight.
            using var gate = new Mutex(false, GateName(originalPath));
            if (!AcquireGate(gate, TimeSpan.FromMinutes(5)))
                throw new UpdateException("Another Updater Setup is busy. Try again after it closes.");
            try
            {
                var installation = ReadInstallation(scope);
                if (installation is null || installation.Version < previous || !PathsMatch(installation.Path, originalPath))
                    throw new UpdateException("Couldn’t find the installed Updater after closing it. Run Setup from the Updater information page.");
                SetupResult result;
                string? detail = null;
                try
                {
                    using var lease = File.Open(Path.Combine(stage, LeaseName), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                    var origin = ReadSetupOrigin(requestingSuite, applicationScope);
                    result = Install(stage, installation, previous, target, size, Convert.FromHexString(args[6]), manual, anchor, origin, out detail);
                }
                catch (Win32Exception error) when (IsSetupCanceled(error.NativeErrorCode)) { result = SetupResult.Canceled; }
                catch (Win32Exception error)
                {
                    result = SetupResult.Failed;
                    detail = $"Windows reported error {error.NativeErrorCode} during Updater Setup.";
                }
                catch (Exception error) when (IsHandoffError(error) || error is FormatException)
                {
                    result = SetupResult.Failed;
                    detail = $"The Updater Setup handoff failed (0x{error.HResult:X8}).";
                }

                var active = ReadInstallation(scope);
                if (active is null || active.Version < previous || !PathsMatch(active.Path, originalPath))
                    throw new UpdateException("Couldn’t reopen the Updater after Setup. Run Setup from the Updater information page.");
                var resume = ProcessCommand(active.Path, [.. resumeArguments]);
                resume.Environment[CleanupVariable] = Path.GetFileName(stage);
                if (manual)
                {
                    resume.Environment[ResultVariable] = result.ToString();
                    resume.Environment[ResultDetailVariable] = detail;
                }
                using var process = Process.Start(resume) ??
                    throw new UpdateException("Couldn’t reopen the Updater after Setup. Choose Check now in your app to try again.");
                return result == SetupResult.Updated ? 0 : 1;
            }
            finally { gate.ReleaseMutex(); }
        }
        catch (Exception error) when (IsHandoffError(error))
        {
            if (manual && accepted)
                MessageBox.Show(error is UpdateException ? error.Message :
                    "Couldn’t reopen the Updater after Setup. Choose Check now in your app to try again.",
                    SetupProductName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return 1;
        }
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
        if (!Guid.TryParseExact(token, "N", out _) || !CanRunUserExecutable())
            return;

        string stage = Path.Combine(StagingRoot(), token!);
        // The parent may still be unwinding WinForms/.NET startup state as this process starts.
        for (int attempt = 0; attempt < 20 && !TryRemoveStage(stage); attempt++)
            Thread.Sleep(50);
    }

    internal static PackageStatus? ReadResumeNotice()
    {
        string? result = Environment.GetEnvironmentVariable(ResultVariable);
        string? detail = Environment.GetEnvironmentVariable(ResultDetailVariable);
        Environment.SetEnvironmentVariable(ResultVariable, null);
        Environment.SetEnvironmentVariable(ResultDetailVariable, null);
        return result switch
        {
            nameof(SetupResult.Updated) => new("Updater Client was upgraded.", PackageStatusKind.Success),
            nameof(SetupResult.Canceled) => new("Updater Setup was canceled."),
            nameof(SetupResult.Failed) => new((detail is { Length: > 0 and <= 200 }
                ? detail : "Updater Setup couldn’t complete.") + " Use Download… to save Setup or try again.", PackageStatusKind.Error),
            _ => null,
        };
    }

    private static SetupResult Install(string stage, Installation installed, Version previous, Version target, long size, byte[] digest,
        bool manual, BrowserAnchor? anchor, SetupOrigin origin, out string? detail)
    {
        detail = null;
        var active = ReadInstallation(installed.Scope);
        if (active is null || !PathsMatch(active.Path, installed.Path) || active.Version != previous ||
            AnotherScopeRegistered(installed.Scope))
        {
            detail = "The installed Updater changed before Setup started.";
            return SetupResult.Failed;
        }
        if (!WaitForOtherUpdatersToClose(installed.Path))
        {
            detail = "Another Updater process was running when Setup tried to start.";
            return SetupResult.Failed;
        }

        string setup = Path.Combine(stage, SetupName);
        using var file = File.Open(setup, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (!IsApprovedSetup(file, size, digest, target))
        {
            detail = "The staged Updater Setup no longer passes verification.";
            return SetupResult.Failed;
        }

        // Only this private, still-locked copy has passed both the digest and signer checks.
        File.Delete(setup + ":Zone.Identifier");
        using var process = Process.Start(SetupCommand(setup, installed.Scope, manual, origin));
        if (process is null)
        {
            detail = "Windows did not start Updater Setup.";
            return SetupResult.Failed;
        }
        if (manual)
        {
            AllowSetForegroundWindow((uint)process.Id);
            YieldForegroundAbout(anchor, GetForegroundWindow());
        }
        process.WaitForExit();

        var replacement = ReadInstallation(installed.Scope);
        if (process.ExitCode == 0 && replacement is not null && PathsMatch(replacement.Path, installed.Path) &&
            replacement.Version == target && replacement.Version > previous)
            return SetupResult.Updated;
        if (IsSetupCanceled(process.ExitCode))
            return SetupResult.Canceled;
        detail = process.ExitCode == 0
            ? "Setup exited successfully, but the installed Updater version could not be verified."
            : $"Updater Setup exited with error 0x{process.ExitCode:X8}.";
        return SetupResult.Failed;
    }

    internal static string? SetupOriginName(SuiteIdentity identity, string? title)
    {
        if (identity.IsLauncher)
            return "Długosz Launcher";
        return title?.Trim() is { Length: > 0 and <= 80 } name && name != identity.Suite &&
            !name.Any(character => character is '[' or ']' || char.GetUnicodeCategory(character) is
                UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            ? name : null;
    }

    private static SetupOrigin ReadSetupOrigin(SuiteIdentity identity, InstallScope? scope)
    {
        string? name = SetupOriginName(identity, Environment.GetEnvironmentVariable(SourceNameVariable));
        string? executable = null;
        if (identity.IsLauncher)
        {
            try
            {
                var target = LauncherUpdateReceiptReader.ReadRegisteredTarget(scope ?? InstallScope.User);
                if (target is null && scope is null)
                    target = LauncherUpdateReceiptReader.ReadRegisteredTarget(InstallScope.Machine);
                if (target is not null)
                    executable = LauncherUpdateReceiptReader.FindArtworkExecutable(target);
            }
            catch (Exception error) when (IsHandoffError(error)) { }
        }
        return new(name, executable);
    }

    internal static ProcessStartInfo SetupCommand(string setup, InstallScope scope, bool manual, SetupOrigin? origin = null)
    {
        string upgradeScope = scope == InstallScope.Machine ? "PerMachine" : "PerUser";
        var command = ProcessCommand(setup, "/norestart", $"UpdaterUpgradeScope={upgradeScope}");
        // Let the user confirm an all-users upgrade in Setup before Burn requests elevation.
        if (!manual && scope == InstallScope.User)
            command.ArgumentList.Insert(0, "/passive");
        command.Environment[SourceNameVariable] = origin?.Name;
        command.Environment[SourceExecutableVariable] = origin?.Executable;
        return command;
    }

    // Burn can return a Win32 status directly or as an HRESULT.
    private static bool IsSetupCanceled(int code) =>
        code is 1223 or 1602 or unchecked((int)0x800704C7) or unchecked((int)0x80070642);

    internal static void YieldForegroundAbout(BrowserAnchor? anchor, nint foreground)
    {
        if (anchor is not BrowserAnchor about || foreground != about.Window || !BrowserPlacement.TryReadAnchor(about, out _))
            return;

        // Burn starts a separate UI process. Make space only when the original
        // About window still has focus, without moving it or activating another app.
        const int bottom = 1;
        const uint noSize = 0x0001, noMove = 0x0002, noActivate = 0x0010, noOwnerZOrder = 0x0200, asyncWindowPos = 0x4000;
        SetWindowPos(about.Window, bottom, 0, 0, 0, 0, noSize | noMove | noActivate | noOwnerZOrder | asyncWindowPos);
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(uint processId);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowPos(nint window, nint insertAfter, int x, int y, int width, int height, uint flags);

    private static bool IsApprovedSetup(FileStream file, long size, byte[] digest, Version target)
    {
        if (file.Length != size || !CryptographicOperations.FixedTimeEquals(SHA256.HashData(file), digest))
            return false;
        file.Position = 0;
        if (!UpdaterSetupSignature.IsTrusted(file))
            return false;
        var metadata = FileVersionInfo.GetVersionInfo(file.Name);
        return metadata.ProductName == SetupProductName &&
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

    private static bool WaitForOtherUpdatersToClose(string path)
    {
        // Closing the catalog can reactivate the product's About dialog, which may
        // start a short-lived Updater process to refresh its review status.
        var elapsed = Stopwatch.StartNew();
        while (AnotherUpdaterRunning(path, 0))
        {
            if (elapsed.Elapsed >= TimeSpan.FromSeconds(2))
                return false;
            Thread.Sleep(75);
        }
        return true;
    }

    private static bool AnotherUpdaterRunning(string path, int exclude)
    {
        const uint queryLimitedInformation = 0x1000;
        const int invalidParameter = 87;
        const uint stillActive = 259;
        var processes = Process.GetProcessesByName("Updater");
        try
        {
            StringBuilder? image = null;
            foreach (var process in processes)
            {
                if (process.Id == exclude)
                    continue;

                // Other products use Updater.exe too. Reading the image path only
                // requires limited process access, even across sessions.
                using var handle = OpenProcess(queryLimitedInformation, false, process.Id);
                if (handle.IsInvalid)
                {
                    if (Marshal.GetLastPInvokeError() == invalidParameter)
                        continue; // The enumerated process has already exited.
                    return true; // Its image could be the installed Updater.
                }

                image ??= new StringBuilder(32768);
                image.Clear();
                uint length = (uint)image.Capacity;
                if (QueryFullProcessImageNameW(handle, 0, image, ref length) && !PathsMatch(image.ToString(), path))
                    continue;
                if (!GetExitCodeProcess(handle, out uint exitCode) || exitCode == stillActive)
                    return true;
            }
            return false;
        }
        finally { foreach (var process in processes) process.Dispose(); }
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int id);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder name, ref uint size);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint exitCode);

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

    internal static bool CanRunUserExecutable()
    {
        const int tokenElevation = 20;
        using var identity = WindowsIdentity.GetCurrent();
        // An executable selected from a user-writable location or setting must not inherit an elevated token.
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
