using System.Globalization;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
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
            SettingsPaths: null, RetryArguments: ["settings"] }, "A legacy typed diagnostic retries only the failed launch.");
        string fixture = Path.GetTempFileName();
        try
        {
            string request = $"\"settings-path={fixture}\"";
            var actionable = LauncherStartupMonitor.WatchLaunches(executable,
                [request, "ready", "settings", request, "exit"], interval, UnexpectedTimeout);
            Check(actionable is { Kind: LauncherStartupKind.Failed, SettingsPaths: [var path], RetryArguments: { } retry } &&
                path == fixture && retry.SequenceEqual([request, "settings", request, "exit"]),
                "The watchdog preserves an exact editor path and retries failed requests in original order, including duplicates.");
            Check(actionable is not null && actionable.Detail.StartsWith("Bad Launcher.toml at line 7.", StringComparison.Ordinal),
                "Machine metadata stays out of the human diagnostic.");
            foreach (string invalid in new[] { "relative.toml", @"\\server\share\file.toml", @"\\?\C:\example.toml",
                fixture + ":stream", Path.GetDirectoryName(fixture)!, Path.GetDirectoryName(fixture) + "\\..\\" + Path.GetFileName(fixture),
                fixture + "\nother.toml", fixture + ".missing" })
            {
                var badPath = LauncherStartupMonitor.ClassifyExit($"settings\nSettings file: {invalid}\n\nFile could not be read.", 42);
                Check(badPath is { Kind: LauncherStartupKind.Settings, SettingsPaths: null },
                    "Malformed and unavailable paths leave the typed diagnosis without an editor target.");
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

    internal static int RunChild(string[] args)
    {
        const string pathArgument = "settings-path=";
        if (args[4] == "settings" || args[4].StartsWith(pathArgument, StringComparison.Ordinal))
        {
            using var pipe = new AnonymousPipeClientStream(PipeDirection.Out, args[3]);
            string header = args[4].StartsWith(pathArgument, StringComparison.Ordinal)
                ? $"Settings file: {args[4][pathArgument.Length..]}\n\n" : "";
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
