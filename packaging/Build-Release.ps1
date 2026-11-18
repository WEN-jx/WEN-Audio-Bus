<#
    WEN Audio Bus - release builder.

    Produces the complete V3 delivery folder:

        <OutputRoot>\WEN-Audio-Bus-3.0.30-Setup\
            Install.cmd / Install.ps1
            Uninstall.cmd / Uninstall.ps1
            Payload\            (self-contained win-x64 program files)
            README.txt
            *.md                (release notes, user guide, limits, device guide)
            BUILD-INFO.txt      (version, commit, hashes)
            SHA256SUMS.txt      (every file in this folder, relative paths)

    a zip of the same folder next to it, and a SHA256SUMS.txt next to the zip
    that covers the zip and every file inside the folder.

    The build always targets Release x64 and publishes self-contained, so the
    result runs on a machine with no .NET runtime installed and never depends on
    a Debug output.

    Usage:
        Build-Release.ps1 [-OutputRoot <folder>] [-Configuration Release]
#>
[CmdletBinding()]
param(
    [string] $OutputRoot    = 'E:\WEN Audio Bus Releases',
    [string] $Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'

$ProductName = 'WEN Audio Bus'
$Version     = '3.0.30'
$Runtime     = 'win-x64'
$PackageName = "WEN-Audio-Bus-$Version-Setup"

$repoRoot = Split-Path -Parent $PSScriptRoot
$project  = Join-Path $repoRoot 'src\WenAudioBus\WenAudioBus.csproj'
$docsDir  = Join-Path $repoRoot 'docs\release'
$dotnet   = 'C:\Program Files\dotnet\dotnet.exe'

if (-not (Test-Path -LiteralPath $dotnet)) {
    $dotnet = 'dotnet'
}

$stage  = Join-Path $OutputRoot $PackageName
$zip    = Join-Path $OutputRoot "$PackageName.zip"

Write-Host ''
Write-Host "$ProductName $Version - release build"
Write-Host '--------------------------------------------------------------'

# ---- 1. Clean staging ------------------------------------------------------
if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
if (Test-Path -LiteralPath $zip)   { Remove-Item -LiteralPath $zip -Force }
New-Item -ItemType Directory -Path $stage -Force | Out-Null

# ---- 2. Publish ------------------------------------------------------------
$payload = Join-Path $stage 'Payload'
Write-Host "  publishing $Configuration $Runtime (self-contained) ..."

$env:TEMP = 'E:\Temp'
$env:TMP  = 'E:\Temp'

& $dotnet publish $project -c $Configuration -r $Runtime --self-contained true `
    -p:PublishSingleFile=false -o $payload | Out-Host
if ($LASTEXITCODE -ne 0) {
    Write-Host "ERROR: publish failed with exit code $LASTEXITCODE" -ForegroundColor Red
    exit 1
}

$exe = Join-Path $payload 'WENAudioBus.exe'
if (-not (Test-Path -LiteralPath $exe)) {
    Write-Host 'ERROR: published payload has no executable.' -ForegroundColor Red
    exit 1
}

# ---- 2b. The package version must be the product's version -----------------
# The number is stated twice on purpose: the csproj stamps the assembly, this
# script names the folder and the zip. Every release has to move both, and the
# failure mode when one is forgotten is a package whose name disagrees with the
# binary inside it - which is exactly what shipped once. So the build refuses to
# pack a payload that says anything other than the version it is about to use.
$exeVersion = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($exe)
$payloadVersion = $exeVersion.FileVersion
if (-not [string]::IsNullOrWhiteSpace($payloadVersion)) {
    $verParts = $payloadVersion.Split('.')
    if ($verParts.Length -eq 4 -and $verParts[3] -eq '0') {
        $payloadVersion = ($verParts[0..2] -join '.')
    }
}
if ($payloadVersion -ne $Version) {
    Write-Host ''
    Write-Host "ERROR: the payload says $payloadVersion but this script packages $Version." -ForegroundColor Red
    Write-Host '       Bump <Version> in src/WenAudioBus/WenAudioBus.csproj,' -ForegroundColor Red
    Write-Host '       ProductInfo.cs, app.manifest and $Version here together.' -ForegroundColor Red

    # The publish already happened, so the staging folder holds a payload with
    # no installer in it. Take it away, or a half-built directory is left behind
    # that looks like a package somebody could run.
    if (Test-Path -LiteralPath $stage) {
        Microsoft.PowerShell.Management\Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
        Write-Host "       removed the half-built $stage" -ForegroundColor Red
    }

    exit 1
}

# ---- 3. Installer scripts --------------------------------------------------
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Install.ps1')   -Destination $stage -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Uninstall.ps1') -Destination $stage -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Install.cmd')   -Destination $stage -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Uninstall.cmd') -Destination $stage -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'README.txt')    -Destination $stage -Force

# ---- 4. Documentation ------------------------------------------------------
if (Test-Path -LiteralPath $docsDir) {
    Copy-Item -Path (Join-Path $docsDir '*') -Destination $stage -Force
}

# ---- 5. Build info ---------------------------------------------------------
$commit = 'unknown'
Push-Location $repoRoot
try {
    $commit = (& git rev-parse HEAD 2>$null)
}
finally {
    Pop-Location
}

$fileCount  = (Get-ChildItem -LiteralPath $payload -Recurse -File | Measure-Object).Count
$payloadSize = (Get-ChildItem -LiteralPath $payload -Recurse -File | Measure-Object -Property Length -Sum).Sum

$exeHash = (Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash

$info = @()
$info += "$ProductName $Version - release build information"
$info += "builtUtc        : $([DateTime]::UtcNow.ToString('o'))"
$info += "configuration   : $Configuration"
$info += "runtime         : $Runtime (self-contained)"
$info += "commit          : $commit"
$info += "productVersion  : $($exeVersion.ProductVersion)"
$info += "fileVersion     : $($exeVersion.FileVersion)"
$info += "payloadFiles    : $fileCount"
$info += "payloadBytes    : $payloadSize"
$info += "exeSha256       : $exeHash"
$info -join [Environment]::NewLine | Set-Content -LiteralPath (Join-Path $stage 'BUILD-INFO.txt') -Encoding UTF8

# ---- 6. Checksums of the package folder ------------------------------------
# Written before the zip so that the unpacked package can be verified in place,
# without the archive and without any network access.
Write-Host '  hashing package files ...'

$stageSums = Join-Path $stage 'SHA256SUMS.txt'
$stageLines = @()
$stageLines += "$ProductName $Version - package checksums (SHA-256)"
$stageLines += '================================================================'
$stageLines += ''
$stageFiles = Get-ChildItem -LiteralPath $stage -Recurse -File |
    Where-Object { $_.FullName -ne $stageSums } |
    Sort-Object FullName
foreach ($file in $stageFiles) {
    $relative = $file.FullName.Substring($stage.Length).TrimStart('\')
    $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    $stageLines += "$hash  $relative"
}
$stageLines -join [Environment]::NewLine |
    Set-Content -LiteralPath $stageSums -Encoding UTF8

# ---- 7. Zip ----------------------------------------------------------------
Write-Host '  packing ...'
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory(
    $stage, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $true)

# ---- 8. Checksums next to the zip ------------------------------------------
# One file that covers the archive itself and every file inside the folder, so
# a download can be verified before it is even unpacked.
$zipHash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
$zipSize = (Get-Item -LiteralPath $zip).Length

$outerSums = Join-Path $OutputRoot 'SHA256SUMS.txt'
$outerLines = @()
$outerLines += "$ProductName $Version - release checksums (SHA-256)"
$outerLines += '================================================================'
$outerLines += ''
$outerLines += "$zipHash  $(Split-Path -Leaf $zip)"
foreach ($file in $stageFiles) {
    $relative = $file.FullName.Substring($stage.Length).TrimStart('\')
    $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    $outerLines += "$hash  $PackageName/$relative"
}
$outerLines += ''
$outerLines += "zip bytes      : $zipSize"
$outerLines += "payload files  : $fileCount"
$outerLines += "payload bytes  : $payloadSize"
$outerLines -join [Environment]::NewLine |
    Set-Content -LiteralPath $outerSums -Encoding UTF8

Write-Host '--------------------------------------------------------------'
Write-Host "  folder : $stage"
Write-Host "  zip    : $zip"
Write-Host "  size   : $([Math]::Round($zipSize / 1MB, 1)) MB"
Write-Host "  sha256 : $zipHash"
Write-Host "  sums   : $outerSums"
Write-Host "           $(Join-Path $stage 'SHA256SUMS.txt')"
Write-Host ''
Write-Host '  Release package ready.' -ForegroundColor Green
Write-Host ''

exit 0
