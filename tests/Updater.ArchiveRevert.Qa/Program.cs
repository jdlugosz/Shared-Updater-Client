namespace SharedUpdater.ArchiveRevertQa;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is not ["launcher", "--check" or "--recovery", "--scope", "user" or "machine"])
            return 2;

        return SharedUpdater.Program.Run(args, static () => new UpdateTransport(new QaArchiveRestoreTransport()));
    }
}
