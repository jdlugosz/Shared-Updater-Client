// Shared Updater Client (Update checks) - src/Updater/UpdateTransport.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace SharedUpdater;

internal sealed class UpdateException(string message, DateTimeOffset? retryAfter = null) : Exception(message)
{
    internal DateTimeOffset? RetryAfter { get; } = retryAfter;
}

internal sealed class UpdateTransport : IDisposable
{
    private const int BufferSize = 64 * 1024;

    private readonly HttpClient client;

    internal UpdateTransport() : this(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        ConnectTimeout = TimeSpan.FromSeconds(10),
    })
    {
    }

    internal UpdateTransport(HttpMessageHandler handler)
    {
        client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    internal async Task<AtomFeed> CheckAsync(Uri endpoint, Guid id, SuiteIdentity identity, CancellationToken cancellationToken)
    {
        if (!identity.IsSupported || !Protocol.IsIdentifier(identity.Suite, suite: true))
            throw new ArgumentException("A supported publisher and canonical suite are required.", nameof(identity));
        if (!Protocol.IsHttpsUri(endpoint))
            throw new ArgumentException("An HTTPS update endpoint is required.", nameof(endpoint));

        var uri = new Uri(endpoint, $"/updchk/{id:D}/{identity.Publisher}/{identity.Suite}");
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/atom+xml"));
        request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true, NoStore = true };
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(35));
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token)
                .ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
                throw new UpdateException("The update server is temporarily unavailable.", ReadRetryAfter(response));
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new UpdateException("The update server has no feed for this application suite.");
            if (response.StatusCode != HttpStatusCode.OK)
                throw new UpdateException($"The update server returned HTTP {(int)response.StatusCode}.");
            if (!string.Equals(response.Content.Headers.ContentType?.MediaType, "application/atom+xml",
                    StringComparison.OrdinalIgnoreCase) || response.Content.Headers.ContentLength > Protocol.MaximumFeedBytes)
                throw new UpdateException("The update server returned an invalid feed.");

            using var input = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            using var content = new MemoryStream();
            var buffer = new byte[BufferSize];
            while (true)
            {
                var count = await input.ReadAsync(buffer.AsMemory(), deadline.Token).ConfigureAwait(false);
                if (count == 0)
                    break;
                if (content.Length + count > Protocol.MaximumFeedBytes)
                    throw new UpdateException("The update feed exceeds its size limit.");
                content.Write(buffer, 0, count);
            }

            content.Position = 0;
            return AtomFeed.Parse(content, identity.Suite);
        }
        catch (InvalidDataException)
        {
            throw new UpdateException("The update server returned an invalid feed.");
        }
        catch (HttpRequestException)
        {
            throw new UpdateException("Could not connect to the update server.");
        }
        catch (IOException)
        {
            throw new UpdateException("The connection closed before the update feed could be read.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new UpdateException("The update check timed out.");
        }
    }

    internal async Task DownloadAsync(Artifact artifact, string destination, CancellationToken cancellationToken)
    {
        var target = Path.GetFullPath(destination);
        if (File.Exists(target))
            throw new UpdateException("Choose a filename that does not already exist.");

        var partial = Path.Combine(Path.GetDirectoryName(target)!, $".updater-{Guid.NewGuid():N}.partial");
        var ownsPartial = false;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(30));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, artifact.DownloadUri);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token)
                .ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK)
                throw new UpdateException($"The download server returned HTTP {(int)response.StatusCode}.");
            if (response.Content.Headers.ContentLength is long length && length != artifact.Size)
                throw new UpdateException("The download size differs from the published size.");

            using var input = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                             BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                ownsPartial = true;
                var remaining = artifact.Size;
                var buffer = new byte[BufferSize];
                while (true)
                {
                    var count = await input.ReadAsync(buffer.AsMemory(), deadline.Token).ConfigureAwait(false);
                    if (count == 0)
                        break;
                    if (count > remaining)
                        throw new UpdateException("The download exceeds the published size.");

                    remaining -= count;
                    hash.AppendData(buffer, 0, count);
                    await output.WriteAsync(buffer.AsMemory(0, count), deadline.Token).ConfigureAwait(false);
                }

                if (remaining != 0)
                    throw new UpdateException("The download ended before reaching the published size.");
                if (!CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), artifact.Sha256))
                    throw new UpdateException("The download did not match its published SHA-256 digest.");

                await output.FlushAsync(deadline.Token).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
            }

            try
            {
                // Preserve Windows' Internet-origin warning when the file is opened later.
                await File.WriteAllTextAsync(partial + ":Zone.Identifier", "[ZoneTransfer]\r\nZoneId=3\r\n",
                    deadline.Token).ConfigureAwait(false);
            }
            catch (IOException)
            {
                throw new UpdateException("Choose a folder that can store Windows download security information.");
            }

            deadline.Token.ThrowIfCancellationRequested();
            File.Move(partial, target);
            ownsPartial = false;
        }
        catch (HttpRequestException)
        {
            throw new UpdateException("Could not connect to the download server.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new UpdateException("The download timed out.");
        }
        finally
        {
            if (ownsPartial)
            {
                try { File.Delete(partial); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }

    internal async Task<byte[]> DownloadSignatureAsync(Uri archiveUri, IReadOnlySet<int> signatureLengths, CancellationToken cancellationToken)
    {
        var signatureUri = new UriBuilder(archiveUri) { Path = archiveUri.AbsolutePath + ".sig", Fragment = "" }.Uri;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(35));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, signatureUri);
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token)
                .ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new UpdateException("The publisher has not supplied an installer archive signature.");
            if (response.StatusCode != HttpStatusCode.OK)
                throw new UpdateException($"The signature server returned HTTP {(int)response.StatusCode}.");
            int maximumLength = signatureLengths.Max();
            if (response.Content.Headers.ContentLength is long length &&
                (length > maximumLength || !signatureLengths.Contains((int)length)))
                throw new UpdateException("The installer archive signature has an invalid length.");

            using var input = await response.Content.ReadAsStreamAsync(deadline.Token).ConfigureAwait(false);
            var buffer = new byte[maximumLength + 1];
            var count = await input.ReadAtLeastAsync(buffer, buffer.Length, false, deadline.Token).ConfigureAwait(false);
            if (!signatureLengths.Contains(count) ||
                (response.Content.Headers.ContentLength is long expected && count != expected))
                throw new UpdateException("The installer archive signature has an invalid length.");
            return buffer[..count];
        }
        catch (HttpRequestException)
        {
            throw new UpdateException("Could not connect to the installer signature server.");
        }
        catch (IOException)
        {
            throw new UpdateException("The connection closed before the installer signature could be read.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new UpdateException("The installer signature download timed out.");
        }
    }

    private static DateTimeOffset? ReadRetryAfter(HttpResponseMessage response)
    {
        var retry = response.Headers.RetryAfter;
        var now = DateTimeOffset.UtcNow;
        if (retry?.Delta is TimeSpan delta)
            return now + (delta > TimeSpan.FromDays(1) ? TimeSpan.FromDays(1) : delta);

        return retry?.Date;
    }

    public void Dispose() => client.Dispose();
}
