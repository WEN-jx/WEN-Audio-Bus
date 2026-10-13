<#
    WEN Audio Bus - release builder.

    Produces the complete V1 delivery folder:

        <OutputRoot>\WEN-Audio-Bus-1.0.0-Setup\
            Install.cmd / Install.ps1
            Uninstall.cmd / Uninstall.ps1
            Payload\            (self-contained win-x64 program files)
            README.txt
            *.md                (release notes, user guide, limits, V2 list)
            BUILD-INFO.txt      (version, commit, hashes)

    and a zip of the same folder next to it.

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
$Version     = '1.0.0'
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

$exeVersion = [System.Diagnostics.FileVersionInfo]::GetVersionInfo($exe)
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

# ---- 6. Zip ----------------------------------------------------------------
Write-Host '  packing ...'
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory(
    $stage, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $true)

$zipHash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
$zipSize = (Get-Item -LiteralPath $zip).Length

Write-Host '--------------------------------------------------------------'
Write-Host "  folder : $stage"
Write-Host "  zip    : $zip"
Write-Host "  size   : $([Math]::Round($zipSize / 1MB, 1)) MB"
Write-Host "  sha256 : $zipHash"
Write-Host ''
Write-Host '  Release package ready.' -ForegroundColor Green
Write-Host ''

exit 0
