# Shared Updater Client design

## Process and user flow

The shared C# executable runs for one check or package-browser session. A native caller starts `Updater.exe Launcher` using the helper's installed absolute path and `CreateProcessW`. Launcher offers an automatic check on startup and schedules subsequent invocations while it runs. The updater owns cadence, networking, and the installation ID lookup. About displays the age of the last successful automatic check. **Check now** starts the updater when present, offers the PowerShell bootstrap when it is missing, or opens the updater information page through the Windows Shell if the bootstrap is blocked.

An automatic run reads the suite's registration and settings, checks whether it is due, and fetches the suite feed over HTTPS. A selected Launcher upgrade with publisher verification and a single known installation scope opens the authenticated Setup directly for the user to complete. Other selected upgrades open the package browser and highlight the artifact. A check with no upgrade exits quietly. Check now bypasses cadence and retry delays and opens the full feed, including archives, companion packages, and artifacts for other platforms. The caller can pass the About window handle and process ID with `--anchor <window> <pid>` on a manual check. The browser validates that window and positions itself beside it when the display has room. The information and download actions are separate. The download dialog starts in the user's Downloads folder and lets them choose a filename and location.

.NET 10 and Windows Forms are the initial runtime and UI choices. The first build is framework-dependent. The eventual shared installer can choose how to provision the Desktop Runtime. A caller can start the helper without waiting for it to finish. One exclusive file handle in the user's local application data serializes sessions for the same suite, including sessions from different logons of the same Windows user. Windows closes the handle if the process terminates.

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
| `CadenceDays` | `REG_DWORD` | Legacy suite or user-wide override. A value saved through **Check every** takes precedence for its suite and track. Defaults are 30 days for `release`, 7 for `beta`, and 1 for other tracks. Zero disables automatic checks. |
| `Track` | `REG_SZ` | With no saved preference, follow `release` when offered. Choose a track in the package browser. |

A successful automatic response, including a valid empty feed, updates `LastSuccessfulAutomaticCheckDay` to the number of whole UTC days since January 1, 1601. This is FILETIME divided by 864,000,000,000. A missing or future success date makes the next automatic check due. A failed automatic check preserves the successful date and saves a retry time as UTC FILETIME ticks. Wait at least one hour, honor a later HTTP 503 Retry-After up to one day, and disregard a stored retry more than a day ahead after a clock change. The helper exits between invocations. An automatic retry happens on the next caller invocation after the delay. Manual checks leave both automatic values alone. The older `LastSuccessfulCheckDay` mixed both modes, so the new automatic date starts with the first successful automatic check.

The `Track` preference is the label the user follows. The catalog assigns track labels to builds independently of an installed build. A successful manual check adds the durable labels on the primary package across platforms to the suite's `KnownTracks`. Use the registered package ID or the suite's same-name package before registration. The selector combines the current feed, remembered labels such as `alpha`, and any saved durable preference. Labels are case-sensitive. A final `*` marks a temporary label, such as `FredWIP*`, that appears only while the primary package offers it. Selecting a track saves the exact label and immediately refreshes the automatic upgrade highlight. If a selected temporary track disappears, its selection is blank and automatic checks wait for that label to return or the user to choose another track.

## Server and selection contract

Use `GET /updchk/<uuid>/<suite>` and accept HTTP 200 with `application/atom+xml`. Parse installation IDs as opaque 128-bit values in hyphenated `8-4-4-4-12` hex form, with the Nil UUID reserved for anonymous checks. A manually assigned UUIDv8 can carry a recognizable eight-digit hex tag in its first group. The server also supports repeated `platform` query parameters. The client requests the full feed so the same response can populate the browser. Each request follows the Windows/.NET default proxy configuration. Give checks a deadline and cap the response at 512 KiB. Disable redirects so an intermediary cannot forward the installation ID in the URL. The updater does not display request URLs in errors.

Parse Atom by namespace. The server's version 1 metadata namespace is `https://dlugosz.enterprises/ns/updater/1`. Require the expected suite, catalog revision, and the artifact's package, kind, build, version, platform, information link, enclosure link, byte length, and SHA-256. Ignore optional extension elements. Reject invalid XML, duplicate artifact keys and conflicting track assignments. The entry identity is package, build, and platform. The same build can be offered for multiple platforms. Keep each artifact distinct in the browser.

Use native list groups for the primary application, Updater Client, and related downloads. The Updater group follows the version reveal. Show version and platform in their own columns and remove the exact legacy suffix from the display title. Mark the matching installed build, older applicable versions, and the automatic update choice. For related downloads, use the Atom ID and SHA-256 to recognize a prior verified save. Record the title, version, platform, UTC completion time, and final path in a per-user JSON Lines file. The marker describes download history, so a moved or deleted file can be downloaded again.

For automatic upgrade discovery, match the registered primary package and selected track. Prefer the native Windows platform and then `any` within each eligible track. The version comparison accepts one to four dotted numeric components and pads absent trailing components with zero. A different build with a strictly higher numeric version is an upgrade. Entries with unknown required capabilities or a version outside this comparison policy remain visible in manual browsing. The `beta` preference also considers the `release` assignment and chooses the newer eligible version, preferring `beta` on equal versions. `development` is a separate preference. The browser displays the publisher's track labels. Untagged archives remain available through manual browsing.

## Download trust

The feed and enclosure use normal TLS server authentication. A configured mirror is trusted to supply the feed and its download metadata. The server protocol supplies no independent signature for the feed. Before exposing a final filename, stream the payload into a temporary file in the destination folder, verify the exact byte length and SHA-256, and apply Windows Internet zone metadata. The folder must support Windows download security information. Move the verified file into place without replacing an existing file. Failed and canceled downloads remove the temporary file when the filesystem permits.

## Installing packages

Offer **Download** for every artifact the client can verify. Offer **Install** for the supported Launcher installer ZIP when the build has a publisher certificate configured. The manual and automatic Launcher installer paths both verify the published size and digest and authenticate the entire ZIP with the publisher's detached RSA PKCS#1 SHA-256 signature at the enclosure path plus `.sig`. Unpack into a fresh staging directory with path and size checks. Open the authenticated root `Install.cmd` without an Internet-zone marker on that private copy. Preserve the marker on the ZIP and the rest of the extracted payload. Keep the suite session and staged files until Setup exits. Launcher Setup owns user confirmation, application shutdown, elevation, file replacement, and restart. If automatic preparation fails, the user can retry through **Check now**. Source, examples, documentation, and other related material remain save-only downloads. [Safe archive extraction](https://learn.microsoft.com/en-us/dotnet/standard/io/zip-tar-best-practices)

Other products can opt in with the single requirement `scoped-product-setup`. The Windows x64 installer must belong to the suite's own package. Its signed ZIP contains `Install.cmd` and `Portable.txt` at the root and `Install.ps1` inside `<suite>-R<version>-windows-x64`. The Updater uses the same archive authentication and extraction checks and passes exactly one literal argument, `user` or `machine`. The caller supplies the scope, and Setup is responsible for confirming and using that exact target. The product writes its version and immutable build ID to the scoped `Software\Długosz\Updater\Suites\<suite>` registration after a successful install. Launcher keeps its existing archive layout and recovery handoff.

## Launcher recovery

### Local storage

Launcher Setup writes `Launcher.install-manifest.json` beside `Launcher.exe`. The default directory is `%LOCALAPPDATA%\Programs\Długosz\Launcher` for **Just me** and `%ProgramFiles%\Długosz\Launcher` for **All users**. Updater finds the actual `InstallLocation` in the 64-bit `Software\Microsoft\Windows\CurrentVersion\Uninstall\Dlugosz.Launcher` registration under HKCU or HKLM, respectively. The manifest records the scope, owner SID for a personal installation, active versioned executable, alias type, and inventory of Setup-managed files with their SHA-256 digests.

The manifest's `LastUpdate` object is the receipt for the most recent committed transition between different versions. It contains `SchemaVersion` (`1`), `TransactionId` (a GUID in 32 lowercase hexadecimal digits), `CommittedUtc` (an ISO 8601 UTC timestamp), and `Previous` and `Current` objects containing each executable's `Version` and `Sha256`. Setup reads the previous version from the verified backup of the formerly active executable. A first install has no transition to record. A later version change replaces the receipt, and a same-byte repair can preserve the matching receipt without starting a new review. The receipt identifies the two executables. Exact archived ZIP identity and prior companion-file evidence are part of the planned restore work below.

Updater stores **Keep this version** in the 64-bit `HKCU\Software\Długosz\Updater\launcher\Review` key. A `REG_SZ` value named `JustMe` or `AllUsers` acknowledges the exact receipt for the current Windows account. The value binds the scope, transaction ID, commit time, both hashes, registered owner SID, and installation directory. **Review later** leaves the decision pending.

Updater stores skipped builds in the 64-bit `HKCU\Software\Długosz\Updater\launcher\SkippedBuilds` key. Each installation has one `REG_MULTI_SZ` value containing its case-sensitive catalog build IDs. The name is `JustMe.<SHA-256>` or `AllUsers.<SHA-256>`. The digest is uppercase hexadecimal SHA-256 of the UTF-16LE scope label, registered owner SID (empty for **All users**), and uppercase normalized installation path, separated by NUL characters. HKCU makes the list personal even for an all-users installation. An upgrade or reinstall at the same scope, path, and owner keeps the list.

### Recovery flow

Launcher Setup owns the scoped **Launcher Update History and Recovery** shortcut and supplies the application icon. The shortcut opens Updater's offline `launcher --recovery` view. Updater validates the receipt against the registered installation and checks the active executable. The review displays the commit time in Windows local time. **Keep this version** verifies the receipt again before saving the acknowledgement and closing the review.

Standalone recovery checks the server only when the user chooses **Browse packages…** for an identified registered installation. A missing or legacy receipt still permits browsing. The offline dialog closes first, then the Updater checks the selected registration again under the normal suite session lock. The catalog opens directly and can show the usual review after a verified Launcher Setup. Dismissal or a dismissed feed error returns to a fresh offline view. An accepted Updater Client handoff exits so its Setup can run.

A scoped manual **Check now** opens a pending review before reading the catalog. **More options** opens the catalog and its dismissal returns to a fresh read of the same installation's review. If the Updater accepts a self-update handoff, it exits so Setup can run. The resumed manual check shows the Setup result in the catalog first, then returns to any pending review.

A scoped automatic check still fetches the feed, gives Updater Client self-updates priority, and records a successful check. A pending Launcher review suppresses both the automatic Launcher Setup and its fallback package prompt for that scope.

When opening authenticated Launcher Setup, the Updater writes a fresh transaction ID beside the outer `Install.cmd` in its private staging directory. Setup can use that ID for the existing `LastUpdate` receipt when it commits a version change. The marker has no effect on Setup's scope, options, or permissions. After Setup exits, the Updater opens **Is the update working?** only when a single registered installation records that transaction and its active executable matches the version and SHA-256 from the verified package. The dialog stays on top and leaves the new Launcher process available to try. **More options** closes it while the catalog is open, then restores the same review. Older packages can ignore the marker and still install normally.

The catalog offers **Skip build** and **Allow build** for Launcher installers when the selected installation can be identified. **Skip build** adds the immutable build ID to the list and excludes it from automatic selection and the **Recommended** highlight on every track. Manual download and installation remain available. **Allow build** removes that ID and deletes the value if the list becomes empty. If the preferences cannot be read, Updater suppresses automatic Launcher selection and the catalog displays the settings error.

Prerelease Setup retains older executables. Registered Release Setup retains one verified previous executable when its numeric version and SHA-256 agree with the scoped update receipt. It keeps that file during a matching same-byte repair as well. **Keep this version** acknowledges the review. Cleanup of that retained file is a separate planned operation.

### Remaining recovery work

Record the active and previous successful installation for each exact copy, including its scope, package, immutable build ID, platform artifact, and verified digest. The installer owns this record so it also captures manual and offline installations. Record a transition when setup has committed and the registered active build confirms the result. A download, a canceled setup, or a failed setup leaves the successful history intact.

Add **Roll back to <version>…** to the review once the installer can verify and restore the selected build.

**Roll back** shows the exact previous build. Offer quick revert only when the previous numbered EXE matches its recorded digest and Setup can prove the executable was the only payload change. Compare the installed companion file sets and digests across the transition, including additions and removals, and account for any Setup changes to the profile. Revalidate the retained EXE and companion files before restoring. The quick path can reuse Launcher's executable-only maintenance operation to replace the alias and refresh installation metadata for the same scope, then start Launcher again.

Preserve the exact archived build and artifact identity in history after cleanup. If another file changed, the quick-revert checks fail, or cleanup already removed the EXE, use the verified previous package to restore the required files while preserving the user's profile.

For exact archived restore, record the package, build, platform, archive size and SHA-256, and installed executable and managed payload identity at commit. A version label alone cannot identify those bytes. Match the archived artifact by its recorded identity and authenticate the signed ZIP again. A dedicated restore operation can reuse the current installer transaction to revalidate the target and reconcile the managed files without running profile migration or Startup changes from the archived package. Preserve edited and unowned files. Older receipts can still show history and identify the missing archive evidence.

Store archive evidence and the installation generation alongside the existing `LastUpdate` record so earlier clients can still read the review. Keep the verified ZIP and detached signature available to Setup through commit. Setup independently verifies them against the publisher key and checks the installed bytes against the payload. Publisher-signed metadata binds the package, build, and platform. Setup calculates the complete ZIP digest after the ZIP is built. Carry forward evidence for the previous installation only when its active bytes, managed payload, scope, and owner agree.

Run restore through trusted maintenance code with both archived payloads treated as input data. Use the current and previous signed inventories to check incoming replacements as well as superseded files. Revalidate the target, generation, manifest, and files under the scoped installation lock after graceful shutdown. Quarantine removable files on the same volume, publish the active alias last, and use a durable journal to recover the file and registration changes after interruption. Confirm the resulting executable and restore receipt before recording a skip decision.

After a confirmed rollback, record the rejected build in that installation's skip preferences. Exclude skipped builds when choosing a rollback target. The publisher can move a widely problematic build off a track while keeping its archive available for recovery. A future hard revocation would also need to block recovery from a cached copy.

### Windows maintenance entry points

Give each registered Launcher installation a maintenance entry that works even if Launcher cannot start. Prefer **Change** or **Modify** in Windows where the custom installer supports it. Where Windows offers only **Uninstall**, use the interactive uninstaller to open a chooser with **Reinstall this version…**, the verified rollback option when available, and an explicit **Uninstall…** action. Make maintenance discoverable from Start as well. Confirm the Windows entry points in Settings and Control Panel on Windows 10 and 11 before relying on them.

Show the installation scope, location, and version before asking the user to choose. Opening or canceling the chooser leaves the running application and installation untouched. Request shutdown and elevation only after the user chooses an action that needs them. Keep the direct noninteractive uninstall command for scripts and deployment tools.

Reinstall the exact installed build from a verified package through Setup's profile-preserving repair transaction. Reuse the same receipt and rollback checks as the post-update review. If the Updater is unavailable, the Launcher-owned maintenance entry can guide the user to the matching Setup package or proceed with an already verified local package.

## Proposed updater distribution and self-update

Full application setup should carry a small, signed Windows PowerShell bootstrap. Setup offers to provision the updater once per installation scope, reusing a compatible existing helper and preserving newer versions. An installed application’s **Check now** can offer the same bootstrap when its helper is missing. The script downloads the signed standalone updater setup from a fixed publisher HTTPS URL and verifies the expected signer before launch. After setup succeeds, rediscover the helper in the requested scope and continue an explicit check as the initiating user.

If policy blocks the PowerShell bootstrap, ask the Windows Shell to open the updater’s HTTPS information page in the registered browser. The page explains that the updater is shared across Długosz applications and offers the same signed standalone setup as a manual download.

Standalone updater setup starts without .NET 10. It embeds the framework-dependent updater MSI. The MSI checks for a compatible .NET 10 Desktop Runtime and can be installed directly when that prerequisite is present. Setup reuses a compatible runtime or downloads and runs Microsoft’s installer before applying the MSI. The system-wide runtime installation requires administrator privileges even when the updater is installed for just the current user. [Windows .NET runtime options](https://learn.microsoft.com/en-us/dotnet/core/install/windows) · [Application setup prerequisites](https://learn.microsoft.com/en-us/visualstudio/deployment/application-deployment-prerequisites)

The x64 build produces one setup executable and one MSI with a choice of Just me or All users. Both scopes install `Długosz\Updater\Updater.exe` under the applicable Programs directory. Callers discover the installed path and version in the 64-bit registry view at `Software\Długosz\Updater\Client` in the matching hive. The shared MSI maintains that discovery registration and seeds the scope’s permanent ID. Suite registrations and preferences retain their own lifetimes. See the [installer guide](installer/README.md).

Running Launcher directly from an extracted folder should keep the portable setup path. A portable **Check now** can initially open the release page and let the user extract a newer copy alongside the old one. Any later in-place portable updating needs an explicit portable target and must preserve files beside that copy.

Publish one `shared-updater` package with signed Setup artifacts. Add it to the package list of each participating application suite, so the same Atom response includes application and updater releases. Assign the prerelease updater's `development` track within each suite using the same published build. The client compares the candidate with the file version embedded in the running updater assembly. The info button reveals both the running Updater Client version and the updater packages in the feed, including available archives. A newer compatible updater appears in bold while its rows are shown. An application's track choice applies to its own package.

A manual check offers **Install…** for a newer eligible Updater and **Download…** for the published Setup packages. A due automatic check gives the Updater's eligible `development` build priority and checks the original app again after the install handoff. Require a `scoped-updater-setup` capability for either integrated handoff. Resolve the helper's scope from the Client registration that matches the running executable. The installer must confirm its actual install plan uses that same scope. Ambiguous or busy installations can be serviced by downloading Setup.

Verify the published Setup length and SHA-256, require Windows Authenticode trust and the pinned Setup signer, and verify the version from the signed executable. Remove the Internet-zone marker from the private Setup copy after verification. The detached runner waits for the initiating updater to exit before opening Setup. A manual handoff shows interactive Setup, then reopens the original check with the Updater section expanded and reports the setup result. A manual check leaves the automatic schedule alone. An automatic handoff resumes the original check as the initiating user, skips self-install for that check to avoid a loop, and records automatic success after the resumed feed request succeeds. The normal Windows elevation consent applies to an all-users upgrade.

Keep a standalone repair download for cases where the updater cannot start. Windows Installer can roll back a failed installation transaction. Recovery after an upgrade that completes but fails to start needs its own previous-version and health-check design. Rolling back an application changes only that application's installation.

## Implementation milestones

1. Check cadence and identity, parse the deployed Atom format, resolve the primary upgrade, browse the full feed, and save verified downloads.
2. Add shared installation and caller discovery. Wire the Launcher startup, timer, About button, and installer registration into the helper contract. Exercise Windows proxy authentication and PAC in a managed environment.
3. Add publisher verification, an explicit installer handoff, and installer-owned history. Expose rollback and rejected-build suppression.
4. Publish and service the shared updater independently.
