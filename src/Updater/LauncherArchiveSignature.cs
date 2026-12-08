// Shared Updater Client (Launcher recovery) - src/Updater/LauncherArchiveSignature.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace SharedUpdater;

internal static class LauncherArchiveSignature
{
    private const string CertificateResource = "SharedUpdater.LauncherArchiveSigner.cer";
    private const string ReleaseCertificateResource = "SharedUpdater.LauncherArchiveReleaseSigner.cer";

    internal static bool Available => HasResource(CertificateResource) || HasResource(ReleaseCertificateResource);

    private static bool HasResource(string name) =>
        typeof(LauncherArchiveSignature).Assembly.GetManifestResourceInfo(name) is not null;

    internal static async Task<byte[]> VerifyAsync(UpdateTransport transport, Artifact artifact, Stream pinnedArchive,
        CancellationToken cancellationToken)
    {
        using var prerelease = ReadPublisher(CertificateResource);
        using var release = ReadPublisher(ReleaseCertificateResource);
        RSA[] publishers = [.. new[] { prerelease, release }.OfType<RSA>()];
        return await VerifyAsync(transport, artifact, pinnedArchive, publishers, cancellationToken).ConfigureAwait(false);
    }

    private static RSA? ReadPublisher(string name)
    {
        using var resource = typeof(LauncherArchiveSignature).Assembly.GetManifestResourceStream(name);
        if (resource is null)
            return null;
        using var encodedCertificate = new MemoryStream();
        resource.CopyTo(encodedCertificate);
        using var certificate = X509CertificateLoader.LoadCertificate(encodedCertificate.ToArray());
        return certificate.GetRSAPublicKey()
            ?? throw new UpdateException("The package signing certificate has no RSA key.");
    }

    internal static async Task<byte[]> VerifyAsync(UpdateTransport transport, Artifact artifact, Stream pinnedArchive,
        IReadOnlyList<RSA> publishers, CancellationToken cancellationToken)
    {
        var hash = await ReadArchiveHashAsync(artifact, pinnedArchive, publishers, cancellationToken).ConfigureAwait(false);
        var signatureLengths = publishers.Select(SignatureLength).ToHashSet();
        var signature = await transport.DownloadSignatureAsync(artifact.DownloadUri, signatureLengths,
            cancellationToken).ConfigureAwait(false);
        VerifyHash(hash, signature, publishers);
        return signature;
    }

    internal static async Task<byte[]> VerifyCachedAsync(Artifact artifact, Stream pinnedArchive, string signaturePath,
        CancellationToken cancellationToken)
    {
        using var prerelease = ReadPublisher(CertificateResource);
        using var release = ReadPublisher(ReleaseCertificateResource);
        RSA[] publishers = [.. new[] { prerelease, release }.OfType<RSA>()];
        var hash = await ReadArchiveHashAsync(artifact, pinnedArchive, publishers, cancellationToken).ConfigureAwait(false);
        using var stream = File.OpenRead(signaturePath);
        if (!publishers.Any(publisher => SignatureLength(publisher) == stream.Length))
            throw new UpdateException("The cached installer signature has the wrong size.");
        var signature = new byte[(int)stream.Length];
        await stream.ReadExactlyAsync(signature, cancellationToken).ConfigureAwait(false);
        VerifyHash(hash, signature, publishers);
        return signature;
    }

    private static async Task<byte[]> ReadArchiveHashAsync(Artifact artifact, Stream pinnedArchive,
        IReadOnlyList<RSA> publishers, CancellationToken cancellationToken)
    {
        if (publishers.Count == 0)
            throw new UpdateException("This updater build has no package signing certificate.");
        if (pinnedArchive.Length != artifact.Size)
            throw new UpdateException("The installer archive no longer matches its published size.");

        pinnedArchive.Position = 0;
        var hash = await SHA256.HashDataAsync(pinnedArchive, cancellationToken).ConfigureAwait(false);
        if (!CryptographicOperations.FixedTimeEquals(hash, artifact.Sha256))
            throw new UpdateException("The installer archive no longer matches its published digest.");
        pinnedArchive.Position = 0;
        return hash;
    }

    private static void VerifyHash(byte[] hash, byte[] signature, IReadOnlyList<RSA> publishers)
    {
        if (!publishers.Any(publisher => SignatureLength(publisher) == signature.Length &&
            publisher.VerifyHash(hash, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)))
            throw new UpdateException("The installer archive is not signed by a trusted publisher.");
    }

    private static int SignatureLength(RSA publisher) => (publisher.KeySize + 7) / 8;
}
