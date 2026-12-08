<!-- Shared Updater Client - README.md
     <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt. -->

# Shared Updater Client

Shared Updater Client is an on-demand Windows helper for Launcher and other Długosz Application Suites. It checks the Shared Updater Server, shows available packages, and saves downloads after verifying their published length and SHA-256 digest.

See the [license](LICENSE.txt) for source inspection and companion use.

To add the updater to a product, follow the [application integration guide](INTEGRATION.md) for discovery, the invocation protocol, scoped Setup, signing, and Launcher recovery. See the [client reference](DESIGN.md) for selection, Windows settings, and self-update, and the [installer guide](installer/README.md) for installing and publishing the shared helper. Server deployment and catalog publication are documented in the [Shared-Updater-Server repository](https://github.com/jdlugosz/Shared-Updater-Server).

## Build and run

Use the [.NET 10 SDK for Windows](https://dotnet.microsoft.com/en-us/download/dotnet/10.0). The project uses Windows Forms and has no third-party package dependencies. A framework-dependent build runs with the .NET 10 Desktop Runtime.

```powershell
dotnet build src/Updater/Updater.csproj -c Release
dotnet run --project tests/Updater.Tests/Updater.Tests.csproj -c Release
```

Run the helper from the project directory.

```powershell
& .\src\Updater\bin\Release\net10.0-windows\Updater.exe Dlugosz Launcher
& .\src\Updater\bin\Release\net10.0-windows\Updater.exe Dlugosz Launcher --check
```

The first command checks when due and can show a selected upgrade in the package list. A client built with the publisher's archive certificate can open authenticated Launcher Setup for an eligible upgrade. The second command checks immediately and opens the full package list. The green check marks the installed package, and bold identifies the automatic update choice. The **Track** picker discovers labels from the feed, including publisher-defined labels, and saves your choice for this application. With no saved choice, the client follows `release` when offered. `beta` also considers a newer `release` while the row keeps its published label.

**Check every** sets the automatic interval for the selected track. Defaults are 30 days for `release`, 7 for `beta`, and 1 for `development` or other tracks. Enter 0 to turn automatic checks off for that track. The app invokes the checker on its own schedule. The new interval applies to its next invocation that is due based on the last successful automatic check.

Either command accepts `--scope user` or `--scope machine` to select the suite registration. Manual browsing works before an installer registers the suite. With anonymous checks enabled, the client uses the all-zero Nil UUID. Otherwise it uses the machine UUID if present, then the per-user UUID, then Nil. Automatic checks save their success date in the current user's registry. Manual checks remember the primary package's durable track labels, such as `alpha`, and leave the automatic check schedule alone. A label ending in `*`, such as `FredWIP*`, is shown only while the feed offers it.

The tests run offline using an Atom feed emitted by the server for its example catalog and controlled HTTP responses.

The [archive Revert QA host](tests/Updater.ArchiveRevert.Qa/) is a separate Windows executable for exercising the full Launcher UI with signed test packages. It uses the normal catalog parser, verifier, Setup handoff, and recovery code with a fixture-backed HTTP handler. Build the QA host with `LauncherArchiveSigningCertificate` set to the fixture’s public certificate. Put `feed.atom`, the test ZIPs, and their detached signatures in `qa-fixture` next to the executable. The [fixture transport](tests/Updater.ArchiveRevert.Qa/QaArchiveRestoreTransport.cs) recognizes the 1.1.0.34 and 1.1.0.35 Windows x64 filenames under `https://archive-restore-qa.invalid/package/`. Run `Updater.ArchiveRevert.Qa.exe dlugosz launcher --check --scope machine` in a disposable Windows VM.

The list groups the application, Updater Client, and related downloads. The Status column identifies installed and older versions, recommended updates, and related files downloaded before. Related downloads can be saved again. After a verified save the client records the artifact ID, SHA-256, and save details in the current user's `%LOCALAPPDATA%\Długosz\Updater\Downloads.jsonl`.

A participating application such as Theater Clock can offer a signed scoped installer in the same catalog. **Install…** uses the scope supplied by the application, including when the user chooses an older archived build. The [installer contract](INTEGRATION.md#package-an-integrated-installer) describes the ZIP layout and Setup arguments.

Select the small **ⓘ** at the top right to show the running Updater Client version and its published packages. Select the version text to hide that section again. If a newer eligible build is offered while the section is hidden, **Updater Client update available** opens it and selects that build. Updater self-update prefers `development` and considers `release` when Development has no eligible upgrade. A newer compatible scoped Setup is recommended and offers **Install…**. The Updater verifies Setup, closes so it can be replaced, and reopens the manual check when Setup finishes. You can also download Setup, close the Updater, and run it yourself.

Updater Client offers come from the maintainer's separate `dlugosz/shared-updater` catalog. A manual check for an unsupported publisher explains that the application check failed and opens the Updater Client section so you can look for a compatible Updater release.

A due automatic check handles an eligible Updater upgrade first, then checks the same application again. Automatic self-update requires a build with a pinned Setup signer and a catalog entry marked `scoped-updater-setup`. For an all-users upgrade, Setup waits for you to choose **Install** before requesting administrator approval.

## Review a Launcher update

```powershell
& .\src\Updater\bin\Release\net10.0-windows\Updater.exe Dlugosz launcher --recovery
```

Open **Launcher Update History and Recovery** under **Długosz** in Start, or use the command above. Earlier versions of Launcher Setup placed it under **Długosz Launcher**. Launcher Setup creates the shortcut for its installation scope. The view works offline and independently of Launcher. It shows the previous and current builds recorded by Setup and checks the active executable against the recorded digest. Add `--scope user` or `--scope machine` to inspect a single installation.

Choose **Browse packages…** to check the update server for a registered installation, even if it has no usable receipt. If both installations are registered, choose **Just me** or **All users**. Closing the catalog or dismissing a check error returns to refreshed offline recovery information.

**Keep this version** records a decision for the verified update and the current Windows account, including when Launcher was installed for all users, then closes recovery. **Review later** leaves the decision pending. Review shows the installation time in Windows local time. **Revert to …** can restore a verified retained executable offline or offer the signed previous archive in the catalog. The [recovery reference](DESIGN.md#launcher-recovery) describes the evidence required for each path.

The verified Launcher installer ZIP and detached signature are kept under `%LOCALAPPDATA%\Długosz\Updater\Archives\dlugosz\launcher`. Standalone Setup can retain them when the original ZIP and signature are beside the extracted download. Just me and All users installations share the current package and up to one predecessor in the Windows account's cache. Catalog Revert verifies and reuses matching copies and downloads any missing copy.

**About → Check now** on a registered Launcher installation opens its pending review before checking the feed. Choose **More options** to open the catalog. Dismissing the catalog returns to the pending review for that installation. If you upgrade the Updater Client from the catalog, Setup runs after the Updater exits and the resumed catalog displays the result before returning to review.

While a decision is pending, automatic checks still fetch the feed and can update the Updater Client. They pause automatic Launcher installation for the copy under review.

When the registered installation records that Setup's transaction and its active executable matches the verified package, Updater opens the post-update review. It shows **Is the update working?** when Launcher is ready to try or when no startup monitoring was requested. The [startup watchdog](DESIGN.md#startup-watchdog) handles startup errors and timeouts. Older Setup packages can still leave a receipt for later review.

In the catalog, select a Launcher installer and choose **Skip build** to exclude that build from automatic updates on any track. **Allow build** clears the preference. The preference belongs to the selected Launcher installation and Windows account. The package stays available for manual download or installation.

Launcher Setup records the latest previous-to-current transition in `Launcher.install-manifest.json` beside `Launcher.exe`. Updater saves skipped catalog build IDs and the **Keep this version** decision under the current user's `HKCU\Software\Długosz\Updater\Publishers\dlugosz\launcher` registry key. See [local storage](DESIGN.md#local-storage) for the fields and how the installation is identified.

## Try a feed connection failure

From the project directory in 64-bit PowerShell, run a manual check for a temporary suite whose HTTPS endpoint is a closed loopback port. The normal Launcher check and its preferences stay separate from this test.

```powershell
$updater = (Resolve-Path '.\src\Updater\bin\Release\net10.0-windows\Updater.exe').Path
$suite = 'feed-test-' + [Guid]::NewGuid().ToString('N')
$state = "HKCU:\Software\Długosz\Updater\Publishers\dlugosz\$suite"
try {
    New-Item -Path $state -Force | Out-Null
    New-ItemProperty -Path $state -Name URLOverride -PropertyType String `
        -Value 'https://127.0.0.1:1' | Out-Null
    Start-Process -FilePath $updater -ArgumentList 'Dlugosz', $suite, '--check' -Wait
} finally {
    if (Test-Path -LiteralPath $state) { Remove-Item -LiteralPath $state }
}
```

The dialog reports that it could not connect to the update server. **Retry** makes another request and shows the same dialog while the endpoint is unavailable. **Dismiss** closes the check. In normal use, an automatic check fails quietly and schedules a retry while keeping the last successful check date.

## Windows installer

The x64 Setup executable contains the updater MSI and downloads the .NET 10 Desktop Runtime from Microsoft if needed. The [installer guide](installer/README.md) covers choosing Just me or All users, building, and testing on a clean VM.
