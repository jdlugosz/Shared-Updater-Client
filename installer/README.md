# Shared Updater Client setup

Use the x64 Setup executable. On a fresh installation, choose the scope on the first page. **Just me** is the default. During an upgrade, the first page shows the existing scope and Setup keeps it.

| Scope | Install location | Discovery hive |
| --- | --- | --- |
| Just me | `%LOCALAPPDATA%\Programs\Długosz\Updater` | HKCU |
| All users | `%ProgramFiles%\Długosz\Updater` | HKLM |

Setup is a single executable with the MSI embedded. It checks for a compatible x64 .NET 10 Desktop Runtime. If the runtime is missing, Setup downloads Microsoft’s installer, verifies the payload against the pinned size and SHA-512, and installs it before the MSI. Installing the system-wide runtime requires administrator privileges. Uninstalling the updater leaves the shared runtime and suite settings in place.

The standalone MSI is available for direct installation or deployment to machines that already have a compatible runtime. For a fresh install on a machine missing the runtime, it reports the missing prerequisite and directs the user to Setup.

Application installers own their Start menu recovery shortcuts. Each link invokes the shared `Updater.exe` with that application's suite and installation scope and uses the application's artwork. An upgrade from Updater 1.0.16 removes the old MSI-owned Launcher shortcut through the normal Windows Installer upgrade.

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

The build outputs one MSI and one Setup executable under `installer\bin\<version>`. When updating the prerequisite, update `desktop-runtime-x64.json` from Microsoft’s release metadata and check the matching download size and SHA-512. The MSI’s minimum version comes from the updater’s published runtime configuration. [Microsoft download verification](https://learn.microsoft.com/en-us/dotnet/core/install/windows#verify-the-download)

The default build produces unsigned local test packages. For a public release, pass a signing command as `-SignArtifact` to the same build invocation. It receives the full path of each file and must sign and timestamp it in place. Build signs the MSI before embedding it, signs the detached Burn engine, then signs the reassembled Setup executable. [WiX signing](https://docs.firegiant.com/wix/tools/signing/)

For a certificate in the current user's personal store, the signing command can call Windows SDK SignTool as shown below. Set `$signTool`, `$thumbprint`, and `$timestampUrl` for the selected signer first. [Microsoft SignTool reference](https://learn.microsoft.com/en-us/windows/win32/seccrypto/signtool)

```powershell
$sign = {
    param([string] $Path)
    & $signTool sign /sha1 $thumbprint /fd SHA256 /tr $timestampUrl /td SHA256 $Path
    if ($LASTEXITCODE -ne 0) { throw "SignTool failed for $Path." }
}.GetNewClosure()
.\Build.ps1 -Wix $wix -AcceptWixEula -SignArtifact $sign
```

The signed build verifies trust and timestamp on all three signatures. It puts the final packages in `installer\bin\<version>\signed` and prints `LAUNCHER_UPDATER_SIGNER_SHA256` for the final Setup certificate. Publish that exact Setup at the versioned URL linked by [the download page](site/index.html). Use the published URL and the printed fingerprint to enable Launcher's PowerShell bootstrap. Keep the versioned executable available for Launcher builds that pin that specific signer certificate.

For prerelease testing, use the separate self-signed development certificate with `-SignArtifact`. Keep the development Setup in a `*-prerelease` download directory and its URL and certificate pin in a development-only Launcher build. Testers verify the public certificate's fingerprint with the release operator and explicitly trust it in their own Windows test account. Keep the formal release credential with the release operator and provide its signing command only for the formal release.

Pass the public DER certificate as `-LauncherArchiveSigningCertificate` to enable **Install** for compatible Launcher ZIPs. The publisher signs each Launcher ZIP and serves the raw RSA PKCS#1 SHA-256 signature at the enclosure URL plus `.sig`. Keep the private signing key with the release operator. Builds without a Launcher publisher certificate offer the save-only download action.

Pass `-UpdaterSetupSigningCertificate` with the public DER certificate of the approved Setup signer to enable automatic Updater self-update. The same public certificate can be supplied for both parameters when the publisher uses it for both purposes. Automatic handoff requires a newer Windows x64 Setup on `development` with `requires = ["scoped-updater-setup"]` in the catalog, and Windows must trust its Authenticode signature. Use that requirement only for signed Setup builds that honor the explicit upgrade scope. The handoff uses the existing scope and allows Windows to request elevation as usual.

## Clean VM check

1. On a snapshot without the x64 .NET 10 Desktop Runtime, open the MSI directly and check for the runtime requirement message.
2. Open Setup and keep Just me selected. Verify the runtime installs first, followed by the updater in the per-user directory.
3. Run `reg query "HKCU\Software\Długosz\Updater" /ve /reg:64` and confirm the default string is present. Check that the registered executable opens with `Updater.exe Launcher --check`.
4. Uninstall from Windows Installed Apps. The updater’s directory and discovery values should be removed. The shared ID and Desktop Runtime should remain.
5. On a fresh snapshot, choose All users and use the same registry check with HKLM.
6. Open a newer Setup over each installed scope. Verify the first page shows the existing scope and the upgrade keeps the executable and discovery registration in that scope.
7. With a machine ID present and the per-user ID absent, install **Just me** and verify that HKCU still has no default UUID. If an older test left IDs in both hives, verify that a check uses the HKLM ID and the HKCU value survives.
8. Upgrade from Updater 1.0.16 in each scope. Verify the old flat Launcher recovery shortcut is removed. With a current Launcher installation, verify the shortcut in the **Długosz Launcher** Start menu folder opens recovery independently of Launcher.
