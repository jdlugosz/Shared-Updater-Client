// Shared Updater Client (Update checks) - src/Updater/MaintainerCatalog.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.Security;

namespace SharedUpdater;

internal sealed record MaintainerCatalog(AtomFeed Feed, bool Available)
{
    internal static async Task<MaintainerCatalog> CheckAsync(UpdateTransport transport, Func<Uri> readEndpoint)
    {
        try
        {
            var feed = await transport.CheckAsync(readEndpoint(), Guid.Empty, SuiteIdentity.Maintainer, CancellationToken.None)
                .ConfigureAwait(false);
            return new(feed with { Artifacts = [.. feed.Artifacts.Where(IsUpdater)] }, true);
        }
        catch (Exception error) when (error is UpdateException or IOException or InvalidDataException or UnauthorizedAccessException or SecurityException)
        {
            return new(new(SuiteIdentity.Maintainer.Suite, "", []) { Title = "Shared Updater Client" }, false);
        }
    }

    internal AtomFeed MergeInto(AtomFeed product) =>
        product with { Artifacts = [.. product.Artifacts.Where(artifact => !IsUpdater(artifact)), .. Feed.Artifacts] };

    private static bool IsUpdater(Artifact artifact) => artifact.Package == UpdatePolicy.UpdaterPackage;
}
