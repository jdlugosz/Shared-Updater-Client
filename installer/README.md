<!-- Shared Updater Client (Setup) - installer/README.md
     <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt. -->

# Shared Updater Client setup

Use the x64 Setup executable. On a fresh installation, choose the scope on the first page. **Just me** is the default. During an upgrade, the first page shows the existing scope and Setup keeps it.

To preselect the scope on a fresh installation, open Setup with
`UpdaterInstallScope=PerMachine` for **All users** or `UpdaterInstallScope=PerUser` for
**Just me**. Setup still waits for **Install**. The existing installation's
scope takes precedence during an upgrade.

| Scope | Install location | Discovery hive |
| --- | --- | --- |
| Just me | `%LOCALAPPDATA%\Programs\Długosz\Updater` | HKCU |
| All users | `%ProgramFiles%\Długosz\Updater` | HKLM |

Setup is a single executable with the MSI embedded. It checks for a compatible x64 .NET 10 Desktop Runtime. If the runtime is missing, Setup downloads Microsoft’s installer, verifies the payload against the pinned size and SHA-512, and installs it before the MSI. Installing the system-wide runtime requires administrator privileges. Uninstalling the updater leaves the shared runtime and suite settings in place.

The standalone MSI is available for direct installation or deployment to machines that already have a compatible runtime. For a fresh install on a machine missing the runtime, it reports the missing prerequisite and directs the user to Setup.

Launcher Setup owns its Start menu recovery shortcut. It invokes the shared `Updater.exe` with `Dlugosz launcher --recovery --scope user` or `Dlugosz launcher --recovery --scope machine` and uses Launcher artwork. An upgrade from Updater 1.0.16 removes the old MSI-owned Launcher shortcut through the normal Windows Installer upgrade. See the [application integration guide](../INTEGRATION.md) for the caller and Setup contracts.

The installer writes `ExecutablePath` and `Version` to `Software\Długosz\Updater\Client` in the 64-bit view of the matching hive. **All users** creates a machine UUIDv4 as the unnamed `REG_SZ` value at `HKLM\Software\Długosz\Updater` when absent. **Just me** creates a per-user UUIDv4 in HKCU only if both hives lack an ID. Existing IDs, including Nil, survive repair, upgrade, and uninstall. When both IDs are present, all checks use the machine ID.

Setup can upgrade the 1.0.0 Just me test installation and fill in its missing ID. For a 1.0.0 All users test installation, uninstall the old setup from Installed Apps before choosing All users in the current Setup.

## Personal machine tags

You can use an existing UUID from another system as your installation ID. The client and server accept any ID in the hyphenated `8-4-4-4-12` hex format. The all-zero value is reserved for anonymous checks.

To create a tagged UUIDv8, put any eight hex digits in the first group and leave the remaining available bits random. This PowerShell example prints a UUIDv8 with the tag `00000001`.

```powershell
$groups = (New-Guid).ToString().Split('-')
$groups[0] = '00000001'
$groups[2] = '8' + $groups[2].Substring(1)
$groups -join '-'
```

To use it, set the **(Default)** string value at `HKLM\Software\Długosz\Updater` for a shared machine ID. A per-user installation uses the same value in HKCU when HKLM has no ID. The server records activity for the new UUID separately from earlier activity under the old UUID.

## Build

Use the .NET 10 SDK, Visual Studio C++ Build Tools with x64 support, and WiX 7.0.1 with matching extensions and native bootstrapper headers. After reviewing and accepting the WiX terms, run the following from the repository root in PowerShell. [WiX binary terms](https://docs.firegiant.com/wix/osmf/)

```powershell
dotnet tool install wix --version 7.0.1 --tool-path .\.local\wix7
Add-Type -AssemblyName System.IO.Compression.FileSystem
$sdk = (New-Item -ItemType Directory -Force .\.local\installer).FullName
foreach ($package in 'wixtoolset.bootstrapperapplicationapi', 'wixtoolset.wixstandardbootstrapperapplicationfunctionapi') {
    $archive = Join-Path $sdk "$package.7.0.1.nupkg"
    $headers = Join-Path $sdk "$package-7.0.1"
    if (!(Test-Path -LiteralPath $headers)) {
        Invoke-WebRequest "https://api.nuget.org/v3-flatcontainer/$package/7.0.1/$package.7.0.1.nupkg" -OutFile $archive
        dotnet nuget verify --all $archive
        if ($LASTEXITCODE -ne 0) { throw "Could not verify $package." }
        [IO.Compression.ZipFile]::ExtractToDirectory($archive, $headers)
    }
}
Push-Location .\installer
$wix = (Resolve-Path ..\.local\wix7\wix.exe).Path
& $wix extension add WixToolset.Netfx.wixext/7.0.1
& $wix extension add WixToolset.Bal.wixext/7.0.1
.\Build.ps1 -Wix $wix -AcceptWixEula
Pop-Location
```

The build outputs one MSI and one Setup executable under `installer\bin\<version>`. Pass `-Version major.minor.patch.revision` explicitly for publication. An even minor number identifies a Release. The Updater assembly, Setup bundle, Client registry entry, and filenames use the full version. Windows Installer compares three fields, so the MSI third field is `256 × patch + revision`, with both inputs limited to 0–255. For example, `1.2.0.0` maps to `1.2.0` and `1.2.1.0` maps to `1.2.256`. Historical three-component versions retain their original MSI version when reproduced. Update `desktop-runtime-x64.json` from Microsoft’s release metadata when updating the prerequisite and verify the size and SHA-512. The MSI’s minimum runtime version comes from the Updater’s published runtime configuration. [Windows Installer ProductVersion](https://learn.microsoft.com/windows/win32/msi/productversion) · [Microsoft download verification](https://learn.microsoft.com/en-us/dotnet/core/install/windows#verify-the-download)

The default build produces unsigned local test packages. For a public release, pass `-SignBatch` a command that receives an array of full file paths and signs and timestamps them in place. The first batch contains `Updater.exe` and `Updater.dll`, which must be signed before creating the MSI. The DLL contains the pinned public certificates used to verify downloads. The MSI, detached Burn engine, and reassembled Setup executable are then signed in three successive calls. Use `-SignArtifact` if your signing command takes a single path per call. [WiX signing](https://docs.firegiant.com/wix/tools/signing/)

For a certificate in the current user's personal store, the signing command can call Windows SDK SignTool as shown below. Set `$signTool`, `$thumbprint`, and `$timestampUrl` for the selected signer first. [Microsoft SignTool reference](https://learn.microsoft.com/en-us/windows/win32/seccrypto/signtool)

```powershell
$sign = {
    param([string[]] $paths)
    & $signTool sign /sha1 $thumbprint /fd SHA256 /tr $timestampUrl /td SHA256 @paths
    if ($LASTEXITCODE -ne 0) { throw "SignTool failed ($LASTEXITCODE)." }
}.GetNewClosure()
.\Build.ps1 -Wix $wix -AcceptWixEula -SignBatch $sign
```

The signed build verifies trust and timestamp on all five signatures. It extracts the EXE and DLL from the signed MSI, checks that they match the verified signed files byte for byte, and confirms that both use the Setup signer's certificate. It puts the final packages in `installer\bin\<version>\signed` and prints `LAUNCHER_UPDATER_SIGNER_SHA256` for the final Setup certificate. Publish that exact Setup at its versioned URL and link it from the [Shared Updater Client download page](https://updates.dlugosz.enterprises/downloads/shared-updater/). Use the published URL and the printed fingerprint to enable Launcher's PowerShell bootstrap. Keep the versioned executable available for Launcher builds that pin that specific signer certificate.

For prerelease testing, use the separate self-signed development certificate with `-SignArtifact`. Keep the development Setup in a `*-prerelease` download directory and its URL and certificate pin in a development-only Launcher build. Testers verify the public certificate's fingerprint with the release operator and explicitly trust it in their own Windows test account. Keep the formal release credential with the release operator and provide its signing command only for the formal release.

Pass the public DER RSA certificate as `-LauncherArchiveSigningCertificate` to enable **Install** for compatible Launcher and generic product ZIPs. Supply the additional Release archive certificate as `-LauncherArchiveReleaseSigningCertificate`. Both ZIP layouts accept a signature from either configured key. The publisher signs each ZIP and serves the raw RSA PKCS#1 SHA-256 signature at the enclosure path plus `.sig`. The Release archive signer can have its own key if the Authenticode signer only signs Windows binaries. With no archive pin configured, the Updater can still save ZIPs.

Pass the public DER Setup certificates as `-UpdaterSetupSigningCertificate` and `-UpdaterSetupReleaseSigningCertificate`. Either pin enables Updater self-update. The same certificate file can be supplied for archive and Setup verification when its publisher uses the key for both. An eligible Windows x64 Setup on `development` or `release` needs `requires = ["scoped-updater-setup"]` for an integrated handoff. Windows must trust its Authenticode signature, and the verified signer must match one of the built-in Setup pins. The handoff uses the existing scope and allows Windows to request elevation as usual.

The catalog track does not assign a signing key. For Public Beta, build the Updater with both signing identities configured and verify a Launcher ZIP and an Updater Setup from each identity before publication. Include both archive pins in the Launcher builds that form the Public Beta recovery baseline. Use the Public Beta baseline and later signed packages for rollback qualification.

## Publish the client

1. Build the intended version with the archive and self-update pins for that distribution. Check the signing output and test Setup and the installed executable on a disposable Windows VM.
2. Compute length and SHA-256 on the final signed Setup EXE. Publish that exact file at its versioned HTTPS URL and update the standalone download page as appropriate. Match the published catalog version, signed Setup's product version, and the installed updater assembly's file version for integrated self-update.
3. Add the Setup to the `shared-updater` package and include that package in participating suites. Assign `development` or `release` in each suite that should offer self-update. The Updater gives an eligible Development build priority and considers Release when Development has no eligible upgrade. Use the server's [catalog publication procedure](../../Shared-Updater-Server/docs/catalog.md) to stage and verify the download and feed before activating it.
4. Verify a manual handoff from an older trusted client in the same scope. Also verify a due automatic check resumes the original suite after Setup. During a signer transition, older clients can launch integrated Setup only when the Setup matches their embedded pin. Keep a signed standalone download available for manual installation.

## Clean VM check

1. On a snapshot without the x64 .NET 10 Desktop Runtime, open the MSI directly and check for the runtime requirement message.
2. Open Setup and keep Just me selected. Verify the runtime installs first, followed by the updater in the per-user directory.
3. Run `reg query "HKCU\Software\Długosz\Updater" /ve /reg:64` and confirm the default string is present. Check that the registered executable opens with `Updater.exe Dlugosz Launcher --check`.
4. Uninstall from Windows Installed Apps. The updater’s directory and discovery values should be removed. The shared ID and Desktop Runtime should remain.
5. On a fresh snapshot, choose All users and use the same registry check with HKLM.
6. Open a newer Setup over each installed scope. Verify the first page shows the existing scope and the upgrade keeps the executable and discovery registration in that scope.
7. With a machine ID present and the per-user ID absent, install **Just me** and verify that HKCU still has no default UUID. If an older test left IDs in both hives, verify that a check uses the HKLM ID and the HKCU value survives.
8. Upgrade from Updater 1.0.16 in each scope. Verify the old flat Launcher recovery shortcut is removed. With a current Launcher installation, verify **Launcher Update History and Recovery** in the **Długosz** Start menu folder opens independently of Launcher.
