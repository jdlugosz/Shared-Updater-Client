// Shared Updater Client - src/Updater/UpdaterWindowTitle.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

namespace SharedUpdater;

internal static class UpdaterWindowTitle
{
    internal const string Default = "Updater";
    internal const string Launcher = "Launcher Updater";

    internal static string ForSuite(string suite) => suite == "launcher" ? Launcher : Default;

    internal static string ForFeed(AtomFeed feed)
    {
        if (feed.Suite == "launcher")
            return Launcher;
        string name = feed.Title.Trim();
        return name.Length == 0 || name == feed.Suite ? Default : $"{name} Updater";
    }
}
