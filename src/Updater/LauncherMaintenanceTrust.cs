// Shared Updater Client (Launcher recovery) - src/Updater/LauncherMaintenanceTrust.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;

namespace SharedUpdater;

// Installed scripts can start an elevated worker for the machine scope.
// Its code and paths must remain protected from ordinary Windows accounts.
internal static class LauncherMaintenanceTrust
{
    internal static IReadOnlyList<string> RequiredFiles { get; } = Array.AsReadOnly(new[]
    {
        "Maintenance.ps1", "Discovery.ps1", "Deployment.ps1", "Lifecycle.ps1",
        "Registration.ps1", "Processes.ps1", "WindowTextQuery.cs"
    });

    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier LocalSystem = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier CreatorOwner = new(WellKnownSidType.CreatorOwnerSid, null);
    // Service SID for the Windows Modules Installer.
    private static readonly SecurityIdentifier TrustedInstaller = new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");

    private const int GenericAll = 0x10000000;
    private const int GenericWrite = 0x40000000;
    private const int ReplaceRights = GenericAll | (int)(FileSystemRights.Delete |
        FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership);
    private const int ModifyRights = ReplaceRights | GenericWrite | (int)(FileSystemRights.WriteData |
        FileSystemRights.AppendData | FileSystemRights.WriteExtendedAttributes | FileSystemRights.WriteAttributes);
    private const AccessControlSections DescriptorSections = AccessControlSections.Access | AccessControlSections.Owner;

    internal static bool IsTrusted(LauncherRegisteredTarget target, params string[] additionalFiles) =>
        IsTrusted(target, requireManifest: true, additionalFiles);

    internal static bool IsTrustedForInterruptedRestore(LauncherRegisteredTarget target) =>
        IsTrusted(target, requireManifest: false, "ArchiveRecovery.ps1", "ArchiveRestoreJournal.ps1", "ArchiveSigner.cer",
            LauncherArchiveRestore.JournalName);

    private static bool IsTrusted(LauncherRegisteredTarget target, bool requireManifest, params string[] additionalFiles)
    {
        if (target.Scope == InstallScope.User)
            return true;
        if (target.Scope != InstallScope.Machine || target.UserSid.Length != 0)
            return false;

        try
        {
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!Path.IsPathFullyQualified(programs))
                return false;
            var install = new DirectoryInfo(Path.Combine(programs, "Długosz", "Launcher"));
            if (!string.Equals(install.FullName, target.Directory, StringComparison.OrdinalIgnoreCase))
                return false;

            bool withinPrograms = true;
            for (DirectoryInfo? directory = install; directory is not null; directory = directory.Parent)
            {
                if (!IsRegular(directory, FileAttributes.Directory) ||
                    !IsProtected(directory.GetAccessControl(DescriptorSections), allowOtherChildren: !withinPrograms))
                    return false;
                if (string.Equals(directory.FullName, programs, StringComparison.OrdinalIgnoreCase))
                    withinPrograms = false;
            }
            var files = RequiredFiles.Concat(additionalFiles);
            if (requireManifest)
                files = files.Append("Launcher.install-manifest.json");
            foreach (string name in files)
            {
                if (name.Length == 0 || name != Path.GetFileName(name) || name.Contains(':'))
                    return false;
                var file = new FileInfo(Path.Combine(install.FullName, name));
                if (!IsRegular(file, 0) || !IsProtected(file.GetAccessControl(DescriptorSections)))
                    return false;
            }
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException
            or ArgumentException or InvalidOperationException or NotSupportedException)
        {
            return false;
        }
    }

    private static bool IsRegular(FileSystemInfo entry, FileAttributes kind) =>
        entry.Exists && (entry.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == kind;

    private static bool IsProtected(FileSystemSecurity security, bool allowOtherChildren = false) =>
        IsProtected(new RawSecurityDescriptor(security.GetSecurityDescriptorBinaryForm(), 0), allowOtherChildren);

    internal static bool IsProtected(RawSecurityDescriptor descriptor, bool allowOtherChildren = false)
    {
        if (!IsPrivileged(descriptor.Owner) || descriptor.DiscretionaryAcl is not { } access)
            return false;
        int forbidden = allowOtherChildren ? ReplaceRights : ModifyRights;
        foreach (GenericAce entry in access)
        {
            if (entry is QualifiedAce { AceQualifier: AceQualifier.AccessDenied })
                continue;
            if (entry is not QualifiedAce { AceQualifier: AceQualifier.AccessAllowed } allow)
                return false;
            // Rights inherited by siblings above Program Files do not change
            // the ACL of the existing protected Program Files directory.
            if (allowOtherChildren && (allow.AceFlags & AceFlags.InheritOnly) != 0)
                continue;
            if ((allow.AccessMask & forbidden) != 0 && !IsPrivileged(allow.SecurityIdentifier) &&
                !(allow.SecurityIdentifier == CreatorOwner && (allow.AceFlags & AceFlags.InheritOnly) != 0))
                return false;
        }
        return true;
    }

    private static bool IsPrivileged(SecurityIdentifier? sid) =>
        sid == Administrators || sid == LocalSystem || sid == TrustedInstaller;
}
