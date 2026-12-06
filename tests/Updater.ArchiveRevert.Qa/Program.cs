// Shared Updater Client (Archive Revert QA) - tests/Updater.ArchiveRevert.Qa/Program.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

namespace SharedUpdater.ArchiveRevertQa;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is not ["dlugosz", "launcher", "--check" or "--recovery", "--scope", "user" or "machine"])
            return 2;

        return SharedUpdater.Program.Run(args, static () => new UpdateTransport(new QaArchiveRestoreTransport()));
    }
}
