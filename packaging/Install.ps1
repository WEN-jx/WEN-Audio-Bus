<#
    WEN Audio Bus - per-user installer.

    Design constraints (V1 delivery spec, section 4.2):
      * installs into %LOCALAPPDATA%\WEN Audio Bus - never into Program Files
      * needs no administrator rights and never elevates
      * writes no HKLM value; the uninstall entry lives under HKCU
      * creates a Start Menu shortcut and a desktop shortcut, both in the
        current user's profile only; the desktop folder is asked of the shell
        rather than assumed, so a redirected desktop still works
      * installs no driver, no service and no scheduled task
      * never touches the user's settings or snapshot data
      * copies an explicit, auditable payload and nothing else

    Usage:
        Install.ps1 [-Source <payload folder>] [-InstallDir <folder>] [-NoShortcut] [-Launch]

        Install.ps1 -TestNamespace verify -InstallDir <scratch folder>
            Installs a throw-away copy under a namespaced display name,
            shortcut name and uninstall key so the release verification can
            exercise the real installer without touching the user's own
            installation. Never needed by an end user.
#>
[CmdletBinding()]
param(
    [string] $Source,
    [string] $InstallDir,
    [string] $TestNamespace,
    [switch] $NoShortcut,
    [switch] $Launch
)

$ErrorActionPreference = 'Stop'

$ProductName   = 'WEN Audio Bus'
$ExeName       = 'WENAudioBus.exe'
$UninstallName = 'Uninstall.ps1'
$Version       = '3.0.18'
$Publisher     = 'WEN'
# The product keeps its settings in a fixed directory of its own. Setup and
# removal must never read, move or delete it.
$DataDirectory = 'E:\WEN Audio Bus Data'
$UninstallKeyBase = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\WENAudioBus'

# Every identity the installer writes - the name in Apps & features, both
# shortcut names and the registry key - comes from these three values. They are
# the plain product identity unless the release verification asked for an
# isolated namespace.
$DisplayName  = $ProductName
$ShortcutName = $ProductName
$UninstallKey = $UninstallKeyBase
if (-not [string]::IsNullOrWhiteSpace($TestNamespace)) {
    if ($TestNamespace -notmatch '^[A-Za-z0-9-]{1,24}$') {
        Write-Host "ERROR: -TestNamespace must match [A-Za-z0-9-]{1,24}." -ForegroundColor Red
        exit 1
    }
    $DisplayName  = "$ProductName ($TestNamespace)"
    $ShortcutName = $DisplayName
    $UninstallKey = "$UninstallKeyBase-$TestNamespace"
}

function Write-Step($text) { Write-Host "  $text" }

Write-Host ''
Write-Host "$ProductName $Version - installer"
Write-Host '--------------------------------------------------------------'

# ---- 1. Resolve the payload ------------------------------------------------
if ([string]::IsNullOrWhiteSpace($Source)) {
    $Source = Join-Path $PSScriptRoot 'Payload'
}
$Source = [System.IO.Path]::GetFullPath($Source)
$sourceExe = Join-Path $Source $ExeName

Write-Step "payload:  $Source"
if (-not (Test-Path -LiteralPath $sourceExe)) {
    Write-Host ''
    Write-Host "ERROR: $ExeName was not found in the payload folder." -ForegroundColor Red
    Write-Host '       Run this script from an unpacked release package.' -ForegroundColor Red
    exit 1
}

# ---- 1b. Resolve the version being installed -------------------------------
# Apps & features has to describe what is actually on disk, so the version is
# read from the payload rather than assumed. $Version is the version this
# package was built for; it is used only when the payload carries no version
# resource at all, and it is what a freshly built release package always agrees
# with (both are 3.0.18 for the V3 release).
$installedVersion = $Version
$payloadFileVersion = (Get-Item -LiteralPath $sourceExe).VersionInfo.FileVersion
if (-not [string]::IsNullOrWhiteSpace($payloadFileVersion)) {
    $parts = $payloadFileVersion.Split('.')
    if ($parts.Length -eq 4 -and $parts[3] -eq '0') {
        $payloadFileVersion = ($parts[0..2] -join '.')
    }
    $installedVersion = $payloadFileVersion
}

# ---- 2. Resolve the install directory --------------------------------------
if ([string]::IsNullOrWhiteSpace($InstallDir)) {
    $InstallDir = Join-Path $env:LOCALAPPDATA $ProductName
}
$InstallDir = [System.IO.Path]::GetFullPath($InstallDir)

# Refuse to install into a privileged location: the whole point is that this
# needs no administrator rights.
$forbidden = @($env:ProgramFiles, ${env:ProgramFiles(x86)}, $env:ProgramData, $env:SystemRoot) |
    Where-Object { $_ -and $_ -ne '' } |
    ForEach-Object { $_.TrimEnd('\') }
foreach ($root in $forbidden) {
    if ($InstallDir.StartsWith($root, [System.StringComparison]::OrdinalIgnoreCase)) {
        Write-Host ''
        Write-Host "ERROR: refusing to install into a system location: $InstallDir" -ForegroundColor Red
        Write-Host '       This is a per-user installer.' -ForegroundColor Red
        exit 1
    }
}
Write-Step "install:  $InstallDir"

# ---- 3. Refuse to replace a running copy -----------------------------------
# Only a copy running *from the folder this install would overwrite* blocks it:
# that is the file that is locked. A copy running from another folder is a
# different installation and must not stop this one. When the path of a process
# cannot be read - it belongs to another user - the answer is still no, because
# we cannot prove that the file we are about to replace is free.
$targetExe = Join-Path $InstallDir $ExeName
$blocking = @()
foreach ($process in @(Get-Process -Name 'WENAudioBus' -ErrorAction SilentlyContinue)) {
    $processPath = $null
    try { $processPath = $process.Path } catch { $processPath = $null }

    if ([string]::IsNullOrWhiteSpace($processPath)) {
        $blocking += "$($process.Id) (path not readable)"
    }
    elseif ($processPath.Equals($targetExe, [System.StringComparison]::OrdinalIgnoreCase)) {
        $blocking += "$($process.Id) ($processPath)"
    }
}
if ($blocking.Count -gt 0) {
    Write-Host ''
    Write-Host "ERROR: WEN Audio Bus is running from the folder this install would replace." -ForegroundColor Red
    Write-Host "       $targetExe" -ForegroundColor Red
    Write-Host "       Process: $($blocking -join ', ')" -ForegroundColor Red
    Write-Host '       Please exit it from its tray icon and run this again.' -ForegroundColor Red
    exit 2
}

# ---- 4. Copy the payload ---------------------------------------------------
New-Item -ItemType Directory -Path $InstallDir -Force | Out-Null
Copy-Item -Path (Join-Path $Source '*') -Destination $InstallDir -Recurse -Force

# The uninstaller has to live next to the product so the HKCU entry can point
# at it without depending on the original package.
$uninstallSource = Join-Path $PSScriptRoot $UninstallName
if (Test-Path -LiteralPath $uninstallSource) {
    Copy-Item -LiteralPath $uninstallSource -Destination (Join-Path $InstallDir $UninstallName) -Force
}

$installedExe = Join-Path $InstallDir $ExeName
if (-not (Test-Path -LiteralPath $installedExe)) {
    Write-Host ''
    Write-Host 'ERROR: the payload copy did not produce the executable.' -ForegroundColor Red
    exit 1
}
Write-Step "copied $((Get-ChildItem -LiteralPath $InstallDir -Recurse -File | Measure-Object).Count) files"

# ---- 5. Per-user uninstall entry (HKCU only) -------------------------------
# Written before the shortcut so that a shell problem can never leave the
# product installed but unregistered in Apps & features.
New-Item -Path $UninstallKey -Force | Out-Null
Set-ItemProperty -Path $UninstallKey -Name 'DisplayName'     -Value $DisplayName
Set-ItemProperty -Path $UninstallKey -Name 'DisplayVersion'  -Value $installedVersion
Set-ItemProperty -Path $UninstallKey -Name 'Publisher'       -Value $Publisher
Set-ItemProperty -Path $UninstallKey -Name 'InstallLocation' -Value $InstallDir
Set-ItemProperty -Path $UninstallKey -Name 'DisplayIcon'     -Value "$installedExe,0"
Set-ItemProperty -Path $UninstallKey -Name 'UninstallString' -Value "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$(Join-Path $InstallDir $UninstallName)`""
Set-ItemProperty -Path $UninstallKey -Name 'NoModify'        -Value 1 -Type DWord
Set-ItemProperty -Path $UninstallKey -Name 'NoRepair'        -Value 1 -Type DWord
Write-Step "registry: $UninstallKey (HKCU)"

# ---- 6. Start Menu shortcut (current user only, best effort) ---------------
# The shortcut is a convenience. On a machine where the shell or the search
# indexer is holding the existing .lnk open, rewriting it is denied; that must
# never abort an otherwise complete installation, so the failure is reported
# and the install still succeeds. The program folder and the uninstall entry
# are already in place at this point.
$shortcutPath = $null
$shortcutOk = $true
if (-not $NoShortcut) {
    $programs = [Environment]::GetFolderPath('Programs')
    if (-not [string]::IsNullOrWhiteSpace($programs)) {
        $shortcutPath = Join-Path $programs "$ShortcutName.lnk"
        try {
            $shell = New-Object -ComObject WScript.Shell
            try {
                $shortcut = $shell.CreateShortcut($shortcutPath)
                $shortcut.TargetPath = $installedExe
                $shortcut.WorkingDirectory = $InstallDir
                $shortcut.IconLocation = "$installedExe,0"
                $shortcut.Description = $DisplayName
                $shortcut.Save()
            }
            finally {
                [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($shell)
            }
            Write-Step "shortcut: $shortcutPath"
        }
        catch {
            $shortcutOk = $false
            Write-Host ''
            Write-Host "  WARNING: the Start Menu shortcut could not be written." -ForegroundColor Yellow
            Write-Host "           $shortcutPath" -ForegroundColor Yellow
            Write-Host "           $($_.Exception.Message)" -ForegroundColor Yellow
            Write-Host '           Everything else is installed. You can start WEN from' -ForegroundColor Yellow
            Write-Host "           $installedExe" -ForegroundColor Yellow
            Write-Host '           or create the shortcut yourself later.' -ForegroundColor Yellow
        }
    }
}

# ---- 7. Desktop shortcut (current user only, best effort) -------------------
# This is the shortcut people actually reach for, so it is created as well, with
# the same properties as the Start Menu one: the installed executable as target,
# no launch arguments, the install folder as working directory and the product's
# own icon.
#
# Two rules keep it safe:
#   * the desktop folder is asked of the shell, never assumed to be
#     %USERPROFILE%\Desktop. On a machine whose desktop is redirected that path
#     is not the desktop at all, and the shortcut would be invisible to the user.
#   * an existing shortcut under the same name is only rewritten when it already
#     belongs to this product. Anything else the user keeps on the desktop is
#     left exactly as it is.
$desktopShortcutPath = $null
$desktopShortcutOk = $true
if (-not $NoShortcut) {
    $desktop = [Environment]::GetFolderPath('Desktop')
    if (-not [string]::IsNullOrWhiteSpace($desktop)) {
        $desktopShortcutPath = Join-Path $desktop "$ShortcutName.lnk"

        $belongsToProduct = $true
        if (Test-Path -LiteralPath $desktopShortcutPath) {
            $existingTarget = ''
            try {
                $probe = New-Object -ComObject WScript.Shell
                try {
                    $existingTarget = $probe.CreateShortcut($desktopShortcutPath).TargetPath
                }
                finally {
                    [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($probe)
                }
            }
            catch {
                $existingTarget = ''
            }

            $belongsToProduct = $false
            if (-not [string]::IsNullOrWhiteSpace($existingTarget)) {
                $existingLeaf = Split-Path -Leaf $existingTarget
                $belongsToProduct =
                    $existingLeaf.Equals($ExeName, [System.StringComparison]::OrdinalIgnoreCase) -or
                    $existingTarget.StartsWith($InstallDir, [System.StringComparison]::OrdinalIgnoreCase)
            }
        }

        if (-not $belongsToProduct) {
            $desktopShortcutOk = $false
            Write-Host ''
            Write-Host '  NOTE: a shortcut with this name is already on the desktop and' -ForegroundColor Yellow
            Write-Host "        it does not belong to $DisplayName, so it was left alone:" -ForegroundColor Yellow
            Write-Host "        $desktopShortcutPath" -ForegroundColor Yellow
        }
        else {
            try {
                $shell = New-Object -ComObject WScript.Shell
                try {
                    $shortcut = $shell.CreateShortcut($desktopShortcutPath)
                    $shortcut.TargetPath = $installedExe
                    $shortcut.Arguments = ''
                    $shortcut.WorkingDirectory = $InstallDir
                    $shortcut.IconLocation = "$installedExe,0"
                    $shortcut.Description = $DisplayName
                    $shortcut.Save()
                }
                finally {
                    [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($shell)
                }
                Write-Step "desktop:  $desktopShortcutPath"
            }
            catch {
                $desktopShortcutOk = $false
                Write-Host ''
                Write-Host '  WARNING: the desktop shortcut could not be written.' -ForegroundColor Yellow
                Write-Host "           $desktopShortcutPath" -ForegroundColor Yellow
                Write-Host "           $($_.Exception.Message)" -ForegroundColor Yellow
                Write-Host '           Everything else is installed. You can start WEN from' -ForegroundColor Yellow
                Write-Host "           $installedExe" -ForegroundColor Yellow
                Write-Host '           or create the shortcut yourself later.' -ForegroundColor Yellow
            }
        }
    }
}

# ---- 8. Done ---------------------------------------------------------------
Write-Host '--------------------------------------------------------------'
Write-Host "$DisplayName $installedVersion installed." -ForegroundColor Green
Write-Host ''
Write-Host "  Program:      $installedExe"
Write-Host "  Settings:     $DataDirectory"
Write-Host "  Start menu:   $(if ($shortcutOk -and $shortcutPath) { $shortcutPath } else { 'not created' })"
Write-Host "  Desktop:      $(if ($desktopShortcutOk -and $desktopShortcutPath) { $desktopShortcutPath } else { 'not created' })"
Write-Host ''
Write-Host '  Your settings and snapshots are never touched by setup.'
Write-Host '  WEN starts quietly in the notification area; click its tray'
Write-Host '  icon to open the panel.'
Write-Host ''

if ($Launch) {
    Start-Process -FilePath $installedExe | Out-Null
    Write-Host 'Launched.'
}

exit 0
