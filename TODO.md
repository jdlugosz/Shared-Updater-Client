# Shared Updater Client TODO

## Launcher installer and Windows verification

- [x] Put **Launcher** and **Launcher Update History and Recovery** under **Długosz** in Start. Keep the normal Launcher shortcut available regardless of the sign-in startup setting. Migrate the old recovery link using Unicode-safe shortcuts. Launcher commit `21ab25f`.
- [x] Verify the Win10 **Just me** upgrade and uninstall with the revised Setup. Both shortcuts opened, recovery worked with Launcher closed, and uninstall removed the owned shortcuts while preserving the profile.
- [ ] Run the revised **All users** Setup and uninstall on Win10 with administrator consent. Confirm the common Start shortcuts and profile preservation through the actual installer. The isolated machine-scope shortcut test passed.
- [ ] Bring **Is the update working?** forward after Setup and verify it is visible when another window has focus during a real automatic update. Verify that **Review later** and a trip through **More options** leave the decision pending.
- [ ] Package the revised Launcher Setup in a new numbered development build and verify the published build through the Updater catalog.

## Recovery and maintenance

- [ ] Offer **Roll back…** with the target version from both post-update review and standalone recovery. Retain the previous release executable until the new release is accepted. Use a verified retained executable for a quick revert when Setup can prove that only the executable changed and the companion files still match. Otherwise restore from the exact verified archive through scoped maintenance, preserving the profile and user edits.
- [ ] Record the exact signed archive identity and managed-file evidence needed for restore. Make interrupted restores recoverable and skip the rejected build only after the rollback succeeds. See [remaining recovery work](DESIGN.md#remaining-recovery-work).
- [ ] Expose verified reinstall or repair, rollback, and explicit uninstall through a scoped Launcher maintenance chooser. Verify discovery in Start, Settings, and Control Panel on Windows 10 and 11. See [Windows maintenance entry points](DESIGN.md#windows-maintenance-entry-points).

## Launcher proposals

- [ ] Make a normal launch with no arguments reveal the existing default drawer for the same user, session, and installation. Slide it out on its current tab, including after **Hide**, or start it if none exists. Handle simultaneous launches and preserve the Restart and Setup relaunch behavior. An explicit configuration path continues to open a separate drawer, with separate runtime settings for each configuration.
- [ ] Confirm how default activation should behave across Task View virtual desktops. The proposed behavior is to indicate that the default drawer is on another desktop and leave it there. Launches with an explicit configuration can open a drawer on the current desktop.
- [ ] Give the Launcher log and filesystem-error journal a minimum retention window, proposed at 48 hours. Keep the 256 KiB rotation threshold and retain recent segments even when total size or file-count limits would otherwise remove them. Verify retention during heavy version discovery and across restarts.

## Completed Updater work

- [x] Offer the verified Updater Setup handoff from a manual check and resume the original interactive check after Setup. See [the self-update design](DESIGN.md#proposed-updater-distribution-and-self-update).
- [x] Show a bold **Updater Client update available** link beside **ⓘ** when a newer eligible build is offered and the section is collapsed. Selecting the link opens the section and selects the update.
- [x] Launch Launcher Setup from **Install…** without opening a console.
- [x] Record the last installed version change, review acknowledgement, and manually skipped builds. See [local storage](DESIGN.md#local-storage).
