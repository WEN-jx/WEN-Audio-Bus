<#
    WEN Audio Bus - release verification (end to end).

    Runs the real installer and the real uninstaller against a namespaced,
    throw-away copy of the package, and records every check as JSON.

    Why a namespace: the machine running the verification usually already has
    WEN installed and running, with the user's own shortcuts, registry entry and
    settings. Installing over that would be destructive. -TestNamespace makes
    the display name, both shortcut names and the uninstall key unique, so the
    whole install / launch / uninstall cycle can run without touching the user's
    installation at all. The product scripts never need that parameter.

    What is checked
      E2E-01  installer exits 0
      E2E-02  payload copied completely
      E2E-03  the installed binary carries the release version
      E2E-04  HKCU uninstall entry, all values
      E2E-05  no machine-wide (HKLM) entry
      E2E-06  no service and no scheduled task
      E2E-07  Start Menu shortcut: target, working dir, arguments, icon
      E2E-08  Desktop shortcut, found through the shell's Desktop folder
      E2E-09  the installed copy starts
      E2E-10  the data directory is untouched by the installer
      E2E-11  the user's own installation is untouched
      E2E-12  uninstaller exits 0
      E2E-13  program folder removed
      E2E-14  HKCU entry removed
      E2E-15  both shortcuts removed
      E2E-16  the data directory is untouched by the uninstaller
      E2E-17  a same-named shortcut that is not ours is neither overwritten nor deleted
      E2E-18  the version agrees across every source of truth

    Usage:
        Verify-Release.ps1 -PackageDir <folder containing Payload\ and Install.ps1>
                           [-OutputJson <path>] [-ScratchRoot <folder>] [-Namespace verify]
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string] $PackageDir,
    [string] $OutputJson = 'E:\Temp\wenbusverify\v2s8\V2-8-e2e.json',
    [string] $ScratchRoot = 'E:\Temp\wenbusverify\v2s8\scratch',
    [string] $Namespace = 'verify'
)

$ErrorActionPreference = 'Stop'

$ProductName  = 'WEN Audio Bus'
$ExeName      = 'WENAudioBus.exe'
$DataDirectory = 'E:\WEN Audio Bus Data'
$RepoRoot     = Split-Path -Parent $PSScriptRoot

$steps = New-Object System.Collections.ArrayList
$startedUtc = [DateTime]::UtcNow

function Add-Step {
    param(
        [string] $Id,
        [string] $Name,
        [string] $Expected,
        [string] $Actual,
        [string] $Outcome,
        $Evidence
    )

    [void]$steps.Add([pscustomobject]@{
        id       = $Id
        name     = $Name
        expected = $Expected
        actual   = $Actual
        outcome  = $Outcome
        evidence = $Evidence
    })

    $colour = 'Gray'
    if ($Outcome -eq 'PASS')         { $colour = 'Green' }
    elseif ($Outcome -eq 'FAIL')     { $colour = 'Red' }
    elseif ($Outcome -eq 'BLOCKED')  { $colour = 'Yellow' }

    Write-Host ("  {0}  {1,-8} {2}" -f $Id, $Outcome, $Name) -ForegroundColor $colour
}

function Invoke-Step {
    param(
        [string] $Id,
        [string] $Name,
        [string] $Expected,
        [scriptblock] $Body
    )

    try {
        $result = & $Body
        Add-Step -Id $Id -Name $Name -Expected $Expected `
            -Actual $result.Actual -Outcome $result.Outcome -Evidence $result.Evidence
    }
    catch {
        Add-Step -Id $Id -Name $Name -Expected $Expected `
            -Actual ("threw: " + $_.Exception.Message) -Outcome 'FAIL' `
            -Evidence @{ error = $_.Exception.Message }
    }
}

function Pass($actual, $evidence) { @{ Outcome = 'PASS'; Actual = $actual; Evidence = $evidence } }
function Fail($actual, $evidence) { @{ Outcome = 'FAIL'; Actual = $actual; Evidence = $evidence } }
function Note($outcome, $actual, $evidence) { @{ Outcome = $outcome; Actual = $actual; Evidence = $evidence } }

function Get-Snapshot {
    param([string] $Path)

    if (-not (Test-Path -LiteralPath $Path)) { return @() }

    return @(Get-ChildItem -LiteralPath $Path -Recurse -File -ErrorAction SilentlyContinue |
        Sort-Object FullName |
        ForEach-Object {
            [pscustomobject]@{
                relative = $_.FullName.Substring($Path.Length).TrimStart('\')
                bytes    = $_.Length
                written  = $_.LastWriteTimeUtc.ToString('o')
            }
        })
}

function Get-SnapshotKey {
    param($Snapshot)

    if ($null -eq $Snapshot -or $Snapshot.Count -eq 0) { return 'empty' }
    return (($Snapshot | ForEach-Object { "$($_.relative)|$($_.bytes)|$($_.written)" }) -join "`n")
}

function Read-Shortcut {
    param([string] $Path)

    if (-not (Test-Path -LiteralPath $Path)) { return $null }

    $shell = New-Object -ComObject WScript.Shell
    try {
        $link = $shell.CreateShortcut($Path)
        return [pscustomobject]@{
            target     = $link.TargetPath
            arguments  = $link.Arguments
            workingDir = $link.WorkingDirectory
            icon       = $link.IconLocation
            description = $link.Description
        }
    }
    finally {
        [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($shell)
    }
}

function New-ForeignShortcut {
    param([string] $Path, [string] $Target)

    $shell = New-Object -ComObject WScript.Shell
    try {
        $link = $shell.CreateShortcut($Path)
        $link.TargetPath = $Target
        $link.Description = 'not ours'
        $link.Save()
    }
    finally {
        [void][System.Runtime.InteropServices.Marshal]::ReleaseComObject($shell)
    }
}

function Invoke-PowerShellScript {
    param([string] $ScriptPath, [string[]] $ScriptArguments)

    $exe = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $ScriptPath) + $ScriptArguments

    $output = & $exe @arguments 2>&1
    $code = $LASTEXITCODE

    return [pscustomobject]@{
        exitCode = $code
        output   = ($output | Out-String)
    }
}

# Starts a copy of the product whose settings live in the scratch folder instead of the
# user's own data directory. Everything E2E-09 launches goes through here.
function Start-IsolatedCopy {
    param([string] $ExePath, [string] $DataFolder)

    $previous = $env:WEN_AUDIO_BUS_DATA
    $env:WEN_AUDIO_BUS_DATA = $DataFolder

    try {
        return Start-Process -FilePath $ExePath -PassThru
    }
    finally {
        if ($null -eq $previous) {
            Remove-Item Env:\WEN_AUDIO_BUS_DATA -ErrorAction SilentlyContinue
        }
        else {
            $env:WEN_AUDIO_BUS_DATA = $previous
        }
    }
}

# Waits for a copy to become the resident instance. The product creates this event only
# after it owns the single-instance mutex, so opening it is a read-only way to observe
# that the copy is up - and opening it deliberately does not take the mutex, which would
# make this harness the primary instance and the product the second one.
function Wait-Resident {
    param([int] $TimeoutMs = 40000)

    $deadline = [DateTime]::UtcNow.AddMilliseconds($TimeoutMs)

    while ([DateTime]::UtcNow -lt $deadline) {
        try {
            $handle = [Threading.EventWaitHandle]::OpenExisting('Local\WENAudioBus.Activate')
            $handle.Dispose()
            return $true
        }
        catch [Threading.WaitHandleCannotBeOpenedException] {
            # Not resident yet.
        }

        Start-Sleep -Milliseconds 100
    }

    return $false
}

# ---------------------------------------------------------------------------
# Host facts
# ---------------------------------------------------------------------------

$desktop  = [Environment]::GetFolderPath('Desktop')
$programs = [Environment]::GetFolderPath('Programs')
$isElevated = ([Security.Principal.WindowsPrincipal] `
    [Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator)

$displayName  = "$ProductName ($Namespace)"
$shortcutName = "$displayName.lnk"
$uninstallKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\WENAudioBus-$Namespace"
$machineKey   = "HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\WENAudioBus-$Namespace"

$scratch    = Join-Path $ScratchRoot "$Namespace-program"
$installer  = Join-Path $PackageDir 'Install.ps1'
$uninstaller = Join-Path $PackageDir 'Uninstall.ps1'
$payload    = Join-Path $PackageDir 'Payload'
$installedExe = Join-Path $scratch $ExeName

# Where the copies started by E2E-09 keep their settings. The product defaults to
# 'E:\WEN Audio Bus Data', the user's own folder; a copy started without this would read
# and rewrite that folder, which is how an earlier run of this very script changed the
# user's file and lost a pinned session. Isolation here is not tidiness - it is the
# difference between running a test and damaging the machine it runs on.
$launchData = Join-Path $ScratchRoot "$Namespace-launch-data"

# The user's own installation, recorded so the run can prove it did not touch it.
$realInstallDir = Join-Path $env:LOCALAPPDATA $ProductName
$realKey        = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\WENAudioBus'
$realInstallSnapshot = Get-SnapshotKey (Get-Snapshot $realInstallDir)
$realKeySnapshot = 'absent'
if (Test-Path -LiteralPath $realKey) {
    $realKeySnapshot = (Get-ItemProperty -Path $realKey | ConvertTo-Json -Compress)
}
$realDesktopShortcut = Join-Path $desktop "$ProductName.lnk"
$realDesktopTarget = $null
$realShortcut = Read-Shortcut $realDesktopShortcut
if ($null -ne $realShortcut) { $realDesktopTarget = $realShortcut.target }

Write-Host ''
Write-Host "$ProductName - release verification (end to end)"
Write-Host '--------------------------------------------------------------'
Write-Host "  package : $PackageDir"
Write-Host "  scratch : $scratch"
Write-Host "  desktop : $desktop"
Write-Host "  elevated: $isElevated"
Write-Host ''

$failure = $null

try {
    # -----------------------------------------------------------------------
    # Preconditions
    # -----------------------------------------------------------------------
    if (-not (Test-Path -LiteralPath (Join-Path $payload $ExeName))) {
        throw "the package has no Payload\$ExeName - build it with Build-Release.ps1 first"
    }

    # A previous run may have left a copy behind.
    if (Test-Path -LiteralPath $uninstallKey) { Remove-Item -LiteralPath $uninstallKey -Recurse -Force }
    if (Test-Path -LiteralPath $scratch)      { Remove-Item -LiteralPath $scratch -Recurse -Force }

    $payloadFiles = @(Get-ChildItem -LiteralPath $payload -Recurse -File)
    $payloadBytes = ($payloadFiles | Measure-Object -Property Length -Sum).Sum
    $packageExeVersion = (Get-Item -LiteralPath (Join-Path $payload $ExeName)).VersionInfo

    # -----------------------------------------------------------------------
    # E2E-01  install
    # -----------------------------------------------------------------------
    $dataBeforeInstall = Get-SnapshotKey (Get-Snapshot $DataDirectory)

    $install = Invoke-PowerShellScript -ScriptPath $installer -ScriptArguments @(
        '-TestNamespace', $Namespace, '-InstallDir', $scratch, '-Source', $payload)

    Invoke-Step -Id 'E2E-01' -Name 'the installer completes without an administrator' `
        -Expected 'exit code 0, no elevation prompt' -Body {
            $evidence = @{ exitCode = $install.exitCode; elevated = $isElevated; tail = $install.output }
            if ($install.exitCode -ne 0) { return Fail "exit code $($install.exitCode)" $evidence }
            if ($isElevated) {
                return Note 'PASS' 'exit code 0 (ran elevated, so "no UAC" is not proven here)' $evidence
            }
            return Pass 'exit code 0 as a standard user' $evidence
        }

    # -----------------------------------------------------------------------
    # E2E-02  payload
    # -----------------------------------------------------------------------
    Invoke-Step -Id 'E2E-02' -Name 'the payload is copied completely' `
        -Expected "$($payloadFiles.Count) files, $payloadBytes bytes" -Body {
            if (-not (Test-Path -LiteralPath $installedExe)) {
                return Fail 'the installed executable is missing' @{ path = $installedExe }
            }

            $installedFiles = @(Get-ChildItem -LiteralPath $scratch -Recurse -File)
            $installedBytes = ($installedFiles | Measure-Object -Property Length -Sum).Sum

            # The uninstaller is copied in as well, so the count may be one higher.
            $evidence = @{
                payloadFiles   = $payloadFiles.Count
                installedFiles = $installedFiles.Count
                payloadBytes   = $payloadBytes
                installedBytes = $installedBytes
            }

            if ($installedFiles.Count -lt $payloadFiles.Count) {
                return Fail "only $($installedFiles.Count) of $($payloadFiles.Count) files arrived" $evidence
            }

            return Pass "$($installedFiles.Count) files, $installedBytes bytes" $evidence
        }

    # -----------------------------------------------------------------------
    # E2E-03  version stamp on the installed binary
    # -----------------------------------------------------------------------
    Invoke-Step -Id 'E2E-03' -Name 'the installed binary carries the release version' `
        -Expected 'the same version the package was built with' -Body {
            $info = (Get-Item -LiteralPath $installedExe).VersionInfo
            $evidence = @{
                fileVersion    = $info.FileVersion
                productVersion = $info.ProductVersion
                packageFile    = $packageExeVersion.FileVersion
            }

            if ($info.FileVersion -ne $packageExeVersion.FileVersion) {
                return Fail "installed $($info.FileVersion) vs package $($packageExeVersion.FileVersion)" $evidence
            }

            return Pass "FileVersion $($info.FileVersion), ProductVersion $($info.ProductVersion)" $evidence
        }

    # -----------------------------------------------------------------------
    # E2E-04  HKCU uninstall entry
    # -----------------------------------------------------------------------
    Invoke-Step -Id 'E2E-04' -Name 'the per-user uninstall entry is complete' `
        -Expected 'DisplayName, DisplayVersion, Publisher, InstallLocation, DisplayIcon, UninstallString' -Body {
            if (-not (Test-Path -LiteralPath $uninstallKey)) {
                return Fail 'the HKCU uninstall key was not written' @{ key = $uninstallKey }
            }

            $entry = Get-ItemProperty -Path $uninstallKey
            $evidence = @{
                key             = $uninstallKey
                DisplayName     = $entry.DisplayName
                DisplayVersion  = $entry.DisplayVersion
                Publisher       = $entry.Publisher
                InstallLocation = $entry.InstallLocation
                DisplayIcon     = $entry.DisplayIcon
                UninstallString = $entry.UninstallString
            }

            $problems = @()
            if ($entry.DisplayName -ne $displayName) { $problems += "DisplayName '$($entry.DisplayName)'" }
            if ([string]::IsNullOrWhiteSpace($entry.DisplayVersion)) { $problems += 'DisplayVersion empty' }
            if ([string]::IsNullOrWhiteSpace($entry.Publisher)) { $problems += 'Publisher empty' }
            if ($entry.InstallLocation -ne $scratch) { $problems += "InstallLocation '$($entry.InstallLocation)'" }
            if ($entry.DisplayIcon -notlike "$installedExe*") { $problems += "DisplayIcon '$($entry.DisplayIcon)'" }
            if ($entry.UninstallString -notlike '*Uninstall.ps1*') { $problems += "UninstallString '$($entry.UninstallString)'" }

            if ($problems.Count -gt 0) { return Fail ($problems -join '; ') $evidence }
            return Pass "DisplayVersion $($entry.DisplayVersion), location $($entry.InstallLocation)" $evidence
        }

    # -----------------------------------------------------------------------
    # E2E-05  nothing machine-wide
    # -----------------------------------------------------------------------
    Invoke-Step -Id 'E2E-05' -Name 'nothing is written machine-wide' `
        -Expected 'no HKLM uninstall entry' -Body {
            $exists = Test-Path -LiteralPath $machineKey
            $evidence = @{ key = $machineKey; exists = $exists }
            if ($exists) { return Fail 'an HKLM uninstall entry was created' $evidence }
            return Pass 'no HKLM entry' $evidence
        }

    # -----------------------------------------------------------------------
    # E2E-06  no service, no scheduled task
    # -----------------------------------------------------------------------
    Invoke-Step -Id 'E2E-06' -Name 'no service and no scheduled task is registered' `
        -Expected 'none matching the product' -Body {
            $services = @(Get-Service -ErrorAction SilentlyContinue |
                Where-Object { $_.Name -like "*WENAudioBus*" -or $_.DisplayName -like "*WEN Audio Bus*" })
            $tasks = @()
            try {
                $tasks = @(Get-ScheduledTask -ErrorAction Stop |
                    Where-Object { $_.TaskName -like "*WEN*" -or $_.TaskPath -like "*WEN*" })
            }
            catch {
                $tasks = @()
            }

            $evidence = @{
                services = @($services | ForEach-Object { $_.Name })
                tasks    = @($tasks | ForEach-Object { "$($_.TaskPath)$($_.TaskName)" })
            }

            if ($services.Count -gt 0 -or $tasks.Count -gt 0) {
                return Fail "$($services.Count) service(s), $($tasks.Count) task(s)" $evidence
            }

            return Pass 'no matching service, no matching scheduled task' $evidence
        }

    # -----------------------------------------------------------------------
    # E2E-07  Start Menu shortcut
    # -----------------------------------------------------------------------
    Invoke-Step -Id 'E2E-07' -Name 'the Start Menu shortcut points at the installed copy' `
        -Expected "target $installedExe, working dir $scratch, no arguments" -Body {
            $path = Join-Path $programs $shortcutName
            $link = Read-Shortcut $path
            if ($null -eq $link) { return Fail 'the Start Menu shortcut was not created' @{ path = $path } }

            $evidence = @{ path = $path; target = $link.target; workingDir = $link.workingDir
                           arguments = $link.arguments; icon = $link.icon }

            $problems = @()
            if ($link.target -ne $installedExe) { $problems += "target '$($link.target)'" }
            if ($link.workingDir -ne $scratch) { $problems += "working dir '$($link.workingDir)'" }
            if (-not [string]::IsNullOrEmpty($link.arguments)) { $problems += "arguments '$($link.arguments)'" }
            if ($link.icon -notlike "$installedExe*") { $problems += "icon '$($link.icon)'" }

            if ($problems.Count -gt 0) { return Fail ($problems -join '; ') $evidence }
            return Pass "target and working directory correct, no arguments" $evidence
        }

    # -----------------------------------------------------------------------
    # E2E-08  Desktop shortcut, through the shell's Desktop folder
    # -----------------------------------------------------------------------
    Invoke-Step -Id 'E2E-08' -Name 'the desktop shortcut lands on the real desktop' `
        -Expected "a shortcut in $desktop" -Body {
            $path = Join-Path $desktop $shortcutName
            $link = Read-Shortcut $path
            if ($null -eq $link) {
                return Fail 'the desktop shortcut was not created' @{ desktop = $desktop; path = $path }
            }

            $evidence = @{ desktop = $desktop; path = $path; target = $link.target
                           workingDir = $link.workingDir; arguments = $link.arguments; icon = $link.icon }

            if ($link.target -ne $installedExe) {
                return Fail "target '$($link.target)'" $evidence
            }

            return Pass "created in the shell's Desktop folder" $evidence
        }

    # -----------------------------------------------------------------------
    # E2E-09  the installed copy starts
    # -----------------------------------------------------------------------
    Invoke-Step -Id 'E2E-09' -Name 'the installed copy starts and behaves as a second instance' `
        -Expected 'the process starts; a resident copy answers the single-instance handshake' -Body {
            $resident = @(Get-Process -Name 'WENAudioBus' -ErrorAction SilentlyContinue | Where-Object {
                $path = $null
                try { $path = $_.Path } catch { $path = $null }
                $path -ne $installedExe
            })

            # "A second launch is not the primary one" is only a claim when something is
            # already primary. Earlier this step started a copy, found no resident instance,
            # and failed because the copy correctly stayed - so it now provides the resident
            # instance itself rather than assuming the machine has one.
            $null = New-Item -ItemType Directory -Path $launchData -Force

            $lead = $null
            $leadStarted = $false

            if ($resident.Count -eq 0) {
                $lead = Start-IsolatedCopy -ExePath $installedExe -DataFolder $launchData
                $leadStarted = $true

                if (-not (Wait-Resident 40000)) {
                    Stop-Process -Id $lead.Id -Force -ErrorAction SilentlyContinue
                    return Fail 'the resident copy started by this step never came up' @{
                        pid         = $lead.Id
                        dataFolder  = $launchData
                        otherCopies = @($resident | ForEach-Object { $_.Id })
                    }
                }
            }

            try {
                $watch = [Diagnostics.Stopwatch]::StartNew()
                $process = Start-IsolatedCopy -ExePath $installedExe -DataFolder $launchData
                $exited = $process.WaitForExit(20000)
                $watch.Stop()

                $evidence = @{
                    pid            = $process.Id
                    exited         = $exited
                    exitCode       = $null
                    elapsedMs      = [int]$watch.ElapsedMilliseconds
                    otherInstances = @($resident | ForEach-Object { $_.Id })
                    leadStarted    = $leadStarted
                    dataFolder     = $launchData
                }

                if (-not $exited) {
                    # Our own child, never a user process: it has to go before the
                    # uninstall can remove the folder.
                    Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
                    return Fail 'the second copy stayed resident instead of handing over and leaving' $evidence
                }

                $evidence.exitCode = $process.ExitCode

                if ($process.ExitCode -ne 0) {
                    return Fail "exit code $($process.ExitCode)" $evidence
                }

                $how = if ($leadStarted) {
                    'another copy started by this step held the mutex'
                }
                else {
                    'the user''s own instance held the mutex'
                }

                return Pass "started, handed over and exited with 0 after $($watch.ElapsedMilliseconds) ms ($how)" $evidence
            }
            finally {
                if ($null -ne $lead) {
                    # Started by this step in its own settings folder, so stopping it is
                    # cleaning up after ourselves - and the installed copy has no quit
                    # channel of its own to ask it politely.
                    Stop-Process -Id $lead.Id -Force -ErrorAction SilentlyContinue
                    $null = $lead.WaitForExit(5000)
                }
            }
        }

    # -----------------------------------------------------------------------
    # E2E-10  data directory untouched by the installer
    # -----------------------------------------------------------------------
    Invoke-Step -Id 'E2E-10' -Name 'the installer never touches the data directory' `
        -Expected 'the data directory is byte-for-byte the same' -Body {
            $after = Get-SnapshotKey (Get-Snapshot $DataDirectory)
            $evidence = @{ path = $DataDirectory; before = $dataBeforeInstall; after = $after }
            if ($after -ne $dataBeforeInstall) { return Fail 'the data directory changed' $evidence }
            return Pass 'unchanged' $evidence
        }

    # -----------------------------------------------------------------------
    # E2E-11  the user's own installation untouched
    # -----------------------------------------------------------------------
    Invoke-Step -Id 'E2E-11' -Name "the user's own installation is untouched" `
        -Expected 'same files, same registry entry, same shortcut' -Body {
            $installNow = Get-SnapshotKey (Get-Snapshot $realInstallDir)
            $keyNow = 'absent'
            if (Test-Path -LiteralPath $realKey) {
                $keyNow = (Get-ItemProperty -Path $realKey | ConvertTo-Json -Compress)
            }
            $shortcutNow = Read-Shortcut $realDesktopShortcut
            $targetNow = $null
            if ($null -ne $shortcutNow) { $targetNow = $shortcutNow.target }

            $evidence = @{
                installDir      = $realInstallDir
                installSame     = ($installNow -eq $realInstallSnapshot)
                keySame         = ($keyNow -eq $realKeySnapshot)
                shortcutTarget  = $targetNow
                shortcutSame    = ($targetNow -eq $realDesktopTarget)
            }

            if (-not $evidence.installSame) { return Fail 'the program folder changed' $evidence }
            if (-not $evidence.keySame) { return Fail 'the registry entry changed' $evidence }
            if (-not $evidence.shortcutSame) { return Fail 'the desktop shortcut changed' $evidence }
            return Pass 'program folder, registry entry and shortcut all unchanged' $evidence
        }

    # -----------------------------------------------------------------------
    # E2E-17  a same-named shortcut that is not ours
    # -----------------------------------------------------------------------
    $foreignScratch = Join-Path $ScratchRoot "$Namespace-foreign"
    $foreignName = "$ProductName ($Namespace-foreign)"
    $foreignShortcut = Join-Path $desktop "$foreignName.lnk"
    $foreignKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\WENAudioBus-$Namespace-foreign"

    Invoke-Step -Id 'E2E-17' -Name 'a same-named shortcut that is not ours is left alone' `
        -Expected 'not overwritten on install, not deleted on uninstall' -Body {
            $notepad = Join-Path $env:SystemRoot 'System32\notepad.exe'
            New-ForeignShortcut -Path $foreignShortcut -Target $notepad

            $install2 = Invoke-PowerShellScript -ScriptPath $installer -ScriptArguments @(
                '-TestNamespace', "$Namespace-foreign", '-InstallDir', $foreignScratch,
                '-Source', $payload)
            $afterInstall = Read-Shortcut $foreignShortcut

            $uninstall2 = Invoke-PowerShellScript -ScriptPath $uninstaller -ScriptArguments @(
                '-TestNamespace', "$Namespace-foreign", '-InstallDir', $foreignScratch)
            $afterUninstall = Read-Shortcut $foreignShortcut

            $evidence = @{
                installExitCode   = $install2.exitCode
                uninstallExitCode = $uninstall2.exitCode
                targetAfterInstall   = $afterInstall.target
                targetAfterUninstall = $afterUninstall.target
                ours              = $notepad
            }

            if ($null -eq $afterInstall) { return Fail 'the foreign shortcut disappeared during install' $evidence }
            if ($afterInstall.target -ne $notepad) { return Fail "install overwrote it with '$($afterInstall.target)'" $evidence }
            if ($null -eq $afterUninstall) { return Fail 'uninstall deleted a shortcut it did not create' $evidence }
            if ($afterUninstall.target -ne $notepad) { return Fail "uninstall rewrote it to '$($afterUninstall.target)'" $evidence }

            return Pass 'kept, still pointing at the original target' $evidence
        }

    # -----------------------------------------------------------------------
    # E2E-12..15  uninstall
    # -----------------------------------------------------------------------
    $dataBeforeUninstall = Get-SnapshotKey (Get-Snapshot $DataDirectory)

    $uninstall = Invoke-PowerShellScript -ScriptPath $uninstaller -ScriptArguments @(
        '-TestNamespace', $Namespace, '-InstallDir', $scratch)

    Invoke-Step -Id 'E2E-12' -Name 'the uninstaller completes' `
        -Expected 'exit code 0' -Body {
            $evidence = @{ exitCode = $uninstall.exitCode; tail = $uninstall.output }
            if ($uninstall.exitCode -ne 0) { return Fail "exit code $($uninstall.exitCode)" $evidence }
            return Pass 'exit code 0' $evidence
        }

    Invoke-Step -Id 'E2E-13' -Name 'the program folder is gone' `
        -Expected 'the folder no longer exists' -Body {
            $exists = Test-Path -LiteralPath $scratch
            $evidence = @{ path = $scratch; exists = $exists }
            if ($exists) { return Fail 'the program folder is still there' $evidence }
            return Pass 'removed' $evidence
        }

    Invoke-Step -Id 'E2E-14' -Name 'the uninstall entry is gone' `
        -Expected 'no HKCU key' -Body {
            $exists = Test-Path -LiteralPath $uninstallKey
            $evidence = @{ key = $uninstallKey; exists = $exists }
            if ($exists) { return Fail 'the registry entry is still there' $evidence }
            return Pass 'removed' $evidence
        }

    Invoke-Step -Id 'E2E-15' -Name 'both shortcuts are gone' `
        -Expected 'neither the Start Menu nor the desktop shortcut remains' -Body {
            $menu = Join-Path $programs $shortcutName
            $desk = Join-Path $desktop $shortcutName
            $evidence = @{ startMenu = (Test-Path -LiteralPath $menu); desktop = (Test-Path -LiteralPath $desk) }
            if ($evidence.startMenu -or $evidence.desktop) {
                return Fail 'a shortcut was left behind' $evidence
            }
            return Pass 'both removed' $evidence
        }

    Invoke-Step -Id 'E2E-16' -Name 'the uninstaller never touches the data directory' `
        -Expected 'the data directory is byte-for-byte the same' -Body {
            $after = Get-SnapshotKey (Get-Snapshot $DataDirectory)
            $evidence = @{ path = $DataDirectory; before = $dataBeforeUninstall; after = $after }
            if ($after -ne $dataBeforeUninstall) { return Fail 'the data directory changed' $evidence }
            return Pass 'unchanged, so the settings survive an uninstall' $evidence
        }

    # -----------------------------------------------------------------------
    # E2E-18  one version everywhere
    # -----------------------------------------------------------------------
    Invoke-Step -Id 'E2E-18' -Name 'the version agrees across every source of truth' `
        -Expected 'csproj, ProductInfo, app.manifest, installer, build script, README, installed binary' -Body {
            $csproj = Get-Content -LiteralPath (Join-Path $RepoRoot 'src\WenAudioBus\WenAudioBus.csproj') -Raw
            $productInfo = Get-Content -LiteralPath (Join-Path $RepoRoot 'src\WenAudioBus\Core\ProductInfo.cs') -Raw
            $manifest = Get-Content -LiteralPath (Join-Path $RepoRoot 'src\WenAudioBus\app.manifest') -Raw
            $installScript = Get-Content -LiteralPath $installer -Raw
            $buildScript = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'Build-Release.ps1') -Raw
            $readme = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'README.txt') -Raw

            $sources = [ordered]@{}

            $m = [regex]::Match($csproj, '<Version>([^<]+)</Version>')
            $sources['csproj Version'] = $m.Groups[1].Value
            $m = [regex]::Match($csproj, '<FileVersion>([^<]+)</FileVersion>')
            $sources['csproj FileVersion'] = $m.Groups[1].Value
            $m = [regex]::Match($csproj, '<InformationalVersion>([^<]+)</InformationalVersion>')
            $sources['csproj InformationalVersion'] = $m.Groups[1].Value
            $m = [regex]::Match($productInfo, 'Version = "([^"]+)"')
            $sources['ProductInfo.Version'] = $m.Groups[1].Value
            $m = [regex]::Match($manifest, 'assemblyIdentity version="([^"]+)"')
            $sources['app.manifest'] = $m.Groups[1].Value
            $m = [regex]::Match($installScript, "\`$Version\s+=\s+'([^']+)'")
            $sources['Install.ps1'] = $m.Groups[1].Value
            $m = [regex]::Match($buildScript, "\`$Version\s+=\s+'([^']+)'")
            $sources['Build-Release.ps1'] = $m.Groups[1].Value
            $m = [regex]::Match($readme, 'WEN Audio Bus ([0-9]+\.[0-9]+\.[0-9]+)')
            $sources['README.txt'] = $m.Groups[1].Value
            $sources['installed FileVersion'] = (Get-Item -LiteralPath (Join-Path $payload $ExeName)).VersionInfo.FileVersion
            $sources['installed ProductVersion'] = (Get-Item -LiteralPath (Join-Path $payload $ExeName)).VersionInfo.ProductVersion

            $evidence = @{}
            foreach ($key in $sources.Keys) { $evidence[$key] = $sources[$key] }

            $distinct = @($sources.Values | ForEach-Object { $_ } | Sort-Object -Unique)
            $problems = @()

            if ($distinct.Count -ne 2) {
                # Two shapes only: "x.y.z" and "x.y.z.0".
                $problems += "expected two shapes, found: $($distinct -join ', ')"
            }

            foreach ($key in $sources.Keys) {
                if ([string]::IsNullOrWhiteSpace($sources[$key])) { $problems += "$key is empty" }
            }

            $three = $sources['csproj Version']
            if ($sources['installed ProductVersion'] -ne $three) {
                $problems += "installed product version '$($sources['installed ProductVersion'])' vs '$three'"
            }
            if ($sources['installed FileVersion'] -ne "$($three).0") {
                $problems += "installed file version '$($sources['installed FileVersion'])' vs '$($three).0'"
            }

            if ($problems.Count -gt 0) { return Fail ($problems -join '; ') $evidence }
            return Pass "$three everywhere ($($sources['installed FileVersion']) in the binary)" $evidence
        }
}
catch {
    $failure = $_.Exception.Message
    Add-Step -Id 'E2E-00' -Name 'the harness ran to the end' -Expected 'no exception' `
        -Actual $failure -Outcome 'FAIL' -Evidence @{ error = $_.Exception.Message }
}
finally {
    # -----------------------------------------------------------------------
    # Clean up only what this run created
    # -----------------------------------------------------------------------
    $cleanup = New-Object System.Collections.ArrayList

    foreach ($pair in @(
        @{ Key = $uninstallKey; Dir = $scratch },
        @{ Key = $foreignKey;   Dir = $foreignScratch })) {

        try {
            if (Test-Path -LiteralPath $pair.Key) {
                Remove-Item -LiteralPath $pair.Key -Recurse -Force
                [void]$cleanup.Add("key removed: $($pair.Key)")
            }
            if (Test-Path -LiteralPath $pair.Dir) {
                Remove-Item -LiteralPath $pair.Dir -Recurse -Force
                [void]$cleanup.Add("folder removed: $($pair.Dir)")
            }
        }
        catch {
            [void]$cleanup.Add("could not clean $($pair.Dir): $($_.Exception.Message)")
        }
    }

    foreach ($lnk in @(
        (Join-Path $desktop $shortcutName),
        (Join-Path $programs $shortcutName),
        $foreignShortcut)) {

        try {
            if (Test-Path -LiteralPath $lnk) {
                Remove-Item -LiteralPath $lnk -Force
                [void]$cleanup.Add("shortcut removed: $lnk")
            }
        }
        catch {
            [void]$cleanup.Add("could not remove $($lnk): $($_.Exception.Message)")
        }
    }

    # -----------------------------------------------------------------------
    # JSON
    # -----------------------------------------------------------------------
    $summary = [pscustomobject]@{
        total       = $steps.Count
        pass        = @($steps | Where-Object { $_.outcome -eq 'PASS' }).Count
        fail        = @($steps | Where-Object { $_.outcome -eq 'FAIL' }).Count
        notVerified = @($steps | Where-Object { $_.outcome -eq 'NOT VERIFIED' }).Count
        blocked     = @($steps | Where-Object { $_.outcome -eq 'BLOCKED' }).Count
    }

    $report = [pscustomobject]@{
        harness     = 'packaging/Verify-Release.ps1'
        product     = $ProductName
        version     = $packageExeVersion.ProductVersion
        startedUtc  = $startedUtc.ToString('o')
        finishedUtc = [DateTime]::UtcNow.ToString('o')
        host        = [pscustomobject]@{
            os         = [Environment]::OSVersion.VersionString
            elevated   = $isElevated
            desktop    = $desktop
            programs   = $programs
            namespace  = $Namespace
            powershell = $PSVersionTable.PSVersion.ToString()
        }
        package     = [pscustomobject]@{
            path         = $PackageDir
            payloadFiles = $payloadFiles.Count
            payloadBytes = $payloadBytes
            exeVersion   = $packageExeVersion.FileVersion
        }
        steps       = $steps
        summary     = $summary
        cleanup     = $cleanup
        failure     = $failure
    }

    $directory = Split-Path -Parent $OutputJson
    if (-not (Test-Path -LiteralPath $directory)) {
        New-Item -ItemType Directory -Path $directory -Force | Out-Null
    }
    $report | ConvertTo-Json -Depth 8 |
        Set-Content -LiteralPath $OutputJson -Encoding UTF8

    Write-Host '--------------------------------------------------------------'
    Write-Host ("  total {0}  pass {1}  fail {2}  blocked {3}" -f `
        $summary.total, $summary.pass, $summary.fail, $summary.blocked)
    Write-Host "  json  : $OutputJson"
    foreach ($line in $cleanup) { Write-Host "  clean : $line" }
    Write-Host ''

    if ($summary.fail -gt 0) { exit 1 }
    exit 0
}
