// Shared Updater Client (Launcher recovery) - src/Updater/LauncherStartupPlan.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.Security;
using System.Text.Json;

namespace SharedUpdater;

internal sealed record LauncherStartupPlan(InstallScope? Scope, string[] Arguments)
{
    internal const string RequestName = ".launcher-updater-watch-startup";
    internal const string PlanName = ".launcher-updater-startup-plan.json";
    private static readonly LauncherStartupPlan Invalid = new(null, []);
    private const int MaximumBytes = 8 * 1024 * 1024;

    internal static LauncherStartupPlan? Read(string directory, Guid transaction)
    {
        string path = Path.Combine(directory, PlanName);
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                return Invalid;
            using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (file.Length is <= 0 or > MaximumBytes)
                return Invalid;
            using var json = JsonDocument.Parse(file, new JsonDocumentOptions { MaxDepth = 3 });
            return Parse(json.RootElement, transaction);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            // Older Setup owns its launches and writes no plan.
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or JsonException)
        {
            return Invalid;
        }
    }

    internal static LauncherStartupPlan Parse(JsonElement root, Guid transaction)
    {
        if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 4 ||
            !root.TryGetProperty("SchemaVersion", out var schema) || schema.ValueKind != JsonValueKind.Number ||
            !schema.TryGetInt32(out int version) || version != 1 ||
            !root.TryGetProperty("TransactionId", out var id) || id.ValueKind != JsonValueKind.String ||
            transaction == Guid.Empty || id.GetString() != transaction.ToString("N") ||
            !root.TryGetProperty("Scope", out var scope) || scope.ValueKind != JsonValueKind.String ||
            !root.TryGetProperty("RestartArguments", out var arguments) || arguments.ValueKind != JsonValueKind.Array ||
            arguments.GetArrayLength() > 128)
            return Invalid;

        InstallScope? target = scope.GetString() switch
        {
            "CurrentUser" => InstallScope.User,
            "AllUsers" => InstallScope.Machine,
            _ => null
        };
        if (target is null)
            return Invalid;
        var result = new List<string>();
        foreach (var item in arguments.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || item.GetString() is not { Length: <= 30_000 } text || text.Contains('\0'))
                return Invalid;
            result.Add(text);
        }
        return new(target, [.. result]);
    }
}
