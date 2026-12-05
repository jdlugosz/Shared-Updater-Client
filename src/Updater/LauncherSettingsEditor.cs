// Shared Updater Client (Launcher recovery) - src/Updater/LauncherSettingsEditor.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Security;
using Microsoft.Win32;

namespace SharedUpdater;

internal static class LauncherSettingsEditor
{
    private const string NotepadPlusPlusKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\notepad++.exe";

    internal static void Open(LauncherSettingsFile file, Action<ProcessStartInfo>? start = null,
        Func<RegistryHive, RegistryView, string?>? readRegistration = null, bool? usePerUserRegistration = null)
    {
        start ??= info =>
        {
            using var process = Process.Start(info) ?? throw new IOException("Windows could not start the editor.");
        };
        readRegistration ??= ReadNotepadPlusPlusRegistration;
        RegistryHive[] hives = (usePerUserRegistration ?? UpdaterSelfInstall.CanRunUserExecutable())
            ? [RegistryHive.CurrentUser, RegistryHive.LocalMachine] : [RegistryHive.LocalMachine];
        var attempted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var hive in hives)
        {
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
            {
                if (ExistingExecutable(readRegistration(hive, view)) is not { } executable || !attempted.Add(executable))
                    continue;
                try
                {
                    start(CreateStartInfo(executable, file, position: true));
                    return;
                }
                catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException)
                {
                    // Try another registration, then the built-in text editor.
                }
            }
        }
        start(CreateStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe"), file, position: false));
    }

    private static ProcessStartInfo CreateStartInfo(string executable, LauncherSettingsFile file, bool position)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false };
        if (position && file.Line is > 0)
        {
            start.ArgumentList.Add("-n" + file.Line.Value.ToString(CultureInfo.InvariantCulture));
            if (file.Column is > 0)
                start.ArgumentList.Add("-c" + file.Column.Value.ToString(CultureInfo.InvariantCulture));
        }
        start.ArgumentList.Add(file.Path);
        return start;
    }

    private static string? ReadNotepadPlusPlusRegistration(RegistryHive hive, RegistryView view)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var key = root.OpenSubKey(NotepadPlusPlusKey);
            return key?.GetValue(null) as string;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            return null;
        }
    }

    private static string? ExistingExecutable(string? value)
    {
        // App Paths' default value is a filename. Installers may surround it with quotes.
        if (value is { Length: >= 2 } && value[0] == '"' && value[^1] == '"')
            value = value[1..^1];
        return value is { Length: > 0 } && !value.Contains('"') && !value.Any(char.IsControl) &&
            Path.IsPathFullyQualified(value) && value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(value)
            ? value : null;
    }
}
