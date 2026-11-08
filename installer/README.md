# Shared Updater Client setup

Choose the x64 package for the application’s installation scope.

| Scope | Install location | Discovery hive |
| --- | --- | --- |
| Just me | `%LOCALAPPDATA%\Programs\Długosz\Updater` | HKCU |
| All users | `%ProgramFiles%\Długosz\Updater` | HKLM |

Setup is a single executable with the MSI embedded. It checks for a compatible x64 .NET 10 Desktop Runtime. If the runtime is missing, Setup downloads Microsoft’s installer, verifies the payload against the pinned size and SHA-512, and installs it before the MSI. Installing the system-wide runtime requires administrator privileges. Uninstalling the updater leaves the shared runtime and suite settings in place.

The standalone MSI is available for direct installation or deployment to machines that already have a compatible runtime. For a fresh install on a machine missing the runtime, it reports the missing prerequisite and directs the user to Setup.

The installer writes `ExecutablePath` and `Version` to `Software\Długosz\Updater\Client` in the 64-bit view of the matching hive. Its uninstall removes its own discovery values.

## Build

Use the .NET 10 SDK and WiX 5.0.2 with matching Netfx and Bal extensions. From the repository root, run the following in PowerShell.

```powershell
dotnet tool install wix --version 5.0.2 --tool-path .\.local\wix
Push-Location .\installer
$wix = (Resolve-Path ..\.local\wix\wix.exe).Path
& $wix extension add WixToolset.Netfx.wixext/5.0.2
& $wix extension add WixToolset.Bal.wixext/5.0.2
.\Build.ps1 -Wix $wix
Pop-Location
```

The build outputs one MSI and one Setup executable per scope under `installer\bin\<version>`. When updating the prerequisite, update `desktop-runtime-x64.json` from Microsoft’s release metadata and check the matching download size and SHA-512. The MSI’s minimum version comes from the updater’s published runtime configuration. [Microsoft download verification](https://learn.microsoft.com/en-us/dotnet/core/install/windows#verify-the-download)

These builds are for local testing. Public release requires signed MSIs and Setup executables, and a supported WiX build toolchain. Sign the MSI before embedding it and follow WiX’s engine and bundle signing procedure. [WiX signing](https://docs.firegiant.com/wix/tools/signing/) · [WiX support](https://docs.firegiant.com/wix/)

## Clean VM check

1. On a snapshot without the x64 .NET 10 Desktop Runtime, open the Just me MSI directly and check for the runtime requirement message.
2. Open the Just me Setup executable. Verify the runtime installs first, followed by the updater in the per-user directory.
3. Check that the registered executable opens with `Updater.exe Launcher --check`.
4. Uninstall from Windows Installed Apps. The updater’s directory and discovery values should be removed, and the shared Desktop Runtime should remain.
