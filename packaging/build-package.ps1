<#
.SYNOPSIS
    Baut DataSend und erzeugt daraus die verteilbaren Pakete.

.DESCRIPTION
    Veröffentlicht das Projekt mit dem .NET SDK als eine einzelne, eigenständige DataSend.exe
    (win-x64, die .NET-Laufzeit ist enthalten) und legt unter .\artifacts die Exe, ein portables
    ZIP-Archiv und auf Wunsch einen Installer ab.

.PARAMETER Version
    Versionsnummer in der Form 1.0.0. Sie steht in den Dateinamen und wird für diesen Build in die
    Exe geschrieben; datasend.csproj bleibt unverändert.
    Standard: die Version aus datasend.csproj.

.PARAMETER Configuration
    Build-Konfiguration. Standard: Release.

.PARAMETER RunTests
    Baut auch die Tests und führt sie aus. Schlagen sie fehl, entsteht kein Paket.

.PARAMETER Installer
    Erzeugt zusätzlich den Installer. Benötigt Inno Setup.

.PARAMETER IsccPath
    Pfad zur ISCC.exe, falls Inno Setup nicht am üblichen Ort installiert ist.

.PARAMETER CertificateFile
    PFX-Datei mit einem Code-Signing-Zertifikat. Ist sie angegeben, werden die Exe und der
    Installer signiert; ohne sie entstehen dieselben Dateien unsigniert. Benötigt signtool.exe
    aus dem Windows SDK.

.PARAMETER CertificatePassword
    Kennwort der PFX-Datei.

.PARAMETER CertificateThumbprint
    Fingerabdruck eines Code-Signing-Zertifikats aus dem Zertifikatsspeicher des Benutzers, statt
    einer PFX-Datei – für das Signieren auf dem eigenen Rechner.

.EXAMPLE
    ./packaging/build-package.ps1 -Version 1.0.0 -RunTests -Installer
#>
[CmdletBinding()]
param(
    [string]$Version,
    [string]$Configuration = 'Release',
    [switch]$RunTests,
    [switch]$Installer,
    [string]$IsccPath,
    [string]$CertificateFile,
    [string]$CertificatePassword,
    [string]$CertificateThumbprint
)

$ErrorActionPreference = 'Stop'

# Projektstamm = übergeordnetes Verzeichnis dieses Skripts.
$root = Split-Path -Parent $PSScriptRoot
$projectFile = Join-Path $root 'datasend.csproj'
if (-not (Test-Path $projectFile)) {
    throw "datasend.csproj wurde unter '$projectFile' nicht gefunden."
}
$testProject = Join-Path $root 'DataSend.Tests\DataSend.Tests.csproj'

function Resolve-Iscc {
    if ($IsccPath) {
        if (Test-Path $IsccPath) { return $IsccPath }
        throw "ISCC.exe wurde unter '$IsccPath' nicht gefunden."
    }

    $command = Get-Command 'ISCC.exe' -ErrorAction SilentlyContinue
    if ($command) { return $command.Source }

    $candidates = @(
        (Join-Path $env:ProgramFiles 'Inno Setup 7\ISCC.exe'),
        (Join-Path ${env:ProgramFiles(x86)} 'Inno Setup 6\ISCC.exe')
    )
    foreach ($c in $candidates) {
        if (Test-Path $c) { return $c }
    }

    throw 'ISCC.exe konnte nicht gefunden werden. Bitte Inno Setup installieren oder -IsccPath angeben.'
}

function Resolve-SignTool {
    $command = Get-Command 'signtool.exe' -ErrorAction SilentlyContinue
    if ($command) { return $command.Source }

    $kits = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
    if (Test-Path $kits) {
        $found = Get-ChildItem -Path $kits -Recurse -Filter 'signtool.exe' -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -match '\\x64\\' } |
            Sort-Object FullName -Descending | Select-Object -First 1
        if ($found) { return $found.FullName }
    }
    throw 'signtool.exe konnte nicht gefunden werden. Bitte das Windows SDK installieren oder ohne -CertificateFile bauen.'
}

# Signiert mit Zeitstempel: Die Signatur bleibt so auch gültig, wenn das Zertifikat abgelaufen ist.
function Invoke-Sign([string]$File) {
    if (-not $signTool) { return }
    $arguments = @('sign', '/fd', 'SHA256', '/tr', 'http://timestamp.digicert.com', '/td', 'SHA256',
        '/d', 'DataSend', '/du', 'https://github.com/DSchuppelius/datasend')
    if ($CertificateFile) {
        $arguments += @('/f', $CertificateFile)
        if ($CertificatePassword) { $arguments += @('/p', $CertificatePassword) }
    } else {
        $arguments += @('/sha1', $CertificateThumbprint)
    }
    & $signTool @arguments $File
    if ($LASTEXITCODE -ne 0) {
        throw "Signieren von '$File' fehlgeschlagen (ExitCode $LASTEXITCODE)."
    }
    Write-Host "Signiert: $File" -ForegroundColor Green
}

# Version bestimmen und prüfen, bevor etwas gebaut wird.
if (-not $Version) {
    $match = [regex]::Match([IO.File]::ReadAllText($projectFile), '<Version>([^<]+)</Version>')
    if (-not $match.Success) {
        throw "Keine <Version> in '$projectFile' gefunden."
    }
    $Version = $match.Groups[1].Value
}
if ($Version -notmatch '^\d+\.\d+\.\d+$') {
    throw "Ungültige Version '$Version'. Erwartet wird die Form 1.0.0."
}

# Fehlende Werkzeuge sollen auffallen, bevor der Build läuft.
if (-not (Get-Command 'dotnet' -ErrorAction SilentlyContinue)) {
    throw 'dotnet wurde nicht gefunden. Bitte das .NET 10 SDK installieren.'
}
$iscc = if ($Installer) { Resolve-Iscc }
$signTool = $null
if ($CertificateFile -or $CertificateThumbprint) {
    if ($CertificateFile -and -not (Test-Path $CertificateFile)) {
        throw "Das Zertifikat wurde unter '$CertificateFile' nicht gefunden."
    }
    $signTool = Resolve-SignTool
}

if ($RunTests) {
    & dotnet test $testProject -c $Configuration --nologo
    if ($LASTEXITCODE -ne 0) {
        throw "Tests fehlgeschlagen (ExitCode $LASTEXITCODE)."
    }
}

$artifacts = Join-Path $root 'artifacts'
$publishDir = Join-Path $artifacts 'publish'
if (Test-Path $publishDir) {
    Remove-Item $publishDir -Recurse -Force
}
New-Item -ItemType Directory -Force -Path $publishDir | Out-Null

# Eine Exe ohne Begleitdateien: Die .NET-Laufzeit und alle Bibliotheken stecken darin, auf dem
# Zielrechner muss nichts installiert sein. Die Komprimierung hält sie dabei handlich.
& dotnet publish $projectFile -c $Configuration -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:EnableCompressionInSingleFile=true -p:DebugType=none `
    -p:Version=$Version -o $publishDir --nologo
if ($LASTEXITCODE -ne 0) {
    throw "Build fehlgeschlagen (ExitCode $LASTEXITCODE)."
}

$publishedExe = Join-Path $publishDir 'DataSend.exe'
if (-not (Test-Path $publishedExe)) {
    throw "DataSend.exe wurde unter '$publishDir' nicht gefunden."
}
# Läge neben der Exe noch etwas, liefe sie allein nicht – und im Installer würde es fehlen.
$extra = @(Get-ChildItem -Path $publishDir -Recurse -File | Where-Object { $_.FullName -ne $publishedExe })
if ($extra.Count -gt 0) {
    throw "Neben DataSend.exe liegen unerwartete Dateien: $(($extra | ForEach-Object Name) -join ', ')"
}

# Vor dem Kopieren und Einpacken, damit alle drei Pakete die signierte Exe enthalten.
Invoke-Sign $publishedExe

$exePath = Join-Path $artifacts 'DataSend.exe'
Copy-Item -LiteralPath $publishedExe -Destination $exePath -Force
Write-Host ""
Write-Host "Exe abgelegt: $exePath" -ForegroundColor Green

$zipPath = Join-Path $artifacts "DataSend-$Version.zip"
if (Test-Path $zipPath) {
    Remove-Item $zipPath -Force
}
Compress-Archive -Path $publishedExe, (Join-Path $root 'LICENSE'), (Join-Path $root 'README.md'), (Join-Path $root 'README.en.md') `
    -DestinationPath $zipPath -CompressionLevel Optimal
Write-Host "Paket erstellt: $zipPath" -ForegroundColor Green

if ($Installer) {
    & $iscc "/DAppVersion=$Version" "/DBuildDir=$publishDir" '/Qp' (Join-Path $PSScriptRoot 'DataSend.iss')
    if ($LASTEXITCODE -ne 0) {
        throw "Installer fehlgeschlagen (ExitCode $LASTEXITCODE)."
    }
    Invoke-Sign (Join-Path $artifacts "DataSend-Setup-$Version.exe")
    Write-Host "Installer erstellt: $(Join-Path $artifacts "DataSend-Setup-$Version.exe")" -ForegroundColor Green
}
