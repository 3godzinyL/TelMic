# TelMic — pobiera oficjalny pakiet VB-CABLE (VB-Audio) i umieszcza jego instalator
# w windows-app\installer\vbcable\, aby instalator TelMic mógł go dołączyć.
# WARUNEK: przeczytaj licencję VB-Audio (pkt 3.4 regulaminu pozwala na dystrybucję
# pakietu AS-IS); produkt VB-Audio jest donationware — rozważ wsparcie twórców.
#
# Użycie: .\scripts\fetch-vbcable.ps1 -AcceptLicense
param(
    [switch]$AcceptLicense,
    [string]$PackUrl = 'https://download.vb-audio.com/Drivers/VBCABLE_Driver_Pack46.zip'
)
$ErrorActionPreference = 'Stop'

if (-not $AcceptLicense) {
    throw 'Najpierw przeczytaj i zaakceptuj warunki VB-Audio (https://vb-audio.com/Services/licensing.htm, pkt 3.4), a potem uruchom z przełącznikiem -AcceptLicense.'
}

$Root = Split-Path -Parent $PSScriptRoot
$DestDir = Join-Path $Root 'windows-app\installer\vbcable'
$SrcDir = Join-Path $Root 'windows-app\installer\vbcable-src'
New-Item -ItemType Directory -Force $DestDir, $SrcDir | Out-Null

$Zip = Join-Path $SrcDir 'VBCABLE_Driver_Pack.zip'
Write-Host "Pobieram oficjalny pakiet VB-CABLE: $PackUrl"
Invoke-WebRequest $PackUrl -OutFile $Zip

$ExtractDir = Join-Path $SrcDir 'extracted'
if (Test-Path $ExtractDir) { Remove-Item $ExtractDir -Recurse -Force }
Expand-Archive -Path $Zip -DestinationPath $ExtractDir -Force

$Setup = Get-ChildItem $ExtractDir -Recurse -Filter 'VBCABLE_Setup_x64.exe' | Select-Object -First 1
if (-not $Setup) { throw 'Nie znaleziono VBCABLE_Setup_x64.exe w pobranym pakiecie. Sprawdź zawartość folderu vbcable-src.' }

Copy-Item $Setup.FullName (Join-Path $DestDir 'VBCABLE_Setup_x64.exe') -Force
Write-Host "Gotowe: $(Join-Path $DestDir 'VBCABLE_Setup_x64.exe')" -ForegroundColor Green
Write-Host 'Teraz zbuduj instalator: .\scripts\build-windows.ps1 — składnik „VB-CABLE” dołączy instalator sterownika.'
Write-Host 'Pamiętaj: to produkt VB-Audio (donationware). https://vb-audio.com/Cable/'
