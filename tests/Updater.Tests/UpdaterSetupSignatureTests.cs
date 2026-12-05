// Shared Updater Client (testing) - tests/Updater.Tests/UpdaterSetupSignatureTests.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.Security.Cryptography;
using SharedUpdater;

internal static class UpdaterSetupSignatureTests
{
    internal static void CheckPublisherPins()
    {
        byte[] prerelease = SHA256.HashData("prerelease certificate"u8);
        byte[] release = SHA256.HashData("release certificate"u8);
        byte[] unknown = SHA256.HashData("other certificate"u8);

        Check(UpdaterSetupSignature.MatchesPublisher(prerelease, prerelease, release), "The prerelease signer is pinned.");
        Check(UpdaterSetupSignature.MatchesPublisher(release, prerelease, release), "The release signer is pinned.");
        Check(!UpdaterSetupSignature.MatchesPublisher(unknown, prerelease, release), "An unpinned signer must be rejected.");
        Check(!UpdaterSetupSignature.MatchesPublisher(prerelease, null, null), "No configured pins means no accepted signer.");
        Check(UpdaterSetupSignature.MatchesPublisher(prerelease, prerelease, null), "A single existing pin still works.");
        Check(!UpdaterSetupSignature.MatchesPublisher(release, prerelease, null), "A missing release pin grants no trust.");
        Check(UpdaterSetupSignature.MatchesPublisher(release, null, release), "A release-only pin works.");
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
