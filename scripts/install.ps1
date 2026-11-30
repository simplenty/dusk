[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$PublishDir,
    [switch]$NoStartup,
    [switch]$ValidateOnly
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

function Assert-PublishDirectory {
    param([string]$Directory)

    if (-not (Test-Path -LiteralPath $Directory -PathType Container)) {
        throw "Publish directory does not exist: $Directory"
    }

    $required = @(
        "Dusk.Agent.exe",
        "Dusk.Agent.dll",
        "Dusk.Agent.deps.json",
        "Dusk.Agent.runtimeconfig.json",
        "Dusk.App.exe",
        "Dusk.App.dll",
        "Dusk.App.deps.json",
        "Dusk.App.runtimeconfig.json",
        "Dusk.Core.dll",
        "App.xbf",
        "MainWindow.xbf",
        "Dusk.App.pri",
        "Assets\app.ico",
        "LICENSE",
        "THIRD_PARTY_NOTICES.md"
    )

    foreach ($name in $required) {
        if (-not (Test-Path -LiteralPath (Join-Path $Directory $name) -PathType Leaf)) {
            throw "Publish output is missing required file: $name"
        }
    }

    if (@(Get-ChildItem -LiteralPath $Directory -Recurse -File -Filter "*.pdb").Count -gt 0) {
        throw "Publish output contains PDB files. Use a clean Release publish directory."
    }

    try {
        $version = [Reflection.AssemblyName]::GetAssemblyName(
            (Join-Path $Directory "Dusk.Agent.dll")).Version
    }
    catch {
        throw "Publish output contains an invalid Dusk.Agent.dll: $($_.Exception.Message)"
    }

    if ($null -eq $version) {
        throw "Could not read the Dusk.Agent assembly version."
    }

    return $version
}

function Assert-PlatformAndRuntime {
    if (-not [Environment]::Is64BitProcess -or -not [Environment]::Is64BitOperatingSystem) {
        throw "Dusk requires 64-bit Windows. Run this script from 64-bit PowerShell."
    }

    if ($env:PROCESSOR_ARCHITECTURE -ne "AMD64") {
        throw "Dusk currently supports x64 Windows only."
    }

    if ([Environment]::OSVersion.Version.Build -lt 17763) {
        throw "Dusk requires Windows 10 version 1809 (build 17763) or later."
    }

    $runtimeRoot = if ($env:DOTNET_ROOT) {
        $env:DOTNET_ROOT
    }
    else {
        Join-Path $env:ProgramFiles "dotnet"
    }

    $sharedRoot = Join-Path $runtimeRoot "shared\Microsoft.NETCore.App"
    $net10 = @(Get-ChildItem -LiteralPath $sharedRoot -Directory -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -like "10.*" })
    if ($net10.Count -eq 0) {
        throw ".NET 10 Runtime was not found under: $sharedRoot"
    }

    $runtimePackage = @(Get-AppxPackage -Name "Microsoft.WindowsAppRuntime.1.8*" -ErrorAction SilentlyContinue |
        Where-Object { $_.Architecture -eq "X64" })
    if ($runtimePackage.Count -eq 0) {
        throw "Windows App Runtime 1.8 x64 is required. Install it before running Dusk."
    }
}

function Get-DuskProcesses {
    param([string[]]$ExecutablePaths)

    $normalizedPaths = @($ExecutablePaths | ForEach-Object { [IO.Path]::GetFullPath($_) })
    $result = @()
    foreach ($name in @("Dusk.Agent", "Dusk.App")) {
        $processes = @(Get-Process -Name $name -ErrorAction SilentlyContinue)
        foreach ($process in $processes) {
            $path = $null
            try { $path = $process.Path } catch { }
            if ($path -and $normalizedPaths -contains [IO.Path]::GetFullPath($path)) {
                $result += $process
            }
        }
    }
    return $result
}

function Stop-DuskProcesses {
    param([string[]]$ExecutablePaths)

    $processes = @(Get-DuskProcesses -ExecutablePaths $ExecutablePaths)
    foreach ($process in $processes) {
        try {
            Stop-Process -Id $process.Id -Force -ErrorAction Stop
        }
        catch [InvalidOperationException] {
            # The process exited between enumeration and Stop-Process.
        }
        catch [System.ComponentModel.Win32Exception] {
            # Access denied or already exited; the wait/check below decides whether to continue.
        }
    }

    foreach ($process in $processes) {
        try {
            Wait-Process -Id $process.Id -Timeout 15 -ErrorAction Stop
        }
        catch [InvalidOperationException] {
            # Already exited.
        }
        catch [System.TimeoutException] {
            throw "Dusk process $($process.Id) did not exit. Close it before installing."
        }
    }

    if (@(Get-DuskProcesses -ExecutablePaths $ExecutablePaths).Count -gt 0) {
        throw "A Dusk process is still using the installation directory."
    }
}

function Copy-PublishFiles {
    param(
        [string]$Source,
        [string]$Destination,
        [string]$UninstallScript
    )

    New-Item -ItemType Directory -Path $Destination -Force | Out-Null
    foreach ($item in Get-ChildItem -LiteralPath $Source -Force) {
        if (-not $item.PSIsContainer -and $item.Extension -ieq ".pdb") {
            continue
        }

        $target = Join-Path $Destination $item.Name
        if ($item.PSIsContainer) {
            Copy-Item -LiteralPath $item.FullName -Destination $target -Recurse -Force
        }
        else {
            Copy-Item -LiteralPath $item.FullName -Destination $Destination -Force
        }
    }

    Copy-Item -LiteralPath $UninstallScript -Destination $Destination -Force
}

function Set-InstallRegistration {
    param(
        [string]$InstallDirectory,
        [string]$Executable,
        [string]$DisplayVersion,
        [switch]$DisableStartup
    )

    $startMenuDirectory = Join-Path ([Environment]::GetFolderPath("ApplicationData")) `
        "Microsoft\Windows\Start Menu\Programs"
    New-Item -ItemType Directory -Path $startMenuDirectory -Force | Out-Null
    $shortcutPath = Join-Path $startMenuDirectory "Dusk.lnk"
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($shortcutPath)
    $shortcut.TargetPath = $Executable
    $shortcut.WorkingDirectory = $InstallDirectory
    $shortcut.IconLocation = $Executable
    $shortcut.Description = "Dusk - automatic day and night appearance"
    $shortcut.Save()

    $runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
    New-Item -Path $runKey -Force | Out-Null
    if ($DisableStartup) {
        Remove-ItemProperty -Path $runKey -Name "Dusk" -ErrorAction SilentlyContinue
    }
    else {
        New-ItemProperty -Path $runKey -Name "Dusk" -Value ('"{0}"' -f $Executable) `
            -PropertyType String -Force | Out-Null
    }

    $uninstallKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Dusk"
    New-Item -Path $uninstallKey -Force | Out-Null
    New-ItemProperty -Path $uninstallKey -Name "DisplayName" -Value "Dusk" -PropertyType String -Force | Out-Null
    New-ItemProperty -Path $uninstallKey -Name "DisplayVersion" -Value $DisplayVersion -PropertyType String -Force | Out-Null
    New-ItemProperty -Path $uninstallKey -Name "Publisher" -Value "simplenty" -PropertyType String -Force | Out-Null
    New-ItemProperty -Path $uninstallKey -Name "DisplayIcon" -Value ($Executable + ",0") -PropertyType String -Force | Out-Null
    New-ItemProperty -Path $uninstallKey -Name "InstallLocation" -Value $InstallDirectory -PropertyType String -Force | Out-Null
    $uninstallScript = Join-Path $InstallDirectory "uninstall.ps1"
    $uninstallCommand = 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File "{0}"' -f $uninstallScript
    New-ItemProperty -Path $uninstallKey -Name "UninstallString" -Value $uninstallCommand -PropertyType String -Force | Out-Null
    New-ItemProperty -Path $uninstallKey -Name "NoModify" -Value 1 -PropertyType DWord -Force | Out-Null
    New-ItemProperty -Path $uninstallKey -Name "NoRepair" -Value 1 -PropertyType DWord -Force | Out-Null
}

$publishDir = (Resolve-Path -LiteralPath $PublishDir).Path
$assemblyVersion = Assert-PublishDirectory -Directory $publishDir
Assert-PlatformAndRuntime

if ($ValidateOnly) {
    "Validation passed: $publishDir"
    return
}

$displayVersion = "{0}.{1}.{2}" -f $assemblyVersion.Major, $assemblyVersion.Minor, $assemblyVersion.Build
$userRoot = Join-Path $env:LOCALAPPDATA "Dusk"
$installDir = Join-Path $userRoot "App"
$installedAgent = Join-Path $installDir "Dusk.Agent.exe"
$installedApp = Join-Path $installDir "Dusk.App.exe"
$publishedAgent = Join-Path $publishDir "Dusk.Agent.exe"
$publishedApp = Join-Path $publishDir "Dusk.App.exe"

if ([IO.Path]::GetFullPath($publishDir) -ieq [IO.Path]::GetFullPath($installDir)) {
    throw "PublishDir must not be the existing installation directory."
}

New-Item -ItemType Directory -Path $userRoot -Force | Out-Null
$stageRoot = Join-Path $userRoot (".install-" + [Guid]::NewGuid().ToString("N"))
$stagedApp = Join-Path $stageRoot "App"
$backup = Join-Path $stageRoot "Backup"
$hadInstall = Test-Path -LiteralPath $installDir
$switched = $false

try {
    Copy-PublishFiles -Source $publishDir -Destination $stagedApp `
        -UninstallScript (Join-Path $PSScriptRoot "uninstall.ps1")
    $null = Assert-PublishDirectory -Directory $stagedApp

    Stop-DuskProcesses -ExecutablePaths @($installedAgent, $installedApp, $publishedAgent, $publishedApp)

    if ($hadInstall) {
        Move-Item -LiteralPath $installDir -Destination $backup
    }

    try {
        Move-Item -LiteralPath $stagedApp -Destination $installDir
        $switched = $true
    }
    catch {
        if ($hadInstall -and (Test-Path -LiteralPath $backup)) {
            Move-Item -LiteralPath $backup -Destination $installDir
        }
        throw
    }

    try {
        Set-InstallRegistration -InstallDirectory $installDir -Executable $installedAgent `
            -DisplayVersion $displayVersion -DisableStartup:$NoStartup
    }
    catch {
        Remove-Item -LiteralPath $installDir -Recurse -Force -ErrorAction SilentlyContinue
        if ($hadInstall -and (Test-Path -LiteralPath $backup)) {
            Move-Item -LiteralPath $backup -Destination $installDir
        }
        Write-Warning "Installation files were rolled back, but shortcut/startup/uninstall registration may be partially updated. Stopped processes are not restarted automatically."
        throw
    }

    if ($hadInstall -and (Test-Path -LiteralPath $backup)) {
        Remove-Item -LiteralPath $backup -Recurse -Force -ErrorAction SilentlyContinue
    }

    "Installed: $installedAgent"
    "UI executable: $installedApp"
    "Startup: {0}" -f (-not $NoStartup)
}
finally {
    if (Test-Path -LiteralPath $stageRoot) {
        if (Test-Path -LiteralPath $backup) {
            Write-Warning "Installation rollback backup retained at: $backup"
        }
        else {
            Remove-Item -LiteralPath $stageRoot -Recurse -Force -ErrorAction SilentlyContinue
        }
    }
}
