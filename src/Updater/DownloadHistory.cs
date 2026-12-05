// Shared Updater Client (Update checks) - src/Updater/DownloadHistory.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.Security;
using System.Text.Json;

namespace SharedUpdater;

internal sealed record DownloadRecord(
    string ArtifactId,
    string Sha256,
    string Title,
    string Version,
    string Platform,
    DateTimeOffset CompletedUtc,
    string Path);

internal sealed class DownloadHistory
{
    private readonly string? filePath;
    private readonly Dictionary<(string Id, string Sha256), DownloadRecord> latest = new();

    private DownloadHistory(string? filePath) => this.filePath = filePath;

    internal static DownloadHistory Load(out bool readFailed, string? filePath = null)
    {
        if (filePath is null)
        {
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (local.Length != 0)
                filePath = Path.Combine(local, "Długosz", "Updater", "Downloads.jsonl");
        }

        var history = new DownloadHistory(filePath);
        readFailed = !history.TryRead();
        return history;
    }

    internal DownloadRecord? Find(Artifact artifact)
    {
        var key = (artifact.Id.AbsoluteUri, Convert.ToHexString(artifact.Sha256));
        lock (latest)
            return latest.GetValueOrDefault(key);
    }

    internal bool TryRecord(Artifact artifact, string finalPath, DateTimeOffset completedAt)
    {
        var record = new DownloadRecord(artifact.Id.AbsoluteUri, Convert.ToHexString(artifact.Sha256),
            artifact.Title, artifact.Version, artifact.Platform, completedAt.ToUniversalTime(), finalPath);
        Remember(record.ArtifactId, record);
        if (filePath is null)
            return false;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            byte[] line = JsonSerializer.SerializeToUtf8Bytes(record);
            using var stream = OpenForAppend(filePath);
            if (stream.Length != 0)
            {
                stream.Position = stream.Length - 1;
                // Separate an interrupted prior write from the new record.
                if (stream.ReadByte() != '\n')
                    stream.WriteByte((byte)'\n');
            }
            stream.Write(line);
            stream.WriteByte((byte)'\n');
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            return false;
        }
    }

    private bool TryRead()
    {
        if (filePath is null)
            return false;

        try
        {
            using var stream = File.Open(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            while (reader.ReadLine() is { } line)
            {
                DownloadRecord? record;
                try { record = JsonSerializer.Deserialize<DownloadRecord>(line); }
                catch (JsonException) { continue; }

                if (record is null || !Uri.TryCreate(record.ArtifactId, UriKind.Absolute, out var id) ||
                    !Protocol.IsHttpsUri(id) || record.Sha256 is not { Length: 64 } ||
                    !record.Sha256.All(Uri.IsHexDigit) || record.CompletedUtc == default ||
                    string.IsNullOrWhiteSpace(record.Title) || string.IsNullOrWhiteSpace(record.Version) ||
                    string.IsNullOrWhiteSpace(record.Platform) || string.IsNullOrWhiteSpace(record.Path))
                    continue;

                Remember(id.AbsoluteUri, record);
            }
            return true;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            return false;
        }
    }

    private void Remember(string id, DownloadRecord record)
    {
        var key = (id, record.Sha256.ToUpperInvariant());
        lock (latest)
        {
            if (!latest.TryGetValue(key, out var previous) || record.CompletedUtc >= previous.CompletedUtc)
                latest[key] = record;
        }
    }

    private static FileStream OpenForAppend(string filePath)
    {
        // An open handle excludes other writers across browser sessions and suites.
        long started = Environment.TickCount64;
        while (true)
        {
            try { return File.Open(filePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read); }
            catch (IOException error) when (Environment.TickCount64 - started < 1000 &&
                (error.HResult & 0xffff) is 32 or 33)
            {
                Thread.Sleep(Random.Shared.Next(10, 30));
            }
        }
    }
}
