// Shared Updater Client (testing) - tests/Updater.Tests/LauncherStartupTests.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using SharedUpdater;

internal static class LauncherStartupTests
{
    internal static void VerifyPlan()
    {
        var id = Guid.NewGuid();
        string[] arguments = ["", "--config \"C:\\Drawers\\other drawer.toml\""];
        JsonElement Plan(string scope, string?[] supplied) => JsonSerializer.SerializeToElement(new
        {
            SchemaVersion = 1, TransactionId = id.ToString("N"), Scope = scope, RestartArguments = supplied
        });

        var plan = LauncherStartupPlan.Parse(Plan("CurrentUser", arguments), id);
        Check(plan.Arguments.SequenceEqual(arguments), "Exact restart arguments are preserved.");
        var noStart = LauncherStartupPlan.Parse(Plan("AllUsers", []), id);
        Check(noStart.Scope is not null && noStart.Scope != plan.Scope && noStart.Arguments.Length == 0, "Declining Start preserves the machine scope.");
        Check(LauncherStartupPlan.Parse(Plan("AllUsers", arguments), Guid.NewGuid()).Scope is null, "Another transaction is rejected.");
        Check(LauncherStartupPlan.Parse(Plan("Portable", arguments), id).Scope is null, "Unregistered scope is rejected.");
        Check(LauncherStartupPlan.Parse(Plan("CurrentUser", [null]), id).Scope is null, "Null arguments are rejected.");
    }

    internal static void VerifyProcess()
    {
        string executable = Path.Combine(AppContext.BaseDirectory, "Updater.Tests.exe");
        var interval = TimeSpan.FromSeconds(10);
        bool UnexpectedTimeout(int _) => throw new InvalidOperationException("The child timed out unexpectedly.");

        Check(LauncherStartupMonitor.WatchLaunches(executable, ["ready"], interval, UnexpectedTimeout) is null, "Readiness wins even if the child has already exited.");
        var settings = LauncherStartupMonitor.WatchLaunches(executable, ["ready", "settings"], interval, UnexpectedTimeout);
        Check(settings is { Kind: LauncherStartupKind.Settings, Detail: "Bad Launcher.toml at line 7.",
            SettingsFiles: null, RetryArguments: ["settings"] }, "A legacy typed diagnostic retries only the failed launch.");
        string fixture = Path.GetTempFileName();
        try
        {
            string request = $"\"settings-path={fixture}\"";
            var actionable = LauncherStartupMonitor.WatchLaunches(executable,
                [request, "ready", "settings", request, "exit"], interval, UnexpectedTimeout);
            Check(actionable is { Kind: LauncherStartupKind.Failed, SettingsFiles: [{ Path: var path, Line: 7, Column: 12 }],
                RetryArguments: { } retry } && path == fixture && retry.SequenceEqual([request, "settings", request, "exit"]),
                "The watchdog preserves the editor location and retries failed requests in original order, including duplicates.");
            Check(actionable is not null && actionable.Detail.StartsWith("Bad Launcher.toml at line 7.", StringComparison.Ordinal),
                "Machine metadata stays out of the human diagnostic.");
            foreach (string invalid in new[] { "relative.toml", @"\\server\share\file.toml", @"\\?\C:\example.toml",
                fixture + ":stream", Path.GetDirectoryName(fixture)!, Path.GetDirectoryName(fixture) + "\\..\\" + Path.GetFileName(fixture),
                fixture + "\nother.toml", fixture + ".missing" })
            {
                var badPath = LauncherStartupMonitor.ClassifyExit($"settings\nSettings file: {invalid}\n\nFile could not be read.", 42);
                Check(badPath is { Kind: LauncherStartupKind.Settings, SettingsFiles: null },
                    "Malformed and unavailable paths leave the typed diagnosis without an editor target.");
            }
            foreach (string header in new[] { "", "Settings location: 0:12\n\n", "Settings location: 7:-1\n\n",
                "Settings location: 2147483648:12\n\n" })
            {
                var issue = LauncherStartupMonitor.ClassifyExit($"settings\nSettings file: {fixture}\n\n{header}Malformed TOML.", 42);
                Check(issue is { SettingsFiles: [{ Path: var existing, Line: null, Column: null }] } && existing == fixture,
                    "Missing or invalid positions keep the editable file without a cursor position.");
            }
        }
        finally
        {
            File.Delete(fixture);
        }
        var exited = LauncherStartupMonitor.WatchLaunches(executable, ["exit"], interval, UnexpectedTimeout);
        Check(exited is { Kind: LauncherStartupKind.Failed, RetryArguments: ["exit"] } && exited.Detail.Contains("42"),
            "The same exit code alone is an early exit that can be retried.");
        var slow = LauncherStartupMonitor.WatchLaunches(executable, ["slow"], TimeSpan.FromMilliseconds(200), count =>
        {
            Check(count == 1, "Only the unready process is counted.");
            return false;
        });
        Check(slow is { Kind: LauncherStartupKind.Slow, RetryArguments: null }, "Reviewing a slow start cannot start a duplicate.");
        var waits = 0;
        Check(LauncherStartupMonitor.WatchLaunches(executable, ["slow"], TimeSpan.FromMilliseconds(200), _ => ++waits < 50) is null && waits > 0,
            "Continuing to wait recognizes readiness from the original child.");
    }

    internal static void VerifyEditor()
    {
        var directory = Directory.CreateTempSubdirectory("Updater Editor Test ");
        string executable = Path.Combine(directory.FullName, "notepad++.exe");
        var file = new LauncherSettingsFile(Path.Combine(directory.FullName, "Launcher settings.toml"), 42, 7);
        try
        {
            File.WriteAllText(executable, "");
            var queries = new List<(RegistryHive, RegistryView)>();
            ProcessStartInfo? opened = null;
            LauncherSettingsEditor.Open(file, info => opened = info, (hive, view) =>
            {
                queries.Add((hive, view));
                return (hive, view) == (RegistryHive.CurrentUser, RegistryView.Registry32) ? $"\"{executable}\"" : "relative.exe";
            }, usePerUserRegistration: true);
            Check(opened is not null && opened.FileName == executable && !opened.UseShellExecute &&
                opened.ArgumentList.SequenceEqual(["-n42", "-c7", file.Path]) &&
                queries.SequenceEqual([(RegistryHive.CurrentUser, RegistryView.Registry64), (RegistryHive.CurrentUser, RegistryView.Registry32)]),
                "Use per-user registrations first and pass line, column, and file as separate arguments.");
            LauncherSettingsEditor.Open(file with { Line = null, Column = null }, info => opened = info,
                (hive, _) => hive == RegistryHive.LocalMachine ? executable : throw new InvalidOperationException(), usePerUserRegistration: false);
            Check(opened is not null && opened.FileName == executable && opened.ArgumentList.SequenceEqual([file.Path]),
                "A registered Notepad++ opens the file even when coordinates are unavailable.");
            foreach (string? bad in new[] { null, executable + " /argument", executable + ".missing.exe", "notepad++.exe" })
            {
                LauncherSettingsEditor.Open(file, info => opened = info, (_, _) => bad, usePerUserRegistration: true);
                Check(opened is not null && opened.FileName == Path.Combine(Environment.SystemDirectory, "notepad.exe") &&
                    opened.ArgumentList.SequenceEqual([file.Path]), "A missing or invalid registration falls back to Windows Notepad.");
            }
            var attempts = new List<string>();
            LauncherSettingsEditor.Open(file, info =>
            {
                attempts.Add(info.FileName);
                if (info.FileName == executable) throw new Win32Exception(193);
                opened = info;
            }, (_, _) => executable, usePerUserRegistration: true);
            Check(attempts.SequenceEqual([executable, Path.Combine(Environment.SystemDirectory, "notepad.exe")]) &&
                opened is not null && opened.ArgumentList.SequenceEqual([file.Path]),
                "When Windows cannot start Notepad++, skip duplicate registrations and open Notepad without position switches.");
        }
        finally
        {
            File.Delete(executable);
            directory.Delete();
        }
    }

    internal static int RunChild(string[] args)
    {
        const string pathArgument = "settings-path=";
        if (args[4] == "settings" || args[4].StartsWith(pathArgument, StringComparison.Ordinal))
        {
            using var pipe = new AnonymousPipeClientStream(PipeDirection.Out, args[3]);
            string header = args[4].StartsWith(pathArgument, StringComparison.Ordinal)
                ? $"Settings file: {args[4][pathArgument.Length..]}\n\nSettings location: 7:12\n\n" : "";
            pipe.Write(Encoding.Unicode.GetBytes($"settings\n{header}Bad Launcher.toml at line 7."));
            return 42;
        }
        if (args[4] == "exit")
            return 42;
        if (args[4] == "slow")
            Thread.Sleep(1000);
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset);
        ready.SafeWaitHandle = new SafeWaitHandle((nint)long.Parse(args[1], CultureInfo.InvariantCulture), ownsHandle: true);
        ready.Set();
        return 0;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
