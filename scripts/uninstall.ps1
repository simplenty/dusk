param(
    [switch]$RemoveUserData
)

$ErrorActionPreference = "Stop"
Set-StrictMode -Version Latest

function Test-SamePath {
    param([string]$Left, [string]$Right)

    if ([string]::IsNullOrWhiteSpace($Left) -or [string]::IsNullOrWhiteSpace($Right)) {
        return $false
    }
    try {
        return [IO.Path]::GetFullPath($Left) -ieq [IO.Path]::GetFullPath($Right)
    }
    catch {
        return $false
    }
}

function Test-StartupCommand {
    param([string]$Command, [string]$Executable)

    if ([string]::IsNullOrWhiteSpace($Command)) {
        return $false
    }
    $trimmed = $Command.Trim()
    return $trimmed -ieq $Executable -or $trimmed -ieq ('"{0}"' -f $Executable)
}

$userRoot = Join-Path $env:LOCALAPPDATA "Dusk"
$installDir = Join-Path $userRoot "App"
$installedAgent = Join-Path $installDir "Dusk.Agent.exe"
$installedApp = Join-Path $installDir "Dusk.App.exe"

$expectedPaths = @(
    [IO.Path]::GetFullPath($installedAgent),
    [IO.Path]::GetFullPath($installedApp)
)
$running = @()
foreach ($name in @("Dusk.Agent", "Dusk.App")) {
    foreach ($process in @(Get-Process -Name $name -ErrorAction SilentlyContinue)) {
        $path = $null
        try { $path = $process.Path } catch { }
        if ($path -and $expectedPaths -contains [IO.Path]::GetFullPath($path)) {
            $running += $process
        }
    }
}

foreach ($process in $running) {
    try { Stop-Process -Id $process.Id -Force -ErrorAction Stop }
    catch [InvalidOperationException] { }
    catch [System.ComponentModel.Win32Exception] { }
}
foreach ($process in $running) {
    try { Wait-Process -Id $process.Id -Timeout 15 -ErrorAction Stop }
    catch [InvalidOperationException] { }
    catch [System.TimeoutException] {
        throw "Dusk process $($process.Id) did not exit. Close it before uninstalling."
    }
}

# Stop the scheduler first so it cannot re-enable the slideshow between cleanup
# and file deletion. Cleanup failure aborts uninstall before user data is touched.
if (-not (Test-Path -LiteralPath $installedAgent)) {
    if (Test-Path -LiteralPath $userRoot) {
        throw "Dusk.Agent.exe is missing, so desktop cleanup cannot be verified. Restore the agent before uninstalling."
    }
}
else {
    $cleanup = Start-Process -FilePath $installedAgent -ArgumentList "--cleanup-and-exit" `
        -WindowStyle Hidden -PassThru
    try {
        if (-not $cleanup.WaitForExit(10000)) {
            Stop-Process -Id $cleanup.Id -Force -ErrorAction SilentlyContinue
            throw "Desktop cleanup timed out. Dusk was not uninstalled."
        }
    }
    catch [System.InvalidOperationException] {
        # The cleanup process already exited.
    }
    if ($cleanup.ExitCode -ne 0) {
        throw "Desktop cleanup failed. Dusk was not uninstalled."
    }
}

$remaining = @(Get-Process -Name "Dusk.Agent", "Dusk.App" -ErrorAction SilentlyContinue)
if ($remaining.Count -gt 0) {
    throw "Another Dusk process is still running. Close it before uninstalling so it cannot restart the slideshow."
}

$runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
$runEntry = Get-ItemProperty -Path $runKey -Name "Dusk" -ErrorAction SilentlyContinue
if ($null -ne $runEntry -and $runEntry.Dusk) {
    if (Test-StartupCommand -Command ([string]$runEntry.Dusk) -Executable $installedAgent) {
        Remove-ItemProperty -Path $runKey -Name "Dusk" -ErrorAction SilentlyContinue
    }
}

$shortcutPath = Join-Path ([Environment]::GetFolderPath("ApplicationData")) `
    "Microsoft\Windows\Start Menu\Programs\Dusk.lnk"
if (Test-Path -LiteralPath $shortcutPath) {
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($shortcutPath)
    if (Test-SamePath -Left $shortcut.TargetPath -Right $installedAgent) {
        Remove-Item -LiteralPath $shortcutPath -Force
    }
}

$uninstallKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Dusk"
$uninstallEntry = Get-ItemProperty -Path $uninstallKey -ErrorAction SilentlyContinue
$locationProperty = if ($null -ne $uninstallEntry) {
    $uninstallEntry.PSObject.Properties["InstallLocation"]
}
else {
    $null
}
if ($null -ne $locationProperty -and $locationProperty.Value) {
    if (Test-SamePath -Left ([string]$locationProperty.Value) -Right $installDir) {
        Remove-Item -Path $uninstallKey -Recurse -Force -ErrorAction SilentlyContinue
    }
}

if (Test-Path -LiteralPath $installDir) {
    Remove-Item -LiteralPath $installDir -Recurse -Force
}

if ($RemoveUserData -and (Test-Path -LiteralPath $userRoot)) {
    Write-Warning "The current wallpaper has been frozen and the Dusk slideshow disabled. User data, including wallpaper folders, will now be deleted."
    Remove-Item -LiteralPath $userRoot -Recurse -Force
}

"Dusk uninstalled. The current wallpaper was frozen; the original wallpaper and theme were not restored. User data removed: $RemoveUserData"
