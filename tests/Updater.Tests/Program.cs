using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using SharedUpdater;

var cases = new (string Name, Func<Task> Run)[]
{
    ("Atom fixture and optional extensions", () => RunSync(ReadFeed)),
    ("Atom rejects malformed or ambiguous feeds", () => RunSync(RejectInvalidFeeds)),
    ("Upgrade selection uses package, track, platform, and numeric version", () => RunSync(ChooseUpgrade)),
    ("Cadence uses UTC days and recovers after clock rollback", () => RunSync(CheckCadence)),
    ("HTTP check-in, no-store, and Retry-After", CheckTransportAsync),
    ("HTTP response size and content type bounds", RejectInvalidHttpAsync),
    ("Verified download preserves Windows Internet origin", VerifyDownloadAsync),
    ("Unverified downloads leave no files", RejectInvalidDownloadsAsync),
    ("Canceled download removes the partial file", CancelDownloadAsync),
    ("Downloads preserve an existing file", PreserveExistingFileAsync)
};

var failures = 0;
foreach (var (name, run) in cases)
{
    try
    {
        await run();
        Console.WriteLine($"PASS {name}");
    }
    catch (Exception error)
    {
        failures++;
        Console.Error.WriteLine($"FAIL {name}\n{error}");
    }
}
Console.WriteLine($"{cases.Length - failures}/{cases.Length} passed");
return failures == 0 ? 0 : 1;

static Task RunSync(Action action)
{
    action();
    return Task.CompletedTask;
}

static string FeedFixture() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "launcher.atom"));

static AtomFeed Parse(string xml, string suite = "launcher")
{
    using var input = new MemoryStream(Encoding.UTF8.GetBytes(xml));
    return AtomFeed.Parse(input, suite);
}

static void ReadFeed()
{
    var xml = XDocument.Parse(FeedFixture());
    var root = xml.Root!;
    XNamespace atom = "http://www.w3.org/2005/Atom";
    XNamespace extension = "https://example.invalid/launcher/extension";
    root.Add(new XElement(extension + "notes", new XElement(extension + "suite", "unrelated")));
    root.Element(atom + "entry")!.Add(new XElement(extension + "track", "beta"));
    var feed = Parse(xml.ToString());
    var artifact = feed.Artifacts.Single();

    Require(feed.Suite == "launcher" && feed.Revision == "example-001", "Feed identity and revision.");
    Require(artifact is { Package: "launcher", Kind: "installer", Build: "example-build-001", Version: "1.0",
        Platform: "windows-x64", MediaType: "application/octet-stream", Size: 1234 }, "Artifact identity and size.");
    Require(artifact.InformationUri.AbsoluteUri == "https://example.invalid/launcher", "Information URL.");
    Require(artifact.DownloadUri.AbsoluteUri == "https://example.invalid/downloads/Launcher.exe", "Enclosure URL.");
    Require(artifact.Sha256.Length == 32 && artifact.Sha256.All(value => value == 0), "Decoded SHA-256 bytes.");
    Require(artifact.Tracks.SequenceEqual(["current"]) && artifact.Requirements.Count == 0, "Namespaced tracks.");
}

static void RejectInvalidFeeds()
{
    var xml = FeedFixture();
    Throws<InvalidDataException>(() => Parse(xml, "windowrecall"));
    Throws<InvalidDataException>(() => Parse(xml.Replace("http://www.w3.org/2005/Atom", "urn:incorrect-atom")));
    Throws<InvalidDataException>(() => Parse(xml.Replace("https://dlugosz.enterprises/ns/updater/1", "urn:incorrect-updater")));
    Throws<InvalidDataException>(() => Parse(xml.Replace("<feed ", "<!DOCTYPE feed [<!ENTITY test 'blocked'>]><feed ")));
    Throws<InvalidDataException>(() => Parse(xml.Replace(new string('0', 64), new string('x', 64))));
    Throws<InvalidDataException>(() => Parse(xml.Replace("https://example.invalid/downloads/", "http://example.invalid/downloads/")));

    var duplicate = XDocument.Parse(xml);
    var root = duplicate.Root!;
    root.Add(new XElement(root.Element(root.Name.Namespace + "entry")!));
    Throws<InvalidDataException>(() => Parse(duplicate.ToString()));
}

static void ChooseUpgrade()
{
    var entry = Parse(FeedFixture()).Artifacts.Single() with { Version = "1.10" };
    var portable = entry with { Platform = "any", Build = "portable", Version = "1.20" };
    var helper = entry with { Package = "helper", Build = "helper-new", Version = "99.0" };
    var beta = entry with { Build = "beta", Version = "100.0", Tracks = ["beta"] };
    var installed = new SuiteRegistration("launcher", "1.2", "installed");
    var feed = new AtomFeed("launcher", "test", [helper, portable, entry]);

    Require(UpdatePolicy.FindUpgrade(feed, installed, "windows-x64", "current") == entry, "Exact platform wins over any.");
    Require(UpdatePolicy.FindUpgrade(feed, installed, "windows-arm64", "current") == portable, "Any platform is the fallback.");
    Require(UpdatePolicy.FindUpgrade(feed with { Artifacts = [helper, beta] }, installed, "windows-x64", "current") is null,
        "Other packages and tracks do not qualify.");
    Require(UpdatePolicy.FindUpgrade(feed, installed with { Version = "1.10.0.0" }, "windows-x64", "current") is null,
        "Versions with omitted zero components compare equal.");
    Require(UpdatePolicy.FindUpgrade(feed, installed with { Version = "1.11" }, "windows-x64", "current") is null,
        "A lower version does not trigger an upgrade.");
    Require(UpdatePolicy.FindUpgrade(feed, installed with { Build = entry.Build }, "windows-x64", "current") is null,
        "An already installed build does not trigger an upgrade.");
    Require(UpdatePolicy.FindUpgrade(feed with { Artifacts = [entry with { Requirements = ["unknown-capability"] }] },
        installed, "windows-x64", "current") is null, "An unknown requirement prevents automatic selection.");
}

static void CheckCadence()
{
    var epoch = new DateTimeOffset(1601, 1, 2, 1, 0, 0, TimeSpan.FromHours(2));
    Require(UpdatePolicy.CheckDay(epoch) == 0 && UpdatePolicy.CheckDay(epoch.AddHours(1)) == 1,
        "Cadence day changes at midnight UTC.");
    var now = new DateTimeOffset(2026, 11, 7, 12, 0, 0, TimeSpan.Zero);
    var today = UpdatePolicy.CheckDay(now);
    Require(!UpdatePolicy.IsDue(0, null, null, now), "Zero cadence disables automatic checks.");
    Require(UpdatePolicy.IsDue(30, null, null, now), "No prior success is due.");
    Require(!UpdatePolicy.IsDue(30, today - 29, null, now), "A recent success is not due.");
    Require(UpdatePolicy.IsDue(30, today - 30, null, now), "The cadence boundary is due.");
    Require(UpdatePolicy.IsDue(30, today + 1, null, now), "A future stored day can recover after clock rollback.");
    Require(!UpdatePolicy.IsDue(30, null, now.AddMinutes(5), now), "Retry backoff delays a due check.");
    Require(UpdatePolicy.IsDue(30, null, now.AddMinutes(-1), now), "An expired retry permits a due check.");
}

static async Task CheckTransportAsync()
{
    var endpoint = new Uri("https://updates.example.invalid");
    var retryAt = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds() + 120);
    var calls = 0;
    using var transport = new UpdateTransport(new FakeHttpHandler((request, _) =>
    {
        Require(request.Method == HttpMethod.Get, "Feed is requested with GET.");
        Require(request.RequestUri?.AbsoluteUri ==
            "https://updates.example.invalid/updchk/00000000-0000-0000-0000-000000000000/launcher", "Canonical nil check-in route.");
        Require(request.Headers.CacheControl is { NoCache: true, NoStore: true }, "Check-in bypasses caches.");
        Require(request.Headers.Accept.Single().MediaType == "application/atom+xml", "Atom is requested.");
        if (++calls == 1)
            return Response(new StringContent(FeedFixture(), Encoding.UTF8, "application/atom+xml"));
        var busy = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        busy.Headers.RetryAfter = new RetryConditionHeaderValue(retryAt);
        return busy;
    }));

    var feed = await transport.CheckAsync(endpoint, Guid.Empty, "launcher", CancellationToken.None);
    Require(feed.Artifacts.Count == 1, "Transport parsed the fixture.");
    var error = await ThrowsAsync<UpdateException>(() =>
        transport.CheckAsync(endpoint, Guid.Empty, "launcher", CancellationToken.None));
    Require(error.RetryAfter == retryAt, "Server retry deadline survives the check.");
}

static async Task RejectInvalidHttpAsync()
{
    var endpoint = new Uri("https://updates.example.invalid");
    var overLimit = new byte[Protocol.MaximumFeedBytes + 1];
    foreach (var content in new HttpContent[]
    {
        new ByteArrayContent(overLimit) { Headers = { ContentType = new MediaTypeHeaderValue("application/atom+xml") } },
        new ByteArrayContent(overLimit) { Headers = { ContentType = new MediaTypeHeaderValue("application/atom+xml"), ContentLength = 1 } },
        new StringContent(FeedFixture(), Encoding.UTF8, "text/html")
    })
    {
        using var transport = new UpdateTransport(new FakeHttpHandler((_, _) => Response(content)));
        await ThrowsAsync<UpdateException>(() => transport.CheckAsync(endpoint, Guid.Empty, "launcher", CancellationToken.None));
    }
}

static async Task VerifyDownloadAsync()
{
    var payload = "Package bytes"u8.ToArray();
    var artifact = DownloadArtifact(payload);
    await WithDestinationAsync(async (directory, target) =>
    {
        using var transport = new UpdateTransport(new FakeHttpHandler((request, _) =>
        {
            Require(request.RequestUri == artifact.DownloadUri, "Request uses the enclosure URL.");
            return Response(new ByteArrayContent(payload));
        }));
        await transport.DownloadAsync(artifact, target, CancellationToken.None);
        Require(File.ReadAllBytes(target).SequenceEqual(payload), "Verified bytes reach the destination.");
        Require(File.ReadAllText(target + ":Zone.Identifier").Contains("ZoneId=3", StringComparison.Ordinal),
            "Windows Internet origin is preserved.");
        Require(Directory.GetFileSystemEntries(directory).SequenceEqual([target]), "No temporary file remains.");
    });
}

static async Task RejectInvalidDownloadsAsync()
{
    var payload = "Package bytes"u8.ToArray();
    var artifact = DownloadArtifact(payload);
    await WithDestinationAsync(async (directory, target) =>
    {
        using var wrongHash = new UpdateTransport(new FakeHttpHandler((_, _) =>
            Response(new ByteArrayContent(new byte[payload.Length]))));
        await ThrowsAsync<UpdateException>(() => wrongHash.DownloadAsync(artifact, target, CancellationToken.None));
        Require(!Directory.EnumerateFileSystemEntries(directory).Any(), "A mismatched digest leaves no file.");

        using var wrongLength = new UpdateTransport(new FakeHttpHandler((_, _) =>
            Response(new ByteArrayContent(payload[..^1]))));
        await ThrowsAsync<UpdateException>(() => wrongLength.DownloadAsync(artifact, target, CancellationToken.None));
        Require(!Directory.EnumerateFileSystemEntries(directory).Any(), "A mismatched length leaves no file.");
    });
}

static async Task CancelDownloadAsync()
{
    var payload = "Package bytes"u8.ToArray();
    var artifact = DownloadArtifact(payload);
    await WithDestinationAsync(async (directory, target) =>
    {
        using var cancellation = new CancellationTokenSource();
        using var transport = new UpdateTransport(new FakeHttpHandler((_, _) =>
            Response(new StreamContent(new CancelAfterFirstRead(payload, cancellation)))));
        await ThrowsAsync<OperationCanceledException>(() => transport.DownloadAsync(artifact, target, cancellation.Token));
        Require(!Directory.EnumerateFileSystemEntries(directory).Any(), "Cancellation removes the partial file.");
    });
}

static async Task PreserveExistingFileAsync()
{
    var payload = "Package bytes"u8.ToArray();
    var artifact = DownloadArtifact(payload);
    await WithDestinationAsync(async (directory, target) =>
    {
        await File.WriteAllTextAsync(target, "Keep these bytes.");
        using var noRequest = new UpdateTransport(new FakeHttpHandler((_, _) =>
            throw new InvalidOperationException("The destination already existed before the HTTP request.")));
        await ThrowsAsync<UpdateException>(() => noRequest.DownloadAsync(artifact, target, CancellationToken.None));
        Require(File.ReadAllText(target) == "Keep these bytes.", "An existing download was preserved.");

        File.Delete(target);
        using var concurrent = new UpdateTransport(new FakeHttpHandler((_, _) =>
        {
            File.WriteAllText(target, "Concurrent file.");
            return Response(new ByteArrayContent(payload));
        }));
        await ThrowsAsync<IOException>(() => concurrent.DownloadAsync(artifact, target, CancellationToken.None));
        Require(File.ReadAllText(target) == "Concurrent file.", "A concurrent destination was preserved.");
        Require(Directory.GetFileSystemEntries(directory).SequenceEqual([target]), "No temporary file remains.");
    });
}

static Artifact DownloadArtifact(byte[] payload) =>
    Parse(FeedFixture()).Artifacts.Single() with { Size = payload.Length, Sha256 = SHA256.HashData(payload) };

static HttpResponseMessage Response(HttpContent content) => new(HttpStatusCode.OK) { Content = content };

static async Task WithDestinationAsync(Func<string, string, Task> action)
{
    var directory = Directory.CreateTempSubdirectory("updater-tests-");
    try
    {
        await action(directory.FullName, Path.Combine(directory.FullName, "package.exe"));
    }
    finally
    {
        foreach (var file in directory.EnumerateFiles())
            file.Delete();
        directory.Delete();
    }
}

static void Require(bool condition, string description)
{
    if (!condition)
        throw new InvalidOperationException(description);
}

static void Throws<TException>(Action action) where TException : Exception
{
    try { action(); }
    catch (TException) { return; }
    throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
}

static async Task<TException> ThrowsAsync<TException>(Func<Task> action) where TException : Exception
{
    try { await action(); }
    catch (TException error) { return error; }
    throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
}

sealed class FakeHttpHandler(Func<HttpRequestMessage, CancellationToken, HttpResponseMessage> respond) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        Task.FromResult(respond(request, cancellationToken));
}

sealed class CancelAfterFirstRead(byte[] payload, CancellationTokenSource cancellation) : MemoryStream(payload)
{
    private bool read;

    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (read)
            cancellation.Cancel();
        read = true;
        return base.ReadAsync(buffer, cancellationToken);
    }
}
