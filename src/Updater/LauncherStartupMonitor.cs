// Shared Updater Client (Launcher recovery) - src/Updater/LauncherStartupMonitor.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SharedUpdater;

internal enum LauncherStartupKind { Settings, Failed, Slow, Unverified }
internal sealed record LauncherSettingsFile(string Path, int? Line = null, int? Column = null);
internal sealed record LauncherStartupIssue(LauncherStartupKind Kind, string Detail, LauncherSettingsFile[]? SettingsFiles = null,
    string[]? RetryArguments = null);

internal static class LauncherStartupMonitor
{
    private const int DiagnosticBytes = 4096;
    private static readonly TimeSpan StartupInterval = TimeSpan.FromSeconds(15);

    // A null result means the requested starts all reported readiness or Setup left Launcher stopped.
    internal static LauncherStartupIssue? Watch(LauncherUpdateReceipt receipt, LauncherStartupPlan plan)
    {
        if (plan.Scope != receipt.Target.Scope)
            return Unverified();
        if (plan.Arguments.Length == 0)
            return null;
        try
        {
            var target = LauncherUpdateReceiptReader.ReadRegisteredTarget(receipt.Target.Scope);
            if (target is null || LauncherUpdateReceiptReader.Read(target) != receipt ||
                receipt.ActiveState != LauncherActiveState.MatchesReceipt)
                return Unverified();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or Win32Exception)
        {
            return Unverified();
        }

        return WatchLaunches(Path.Combine(receipt.Target.Directory, "Launcher.exe"), plan.Arguments, StartupInterval, KeepWaiting);
    }

    internal static LauncherStartupIssue? WatchLaunches(string executable, IReadOnlyList<string> argumentsList,
        TimeSpan startupInterval, Func<int, bool> keepWaiting)
    {
        var pending = new List<Launch>();
        var failures = new LauncherStartupIssue?[argumentsList.Count];
        LauncherStartupIssue? slow = null;
        try
        {
            for (int index = 0; index < argumentsList.Count; index++)
            {
                try { pending.Add(Launch.Start(executable, argumentsList[index], index)); }
                catch (Win32Exception error)
                {
                    failures[index] = new(LauncherStartupKind.Failed, $"Windows could not start Launcher. {error.Message}");
                }
            }

            while (pending.Count != 0)
            {
                var timer = Stopwatch.StartNew();
                while (pending.Count != 0 && timer.Elapsed < startupInterval)
                {
                    Poll(pending, failures);
                    if (pending.Count != 0)
                        Thread.Sleep(50);
                }
                Poll(pending, failures);
                if (pending.Count == 0)
                    break;
                if (!keepWaiting(pending.Count))
                {
                    slow = new(LauncherStartupKind.Slow, pending.Count == 1
                        ? "Launcher hasn’t finished starting." : $"{pending.Count} Launcher instances haven’t finished starting.");
                    break;
                }
            }
        }
        finally
        {
            foreach (var launch in pending)
                launch.Dispose();
        }

        var issues = failures.OfType<LauncherStartupIssue>().ToList();
        if (slow is not null)
            issues.Add(slow);
        if (issues.Count == 0)
            return null;
        var kind = issues.Any(issue => issue.Kind == LauncherStartupKind.Failed) ? LauncherStartupKind.Failed :
            slow is not null ? LauncherStartupKind.Slow : LauncherStartupKind.Settings;
        var files = issues.SelectMany(issue => issue.SettingsFiles ?? [])
            .GroupBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.FirstOrDefault(file => file.Line is not null) ?? group.First()).ToArray();
        var retry = slow is null ? argumentsList.Where((_, index) => failures[index] is not null).ToArray() : null;
        return new(kind, string.Join("\n\n", issues.Select(issue => issue.Detail).Distinct()),
            files.Length == 0 ? null : files, retry);
    }

    private static LauncherStartupIssue Unverified() =>
        new(LauncherStartupKind.Unverified, "Updater couldn’t verify the launch request from Setup. Open Launcher from Start to try it.");

    private static bool KeepWaiting(int count)
    {
        var wait = new TaskDialogButton("Keep waiting");
        var review = new TaskDialogButton("Review update");
        return TaskDialog.ShowDialog(new TaskDialogPage
        {
            Caption = UpdaterWindowTitle.Launcher,
            Heading = "Launcher is taking longer to start",
            Text = count == 1 ? "The new Launcher is still starting." : $"{count} Launcher instances are still starting.",
            Buttons = { wait, review },
            DefaultButton = wait,
            AllowCancel = true
        }) == wait;
    }

    private static void Poll(List<Launch> pending, LauncherStartupIssue?[] failures)
    {
        for (int index = pending.Count - 1; index >= 0; index--)
        {
            var launch = pending[index];
            bool exited = WaitForSingleObject(launch.Process, 0) == 0;
            if (WaitForSingleObject(launch.Ready, 0) != 0)
            {
                if (!exited)
                    continue;
                uint? exitCode = GetExitCodeProcess(launch.Process, out uint code) ? code : null;
                failures[launch.Index] = ClassifyExit(launch.ReadDiagnostic(), exitCode);
            }
            pending.RemoveAt(index);
            launch.Dispose();
        }
    }

    internal static LauncherStartupIssue ClassifyExit(string diagnostic, uint? exitCode)
    {
        const string settings = "settings\n", startup = "startup\n";
        if (diagnostic.StartsWith(settings, StringComparison.Ordinal) && diagnostic.Length > settings.Length)
        {
            const string filePrefix = "Settings file: ";
            string detail = diagnostic[settings.Length..];
            int separator = detail.IndexOf("\n\n", StringComparison.Ordinal);
            if (detail.StartsWith(filePrefix, StringComparison.Ordinal) && separator > filePrefix.Length &&
                separator + 2 < detail.Length)
            {
                string? path = GetEditableSettingsPath(detail[filePrefix.Length..separator]);
                if (path is not null)
                {
                    string message = detail[(separator + 2)..];
                    var file = ReadSettingsLocation(path, ref message);
                    return new(LauncherStartupKind.Settings, message, SettingsFiles: [file]);
                }
            }
            return new(LauncherStartupKind.Settings, detail);
        }
        if (diagnostic.StartsWith(startup, StringComparison.Ordinal) && diagnostic.Length > startup.Length)
            return new(LauncherStartupKind.Failed, diagnostic[startup.Length..]);
        return new(LauncherStartupKind.Failed, exitCode is { } code
            ? $"Launcher exited before it was ready (exit code {code})." : "Launcher exited before it was ready.");
    }

    private static LauncherSettingsFile ReadSettingsLocation(string path, ref string message)
    {
        const string prefix = "Settings location: ";
        int end = message.IndexOf("\n\n", StringComparison.Ordinal);
        if (message.StartsWith(prefix, StringComparison.Ordinal) && end > prefix.Length && end + 2 < message.Length)
        {
            var position = message.AsSpan(prefix.Length, end - prefix.Length);
            int delimiter = position.IndexOf(':');
            if (delimiter > 0 &&
                int.TryParse(position[..delimiter], NumberStyles.None, CultureInfo.InvariantCulture, out int line) && line > 0 &&
                int.TryParse(position[(delimiter + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int column) && column > 0)
            {
                message = message[(end + 2)..];
                return new(path, line, column);
            }
        }
        return new(path);
    }

    internal static string? GetEditableSettingsPath(string path)
    {
        // Use a normal drive-qualified filename. Extended/device paths, UNC names,
        // alternate streams and control characters cannot be editor targets here.
        if (path.Length <= 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\' ||
            path.AsSpan(3).IndexOfAny("<>:\"/|?*") >= 0 || path.Any(char.IsControl))
            return null;
        try
        {
            string fullPath = Path.GetFullPath(path);
            if (!string.Equals(fullPath, path, StringComparison.OrdinalIgnoreCase))
                return null;
            const FileAttributes unsupported = FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Device;
            return (File.GetAttributes(fullPath) & unsupported) == 0 ? fullPath : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException)
        {
            return null;
        }
    }

    private sealed class Launch(SafeFileHandle process, SafeFileHandle ready, SafeFileHandle errorRead, int index) : IDisposable
    {
        internal SafeFileHandle Process => process;
        internal SafeFileHandle Ready => ready;
        internal int Index => index;

        internal static Launch Start(string executable, string arguments, int index)
        {
            var security = new SecurityAttributes { Size = Marshal.SizeOf<SecurityAttributes>(), Inherit = 1 };
            var ready = CreateEventW(ref security, true, false, null);
            SafeFileHandle? errorRead = null;
            try
            {
                if (ready.IsInvalid || !CreatePipe(out errorRead, out var writer, ref security, DiagnosticBytes))
                    throw new Win32Exception();
                using (writer)
                {
                    if (!SetHandleInformation(errorRead, 1, 0))
                        throw new Win32Exception();
                    return new(StartChild(executable, arguments, ready, writer), ready, errorRead, index);
                }
            }
            catch
            {
                ready.Dispose();
                errorRead?.Dispose();
                throw;
            }
        }

        internal string ReadDiagnostic()
        {
            byte[] bytes = new byte[DiagnosticBytes];
            if (!PeekNamedPipe(errorRead, 0, 0, 0, out uint available, 0) || available == 0 ||
                !ReadFile(errorRead, bytes, Math.Min(available, DiagnosticBytes), out uint read, 0))
                return "";
            return Encoding.Unicode.GetString(bytes, 0, (int)read & ~1);
        }

        public void Dispose()
        {
            process.Dispose();
            ready.Dispose();
            errorRead.Dispose();
        }
    }

    private static SafeFileHandle StartChild(string executable, string arguments, SafeFileHandle ready, SafeFileHandle writer)
    {
        nuint size = 0;
        InitializeProcThreadAttributeList(0, 1, 0, ref size);
        if (size == 0)
            throw new Win32Exception();
        nint attributes = Marshal.AllocHGlobal(checked((nint)size));
        bool initialized = false;
        nint handles = 0;
        try
        {
            if (!InitializeProcThreadAttributeList(attributes, 1, 0, ref size))
                throw new Win32Exception();
            initialized = true;
            handles = Marshal.AllocHGlobal(2 * IntPtr.Size);
            Marshal.WriteIntPtr(handles, ready.DangerousGetHandle());
            Marshal.WriteIntPtr(handles, IntPtr.Size, writer.DangerousGetHandle());
            const int handleList = 0x00020002;
            if (!UpdateProcThreadAttribute(attributes, 0, handleList, handles, (nuint)(2 * IntPtr.Size), 0, 0))
                throw new Win32Exception();

            var command = new StringBuilder(FormattableString.Invariant(
                $"\"{executable}\" --update-ready {ready.DangerousGetHandle()} --update-error {writer.DangerousGetHandle()}"));
            if (arguments.Length != 0)
                command.Append(' ').Append(arguments);
            var startup = new StartupInfoEx { Info = new StartupInfo { Size = Marshal.SizeOf<StartupInfoEx>() }, Attributes = attributes };
            const uint extendedStartupInfo = 0x00080000;
            if (!CreateProcessW(executable, command, 0, 0, true, extendedStartupInfo, 0, Path.GetDirectoryName(executable)!, ref startup, out var child))
                throw new Win32Exception();
            using var thread = new SafeFileHandle(child.Thread, ownsHandle: true);
            return new(child.Process, ownsHandle: true);
        }
        finally
        {
            if (initialized)
                DeleteProcThreadAttributeList(attributes);
            Marshal.FreeHGlobal(handles);
            Marshal.FreeHGlobal(attributes);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SecurityAttributes { internal int Size; internal nint Descriptor; internal int Inherit; }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfo
    {
        internal int Size;
        internal nint Reserved, Desktop, Title;
        internal uint X, Y, Width, Height, Columns, Rows, Fill, Flags;
        internal ushort ShowWindow, ReservedBytes;
        internal nint ReservedData, StandardInput, StandardOutput, StandardError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StartupInfoEx { internal StartupInfo Info; internal nint Attributes; }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInformation { internal nint Process, Thread; internal uint ProcessId, ThreadId; }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateEventW(ref SecurityAttributes security, bool manualReset, bool initialState, string? name);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, ref SecurityAttributes security, int size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetHandleInformation(SafeFileHandle handle, uint mask, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(nint attributes, int count, uint flags, ref nuint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(nint attributes, uint flags, nuint attribute, nint value, nuint size, nint previous, nint returnedSize);
    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(nint attributes);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool CreateProcessW(string application, StringBuilder command, nint processSecurity, nint threadSecurity,
        bool inheritHandles, uint flags, nint environment, string directory, ref StartupInfoEx startup, out ProcessInformation information);
    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(SafeFileHandle handle, uint milliseconds);
    [DllImport("kernel32.dll")]
    private static extern bool GetExitCodeProcess(SafeFileHandle process, out uint exitCode);
    [DllImport("kernel32.dll")]
    private static extern bool PeekNamedPipe(SafeFileHandle pipe, nint buffer, uint size, nint read, out uint available, nint remaining);
    [DllImport("kernel32.dll")]
    private static extern bool ReadFile(SafeFileHandle file, byte[] buffer, uint size, out uint read, nint overlapped);
}
