# Architecture

## Overview

Dusk is a Windows-only, unpackaged desktop application with a lightweight background agent and on-demand WinUI 3 tray-menu and settings UI. It targets .NET 10 and Windows 10 version 1809 or later, and publishes two x64 framework-dependent executables into one portable directory.

The solution separates the background runtime and Windows integration, the on-demand WinUI UI, and the reusable application logic:

| Project | Responsibility |
| --- | --- |
| `src/Dusk.Agent` | Lightweight resident process, single-instance mutex, native `Shell_NotifyIcon` tray icon, waitable timer, wallpaper/theme scheduling, location refresh, and startup |
| `src/Dusk.App` | Short-lived WinUI 3 tray menu and settings window, launched only when requested; each UI process exits after its menu or window closes |
| `src/Dusk.Core` | Shared settings and runtime state, sunrise/sunset calculations, day/night phase evaluation, wallpaper handling, system theme, local storage, and logging |

## Runtime model

Dusk runs in the current user's context and does not require administrator privileges. It has no package identity and does not use MSIX deployment.

`Dusk.Agent` is the long-lived process. It owns the single-instance mutex, native tray icon, and waitable timer, and applies wallpaper and theme transitions on schedule.

The WinUI UI is not resident. Right-clicking the tray icon starts a short-lived `Dusk.App.exe --menu-at=...` process for the original WinUI menu. Selecting "Open settings..." starts `Dusk.App.exe --settings`. Closing either UI exits that `Dusk.App` process and releases its WinUI memory; `Dusk.Agent` continues running with the native tray icon and scheduler.

Settings writes use an optimistic-concurrency revision so a stale settings window or tray process cannot silently overwrite newer values. Location refreshes merge only the location fields. The agent's waitable timer checks native return values, uses a stop event for shutdown, retries failed reconciliation after one minute, and performs a ten-minute watchdog reconciliation.

The agent keeps its configuration and runtime data under the current user's local application data. Installation creates a per-user start-menu shortcut and an uninstall entry; the shortcut, optional `HKCU\...\Run` startup value, and uninstall display icon all target `Dusk.Agent.exe`. Normal exit and uninstall freeze the currently displayed wallpaper per monitor and disable Dusk's Windows slideshow; the original wallpaper and theme are not restored.

## Core concepts

- **Time source:** the current local time combined with either Windows location, fixed coordinates, or fixed times.
- **Appearance phase:** sunrise/sunset calculations and optional offsets determine the day or night phase.
- **Actions:** the selected phase can update the wallpaper, Windows light/dark appearance, and mouse cursor style and size independently.
- **Overrides:** choosing fixed light or fixed dark from the tray menu disables automatic mode persistently until automatic mode is selected again.
- **Scheduling:** the background agent recalculates the next transition and uses a Windows waitable timer to wake for it.

Persistence, scheduling, wallpaper/theme COM, and registry adapters live in `Dusk.Core`. Process lifetime, tray, timer, IPC, and background location refresh live in `Dusk.Agent`; the on-demand tray-menu and settings UI adapters live in `Dusk.App`.

## Build and publish

`Dusk.slnx` contains all three projects. `Directory.Build.props` centralizes shared metadata, including version, author, repository URL, and MIT license expression.

Both executables are framework-dependent and fixed to `win-x64`. Portable publishing runs `dotnet publish` for `Dusk.Agent` and `Dusk.App` into the same `artifacts/publish/win-x64` directory.

The WinUI UI app is unpackaged (`WindowsPackageType=None`). The project explicitly includes compiled XAML (`.xbf`) and package resources (`.pri`) in publish output because the unpackaged publish pipeline does not include them by default.

The portable build also includes Dusk's license and third-party notices. CI restores, builds, publishes both executables, and uploads the portable output on Windows.

## Platform constraints

- Windows desktop only; there is no cross-platform UI backend.
- x64 is the only configured runtime identifier.
- Portable builds require the .NET 10 Runtime (the Desktop Runtime also satisfies this); the on-demand WinUI tray menu and settings UI also require Windows App Runtime 1.8.
- Native AOT and trimming are disabled.
- System location depends on Windows location permission; fixed coordinates and fixed times remain available without it.

## Testing status

The core test project covers fixed-time DST transitions, polar day/night, missing location, invalid settings, safe defaults, and basic solar calculations. CI runs these tests plus compilation and publishing; wallpaper, theme, tray, startup, and location behavior still require manual Windows verification.
