using System.Diagnostics;
using System.Globalization;
using System.Security;
using Microsoft.Win32;

namespace SharedUpdater;

internal static class LauncherSettingsEditor
{
    private const string NotepadPlusPlusKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\notepad++.exe";

    internal static ProcessStartInfo CreateStartInfo(LauncherSettingsFile file, Func<RegistryView, string?>? readRegistration = null)
    {
        readRegistration ??= ReadNotepadPlusPlusRegistration;
        string? executable = ExistingExecutable(readRegistration(RegistryView.Registry64)) ??
            ExistingExecutable(readRegistration(RegistryView.Registry32));
        var start = new ProcessStartInfo(executable ?? Path.Combine(Environment.SystemDirectory, "notepad.exe"))
        {
            UseShellExecute = false
        };
        if (executable is not null && file.Line is > 0)
        {
            start.ArgumentList.Add("-n" + file.Line.Value.ToString(CultureInfo.InvariantCulture));
            if (file.Column is > 0)
                start.ArgumentList.Add("-c" + file.Column.Value.ToString(CultureInfo.InvariantCulture));
        }
        start.ArgumentList.Add(file.Path);
        return start;
    }

    private static string? ReadNotepadPlusPlusRegistration(RegistryView view)
    {
        try
        {
            using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var key = machine.OpenSubKey(NotepadPlusPlusKey);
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
