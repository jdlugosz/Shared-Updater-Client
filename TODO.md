<!-- Shared Updater Client (documentation) - TODO.md
     <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt. -->

# Shared Updater Client TODO

## Public Beta readiness

- [ ] Configure the actual Release verification certificates alongside the prerelease certificates. Verify signed Launcher ZIPs and Updater Setup EXEs from both identities before publishing Public Beta.
- [ ] Verify mixed-signer Launcher rollback using the Public Beta baseline and later builds. Earlier builds are outside the rollback qualification scope.

## Next development publication

- [x] Publish signed Launcher 1.1.0.37 and Updater Client 1.0.23 to the development catalog. The public Atom feed, Launcher ZIP and detached signature, and Updater Setup matched staging. Launcher 1.1.0.37 is the first live archive Revert baseline.
- [x] Establish the Windows 10 live baseline with Updater Client 1.0.23 and Launcher 1.1.0.37. The All users installation recorded the exact signed .37 archive identity, and all three installed executables matched the package.
- [x] Publish signed Launcher 1.1.0.39 with separate product and file versions. The public feed, both ZIPs, and their detached signatures matched staging. Launcher source commit `8bbfceb`, catalog commit `e4e3872`.
- [x] Verify archive Revert through the live HTTPS development catalog on Windows 10 with Updater Client 1.0.23. The 1.1.0.39 review recorded the exact .37 and .39 archives. Revert restored .37 and both companion executables byte for byte, preserved the All users installation and profile files, restarted Launcher, and skipped .39 for that installation.

## Launcher installer and Windows verification

- [x] Put **Launcher** and **Launcher Update History and Recovery** under **Długosz** in Start. Keep the normal Launcher shortcut available regardless of the sign-in startup setting. Migrate the old recovery link using Unicode-safe shortcuts. Launcher commit `21ab25f`.
- [x] Verify the Win10 **Just me** upgrade and uninstall with the revised Setup. Both shortcuts opened, recovery worked with Launcher closed, and uninstall removed the owned shortcuts while preserving the profile.
- [x] Verify the Win10 **All users** upgrade and Apps & features uninstall with the revised Setup. Both common Start shortcuts opened, recovery worked with Launcher closed, and uninstall removed the owned shortcuts and registration while preserving the profile.
- [x] Verify on Win10 that **More options** returns to the same post-update review after browsing and **Review later** leaves the decision pending.
- [x] Keep **Is the update working?** visible after an automatic update while another window has focus. Verified the fix in a Win10 1.1.0.27 to 1.1.0.33 upgrade with PowerShell retaining keyboard focus. Updater Client commit `351a191`.
- [x] Publish the first recovery and startup-watchdog builds on development. Launcher 1.1.0.34 and Updater Client 1.0.20 were published together. The public Atom feed and both signed downloads matched staging.
- [x] Compact Setup's Finish page and give the wizard its own taskbar identity and Launcher icon. The default Finish layout fit at 100%, 150%, and 200% scaling. Windows returned the assigned identity and icon from the wizard's window.
- [x] Publish Launcher 1.1.0.35 and Updater Client 1.0.21 on development with the compact Finish page, review actions, and Notepad++ navigation. The public feed and signed downloads matched staging, and the installed Updater selected both packages.
- [x] Publish Updater Client 1.0.22 on development with the self-update process checks and status markers. The signed Setup and public Atom feed matched staging. The in-app 1.0.21 to 1.0.22 upgrade kept the **All users** scope and reopened the catalog on 1.0.22.
- [ ] Verify the published Setup Finish page and its Launcher taskbar icon on the desktop.

## Recovery and maintenance

- [x] Open **Launcher Update History and Recovery** when Launcher cannot start. **Browse packages…** lets the user choose and install an older verified package through normal Setup. See [recovery flow](DESIGN.md#recovery-flow).
- [x] Retain older prerelease executables and the verified previous Release executable during registered updates, including a same-byte Release repair. **Keep this version** records acceptance. Launcher commit `639b298`.
- [x] Provide scoped installer commands for executable-only rollback, profile-preserving repair from an extracted package, and uninstall.
- [x] Label the About action **Review pending** while a decision is outstanding, remind once a day while Launcher runs, and use the Launcher recovery artwork on both review windows. See [recovery flow](DESIGN.md#recovery-flow).
- [x] Offer **Revert to …** with the target version. Quick rollback verifies the retained executable and unchanged companion files before switching the alias. On Windows 10, the Start recovery shortcut restored Launcher after a signed test update made it unable to start. See [verified quick rollback](DESIGN.md#verified-quick-rollback).
- [x] After a verified quick rollback, skip the rejected build when its exact catalog identity is available, then restart Launcher in the original user's session.
- [x] Show users the Start recovery shortcut on Setup's Finish page. Monitor launches after Setup and distinguish settings failures, early exits, and slow startup. See [startup watchdog](DESIGN.md#startup-watchdog).
- [x] Open an identified settings file from a failed startup review. Retry only failed launches and return to acceptance after successful readiness.
- [x] Use the machine-wide App Paths registration for Notepad++ and pass the TOML parser's line and column when available. Fall back to Windows Notepad. Verified the command using a real Launcher parse error and the installed Notepad++ registration.
- [x] Exercise successful startup and recovery after an early exit with private signed packages on Windows 10. The 1.1.0.35 upgrade reached **Is the update working?**. A separate test Launcher exited with code 42 and was restored through the Start recovery shortcut.
- [ ] Verify the packaged settings-error workflow on Windows 10 and 11. Click **Edit** and confirm Notepad++ opens the right file at the reported line and column. Fix the settings and confirm **Start again** returns to **Is the update working?**.
- [ ] Finish the packaged startup watchdog checks. Cover successful readiness on Windows 11, and verify the watchdog UI for early exit, late readiness, declining Start, and multiple restored drawers with distinct configurations on Windows 10 and 11.
- [x] Record the catalog archive identity for verified Updater-driven version changes. Prefer that exact prior archive when Revert opens the catalog and a matching prior record exists.
- [x] Record the exact signed archives and restore the previous Launcher when quick revert is unavailable. Preserve the profile and unowned files, journal the transaction, and record the rejected build only after verifying the result. See [Revert from verified archives](DESIGN.md#revert-from-verified-archives).
- [x] Preserve the exact archive history during a same-byte repair from extracted files. Verified that changed managed bytes prevent stale history from being carried forward. Launcher commit `b907b55`.
- [x] Verify the packaged **All users** archive restore in the Windows 10 VM with the offline QA catalog. The Updater restored 1.1.0.34 and its exact SVG Extractor from 1.1.0.35, preserved the profile and registration scope, relaunched Launcher, and marked only the rejected build skipped. See [Revert from verified archives](DESIGN.md#revert-from-verified-archives).
- [x] Build the [archive Revert QA host](tests/Updater.ArchiveRevert.Qa/) against the normal Updater project and inject fixture HTTP responses at startup. Verified both catalog entries, downloads, and detached signatures with the new host.
- [x] After **Keep this version** on a Release upgrade, retire the retained executable only after verifying both signed archives. A Windows installer fixture verified that cleanup preserves the receipt and settings, a same-byte repair leaves the retired copy absent, and a later archive Revert restores the previous executable and companion. See [Cleanup after accepting a Release](DESIGN.md#cleanup-after-accepting-a-release).
- [ ] Verify **Keep this version** and later archive Revert from Start with a published signed Release in the Windows test VM, including the **All users** cleanup elevation prompt.
- [ ] Expose verified reinstall or repair, rollback, and explicit uninstall through a scoped Launcher maintenance chooser. Verify discovery in Start, Settings, and Control Panel on Windows 10 and 11. See [Windows maintenance entry points](DESIGN.md#windows-maintenance-entry-points).

## Launcher startup

- [x] Make a normal launch with no arguments reveal the existing default drawer for the same user, session, and installation. Slide it out on its current tab, including after **Hide**, or start it if none exists. Handle simultaneous launches and preserve the Restart and Setup relaunch behavior. An explicit configuration path continues to open a separate drawer, with separate runtime settings for each configuration. Verified with the native Restart and default-drawer checks in Launcher commit `4c83916`.

## Launcher logging

- [x] Use the reusable `jmd.log` writer for the Launcher log and filesystem-error journal. Rotate at a nominal 256 KiB and retain recent segments for at least 48 hours. Verified live appends, cleanup of aged archives, restart, and native version discovery. Launcher commit `249840b`.

## Completed Updater work

- [x] Offer the verified Updater Setup handoff from a manual check and resume the original interactive check after Setup. See [the self-update reference](DESIGN.md#updater-distribution-and-self-update).
- [x] Show a bold **Updater Client update available** link beside **ⓘ** when a newer eligible build is offered and the section is collapsed. Selecting the link opens the section and selects the update.
- [x] Launch Launcher Setup from **Install…** without opening a console.
- [x] Record the last installed version change, review acknowledgement, and manually skipped builds. See [local storage](DESIGN.md#local-storage).

## After the first Launcher release

- [ ] Decide how default drawer activation should behave across Task View virtual desktops. The proposed behavior is to indicate that the default drawer is on another desktop and leave it there. Launches with an explicit configuration can open a drawer on the current desktop.
