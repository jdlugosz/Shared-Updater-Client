# Shared Updater Client TODO

- [x] Offer the verified Updater Setup handoff from a manual check and resume the original interactive check after Setup. See [the self-update design](DESIGN.md#proposed-updater-distribution-and-self-update).
- [x] Show an **Updater Client update available** notice beside **ⓘ** when a newer eligible build is offered and the section is collapsed. Selecting the notice opens the section and selects the update. Keep the installed and older versions behind the reveal control.
- [ ] Expose repair, verified rollback, and explicit uninstall through a scoped Launcher maintenance chooser. Verify discovery in Start, Settings, and Control Panel. See [Windows maintenance entry points](DESIGN.md#windows-maintenance-entry-points).
