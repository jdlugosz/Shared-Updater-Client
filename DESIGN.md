<!-- Shared Updater Client (documentation) - DESIGN.md
     <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt. -->

# Shared Updater Client reference

See the [application integration guide](INTEGRATION.md) for onboarding a new Windows product. The [server protocol](../Shared-Updater-Server/docs/protocol.md) specifies the HTTP and Atom fields.

## Process and user flow

The shared C# executable runs for one check or package-browser session. A native caller starts `Updater.exe Launcher` using the helper's installed absolute path and `CreateProcessW`. Launcher offers an automatic check on startup and schedules subsequent invocations while it runs. The updater owns cadence, networking, and the installation ID lookup. About displays the age of the last successful automatic check. **Check now** starts the updater when present, offers the PowerShell bootstrap when it is missing, or opens the updater information page through the Windows Shell if the bootstrap is blocked.

An automatic run reads the suite's registration and settings, checks whether it is due, and fetches the suite feed over HTTPS. A selected Launcher upgrade with publisher verification and a single known installation scope opens the authenticated Setup directly for the user to complete. Other selected upgrades open the package browser and highlight the artifact. A check with no upgrade exits quietly. Check now bypasses cadence and retry delays and opens the full feed, including archives, companion packages, and artifacts for other platforms. The caller can pass the About window handle and process ID with `--anchor <window> <pid>` on a manual check. The browser validates that window and positions itself beside it when the display has room. The information and download actions are separate. The download dialog starts in the user's Downloads folder and lets them choose a filename and location.

The Windows Forms client is framework-dependent and requires the .NET 10 Desktop Runtime. The shared Setup supplies the x64 runtime when required. A caller can start the helper asynchronously. One exclusive file handle in the user's local application data serializes sessions for the same suite, including sessions from different logons of the same Windows user. Windows closes the handle if the process terminates.

## Registration, identity, and preferences

Read the 64-bit registry view. Use the stable ASCII suite ID in lowercase for subkeys and HTTP paths. Suite names passed on the command line may use mixed case.

| Registry location | Values |
| --- | --- |
| `HKLM\Software\Długosz\Updater` | Unnamed `REG_SZ` value for the machine-wide UUID |
| `HKCU\Software\Długosz\Updater` | Unnamed `REG_SZ` value for the fallback per-user UUID, global preferences, and `Anonymous` as a DWORD |
| `HKCU\Software\Długosz\Updater\<suite>` | Suite preferences, `LastSuccessfulAutomaticCheckDay` as a DWORD, `AutomaticRetryAfterUtc` as a QWORD, and `KnownTracks` as `REG_MULTI_SZ` |
| `HKCU` or `HKLM\Software\Długosz\Updater\Suites\<suite>` | Installed `Package`, `Version`, and `Build` as strings |

Shared Updater setup generates a random UUIDv4 when it needs an ID. **All users** provisions the machine ID in HKLM as part of the elevated MSI transaction. **Just me** provisions an HKCU ID only when neither hive already has an ID. Existing IDs, including an explicit Nil UUID, survive repair, upgrades, and uninstall. The helper uses the HKLM ID if present and otherwise reads HKCU. With neither value present, it sends Nil. `Anonymous=1` in HKCU selects Nil for either scope.

Suite installers can register their installed package, version, and build. A suite-only invocation prefers a per-user registration and then a machine registration. The caller can pass `--scope user` or `--scope machine` to select the suite registration. For existing Launcher installations, the updater can read the active executable's file version using the install directory in the Launcher Programs and Features registration for the same scope. This supplies a version even when the build ID is unavailable.

Resolve each preference independently from suite, user-wide, then built-in values.

| Preference | Type | Built-in value and behavior |
| --- | --- | --- |
| `URLOverride` | `REG_SZ` | `https://updates.dlugosz.enterprises/`. Accept an HTTPS origin, optionally with a port. An empty suite value selects the built-in origin even if the user-wide value specifies a mirror. |
| `CadenceDays.<hex>` | `REG_DWORD` | Suite-and-track override saved through **Check every**. `<hex>` is the uppercase hexadecimal encoding of the case-sensitive ASCII track name. The default track slot encodes `release`. |
| `CadenceDays` | `REG_DWORD` | Legacy suite or user-wide override, used when the suite's track-specific value is absent. Defaults are 30 days for `release`, 7 for `beta`, and 1 for other tracks. Zero disables automatic checks. |
| `Track` | `REG_SZ` | With no saved preference, follow `release` when offered. Choose a track in the package browser. |

A successful automatic response, including a valid empty feed, updates `LastSuccessfulAutomaticCheckDay` to the number of whole UTC days since January 1, 1601. This is FILETIME divided by 864,000,000,000. A missing or future success date makes the next automatic check due. A failed automatic check preserves the successful date and saves a retry time as UTC FILETIME ticks. Wait at least one hour, honor a later HTTP 503 Retry-After up to one day, and disregard a stored retry more than a day ahead after a clock change. The helper exits between invocations. An automatic retry happens on the next caller invocation after the delay. Manual checks leave both automatic values alone. The older `LastSuccessfulCheckDay` mixed both modes, so the new automatic date starts with the first successful automatic check.

Updater checks the feed before recording automatic success. If it hands off to its own Setup, it records success only after the resumed check fetches and validates the feed. For an application Setup, the last check day records the successful catalog check and is independent of the installation outcome.

The `Track` preference is the label the user follows. The catalog assigns track labels to builds independently of an installed build. A successful manual check adds the durable labels on the primary package across platforms to the suite's `KnownTracks`. Use the registered package ID or the suite's same-name package before registration. The selector combines the current feed, remembered labels such as `alpha`, and any saved durable preference. Labels are case-sensitive. A final `*` marks a temporary label, such as `FredWIP*`, that appears only while the primary package offers it. Selecting a track saves the exact label and immediately refreshes the automatic upgrade highlight. If a selected temporary track disappears, its selection is blank and automatic checks wait for that label to return or the user to choose another track.

## Server and selection contract

The client sends `GET /updchk/<uuid>/dlugosz/<suite>` and accepts HTTP 200 with `application/atom+xml`. The 35-second check has a 512 KiB body limit. Installation IDs are opaque 128-bit values in hyphenated `8-4-4-4-12` hex form, with the Nil UUID reserved for anonymous checks. A manually assigned UUIDv8 can carry a recognizable eight-digit hex tag in its first group. The client requests the full feed using the Windows/.NET default proxy configuration. Redirects and cookies are disabled. Error dialogs omit request URLs.

Parse Atom by namespace. The server's version 1 metadata namespace is `https://dlugosz.enterprises/ns/updater/1`. Require the expected suite, catalog revision, and the artifact's package, kind, build, version, platform, information link, enclosure link, byte length, and SHA-256. Ignore optional extension elements. Reject invalid XML, duplicate artifact keys and conflicting track assignments. The entry identity is package, build, and platform. The same build can be offered for multiple platforms. Keep each artifact distinct in the browser.

Use native list groups for the primary application, Updater Client, and related downloads. The Updater group follows the version reveal. Show version and platform in their own columns and remove the exact legacy suffix from the display title. Mark the matching installed build, older applicable versions, and the automatic update choice. For related downloads, use the Atom ID and SHA-256 to recognize a prior verified save. Record the title, version, platform, UTC completion time, and final path in a per-user JSON Lines file. The marker describes download history, so a moved or deleted file can be downloaded again.

For automatic upgrade discovery, match the registered primary package and selected track. Within each eligible track, take the native Windows artifact when offered and otherwise take `any`, then check that artifact's build, requirements and version. The version comparison accepts one to four dotted numeric components and pads absent trailing components with zero. A different build with a strictly higher numeric version is an upgrade. Entries with unknown required capabilities or a version outside this comparison policy remain visible in manual browsing. The `beta` preference also considers the `release` assignment and chooses the newer eligible version, preferring `beta` on equal versions. `development` is a separate preference. The browser displays the publisher's track labels. Untagged archives remain available through manual browsing.

## Download trust

The feed and enclosure use normal TLS server authentication. A configured mirror is trusted to supply the feed and its download metadata. The server protocol supplies no independent signature for the feed. Before exposing a final filename, stream the payload into a temporary file in the destination folder, verify the exact byte length and SHA-256, and apply Windows Internet zone metadata. The folder must support Windows download security information. Move the verified file into place without replacing an existing file. Failed and canceled downloads remove the temporary file when the filesystem permits.

## Installing packages

Offer **Download** for every artifact the client can verify. Offer **Install** for the supported Launcher installer ZIP when the build has a publisher certificate configured. The manual and automatic Launcher installer paths both verify the published size and digest and authenticate the entire ZIP with the publisher's detached RSA PKCS#1 SHA-256 signature at the enclosure path plus `.sig`. Unpack into a fresh staging directory with path and size checks. Open the authenticated root `Install.cmd` and, when present, its versioned `Launcher Setup.exe` without an Internet-zone marker on those private copies. Preserve the marker on the ZIP and all other extracted files. Keep the suite session and staged files until Setup exits, then clean up the temporary ZIP and extracted files. **Download…** instead saves the verified ZIP to the location the user chooses. Launcher Setup owns user confirmation, application shutdown, elevation, file replacement, and restart. If automatic preparation fails, the user can retry through **Check now**. Source, examples, documentation, and other related material remain save-only downloads. [Safe archive extraction](https://learn.microsoft.com/en-us/dotnet/standard/io/zip-tar-best-practices)

Other products can opt in with the single requirement `scoped-product-setup`. The generic contract uses the same signature pin and requires an explicit scope. See [package an integrated installer](INTEGRATION.md#package-an-integrated-installer) for the exact ZIP layout, scope argument, and Setup ownership.

## Launcher recovery

### Local storage

Launcher Setup writes `Launcher.install-manifest.json` beside `Launcher.exe`. The default directory is `%LOCALAPPDATA%\Programs\Długosz\Launcher` for **Just me** and `%ProgramFiles%\Długosz\Launcher` for **All users**. Updater finds the actual `InstallLocation` in the 64-bit `Software\Microsoft\Windows\CurrentVersion\Uninstall\Dlugosz.Launcher` registration under HKCU or HKLM, respectively. The manifest records the scope, owner SID for a personal installation, active versioned executable, alias type, and inventory of Setup-managed files with their SHA-256 digests.

The manifest's `LastUpdate` object is the receipt for the most recent committed transition between different versions. It contains `SchemaVersion` (`1`), `TransactionId` (a GUID in 32 lowercase hexadecimal digits), `CommittedUtc` (an ISO 8601 UTC timestamp), and `Previous` and `Current` objects containing each executable's `Version` and `Sha256`. Setup reads the previous version from the verified backup of the formerly active executable. A first install has no transition to record. A later version change replaces the receipt, and a same-byte repair can preserve the matching receipt without starting a new review. See [archive Revert](#revert-from-verified-archives) for the additional ZIP and companion-file evidence.

Updater stores **Keep this version** in the 64-bit `HKCU\Software\Długosz\Updater\launcher\Review` key. A `REG_SZ` value named `JustMe` or `AllUsers` acknowledges the exact receipt for the current Windows account. The value binds the scope, transaction ID, commit time, both hashes, registered owner SID, and installation directory. **Review later** leaves the decision pending.

The parent `launcher` key holds the reminder for each scope in `ReviewReminder.JustMe` or `ReviewReminder.AllUsers`. This `REG_SZ` combines the next reminder time as a decimal Windows FILETIME, a pipe, and the exact receipt token. Updater replaces the deadline when it presents or dismisses that review and clears it when the receipt is accepted or no longer pending. Launcher uses the time to schedule the next wake. Updater verifies the full receipt identity before showing a reminder.

Updater stores skipped builds in the 64-bit `HKCU\Software\Długosz\Updater\launcher\SkippedBuilds` key. Each installation has one `REG_MULTI_SZ` value containing its case-sensitive catalog build IDs. The name is `JustMe.<SHA-256>` or `AllUsers.<SHA-256>`. The digest is uppercase hexadecimal SHA-256 of the UTF-16LE scope label, registered owner SID (empty for **All users**), and uppercase normalized installation path, separated by NUL characters. HKCU makes the list personal even for an all-users installation. An upgrade or reinstall at the same scope, path, and owner keeps the list.

### Recovery flow

Launcher Setup owns the scoped **Launcher Update History and Recovery** shortcut and supplies the application icon. The shortcut opens Updater's offline `launcher --recovery` view. Updater validates the receipt against the registered installation and checks the active executable. The review displays the commit time in Windows local time. **Keep this version** verifies the receipt again before saving the acknowledgement and closing the review.

Standalone recovery checks the server only when the user chooses **Browse packages…** for an identified registered installation. A missing or legacy receipt still permits browsing. The offline dialog closes first, then the Updater checks the selected registration again under the normal suite session lock. The catalog opens directly and can show the usual review after a verified Launcher Setup. Dismissal or a dismissed feed error returns to a fresh offline view. An accepted Updater Client handoff exits so its Setup can run.

A scoped manual **Check now** opens a pending review before reading the catalog. About displays **Review pending** when the Updater's offline status query finds a pending receipt. **More options** opens the catalog and its dismissal returns to a fresh read of the same installation's review. To return to an older build today, select it in the catalog and run **Install…** for the same scope. Use **Skip build** on the unwanted build to exclude it from automatic selection. If the Updater accepts a self-update handoff, it exits so Setup can run. The resumed manual check shows the Setup result in the catalog first, then returns to any pending review.

While Launcher is running, its update timer also schedules an offline reminder 24 hours after the review was last shown or dismissed. This deadline is independent of the track's check interval and feed retries. An existing pending receipt without a reminder record becomes due 24 hours after the update was committed. Opening **More options** from the reminder goes to the catalog on request. Scheduled feed checks can still discover Updater Client self-updates. A pending Launcher review suppresses both the automatic Launcher Setup and its fallback package prompt for that scope.

When opening authenticated Launcher Setup, the Updater writes a fresh transaction ID beside the outer `Install.cmd` in its private staging directory. Setup can use that ID for the existing `LastUpdate` receipt when it commits a version change. The marker has no effect on Setup's scope, options, or permissions. After Setup exits, the Updater opens **Is the update working?** when a single registered installation records that transaction and its active executable matches the version and SHA-256 from the verified package. Pending reviews opened later use the same form. The form stays on top and leaves the new Launcher process available to try. Automatic reviews preserve the other window's keyboard focus. Both review and standalone recovery use Launcher icon group `20000` for the window and taskbar when available. Older packages can ignore the marker and still install normally.

The catalog offers **Skip build** and **Allow build** for Launcher installers when the selected installation can be identified. **Skip build** adds the immutable build ID to the list and excludes it from automatic selection and the **Recommended** highlight on every track. Manual download and installation remain available. **Allow build** removes that ID and deletes the value if the list becomes empty. If the preferences cannot be read, Updater suppresses automatic Launcher selection and the catalog displays the settings error.

Prerelease Setup retains older executables. Registered Release Setup retains one verified previous executable when its numeric version and SHA-256 agree with the scoped update receipt. **Keep this version** saves the review decision for the current Windows account. On an upgrade to a Release, Updater then attempts to retire the retained executable after verifying both exact signed archives against the live catalog. The local copy stays available when cleanup cannot complete.

### Startup watchdog

Setup's Finish page shows a curved downward arrow and a Start search callout for **Launcher Update History and Recovery** when the scoped shortcut has a usable Updater target. The shortcut also covers failures after the first launch or after a user chose to leave Launcher stopped.

The watchdog reuses the readiness and diagnostic parts of Launcher's [Restart handshake](../Launcher/docs/windows-relaunch.md). An update has already closed the original instances to replace their files.

After an opted-in version change, the ordinary wizard returns the exact launch arguments and scope to Updater on Finish. Updater matches that plan to the transaction and independently verifies the registered executable against the receipt. It starts the requested instances in the same user session with a private readiness event and diagnostic pipe for each child. Launcher signals readiness when its dock has initialized and its main message pump handles the notification. A hidden drawer can still be ready.

A typed settings failure shows **Launcher could not load its settings** and the diagnostic from Launcher. **Edit** checks both Windows registry views for the Notepad++ App Paths registration. In a regular desktop session it checks the user's registration before the machine's. Notepad++ receives the parser’s line and column when available. Windows Notepad opens the file if a registered editor cannot start. The updater uses these built-in choices because a failed startup has no successfully loaded profile from which to take editor settings. The review stays open while the file is edited. **Start again** closes the error dialog, re-verifies the same installation, and reruns the watchdog for the failed launch arguments. Ready drawers are left running. Another failure updates the review. Successful readiness opens **Is the update working?** for the same pending update. Ordinary launches still show Launcher's own settings diagnostic.

An early exit shows **Launcher didn’t start**, including a startup diagnostic or exit code when available. After 15 seconds, **Launcher is taking longer to start** offers **Keep waiting** or **Review update**. Review leaves any slow instance running. These reviews can offer the existing verified rollback action when eligible. Rollback still requires confirmation and the scoped shutdown checks. A successful startup leads to **Is the update working?** so the user can evaluate the update.

A launch the user declined or a package without the handshake follows the existing review flow. Standalone Setup launches directly.

### Verified quick rollback

**Is the update working?** and **Launcher Update History and Recovery** offer **Revert to …** for verified quick rollback. Setup records a top-level `QuickRollback` marker with the exact `LastUpdate` transaction when the previous and incoming managed companion paths and SHA-256 digests agree, the installed companion bytes match, and no profile migration or other incompatible Setup changes are planned. The previous numbered executable must still match its receipt.

When quick rollback is unavailable, **Revert to …** in the pending review opens the catalog. After a confirmed catalog update, Updater records the exact current archive's build, platform, size, and SHA-256 under the per-user `InstalledBuild` key. It carries forward the prior archive only when its installation directory, scope, owner, and installed executable agree with the new receipt's previous build. The pending receipt binds that hint to the current transition.

With a previous archive hint, the catalog selects only the exact matching installer. Without a hint, it selects a unique compatible previous version when offered. The user chooses **Install…** and the original installation scope in Setup. The package follows normal download verification and Setup. The hint supplies catalog selection only. Archive restoration and its independent maintenance checks are described below.

Express Revert compares actual managed companion hashes. The SVG Extractor has its own file version and can remain byte-identical across numbered Launcher packages. A change to it, LauncherDrop, or any other managed companion still requires the archive restore path below.

After confirmation, Updater runs the installed maintenance command for the selected registration. The command takes the expected transaction ID and derives the destination and previous version from that receipt. Machine rollback uses the protected Program Files installation and requests elevation for the file and registration work. It stops the scoped instances, retains their restart arguments, and rechecks the active and previous executables and managed companions under the install lock. It changes the executable alias, registration, and manifest while preserving profile and companion files. On a handled failure, it restores the prior state from its staged backups.

A successful restore replaces the pending `LastUpdate` with `LastRollback`, which records the rejected transaction ID and the restored version and SHA-256. Updater checks that proof against the restored registration and executable. It takes the rejected build ID from installer-owned archive history when available, or from the verified Updater installation record in the per-user `InstalledBuild` key. After verifying the restore, it adds that build ID to the scoped skip list, then restarts Launcher in the original user's session. If the catalog identity or skip write is unavailable, the result directs the user to **Skip build** before restarting. The restored installation remains usable offline.

### Revert from verified archives

Launcher Setup can record `ArchiveHistory` when it can authenticate the original ZIP and its detached signature. Publisher-signed `Launcher.archive.json` inside the ZIP identifies the package, build, platform, and version. Setup compares the extracted managed files with the signed ZIP before recording its size and SHA-256. The previous archive identity is carried forward only when it can be bound to the same installation and update transaction.

When quick rollback is unavailable, **Revert to …** can open the catalog at the exact previous archive. If the catalog has both recorded archives and the scoped installation has trusted archive maintenance, the button on that row reads **Revert…**. Updater downloads both ZIPs, verifies both digests and publisher signatures, and passes them to the installed Launcher maintenance command. Maintenance verifies them independently and restores the managed files in the existing scope. A mixed-signer rollback requires both archive keys in the Updater and in the installed Launcher's maintenance. The Public Beta baseline is the first release in scope for rollback qualification. The user's profile and unowned files stay in place. Conflicting edits to managed program files stop the restore before activation.

An interrupted archive restore leaves a transaction journal in the registered installation. **Launcher Update History and Recovery** can ask the trusted installed maintenance command to recover it. Setup can also recover the journal before its own file changes. Catalog reinstall remains available for older receipts without both verified archive identities.

Setup keeps archive evidence and the installation generation beside `LastUpdate`. It can capture evidence from an Updater install or from a manual extraction when the original signed ZIP is available. The archive itself is temporary. Updater can re-download the exact bytes later from the catalog by matching the stored identity. Canceled or failed Setup leaves the previous successful history intact.

The installed maintenance code treats the archived payloads as data. It revalidates the target, generation, manifest, and signed file inventories under the installation lock after graceful shutdown. It stages replacements and quarantines removable files on the installation volume, records a durable journal before publishing changes, and publishes the active alias last. Replay checks the saved and installed bytes before restoring file and registration state. Updater verifies the resulting receipt and executable before recording a skip.

### Cleanup after accepting a Release

Updater verifies that the recorded archive pair can still be used for Revert and invokes the registered maintenance command. All users cleanup uses the same protected maintenance and elevation path as archive Revert. Maintenance checks the receipt, signed packages and Release metadata independently and removes only the exact retained executable. The existing receipt and archive history continue to support **Revert to …** from the Start menu recovery shortcut after acceptance and cleanup.

The publisher can move a problematic build off a track while keeping its archive available for recovery. A future hard revocation would also need to block recovery from a cached copy.

### Windows maintenance entry points

The maintenance chooser below is planned. See [TODO.md](TODO.md#recovery-and-maintenance) for its status.

Give each registered Launcher installation a maintenance entry that works even if Launcher cannot start. Prefer **Change** or **Modify** in Windows where the custom installer supports it. Where Windows offers only **Uninstall**, use the interactive uninstaller to open a chooser with **Reinstall this version…**, the verified rollback option when available, and an explicit **Uninstall…** action. Make maintenance discoverable from Start as well. Confirm the Windows entry points in Settings and Control Panel on Windows 10 and 11 before relying on them.

Show the installation scope, location, and version before asking the user to choose. Opening or canceling the chooser leaves the running application and installation untouched. Request shutdown and elevation only after the user chooses an action that needs them. Keep the direct noninteractive uninstall command for scripts and deployment tools.

Reinstall the exact installed build from a verified package through Setup's profile-preserving repair transaction. Reuse the same receipt and rollback checks as the post-update review. If the Updater is unavailable, the Launcher-owned maintenance entry can guide the user to the matching Setup package or proceed with an already verified local package.

## Updater distribution and self-update

An application’s installer or **Check now** can offer a publisher-configured Windows PowerShell bootstrap when the helper is missing. Launcher provides the working bootstrap. The script downloads signed standalone Updater Setup from a fixed publisher HTTPS URL and verifies the expected signer before launch. After Setup succeeds, the manual caller rediscovers the helper in the requested scope and continues the explicit check as the initiating user.

If policy blocks the PowerShell bootstrap, ask the Windows Shell to open the updater’s HTTPS information page in the registered browser. The page explains that the updater is shared across Długosz applications and offers the same signed standalone setup as a manual download.

Standalone updater setup starts without .NET 10. It embeds the framework-dependent updater MSI. The MSI checks for a compatible .NET 10 Desktop Runtime and can be installed directly when that prerequisite is present. Setup reuses a compatible runtime or downloads and runs Microsoft’s installer before applying the MSI. The system-wide runtime installation requires administrator privileges even when the updater is installed for just the current user. [Windows .NET runtime options](https://learn.microsoft.com/en-us/dotnet/core/install/windows) · [Application setup prerequisites](https://learn.microsoft.com/en-us/visualstudio/deployment/application-deployment-prerequisites)

The x64 build produces one setup executable and one MSI with a choice of Just me or All users. Both scopes install `Długosz\Updater\Updater.exe` under the applicable Programs directory. Callers discover the installed path and version in the 64-bit registry view at `Software\Długosz\Updater\Client` in the matching hive. The shared MSI maintains that discovery registration and seeds the scope’s permanent ID. Suite registrations and preferences retain their own lifetimes. See the [installer guide](installer/README.md).

Running Launcher directly from an extracted folder keeps the portable setup path. A portable **Check now** opens the configured download page where the user can download and extract a newer copy.

Publish one `shared-updater` package with signed Setup artifacts. Add it to the package list of each participating application suite, so the same Atom response includes application and updater releases. Assign the prerelease updater's `development` track within each suite using the same published build. The client compares the candidate with the file version embedded in the running updater assembly. The info button reveals both the running Updater Client version and the updater packages in the feed, including available archives. A newer compatible updater appears in bold while its rows are shown. An application's track choice applies to its own package.

A manual check offers **Install…** for a newer eligible Updater and **Download…** for the published Setup packages. A due automatic check gives an eligible Updater upgrade priority and checks the original app again after the install handoff. For either integrated handoff, the artifact must be a `shared-updater` Windows x64 installer on `development` or `release`, with exactly `requires = ["scoped-updater-setup"]`, an HTTPS `.exe` path, a positive size up to 64 MiB, and media type `application/octet-stream` or `application/vnd.microsoft.portable-executable`. An eligible Development offer is preferred. Its version must exceed the running client's file version and be at least 1.0.9. The running helper must match the path and version of a single scoped Client registration, and Setup must confirm its install plan uses that same scope. Close other sessions before upgrading, or use **Download…** to run Setup directly.

Verify the published Setup length and SHA-256, require Windows Authenticode trust and a match to either configured Setup certificate, and verify the version from the signed executable. Verify Launcher and other signed ZIPs with either configured archive key. The same pins apply regardless of catalog track. Remove the Internet-zone marker from the private Setup copy after verification. The detached runner waits for the initiating updater to exit before opening Setup. A manual handoff shows interactive Setup, then reopens the original check with the Updater section expanded and reports the setup result. A manual check leaves the automatic schedule alone. An automatic handoff uses interactive Setup for an all-users upgrade so the user chooses Install before the Windows elevation prompt. A per-user automatic handoff uses passive Setup. The automatic handoff resumes the original check as the initiating user, skips self-install for that check to avoid a loop, and records automatic success after the resumed feed request succeeds.

Keep a standalone repair download for cases where the updater cannot start. Windows Installer can roll back a failed installation transaction. Recovery after an upgrade that completes but fails to start needs its own previous-version and health-check design. Rolling back an application changes only that application's installation.

See [TODO.md](TODO.md) for remaining verification and recovery work.
