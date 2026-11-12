using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace SharedUpdater;

internal static class LauncherArchiveSignature
{
    private const string CertificateResource = "SharedUpdater.LauncherArchiveSigner.cer";

    internal static bool Available => typeof(LauncherArchiveSignature).Assembly.GetManifestResourceInfo(CertificateResource) is not null;

    internal static async Task<byte[]> VerifyAsync(UpdateTransport transport, Artifact artifact, Stream pinnedArchive,
        CancellationToken cancellationToken)
    {
        using var resource = typeof(LauncherArchiveSignature).Assembly.GetManifestResourceStream(CertificateResource)
            ?? throw new UpdateException("This updater build has no package signing certificate.");
        using var encodedCertificate = new MemoryStream();
        resource.CopyTo(encodedCertificate);
        using var certificate = X509CertificateLoader.LoadCertificate(encodedCertificate.ToArray());
        using var publisher = certificate.GetRSAPublicKey()
            ?? throw new UpdateException("The package signing certificate has no RSA key.");
        return await VerifyAsync(transport, artifact, pinnedArchive, publisher, cancellationToken).ConfigureAwait(false);
    }

    internal static async Task<byte[]> VerifyAsync(UpdateTransport transport, Artifact artifact, Stream pinnedArchive,
        RSA publisher, CancellationToken cancellationToken)
    {
        if (pinnedArchive.Length != artifact.Size)
            throw new UpdateException("The installer archive no longer matches its published size.");

        pinnedArchive.Position = 0;
        var hash = await SHA256.HashDataAsync(pinnedArchive, cancellationToken).ConfigureAwait(false);
        if (!CryptographicOperations.FixedTimeEquals(hash, artifact.Sha256))
            throw new UpdateException("The installer archive no longer matches its published digest.");

        var signature = await transport.DownloadSignatureAsync(artifact.DownloadUri, (publisher.KeySize + 7) / 8,
            cancellationToken).ConfigureAwait(false);
        if (!publisher.VerifyHash(hash, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw new UpdateException("The installer archive is not signed by the trusted publisher.");

        pinnedArchive.Position = 0;
        return signature;
    }
}
