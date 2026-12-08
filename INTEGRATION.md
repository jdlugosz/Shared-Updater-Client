<!-- Shared Updater Client (documentation) - INTEGRATION.md
     <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt. -->

# Integrating a Windows application with Shared Updater

An application launches `Updater.exe` for its suite and installation scope. The
Updater handles check timing, the HTTPS feed, selection, downloads, and signature
verification. For an installable product package it starts the product's Setup
and keeps the staged files until Setup exits. The product's Setup owns the
installation, including confirmation, elevation, shutdown, file replacement,
registration, and relaunch. Theater Clock is a working example of the generic
contract. Launcher also implements the recovery and startup handshake described
[below](#launcher-setup-and-recovery).

## Choose the suite and package

Choose a permanent, lowercase ASCII suite ID, such as `theater-clock`. Use
1–64 characters, start with a letter, and use letters, digits, `_`, and `-`.
Use the same ID for the primary package to support integrated Setup. A suite can
also offer related packages, such as source or documentation, and the shared
`shared-updater` package. Keep these package IDs separate from the product's
display name and Windows installation directory.

Give each build a stable, immutable lowercase catalog build ID. Use 1–64 ASCII
letters, digits, `_`, and `-`, starting with a letter or digit. The registry
registration, package metadata, and catalog must agree on the ID. Use a new
build ID and versioned download URL when published package bytes change. For an
automatic update, advance the numeric version as well.

The client compares one to four dotted nonnegative integer version components,
padding missing trailing components with zero. A different build must have a
strictly greater numeric version for automatic selection. For an installable ZIP,
use two to four components, each at most 65535, with at most 23 characters in
the version string. Match the version text exactly in the catalog and the ZIP's
internal directory. The browser can still show and save older builds and artifacts
with other valid version strings.

## Register the installed copy

After committing the installation, write these `REG_SZ` values in the 64-bit
registry view at `Software\Długosz\Updater\Publishers\<publisher>\Suites\<suite>`. Use HKCU for
**Just me** and HKLM for **All users**.

| Value | Example | Meaning |
| --- | --- | --- |
| `Package` | `theater-clock` | Primary package ID used in the Atom feed |
| `Version` | `1.0.0` | Version of the active installed build |
| `Build` | `theater-clock-1-0-0` | Immutable build ID used in the feed |
| `ExecutablePath` | `C:\Program Files\Długosz\TheaterClock\TheaterClock.exe` | Optional absolute path to the installed app executable for its icon |

The path identifies the installed copy for both automatic and manual checks.
For older registrations, a manual check can get the icon from the About
window's owning executable. The catalog displays the version label by itself
when no app icon is available.

Repair, downgrade, and uninstall need to keep the scoped registration consistent
with the active files. On uninstall, remove the suite registration owned by that
copy. The shared client installer owns its own registration and the persistent
UUID. The Updater owns check dates, track choices, and other preferences under
`HKCU\Software\Długosz\Updater\Publishers\<publisher>\<suite>`. These preferences are per Windows
user and suite and are shared across that user's installation scopes. See the
[registry reference](DESIGN.md#registration-identity-and-preferences).

An explicit `--scope` selects only that hive's registration. Without it the
Updater tries HKCU first and then HKLM. An unregistered suite can be browsed
manually. Installed-build matching and automatic product selection need a
registration. Launcher has an additional fallback that reads the active
executable's version from the scoped Launcher uninstall registration. Existing Dlugosz installations can also use the former `Updater\Suites\<suite>` key during an upgrade.

## Start checks from the application

Discover the helper from the matching hive's 64-bit
`Software\Długosz\Updater\Client` key. Setup writes `ExecutablePath` and
`Version` as strings. Launch the absolute installed `Updater.exe` in the
ordinary desktop user's context. The conventional locations are
`%LOCALAPPDATA%\Programs\Długosz\Updater\Updater.exe` for **Just me** and
`%ProgramFiles%\Długosz\Updater\Updater.exe` for **All users**.

| Invocation arguments | Behavior |
| --- | --- |
| `<publisher> <suite> --scope <scope>` | Automatic check when due |
| `<publisher> <suite> --check --scope <scope>` | Interactive check and package browser, bypassing cadence and retry |
| `<publisher> <suite> --check --scope <scope> --anchor <hwnd> <pid>` | Interactive check with optional About-window placement |
| `Dlugosz launcher --recovery [--scope <scope>]` | Launcher-only offline recovery and optional catalog browsing |
| `Dlugosz launcher --review-status --scope <scope>` | Launcher-only silent probe for an outstanding review |
| `Dlugosz launcher --review-reminder --scope <scope>` | Launcher-only offline reminder when due |

Publisher and suite arguments are case-insensitive ASCII. The supported publisher is `Dlugosz`. Pass `user` or `machine` literally.

Existing Launcher builds can continue to pass the suite-only `launcher`
command when the installed Client is upgraded. New callers pass both IDs.
For a scoped Launcher manual check, an outstanding review opens first. Choose
**More options** in that review to open the catalog.
For placement, pass the HWND and owning PID as nonzero decimal integers. The
Updater verifies the window and its process and uses an ordinary placement if
the anchor is unavailable. The application's About button can launch the process
and return immediately. The Updater serializes checks and browsing per user and
publisher and suite with an exclusive handle on `%LOCALAPPDATA%\Długosz\Updater\Locks\suite-<publisher>.<suite>.lock`.
If a session already holds the lock, automatic checks exit quietly and manual
checks display that the suite already has an open session.

Invoke automatic checks soon after startup and occasionally while the app runs.
Use an application timer or scheduler that returns control to the UI immediately.
The Updater decides whether a network check is due. On a failure it writes the
next allowed retry time and exits, so the host must invoke it again for a retry
to occur. The default intervals are 30 UTC days for `release`, 7 for `beta`, and
1 for other tracks. The retry delay is at least an hour, or longer when the server
asks, up to a day. Manual checks bypass and preserve the automatic dates. If About
displays the last successful automatic check, read `LastSuccessfulAutomaticCheckDay`
from the suite's HKCU settings. Its units are whole UTC days since 1601-01-01.

Ordinary checks return `0` on normal completion, including nothing due, a busy
session, or an accepted handoff, `1` for a check or settings failure, and `2`
for invalid arguments, and `4` for a well-formed request for an unsupported publisher. For Launcher `--review-status`, `3` means a
verified receipt awaits review, `0` means none, and `2` means an invalid request
or unreadable state. Use the registration and, for Launcher, the verified
receipt to establish what was installed. The worker and resume switches are
internal to self-update.

An unsupported automatic request returns `4` quietly. An unsupported manual
request opens the Updater Client section with a check failure for the requested
suite. The Client uses its own catalog and the anonymous UUID for this check.
The section can display and install approved Updater Client packages, including
when the original application uses a separate feed origin.

### Reuse the Win32 caller

The `jmd.updater` module in [JMDlib.Cpp](../JMDlib.Cpp/README.md#jmdupdater)
implements discovery, process launch, the optional About anchor, and missing-helper
handling. Integrate `files` and `updater` with `jmd_use_modules`, define an
`UpdaterProduct`, and call `jmd::check_for_updates` with the absolute application
path and the About HWND. For the automatic timer, call
`jmd::find_automatic_updater` and then `jmd::start_automatic_update_check` for a
nonempty discovery result. Automatic discovery requires an ordinary, non-elevated
installed copy and Updater 1.0.29 or later. `install_vendor` defaults to the
physical `Długosz` product directory and can be set independently of `publisher`.
The module checks the registered helper path against the expected location and
requires ordinary publisher and updater directories and executable.

```cpp
constexpr jmd::UpdaterProduct updater{
    .install_directory = L"My App",
    .publisher = L"Dlugosz",
    .suite = L"my-app",
    .display_name = L"My App",
    .portable_page = portable_download_url,
    .information_page = updater_information_url,
    .open_page = open_in_browser,
};

// In the About dialog's Check now handler:
return jmd::update_request_handled(jmd::check_for_updates(updater, app_executable, is_portable, about_window));

// From the startup and timer callback:
if (!is_portable) {
    auto helper = jmd::find_automatic_updater(app_executable, updater);
    if (!helper.executable.empty()) {
        (void)jmd::start_automatic_update_check(helper, updater);
    }
}
```

For an application that handles the Client exit code, retain the `UpdaterResult`
and poll `wait_for` from the UI loop. The result owns the Client's process handle
when launch succeeds. `get()` yields the exit code after the handle signals.

Configure an HTTPS download page for portable copies and an information page for
installed copies that need the helper. Portable copies use their browser link.
For a bootstrap, embed a publisher-configured `RCDATA` script that downloads a
versioned Setup from HTTPS, checks Windows Authenticode trust and the expected
leaf-certificate SHA-256, and launches Setup. A bootstrap exit of `0` triggers
rediscovery and the manual check in the original scope. `3` ends the request.
Other failures open the information page. The `open_page` callback can run on
the worker thread with a null owner. Launcher supplies an example in
[`UpdaterBootstrap.ps1.in`](../Launcher/tools/installer/UpdaterBootstrap.ps1.in).

Theater Clock demonstrates About integration in
[`src/main.cpp`](../TheaterClock/src/main.cpp) and an optional portable page.
Launcher demonstrates host scheduling and retry notifications in
[`src/updater_integration.cpp`](../Launcher/src/updater_integration.cpp). A C# or
other Windows caller can follow the same registry and CLI contract directly.

## Package an integrated installer

Publish a `windows-x64` artifact of kind `installer` whose package equals the
suite ID. Use an HTTPS enclosure path ending in `.zip` and exactly
`requires = ["scoped-product-setup"]`. The ZIP must use this layout, with the
literal version string from the feed and the exact case shown.

```text
Install.cmd
Portable.txt
<suite>-R<version>-windows-x64/
    Install.ps1
    ... product payload and Setup dependencies ...
```

All payload files belong under the single inner directory. Use `/` in ZIP entry
paths and regular files and directories. The extractor rejects unsafe Windows
names, links, case-insensitive duplicate paths, malformed sizes, ZIPs above
64 MiB, archives with more than 1,024 entries, and expanded payloads above
256 MiB. The compressed archive must have positive length.

Sign the completed ZIP using RSA PKCS#1 v1.5 with SHA-256 and publish the raw
signature bytes at the same enclosure path with `.sig` appended, for example
`MyApp-R2.3.1-windows-x64.zip.sig`. Supply final ZIP length and SHA-256 to the
catalog. Serve the ZIP and signature directly over HTTPS. The running Updater
build embeds the publisher's public DER RSA certificates through
`LauncherArchiveSigningCertificate` and `LauncherArchiveReleaseSigningCertificate`.
Both pins authorize either signed ZIP layout. A separate pair of Setup pins,
`UpdaterSetupSigningCertificate` and `UpdaterSetupReleaseSigningCertificate`,
applies to the shared helper's own Authenticode-signed Setup EXE. See the
[installer build guide](installer/README.md#build).

For example, a publisher that manages signing keys through OpenSSL can generate
and verify the raw signature with these commands using its release tooling.

```powershell
openssl dgst -sha256 -sign publisher-private.pem -out MyApp.zip.sig MyApp.zip
openssl dgst -sha256 -verify publisher-public.pem -signature MyApp.zip.sig MyApp.zip
```

The Updater downloads, checks the length and digest, authenticates the ZIP, and
unpacks it into private staging. It starts `Install.cmd` with the staging root
as its working directory and exactly one argument, `user` or `machine`.
Keep the batch command alive until Setup and any elevated worker have finished.
Return a nonzero exit code for failures so the Updater can report the error.
The client deletes staging after the command exits. The root entry script is
unblocked in staging after publisher verification. In the legacy Launcher layout,
the versioned folder's `Launcher Setup.exe` also runs without an Internet-zone
marker. All other extracted files retain the marker.

For a due automatic check, a newer eligible package can open Setup directly.
If the client cannot open Setup for that offer, for example because the archive
certificate is absent or no scope was given, it instead opens the package
browser. A signature or staging failure while preparing Setup produces an error
and directs the user to **Check now**. If no applicable upgrade is offered, a
normal automatic check exits quietly.

Setup must honor the supplied scope, show the target before changing files, and
ask for elevation when needed for **All users**. It owns graceful shutdown of
the affected installation, preservation of user data, recovery from a partial
failure, and relaunch in the original user session where appropriate. Where
multiple installations exist, use the selected scope and installed executable
path to identify affected processes. Advertise the capability only for packages
that honor both explicit scope arguments. The client can also install an older
eligible archive when the user selects **Install…** manually.

Theater Clock's [`Package.ps1`](../TheaterClock/tools/Package.ps1) generates the
ZIP and its catalog values. Its [`Install.ps1`](../TheaterClock/tools/installer/Install.ps1)
receives the scope, closes the selected running copy, applies the files and
registration, and restarts that copy when appropriate. For delivery without
integrated Setup, the client can verify and save an enclosure from the browser.
The operator workflow and wire format live in the sibling Shared-Updater-Server
repository's [catalog guide](../Shared-Updater-Server/docs/catalog.md) and
[HTTP and Atom protocol](../Shared-Updater-Server/docs/protocol.md).

## Launcher Setup and recovery

The `launcher` installer with no `requires` uses the existing Launcher layout
with inner directory `Launcher-R<version>-windows-x64`. Its signed ZIP contains
the versioned `Launcher-R<version>.exe`. Use the exact version text from those
names for the catalog. For packages with archive recovery, it also appears in
`Launcher.archive.json`. For example, a final `1.2.0.0` File version can have
`1.2` in its package names and catalog. The Updater starts root `Install.cmd`
without a scope argument. In current Launcher packages that entry point waits
for the native `Launcher Setup.exe`. Launcher Setup chooses and confirms the
target.
Automatic Setup requires a conventional registered installation and the absence
of a competing scope directory. If both existing installations are present,
manual Launcher Setup upgrades the personal copy and leaves the all-users
copy alone. The scope choice is available for a fresh installation.

For the recovery handoff, the Updater writes `.launcher-updater-transaction`
and `.launcher-updater-watch-startup` next to the staged `Install.cmd`. Each
contains the same new GUID as exactly 32 lowercase hexadecimal ASCII digits.
The optional `.launcher-updater-archive.json` carries schema version 1, that
transaction ID, and the catalog `Build`, `Platform`, `Size`, and `Sha256`. These
files correlate the staged installer and later receipt. Launcher Setup verifies
the signed ZIP itself when recording exact archive history.

Launcher Setup closes affected instances after reading their persistent launch
arguments over `Dlugosz.RestartArguments.v1`, a registered window message with a
correlated `WM_COPYDATA` reply. On a committed version change, Setup records the
scope and previous/current executable versions and hashes in
`Launcher.install-manifest.json` on disk. For an opted-in watchdog handoff, it
returns `.launcher-updater-startup-plan.json` with `SchemaVersion` 1,
`TransactionId`, `Scope` (`CurrentUser` or `AllUsers`), and an ordered
`RestartArguments` string array. `[]` keeps the app stopped, while `[""]`
requests one default launch. The Updater checks the transaction, registration,
and executable hash before starting those instances with private `--update-ready`
and `--update-error` handles. Launcher signals readiness from its initialized
main message pump and can send a diagnostic over the inherited pipe. The
[Launcher relaunch protocol](../Launcher/docs/windows-relaunch.md) specifies the
window message, startup handles, diagnostics, and installer sequencing.

The [Launcher recovery reference](DESIGN.md#launcher-recovery) covers offline
review, build skip, verified quick rollback, and restoration from signed archived
ZIPs. Those paths are implemented for Launcher. Products using the generic Setup
capability can provide their own recovery and use the shared browser to expose
older packages.

### Independently numbered Launcher packages

Launcher ZIPs with a `Launcher.package.json` identity manifest use
`requires = ["launcher-package-version"]` in the catalog. The root directory
continues to use the catalog package version. After authenticating the archive,
Updater uses the manifest to find the retained Launcher executable and binds
its actual hash to the full package version and catalog Build ID in the Setup
transaction. Earlier clients leave this capability out of their supported
installer choices. Publish a compatible Client before offering packages that
use it.

## Verify a new integration

1. Build and sign a small pair of numbered packages. Publish both in a staging
   catalog with the newer version selected by a track. Install the first package
   and verify its scoped registry values in the 64-bit view.
2. Use the signed Updater build configured with the matching public certificate.
   Test **Check now** and a due automatic check. Verify the recommended package,
   the requested scope in Setup, cancellation, and successful installation and
   relaunch. Verify the new registration and the installed indicator on the next
   manual check.
3. Exercise both installation scopes and keep one copy open while updating the
   other. Test a saved archive and a manual downgrade. Confirm the other copy
   and user settings survive both operations.
4. Try a deliberately mismatched digest or signature in a test feed. Verify the
   client reports the failure before running Setup. Test unavailable or missing
   updater cases, including the browser fallback, and the portable download path
   if offered.
