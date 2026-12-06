// Shared Updater Client (Update checks) - src/Updater/SuiteIdentity.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

namespace SharedUpdater;

internal readonly record struct SuiteIdentity(string Publisher, string Suite)
{
    internal const string Dlugosz = "dlugosz";
    internal static readonly SuiteIdentity Launcher = new(Dlugosz, "launcher");
    internal static readonly SuiteIdentity Maintainer = new(Dlugosz, "shared-updater");

    internal bool IsSupported => Publisher == Dlugosz;
    internal bool IsLauncher => this == Launcher;

    internal static bool TryRead(string publisher, string suite, out SuiteIdentity identity)
    {
        identity = new(publisher.ToLowerInvariant(), suite.ToLowerInvariant());
        return publisher.All(char.IsAscii) && suite.All(char.IsAscii) &&
            Protocol.IsIdentifier(identity.Publisher, suite: true) && Protocol.IsIdentifier(identity.Suite, suite: true);
    }
}
