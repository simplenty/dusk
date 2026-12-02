# Testing

## Automated checks

Run from the repository root on Windows x64:

```powershell
dotnet restore Dusk.slnx --locked-mode
dotnet build Dusk.slnx --configuration Release --no-restore -warnaserror
dotnet test tests/Dusk.Core.Tests/Dusk.Core.Tests.csproj --configuration Release --no-build --no-restore
```

The core tests cover safe defaults, settings validation, fixed-time DST transitions, polar day/night, missing location, next-event selection, solar calculations, and wallpaper image discovery. They do not change the desktop.

## Manual Windows checks

Use a test account or virtual machine for install, upgrade, uninstall, wallpaper, and theme checks.

### First run and scheduling

- Confirm first launch does not change the current wallpaper or theme.
- Enable fixed-time mode and verify transitions around the configured times.
- Select different cursor styles and sizes for light and dark, enable cursor switching, and verify the pointer changes with the phase.
- Check a time zone with DST on spring-forward and fall-back dates.
- Deny Windows location access and confirm the app remains usable with fixed coordinates or fixed times.
- Verify wallpaper and theme failures do not prevent the other action from running.

### Tray and UI

- Right-click the tray icon with the taskbar on every screen edge.
- Check 100%, 150%, and 200% display scaling.
- Verify keyboard navigation, focus visuals, Narrator labels, and High Contrast.
- Confirm closing the menu or settings window exits only the UI process; the background agent keeps running.
- Confirm selecting Exit stops the agent and removes its tray icon.

### Install, upgrade, and uninstall

- Run `scripts/install.ps1 -ValidateOnly` against a complete publish directory.
- Install with and without `-NoStartup`; verify the shortcut, startup value, and uninstall entry.
- Upgrade an existing installation and confirm user settings and wallpaper files remain.
- Simulate an incomplete publish directory and confirm validation fails before replacement.
- Uninstall and confirm it does not stop unrelated same-name processes outside the install directory.
- Confirm uninstall freezes the current wallpaper, disables the Dusk slideshow, and does not restore the original wallpaper/theme. Test `-RemoveUserData` only after verifying that cleanup succeeded.

## Evidence to include in a pull request

Record the Windows version, architecture, DPI, steps performed, and relevant redacted logs or screenshots. Never include precise personal coordinates, local usernames, or private desktop content.
