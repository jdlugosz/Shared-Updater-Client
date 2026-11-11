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
        Check(settings is { Kind: LauncherStartupKind.Settings, Detail: "Bad Launcher.toml at line 7." }, "The private pipe preserves the typed settings diagnostic.");
        var exited = LauncherStartupMonitor.WatchLaunches(executable, ["exit"], interval, UnexpectedTimeout);
        Check(exited?.Kind == LauncherStartupKind.Failed && exited.Detail.Contains("42"), "The same exit code alone is an early exit.");
        var slow = LauncherStartupMonitor.WatchLaunches(executable, ["slow"], TimeSpan.FromMilliseconds(200), count =>
        {
            Check(count == 1, "Only the unready process is counted.");
            return false;
        });
        Check(slow?.Kind == LauncherStartupKind.Slow, "Reviewing a slow start preserves the timeout diagnosis.");
        var waits = 0;
        Check(LauncherStartupMonitor.WatchLaunches(executable, ["slow"], TimeSpan.FromMilliseconds(200), _ => ++waits < 50) is null && waits > 0,
            "Continuing to wait recognizes readiness from the original child.");
    }

    internal static int RunChild(string[] args)
    {
        if (args[4] == "settings")
        {
            using var pipe = new AnonymousPipeClientStream(PipeDirection.Out, args[3]);
            pipe.Write(Encoding.Unicode.GetBytes("settings\nBad Launcher.toml at line 7."));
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
