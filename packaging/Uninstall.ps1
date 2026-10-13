<#
    WEN Audio Bus - per-user uninstaller.

    Removes only what the installer created:
      * the per-user program folder
      * the Start Menu shortcut in the current user's profile
      * the desktop shortcut, and only when it is this product's
      * the HKCU uninstall entry

    It deliberately keeps everything the user created:
      * the settings file and the snapshot it carries
      * the rollback copy of the settings file
      * any other file in the data directory

    Usage:
        Uninstall.ps1 [-InstallDir <folder>] [-KeepShortcut]
#>
[CmdletBinding()]
param(
    [string] $InstallDir,
    [switch] $KeepShortcut
)

$ErrorActionPreference = 'Stop'

$ProductName   = 'WEN Audio Bus'
$ExeName       = 'WENAudioBus.exe'
$DataDirectory = 'E:\WEN Audio Bus Data'
$UninstallKey  = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\WENAudioBus'

function Write-Step($text) { Write-Host "  $text" }

Write-Host ''
Write-Host "$ProductName - uninstaller"
Write-Host '--------------------------------------------------------------'

# ---- 1. Where was it installed? -------------------------------------------
if ([string]::IsNullOrWhiteSpace($InstallDir)) {
    $InstallDir = $null
    if (Test-Path -LiteralPath $UninstallKey) {
        $InstallDir = (Get-ItemProperty -Path $UninstallKey -Name 'InstallLocation' -ErrorAction SilentlyContinue).InstallLocation
    }
    if ([string]::IsNullOrWhiteSpace($InstallDir)) {
        $InstallDir = Join-Path $env:LOCALAPPDATA $ProductName
    }
}
$InstallDir = [System.IO.Path]::GetFullPath($InstallDir)
Write-Step "program folder: $InstallDir"

# ---- 2. Refuse to delete a running copy -----------------------------------
$running = @(Get-Process -Name 'WENAudioBus' -ErrorAction SilentlyContinue)
if ($running.Count -gt 0) {
    Write-Host ''
    Write-Host 'ERROR: WEN Audio Bus is running.' -ForegroundColor Red
    Write-Host '       Please exit it from its tray icon and run this again.' -ForegroundColor Red
    exit 2
}

# ---- 3. Program folder -----------------------------------------------------
if (Test-Path -LiteralPath $InstallDir) {
    Remove-Item -LiteralPath $InstallDir -Recurse -Force
    Write-Step 'program folder removed'
}
else {
    Write-Step 'program folder was already absent'
}

# ---- 4. Uninstall entry -----------------------------------------------------
# Removed before the shortcut so that a shell problem can never leave the
# product gone from disk but still listed in Apps & features.
if (Test-Path -LiteralPath $UninstallKey) {
    Remove-Item -LiteralPath $UninstallKey -Recurse -Force
    Write-Step 'registry entry removed'
}

# ---- 5. Start Menu shortcut (best effort) -----------------------------------
# If the shell or the search indexer is holding the .lnk open, deleting it is
# denied. That must never abort an uninstall, so it is reported instead.
if (-not $KeepShortcut) {
    $programs = [Environment]::GetFolderPath('Programs')
    if (-not [string]::IsNullOrWhiteSpace($programs)) {
        $shortcutPath = Join-Path $programs "$ProductName.lnk"
        if (Test-Path -LiteralPath $shortcutPath) {
            try {
                Remove-Item -LiteralPath $shortcutPath -Force -ErrorAction Stop
                Write-Step 'start menu shortcut removed'
            }
            catch {
                Write-Host ''
                Write-Host '  WARNING: the Start Menu shortcut could not be removed.' -ForegroundColor Yellow
                Write-Host "           $shortcutPath" -ForegroundColor Yellow
                Write-Host "           $($_.Exception.Message)" -ForegroundColor Yellow
                Write-Host '           Delete it by hand if you want it gone.' -ForegroundColor Yellow
            }
        }
    }
}

# ---- 6. Desktop shortcut (best effort, and only if it is ours) --------------
# A shortcut of the same name that does not point at this product was not put
# there by WEN, so it is left alone. The desktop folder is asked of the shell
# because a redirected desktop is not %USERPROFILE%\Desktop.
if (-not $KeepShortcut) {
    $desktop = [Environment]::GetFolderPath('Desktop')
    if (-not [string]::IsNullOrWhiteSpace($desktop)) {
        $desktopShortcut = Join-Path $desktop "$ProductName.lnk"
        if (Test-Path -LiteralPath $desktopShortcut) {
            $target = ''
            try {
                $probe = New-Object -ComObject WScript.Shell
                try {
                    $target = $probe.CreateShortcut($desktopShortcut).TargetPath
                }
                finally {
                    [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($probe)
                }
            }
            catch {
                $target = ''
            }

            $isOurs = $false
            if (-not [string]::IsNullOrWhiteSpace($target)) {
                $leaf = Split-Path -Leaf $target
                $isOurs =
                    $leaf.Equals($ExeName, [System.StringComparison]::OrdinalIgnoreCase) -or
                    $target.StartsWith($InstallDir, [System.StringComparison]::OrdinalIgnoreCase)
            }

            if (-not $isOurs) {
                Write-Step 'desktop shortcut was not created by WEN; kept'
            }
            else {
                try {
                    Remove-Item -LiteralPath $desktopShortcut -Force -ErrorAction Stop
                    Write-Step 'desktop shortcut removed'
                }
                catch {
                    Write-Host ''
                    Write-Host '  WARNING: the desktop shortcut could not be removed.' -ForegroundColor Yellow
                    Write-Host "           $desktopShortcut" -ForegroundColor Yellow
                    Write-Host "           $($_.Exception.Message)" -ForegroundColor Yellow
                    Write-Host '           Delete it by hand if you want it gone.' -ForegroundColor Yellow
                }
            }
        }
    }
}

# ---- 7. Done ---------------------------------------------------------------
Write-Host '--------------------------------------------------------------'
Write-Host "$ProductName removed." -ForegroundColor Green
Write-Host ''
Write-Host '  Your personal data was NOT deleted:'
Write-Host "      $DataDirectory"
Write-Host ''
Write-Host '  That folder holds your settings and the volume/mute values'
Write-Host '  WEN remembers for each application. Installing WEN again will'
Write-Host '  pick them up exactly as you left them. Delete the folder by'
Write-Host '  hand if you really want a fresh start.'
Write-Host ''

exit 0
