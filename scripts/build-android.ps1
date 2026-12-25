# TelMic — budowanie aplikacji Android (Windows/PowerShell).
# Użycie: .\scripts\build-android.ps1 [-Release] [-Install]
param([switch]$Release, [switch]$Install)
$ErrorActionPreference = 'Stop'

$Root = Split-Path -Parent $PSScriptRoot
$App = Join-Path $Root 'android-app'
Set-Location $App

# 0) Narzędzia: Java 21 (JDK) + Android SDK — wykryj, a brakujące pobierz sam (lokalnie, za darmo).
function Find-Java21 {
    $cands = @()
    if ($env:JAVA_HOME) { $cands += $env:JAVA_HOME }
    $cands += (Join-Path $env:LOCALAPPDATA 'TelMic\jdk-21')
    $bases = @($env:ProgramFiles, ${env:ProgramFiles(x86)})
    foreach ($base in $bases) {
        if (-not $base) { continue }
        foreach ($pat in @('Microsoft\jdk-21*', 'Eclipse Adoptium\jdk-21*', 'Java\jdk-21*', 'Java\jdk-*', 'JetBrains\*\jbr')) {
            Get-ChildItem -Path (Join-Path $base $pat) -Directory -ErrorAction SilentlyContinue | ForEach-Object { $cands += $_.FullName }
        }
    }
    $cands += (Join-Path $env:ProgramFiles 'Android\Android Studio\jbr')
    foreach ($jh in $cands) {
        if (-not (Test-Path (Join-Path $jh 'bin\javac.exe'))) { continue }
        try {
            $verLine = (& (Join-Path $jh 'bin\java.exe') -version 2>&1 | Select-Object -First 1).ToString()
            if ($verLine -match '"(\d+)') {
                if ([int]$Matches[1] -ge 21) { return $jh }
            }
        } catch { }
    }
    return $null
}

function Test-SdkComplete($root) {
    if (-not $root -or -not (Test-Path $root)) { return $false }
    if (-not (Test-Path (Join-Path $root 'cmdline-tools\latest\bin\sdkmanager.bat'))) { return $false }
    $plat = (Test-Path (Join-Path $root 'platforms\android-37.0')) -or (Test-Path (Join-Path $root 'platforms\android-37'))
    if (-not $plat) { return $false }
    if (-not (Test-Path (Join-Path $root 'build-tools\37.0.0'))) { return $false }
    if (-not (Test-Path (Join-Path $root 'ndk\27.2.12479018'))) { return $false }
    if (-not (Test-Path (Join-Path $root 'cmake\3.22.1'))) { return $false }
    return $true
}

$javaHome = Find-Java21
if (-not $javaHome) {
    Write-Host 'Nie wykryto Javy 21 — pobieram Microsoft OpenJDK 21 (ok. 200 MB, tylko raz)…' -ForegroundColor Cyan
    $jdkZip = Join-Path $env:TEMP 'telmic-jdk21.zip'
    Invoke-WebRequest 'https://aka.ms/download-jdk/microsoft-jdk-21-windows-x64.zip' -OutFile $jdkZip -UseBasicParsing
    $jdkExtract = Join-Path $env:LOCALAPPDATA 'TelMic\jdk-extract'
    if (Test-Path $jdkExtract) { Remove-Item $jdkExtract -Recurse -Force }
    Expand-Archive $jdkZip -DestinationPath $jdkExtract -Force
    $javacFound = Get-ChildItem $jdkExtract -Recurse -Filter javac.exe | Select-Object -First 1
    if (-not $javacFound) { throw 'Pobrany JDK 21 nie zawiera javac.exe.' }
    $srcHome = Split-Path (Split-Path $javacFound.FullName -Parent) -Parent
    $destHome = Join-Path $env:LOCALAPPDATA 'TelMic\jdk-21'
    if (Test-Path $destHome) { Remove-Item $destHome -Recurse -Force }
    New-Item -ItemType Directory -Force (Split-Path $destHome -Parent) | Out-Null
    Move-Item $srcHome $destHome
    $javaHome = $destHome
    Write-Host "Zainstalowano Javę: $javaHome" -ForegroundColor Green
}
$env:JAVA_HOME = $javaHome
$env:PATH = "$javaHome\bin;$env:PATH"
Write-Host "Java 21: $javaHome"

$sdkCandidates = @($env:ANDROID_SDK_ROOT, $env:ANDROID_HOME,
    (Join-Path $env:LOCALAPPDATA 'Android\Sdk'),
    (Join-Path $env:LOCALAPPDATA 'TelMic\android-sdk')) | Where-Object { $_ }
$SdkRoot = $null
foreach ($cand in $sdkCandidates) { if (Test-Path $cand) { $SdkRoot = $cand; break } }
if (-not $SdkRoot) { $SdkRoot = Join-Path $env:LOCALAPPDATA 'TelMic\android-sdk' }
New-Item -ItemType Directory -Force $SdkRoot | Out-Null

if (-not (Test-SdkComplete $SdkRoot)) {
    Write-Host "Brakuje kompletnego Android SDK ($SdkRoot) — pobieram narzędzia Google i pakiety…" -ForegroundColor Cyan
    $manager = Join-Path $SdkRoot 'cmdline-tools\latest\bin\sdkmanager.bat'
    if (-not (Test-Path $manager)) {
        $cmdZip = Join-Path $env:TEMP 'telmic-cmdtools.zip'
        $urls = @(
            'https://dl.google.com/android/repository/commandlinetools-win-13114758_latest.zip',
            'https://dl.google.com/android/repository/commandlinetools-win-12266719_latest.zip',
            'https://dl.google.com/android/repository/commandlinetools-win-11076708_latest.zip')
        $downloaded = $false
        foreach ($u in $urls) {
            try {
                Invoke-WebRequest $u -OutFile $cmdZip -UseBasicParsing
                $downloaded = $true; break
            } catch { Write-Warning "Nie udało się pobrać z $u" }
        }
        if (-not $downloaded) { throw 'Nie udało się pobrać Android command-line tools z serwerów Google. Sprawdź internet.' }
        $cmdExtract = Join-Path $env:TEMP 'telmic-cmdtools-extract'
        if (Test-Path $cmdExtract) { Remove-Item $cmdExtract -Recurse -Force }
        Expand-Archive $cmdZip -DestinationPath $cmdExtract -Force
        $cmdSrc = Join-Path $cmdExtract 'cmdline-tools'
        if (-not (Test-Path $cmdSrc)) { $cmdSrc = $cmdExtract }
        $destLatest = Join-Path $SdkRoot 'cmdline-tools\latest'
        if (Test-Path $destLatest) { Remove-Item $destLatest -Recurse -Force }
        New-Item -ItemType Directory -Force (Join-Path $SdkRoot 'cmdline-tools') | Out-Null
        Move-Item $cmdSrc $destLatest
    }
    Write-Host 'Akceptuję licencje Android SDK i instaluję pakiety (platforma 37, NDK, CMake) — kilka minut…' -ForegroundColor Cyan
    $yes = (1..60 | ForEach-Object { 'y' }) -join "`r`n"
    $yes | & $manager --sdk_root="$SdkRoot" --licenses | Out-Null
    & $manager --sdk_root="$SdkRoot" 'platforms;android-37.0' 'build-tools;37.0.0' 'platform-tools' 'ndk;27.2.12479018' 'cmake;3.22.1'
    if ($LASTEXITCODE -ne 0) { throw 'Instalacja pakietów Android SDK nie powiodła się.' }
    Write-Host 'Android SDK gotowe.' -ForegroundColor Green
}
$env:ANDROID_SDK_ROOT = $SdkRoot
Write-Host "Android SDK: $SdkRoot"
"sdk.dir=$($SdkRoot -replace '\\', '/')" | Set-Content -Encoding ascii (Join-Path $App 'local.properties')

# 1) libopus (źródła) — potrzebne do kompilacji natywnej
$OpusConfigure = Join-Path $App 'app\src\main\cpp\opus\configure'
if (-not (Test-Path $OpusConfigure)) {
    Write-Host 'Pobieram libopus…' -ForegroundColor Cyan
    $tmp = Join-Path $env:TEMP "opus-1.6.1.zip"
    $url = 'https://downloads.xiph.org/releases/opus/opus-1.6.1.tar.gz'
    $tar = Join-Path $env:TEMP 'opus-1.6.1.tar.gz'
    Invoke-WebRequest $url -OutFile $tar
    $dest = Join-Path $App 'app\src\main\cpp'
    # tar.exe jest w Windows 10/11
    & tar.exe -xzf $tar -C $dest
    if (-not (Test-Path $OpusConfigure)) { throw 'Rozpakowanie libopus nie powiodło się.' }
    Write-Host 'libopus gotowy.'
}

# 2) Wrapper Gradle
if (-not (Test-Path (Join-Path $App 'gradlew.bat'))) {
    if (Get-Command gradle -ErrorAction SilentlyContinue) {
        Write-Host 'Generuję wrapper Gradle…' -ForegroundColor Cyan
        gradle wrapper --gradle-version 9.6.1 --distribution-type bin
    } else {
        throw 'Brak gradlew.bat i brak polecenia gradle w PATH. Zainstaluj Gradle 9.6.1 (https://gradle.org/install) lub Android Studio i uruchom ponownie.'
    }
}

# 3) Budowanie
$Task = if ($Release) { 'assembleRelease' } else { 'assembleDebug' }
if ($Release -and -not (Test-Path (Join-Path $App 'app\signing.properties'))) {
    Write-Warning 'Brak app\signing.properties — release będzie NIEpodpisany. Instrukcja podpisywania: docs\README_PL.md.'
}
Write-Host "Buduję: $Task" -ForegroundColor Cyan
& .\gradlew.bat $Task
if ($LASTEXITCODE -ne 0) { throw 'Budowanie nie powiodło się.' }

$Kind = if ($Release) { 'release' } else { 'debug' }
$ApkDir = Join-Path $App "app\build\outputs\apk\$Kind"
$Dist = Join-Path $Root 'dist'
New-Item -ItemType Directory -Force $Dist | Out-Null
Copy-Item (Join-Path $ApkDir '*.apk') $Dist -Force
$Apk = (Get-ChildItem $Dist -Filter *.apk | Select-Object -First 1).FullName
Write-Host "APK gotowy: $Apk" -ForegroundColor Green

if ($Install) {
    Write-Host 'Instaluję na telefon (adb install -r)…' -ForegroundColor Cyan
    $AdbCmds = @('adb')
    $adbCmd = Get-Command adb -ErrorAction SilentlyContinue
    $Adb = if ($null -ne $adbCmd) { $adbCmd.Source } else { $null }
    if (-not $Adb) {
        $cand = Join-Path $env:LOCALAPPDATA 'TelMic\platform-tools\adb.exe'
        if (Test-Path $cand) { $Adb = $cand }
    }
    if (-not $Adb) { throw 'Nie znaleziono adb. Zainstaluj platform-tools (Google) albo pobierz ADB z kreatora TelMic.' }
    & $Adb install -r $Apk
    Write-Host 'Zainstalowano. Otwórz TelMic na telefonie i dotknij „Połącz”.' -ForegroundColor Green
}
