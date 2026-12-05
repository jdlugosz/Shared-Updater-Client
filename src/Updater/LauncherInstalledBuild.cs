// Shared Updater Client (Launcher recovery) - src/Updater/LauncherInstalledBuild.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.ComponentModel;
using System.Security;
using System.Text.Json;
using Microsoft.Win32;

namespace SharedUpdater;

internal sealed record LauncherArchiveIdentity(string Build, string Platform, long Size, string Sha256)
{
    internal static LauncherArchiveIdentity FromArtifact(Artifact artifact) =>
        new(artifact.Build, artifact.Platform, artifact.Size, Convert.ToHexString(artifact.Sha256));

    internal bool IsValid => Build is not null && Protocol.IsIdentifier(Build) && Platform == "windows-x64" &&
        Size is > 0 and <= ProductInstaller.MaximumArchiveBytes &&
        Sha256 is { Length: 64 } && Sha256.All(Uri.IsHexDigit);

    internal bool Matches(Artifact artifact) => artifact.Package == "launcher" && Build == artifact.Build &&
        Platform == artifact.Platform && Size == artifact.Size &&
        Sha256.Equals(Convert.ToHexString(artifact.Sha256), StringComparison.OrdinalIgnoreCase);
}

internal sealed record LauncherArchiveTransition(LauncherArchiveIdentity Current, LauncherArchiveIdentity Previous);

internal sealed record LauncherRevertTarget(string Version, LauncherArchiveIdentity? Archive, LauncherUpdateReceipt? Receipt = null)
{
    internal static LauncherRevertTarget FromReceipt(LauncherUpdateReceipt receipt) =>
        new(receipt.Previous.Version, receipt.ArchiveHistory?.Previous ?? LauncherInstalledBuild.ReadPreviousArchive(receipt), receipt);
}

// User-local hints from confirmed Updater installs. The archive hint identifies
// a catalog choice only; it cannot authorize maintenance or any file changes.
internal static class LauncherInstalledBuild
{
    private const string StateKey = @"Software\Długosz\Updater\launcher\InstalledBuild";
    private const int MaximumArchiveRecordLength = 16 * 1024;
    private sealed record ArchiveRecord(string Token, string Directory, string UserSid,
        LauncherReceiptBuild Installed, LauncherArchiveIdentity Current, LauncherArchiveIdentity? Previous);

    internal static void Remember(LauncherUpdateReceipt receipt, string buildId, LauncherArchiveIdentity? archive = null)
    {
        try
        {
            using var gate = WindowsSettings.TryAcquire("launcher-recovery");
            if (gate is null)
                return;
            TryRemember(receipt, buildId, LauncherUpdateReceiptReader.Read, () =>
            {
                using var user = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
                return user.CreateSubKey(StateKey);
            }, archive);
        }
        catch (Exception error) when (IsStateFailure(error))
        {
            // Setup and its review remain usable without a catalog skip binding.
        }
    }

    internal static bool TryRemember(LauncherUpdateReceipt receipt, string buildId,
        Func<InstallScope, LauncherUpdateReceipt?> readReceipt, Func<RegistryKey> openState, LauncherArchiveIdentity? archive = null)
    {
        if (!Protocol.IsIdentifier(buildId) || receipt.ActiveState != LauncherActiveState.MatchesReceipt ||
            readReceipt(receipt.Target.Scope) is not { ActiveState: LauncherActiveState.MatchesReceipt } current ||
            !SameReceipt(LauncherReviewState.Token(receipt), LauncherReviewState.Token(current)))
            return false;

        using var state = openState();
        string token = LauncherReviewState.Token(receipt);
        state.SetValue(ValueName(receipt.Target.Scope), $"{buildId}|{token}",
            RegistryValueKind.String);
        string archiveName = ArchiveName(receipt.Target.Scope);
        if (archive is { IsValid: true } && archive.Build == buildId)
        {
            var saved = ReadArchiveRecord(state, receipt.Target.Scope);
            LauncherArchiveIdentity? previous = null;
            if (saved is not null && saved.UserSid == receipt.Target.UserSid &&
                string.Equals(saved.Directory, receipt.Target.Directory, StringComparison.OrdinalIgnoreCase))
            {
                if (SameReceipt(saved.Token, token))
                    previous = saved.Previous;
                else if (saved.Installed == receipt.Previous)
                    previous = saved.Current;
            }
            string record = JsonSerializer.Serialize(new ArchiveRecord(token, receipt.Target.Directory,
                receipt.Target.UserSid, receipt.Current, archive, previous));
            if (record.Length <= MaximumArchiveRecordLength)
                state.SetValue(archiveName, record, RegistryValueKind.String);
            else
                state.DeleteValue(archiveName, throwOnMissingValue: false);
        }
        else
            state.DeleteValue(archiveName, throwOnMissingValue: false);
        return true;
    }

    internal static LauncherArchiveIdentity? ReadPreviousArchive(LauncherUpdateReceipt receipt)
    {
        try
        {
            using var user = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            using var state = user.OpenSubKey(StateKey);
            return ReadPreviousArchive(state, receipt);
        }
        catch (Exception error) when (IsStateFailure(error))
        {
            return null;
        }
    }

    internal static LauncherArchiveIdentity? ReadPreviousArchive(RegistryKey? state, LauncherUpdateReceipt receipt) =>
        ReadArchiveRecord(state, receipt.Target.Scope) is { } saved &&
        SameReceipt(saved.Token, LauncherReviewState.Token(receipt)) ? saved.Previous : null;

    private static ArchiveRecord? ReadArchiveRecord(RegistryKey? state, InstallScope scope)
    {
        string name = ArchiveName(scope);
        if (state?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string value ||
            value.Length is 0 or > MaximumArchiveRecordLength || state.GetValueKind(name) != RegistryValueKind.String)
            return null;
        try
        {
            var saved = JsonSerializer.Deserialize<ArchiveRecord>(value);
            return saved is { Token.Length: > 0, Directory.Length: > 0, UserSid: not null, Installed: not null,
                Current.IsValid: true, Previous: null or { IsValid: true } } ? saved : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static string? Read(LauncherUpdateReceipt receipt)
    {
        try
        {
            using var user = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            using var state = user.OpenSubKey(StateKey);
            return Read(state, receipt);
        }
        catch (Exception error) when (IsStateFailure(error))
        {
            return null;
        }
    }

    internal static string? Read(RegistryKey? state, LauncherUpdateReceipt receipt)
    {
        string name = ValueName(receipt.Target.Scope);
        if (state?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not string value ||
            state.GetValueKind(name) != RegistryValueKind.String)
            return null;

        int separator = value.IndexOf('|');
        if (separator is < 1 or > 64 || !SameReceipt(value[(separator + 1)..], LauncherReviewState.Token(receipt)))
            return null;
        string buildId = value[..separator];
        return Protocol.IsIdentifier(buildId) ? buildId : null;
    }

    private static string ValueName(InstallScope scope) => scope == InstallScope.User ? "JustMe" : "AllUsers";
    private static string ArchiveName(InstallScope scope) => $"{ValueName(scope)}Archive";

    private static bool SameReceipt(string first, string second) =>
        string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    private static bool IsStateFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or Win32Exception;
}
