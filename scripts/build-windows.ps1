# TelMic — budowanie aplikacji Windows i instalatora jednym poleceniem.
# Użycie (PowerShell):  .\scripts\build-windows.ps1            (buduje publish + instalator)
#                       .\scripts\build-windows.ps1 -NoInstaller (tylko publikacja aplikacji)
param([switch]$NoInstaller)
$ErrorActionPreference = 'Stop'

$Root = Split-Path -Parent $PSScriptRoot
$WinApp = Join-Path $Root 'windows-app'
$PublishDir = Join-Path $WinApp 'publish'
$Project = Join-Path $WinApp 'src\TelMic.Windows\TelMic.Windows.csproj'

if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
    throw 'Brak .NET SDK. Zainstaluj .NET 10 SDK z https://dotnet.microsoft.com/download (albo użyj Visual Studio 2026 z obciążeniem .NET desktop).'
}

Write-Host '== Testy jednostkowe Core ==' -ForegroundColor Cyan
dotnet test (Join-Path $WinApp 'tests\TelMic.Core.Tests\TelMic.Core.Tests.csproj') --nologo
if ($LASTEXITCODE -ne 0) { throw 'Testy nie przeszły — przerywam budowanie.' }

Write-Host '== Publikacja self-contained win-x64 ==' -ForegroundColor Cyan
if (Test-Path $PublishDir) { Remove-Item $PublishDir -Recurse -Force }
dotnet publish $Project -c Release -r win-x64 --self-contained true -o $PublishDir --nologo
if ($LASTEXITCODE -ne 0) { throw 'Publikacja nie powiodła się.' }
Write-Host "Opublikowano: $PublishDir"

if (-not $NoInstaller) {
    $Iss = Join-Path $WinApp 'installer\TelMic.iss'
    $Iscc = Get-Command iscc -ErrorAction SilentlyContinue
    if (-not $Iscc) {
        foreach ($candidate in @(
            "${env:ProgramFiles}\Inno Setup 6\ISCC.exe",
            "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
            "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe")) {
            if (Test-Path $candidate) { $Iscc = $candidate; break }
        }
    }
    if ($Iscc) {
        Write-Host '== Budowanie instalatora (Inno Setup) ==' -ForegroundColor Cyan
        & $Iscc $Iss
        if ($LASTEXITCODE -ne 0) { throw 'Budowanie instalatora nie powiodło się.' }
        Write-Host "Instalator: $(Join-Path $WinApp 'output\TelMic-Setup-1.0.0.exe')"
    } else {
        Write-Warning 'Nie znaleziono Inno Setup (ISCC.exe). Zainstaluj Inno Setup 6 z https://jrsoftware.org/isdl.php i uruchom ponownie — aplikacja jest już opublikowana w folderze publish.'
    }
}
Write-Host 'Gotowe.' -ForegroundColor Green
