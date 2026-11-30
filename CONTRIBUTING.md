# Contributing to Dusk

Thanks for your interest in improving Dusk. Bug reports, documentation fixes, and focused pull requests are welcome.

## Development environment

- Windows 10 version 1809 or later, x64
- .NET 10 SDK (the version is selected by `global.json`)
- PowerShell 5.1 or later for the install/uninstall scripts
- A Windows account allowed to change its own theme and wallpaper

Visual Studio is optional; the project builds with the .NET CLI. The app project includes the WinUI analyzer as a private build-time dependency; address new `WUIxxxx` diagnostics instead of suppressing them globally.

## Build and run

From the repository root:

```powershell
dotnet restore Dusk.slnx
dotnet build Dusk.slnx --configuration Release --no-restore
dotnet run --project src/Dusk.Agent/Dusk.Agent.csproj --configuration Release
```

The background agent and on-demand UI are unpackaged and run as the current user. The agent stays in the tray with a native icon; right-click launches the WinUI tray-menu process, and opening settings launches `Dusk.App.exe --settings`. Closing either UI exits that process and releases its WinUI memory without stopping wallpaper or theme scheduling. Dusk may change your wallpaper and system appearance while running, so stop it before manual UI testing if those changes are disruptive.

## Publish a portable build

```powershell
dotnet publish src/Dusk.Agent/Dusk.Agent.csproj `
  --configuration Release `
  --runtime win-x64 `
  --self-contained false `
  --output artifacts/publish/win-x64 `
  --no-restore

dotnet publish src/Dusk.App/Dusk.App.csproj `
  --configuration Release `
  --runtime win-x64 `
  --self-contained false `
  --output artifacts/publish/win-x64 `
  --no-restore
```

The output requires the .NET 10 Runtime (or Desktop Runtime) and Windows App Runtime 1.8. To install it for the current user and optionally enable startup:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass `
  -File .\scripts\install.ps1 `
  -PublishDir .\artifacts\publish\win-x64
```

Add `-NoStartup` to leave the existing startup setting disabled, or `-ValidateOnly` to check the publish files, architecture, and runtimes without installing. The installer stages and validates files before replacing `%LOCALAPPDATA%\Dusk\App`, stops only matching `Dusk.Agent`/`Dusk.App` executable paths, and rolls back the installation directory on failure. Registration may be partially updated and stopped processes are not restarted automatically. Its shortcut and startup entry target `Dusk.Agent.exe`; user settings and wallpaper files are not deleted.

## Pull requests

1. Describe the problem and the intended behavior.
2. Keep the change focused and follow the existing project structure.
3. Use four spaces for C# and two spaces for XAML/XML/YAML.
4. Preserve keyboard access, automation names, and light/dark theme behavior in UI changes.
5. Run `dotnet build`, `dotnet test`, and the relevant manual scenario. Include screenshots for visible UI changes.
6. Do not include credentials, personal coordinates, logs, generated files, or local investigation screenshots.

CI verifies locked restore, Release build, core unit tests, and portable publishing on Windows. Manual verification is still required for wallpaper, tray, startup, location, and other Windows integration behavior; use the [manual test checklist](docs/testing.md).

## Reporting issues

Use the issue templates and include your Windows version, Dusk version, installation method, reproduction steps, and relevant log excerpt. Remove personal paths, precise coordinates, and other sensitive information before posting.
