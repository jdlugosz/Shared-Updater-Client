// Shared Updater Client (Update checks) - src/Updater/AtomFeed.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.Globalization;
using System.Net.Http.Headers;
using System.Xml;
using System.Xml.Linq;

namespace SharedUpdater;

internal sealed record Artifact(
    Uri Id,
    string Title,
    string Package,
    string Kind,
    string Build,
    string Version,
    string Platform,
    Uri InformationUri,
    Uri DownloadUri,
    string MediaType,
    long Size,
    byte[] Sha256,
    IReadOnlyList<string> Tracks,
    IReadOnlyList<string> Requirements)
{
    internal string DisplayTitle
    {
        get
        {
            string suffix = $" {Version} ({Platform})";
            return Title.Length > suffix.Length && Title.EndsWith(suffix, StringComparison.Ordinal)
                ? Title[..^suffix.Length] : Title;
        }
    }
}

internal sealed record AtomFeed(string Suite, string Revision, IReadOnlyList<Artifact> Artifacts)
{
    internal string Title { get; init; } = Suite;

    private static readonly XNamespace Atom = "http://www.w3.org/2005/Atom";
    private static readonly XNamespace Updater = "https://dlugosz.enterprises/ns/updater/1";

    internal static AtomFeed Parse(Stream input, string expectedSuite)
    {
        XDocument document;
        try
        {
            using var reader = XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = Protocol.MaximumFeedBytes,
            });
            document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException error)
        {
            throw new InvalidDataException("The response is not valid Atom XML.", error);
        }

        var root = document.Root;
        if (root?.Name != Atom + "feed")
            throw new InvalidDataException("Expected an Atom feed.");

        var suite = Identifier(RequiredText(root, Updater + "suite"), suite: true);
        if (!string.Equals(suite, expectedSuite, StringComparison.Ordinal))
            throw new InvalidDataException("The feed describes a different application suite.");

        _ = HttpsUri(RequiredText(root, Atom + "id"));
        var title = RequiredText(root, Atom + "title");
        _ = RequiredText(RequiredElement(root, Atom + "author"), Atom + "name");
        ValidateTimestamp(RequiredText(root, Atom + "updated"));
        var revision = RequiredText(root, Updater + "revision");

        var artifacts = new List<Artifact>();
        var entryIds = new HashSet<Uri>();
        var artifactKeys = new HashSet<(string Package, string Build, string Platform)>();
        var trackKeys = new HashSet<(string Package, string Platform, string Track)>();
        foreach (var entry in root.Elements(Atom + "entry"))
        {
            var artifact = ParseArtifact(entry);
            if (!entryIds.Add(artifact.Id) ||
                !artifactKeys.Add((artifact.Package, artifact.Build, artifact.Platform)))
                throw new InvalidDataException("The feed contains a duplicate artifact.");

            foreach (var track in artifact.Tracks)
                if (!trackKeys.Add((artifact.Package, artifact.Platform, track)))
                    throw new InvalidDataException("The feed assigns a track to multiple builds for the same platform.");

            artifacts.Add(artifact);
        }

        return new AtomFeed(suite, revision, artifacts.AsReadOnly()) { Title = title };
    }

    private static Artifact ParseArtifact(XElement entry)
    {
        ValidateTimestamp(RequiredText(entry, Atom + "updated"));
        ValidateTimestamp(RequiredText(entry, Atom + "published"));

        var information = RequiredLink(entry, "alternate");
        var download = RequiredLink(entry, "enclosure");
        if (!long.TryParse((string?)download.Attribute("length"), NumberStyles.None,
                CultureInfo.InvariantCulture, out var size))
            throw new InvalidDataException("The enclosure has an invalid byte length.");

        var mediaType = (string?)download.Attribute("type");
        if (mediaType is null || !MediaTypeHeaderValue.TryParse(mediaType, out var parsedMediaType) ||
            parsedMediaType.MediaType != mediaType)
            throw new InvalidDataException("The enclosure has an invalid media type.");

        var checksum = RequiredText(entry, Updater + "sha256");
        if (checksum.Length != 64 || !checksum.All(Uri.IsHexDigit))
            throw new InvalidDataException("The enclosure has an invalid SHA-256 digest.");

        return new Artifact(
            HttpsUri(RequiredText(entry, Atom + "id")),
            RequiredText(entry, Atom + "title"),
            Identifier(RequiredText(entry, Updater + "package")),
            Identifier(RequiredText(entry, Updater + "kind")),
            Identifier(RequiredText(entry, Updater + "build")),
            RequiredText(entry, Updater + "version"),
            Identifier(RequiredText(entry, Updater + "platform")),
            HttpsUri((string?)information.Attribute("href")),
            HttpsUri((string?)download.Attribute("href")),
            mediaType,
            size,
            Convert.FromHexString(checksum),
            Labels(entry, Updater + "track", Protocol.IsTrackLabel),
            Labels(entry, Updater + "requires", value => Protocol.IsIdentifier(value)));
    }

    private static XElement RequiredElement(XElement parent, XName name) =>
        ExactlyOne(parent.Elements(name), name.LocalName);

    private static XElement RequiredLink(XElement entry, string relation) => ExactlyOne(
        entry.Elements(Atom + "link").Where(link =>
            ((string?)link.Attribute("rel") ?? "alternate") == relation), $"{relation} link");

    private static XElement ExactlyOne(IEnumerable<XElement> elements, string field)
    {
        using var iterator = elements.GetEnumerator();
        if (!iterator.MoveNext())
            throw new InvalidDataException($"The feed is missing {field}.");
        var element = iterator.Current;
        if (iterator.MoveNext())
            throw new InvalidDataException($"The feed has more than one {field}.");
        return element;
    }

    private static string RequiredText(XElement parent, XName name) => Text(RequiredElement(parent, name));

    private static string Text(XElement element)
    {
        if (element.HasElements || element.Value.Length == 0)
            throw new InvalidDataException($"The feed has invalid {element.Name.LocalName} text.");
        return element.Value;
    }

    private static string Identifier(string value, bool suite = false)
    {
        if (!Protocol.IsIdentifier(value, suite))
            throw new InvalidDataException("The feed has an invalid catalog identifier.");
        return value;
    }

    private static IReadOnlyList<string> Labels(XElement parent, XName name, Func<string, bool> isValid)
    {
        var values = parent.Elements(name).Select(Text).ToList();
        if (!values.All(isValid))
            throw new InvalidDataException($"The feed has an invalid {name.LocalName} identifier.");
        if (values.Distinct(StringComparer.Ordinal).Count() != values.Count)
            throw new InvalidDataException($"The feed repeats a {name.LocalName} identifier.");
        return values.AsReadOnly();
    }

    private static Uri HttpsUri(string? value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || !Protocol.IsHttpsUri(uri))
            throw new InvalidDataException("The feed has an invalid HTTPS link or identifier.");
        return uri;
    }

    private static void ValidateTimestamp(string value)
    {
        // The server emits UTC with up to nine fractional digits. Validate the digits
        // separately so sub-tick precision never rounds the timestamp into another second.
        if (value.Length is < 20 or > 30 || value[^1] != 'Z' ||
            !DateTime.TryParseExact(value.AsSpan(0, 19), "yyyy-MM-dd'T'HH:mm:ss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ||
            (value.Length > 20 && (value.Length == 21 || value[19] != '.' ||
                value.AsSpan(20, value.Length - 21).IndexOfAnyExceptInRange('0', '9') >= 0)))
            throw new InvalidDataException("The feed has an invalid publication timestamp.");
    }
}

internal static class Protocol
{
    internal const int MaximumFeedBytes = 512 * 1024;

    internal static bool IsIdentifier(string value, bool suite = false)
    {
        if (value.Length is < 1 or > 64 ||
            !(char.IsAsciiLetterLower(value[0]) || (!suite && char.IsAsciiDigit(value[0]))))
            return false;

        return value.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '_' or '-');
    }

    internal static bool IsTrackLabel(string value)
    {
        if (value.Length is < 1 or > 64)
            return false;
        var label = value.AsSpan();
        if (label[^1] == '*')
            label = label[..^1];
        if (label.IsEmpty || !char.IsAsciiLetterOrDigit(label[0]))
            return false;
        foreach (char c in label[1..])
            if (!char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-'))
                return false;
        return true;
    }

    internal static bool IsHttpsUri(Uri uri) =>
        uri.IsAbsoluteUri && uri.Scheme == Uri.UriSchemeHttps && uri.Host.Length > 0 &&
        !uri.GetLeftPart(UriPartial.Authority).Contains('@') && uri.IsWellFormedOriginalString();
}
