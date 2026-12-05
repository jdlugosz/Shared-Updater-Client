// Shared Updater Client (Archive Revert QA) - tests/Updater.ArchiveRevert.Qa/QaArchiveRestoreTransport.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.Net;
using System.Net.Http.Headers;

namespace SharedUpdater.ArchiveRevertQa;

internal sealed class QaArchiveRestoreTransport : HttpMessageHandler
{
    private static readonly HashSet<string> Archives =
    [
        "Launcher-R1.1.0.34-windows-x64.zip",
        "Launcher-R1.1.0.34-windows-x64.zip.sig",
        "Launcher-R1.1.0.35-windows-x64.zip",
        "Launcher-R1.1.0.35-windows-x64.zip.sig"
    ];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var uri = request.RequestUri;
        if (request.Method != HttpMethod.Get || uri?.Scheme != Uri.UriSchemeHttps)
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));

        string name;
        string contentType;
        var path = uri.AbsolutePath.Split('/');
        if (path.Length == 4 && path[1] == "updchk" && Guid.TryParseExact(path[2], "D", out _) && path[3] == "launcher")
        {
            name = "feed.atom";
            contentType = "application/atom+xml";
        }
        else if (uri.Host == "archive-restore-qa.invalid" && path.Length == 3 && path[1] == "package" && Archives.Contains(path[2]))
        {
            name = path[2];
            contentType = name.EndsWith(".sig", StringComparison.Ordinal) ? "application/octet-stream" : "application/zip";
        }
        else
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }

        var file = Path.Combine(AppContext.BaseDirectory, "qa-fixture", name);
        if (!File.Exists(file))
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        var content = new StreamContent(File.OpenRead(file));
        content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
    }
}
